using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SkiaSharp;

namespace Evidence;

internal static class RtfExporter
{
    public static void Write(ExportDocument document, string outputPath) =>
        File.WriteAllText(outputPath, Build(document), new UTF8Encoding(false));

    private static string Build(ExportDocument document)
    {
        var rtf = new StringBuilder();
        rtf.Append("{\\rtf1\\ansi\\ansicpg1251\\deff0")
            .Append("{\\fonttbl{\\f0\\fswiss Segoe UI;}{\\f1\\fmodern Consolas;}}")
            .Append("\\viewkind4\\uc1\\pard\\f0\\fs22 ");
        if (document.Title.Length > 0)
        {
            rtf.Append("\\pard\\qc\\b\\fs40 ").Append(Escape(document.Title))
                .Append("\\b0\\fs22\\par\\pard\\ql ");
        }

        foreach (var block in document.Blocks)
            AppendBlock(rtf, block);
        rtf.Append('}');
        return rtf.ToString();
    }

    private static void AppendBlock(StringBuilder rtf, ExportBlock block)
    {
        switch (block.Kind)
        {
            case ExportBlockKind.Heading1:
                rtf.Append("\\pard\\b\\fs36 ").Append(Runs(block.Runs)).Append("\\b0\\fs22\\par ");
                break;
            case ExportBlockKind.Heading2:
                rtf.Append("\\pard\\b\\fs30 ").Append(Runs(block.Runs)).Append("\\b0\\fs22\\par ");
                break;
            case ExportBlockKind.Heading3:
                rtf.Append("\\pard\\b\\fs26 ").Append(Runs(block.Runs)).Append("\\b0\\fs22\\par ");
                break;
            case ExportBlockKind.Paragraph:
                rtf.Append("\\pard ").Append(Runs(block.Runs)).Append("\\par ");
                break;
            case ExportBlockKind.BulletItem:
                rtf.Append("\\pard\\li360\\fi-360 \\u8226?\\tab ").Append(Runs(block.Runs))
                    .Append("\\par ");
                break;
            case ExportBlockKind.NumberedItem:
                rtf.Append("\\pard\\li360\\fi-360 ").Append(block.Number.ToString(CultureInfo.InvariantCulture))
                    .Append(".\\tab ").Append(Runs(block.Runs)).Append("\\par ");
                break;
            case ExportBlockKind.Quote:
                rtf.Append("\\pard\\li720\\i ").Append(Runs(block.Runs)).Append("\\i0\\par ");
                break;
            case ExportBlockKind.Code:
                foreach (var line in block.Text.Split('\n'))
                {
                    rtf.Append("\\pard\\f1\\fs20 ").Append(Escape(line.Length == 0 ? " " : line))
                        .Append("\\f0\\fs22\\par ");
                }
                break;
            case ExportBlockKind.Separator:
                rtf.Append("\\pard\\qc \\u8212?\\u8212?\\u8212?\\par ");
                break;
            case ExportBlockKind.Image:
                if (block.ImagePath is not null)
                    AppendImage(rtf, block);
                break;
            case ExportBlockKind.Table:
                AppendTable(rtf, block.Rows);
                break;
        }
    }

    private static string Runs(IReadOnlyList<ExportRun> runs)
    {
        var builder = new StringBuilder();
        foreach (var run in runs)
        {
            if (run.Monospace)
                builder.Append("\\f1\\fs20 ");
            if (run.Bold)
                builder.Append("\\b ");
            if (run.Italic)
                builder.Append("\\i ");
            builder.Append(Escape(run.Text));
            if (run.Italic)
                builder.Append("\\i0 ");
            if (run.Bold)
                builder.Append("\\b0 ");
            if (run.Monospace)
                builder.Append("\\f0\\fs22 ");
        }
        return builder.ToString();
    }

    private static void AppendTable(StringBuilder rtf, IReadOnlyList<List<string>> rows)
    {
        if (rows.Count == 0)
            return;
        var columns = rows.Max(row => row.Count);
        foreach (var row in rows)
        {
            rtf.Append("\\trowd\\trgaph108");
            for (var column = 0; column < columns; column++)
                rtf.Append("\\cellx").Append((column + 1) * 2000);
            for (var column = 0; column < columns; column++)
            {
                var text = column < row.Count ? row[column] : string.Empty;
                rtf.Append("\\pard\\intbl ").Append(Escape(text)).Append("\\cell ");
            }
            rtf.Append("\\row ");
        }
    }

        private static void AppendImage(StringBuilder rtf, ExportBlock block)
    {
        if (!ExportImageAccess.TryRead(block, out var source))
            return;
        byte[] bytes;
        int width;
        int height;
        try
        {
            using var original = SKBitmap.Decode(source);
            if (original is null || original.Width <= 0 || original.Height <= 0)
                return;
            using var image = SKImage.FromBitmap(original);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            if (data is null)
                return;
            bytes = data.ToArray();
            width = original.Width;
            height = original.Height;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or
                                           NotSupportedException)
        {
            return;
        }

        
        var goalWidth = Math.Min(width * 15, 8640);
        var goalHeight = (int)(goalWidth * (double)height / Math.Max(1, width));
        rtf.Append("\\pard{\\pict\\pngblip\\picw").Append(width).Append("\\pich").Append(height)
            .Append("\\picwgoal").Append(goalWidth).Append("\\pichgoal").Append(goalHeight).Append('\n')
            .Append(Convert.ToHexString(bytes))
            .Append("}\\par ");
    }

        private static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length + 8);
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\' or '{' or '}':
                    builder.Append('\\').Append(character);
                    break;
                case '\n':
                    builder.Append("\\line ");
                    break;
                case '\t':
                    builder.Append("\\tab ");
                    break;
                default:
                    if (character is >= ' ' and <= '~')
                        builder.Append(character);
                    else if (character >= 128)
                        builder.Append("\\u").Append((short)character).Append('?');
                    break;
            }
        }
        return builder.ToString();
    }
}
