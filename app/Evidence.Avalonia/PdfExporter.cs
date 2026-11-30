using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SkiaSharp;

namespace Evidence;

internal static class PdfExporter
{
    private const float PageWidth = 595f;
    private const float PageHeight = 842f;
    private const float Margin = 56f;
    private const float BodySize = 11f;
    private const float LineFactor = 1.45f;

    public static void Write(ExportDocument document, string outputPath)
    {
        using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
        using var pdf = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata
        {
            Title = document.Title,
            Creator = "evidence",
            Producer = "evidence"
        });
        var layout = new Layout(pdf);
        layout.DrawTitle(document.Title);
        foreach (var block in document.Blocks)
            layout.Draw(block);
        layout.Finish();
    }

    private sealed class Layout
    {
        private readonly SKDocument _document;
        private readonly SKTypeface _regular;
        private readonly SKTypeface _bold;
        private readonly SKTypeface _italic;
        private readonly SKTypeface _boldItalic;
        private readonly SKTypeface _mono;
        private readonly Dictionary<(bool Bold, bool Italic, bool Mono, int Size), SKFont> _fonts = [];
        private SKCanvas? _canvas;
        private float _y;

        public Layout(SKDocument document)
        {
            _document = document;
            _regular = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
            _bold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? _regular;
            _italic = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Italic) ?? _regular;
            _boldItalic = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.BoldItalic) ?? _bold;
            _mono = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.FromFamilyName("Courier New") ?? _regular;
            NewPage();
        }

        private float MaxWidth => PageWidth - Margin * 2;

        private void NewPage()
        {
            if (_canvas is not null)
                _document.EndPage();
            _canvas = _document.BeginPage(PageWidth, PageHeight);
            _canvas.Clear(SKColors.White);
            _y = Margin;
        }

        private void EnsureSpace(float height)
        {
            if (_y + height > PageHeight - Margin)
                NewPage();
        }

        private SKFont Font(bool bold, bool italic, bool mono, float size)
        {
            var key = (bold, italic, mono, (int)Math.Round(size));
            if (_fonts.TryGetValue(key, out var cached))
                return cached;
            var typeface = mono ? _mono
                : bold && italic ? _boldItalic
                : bold ? _bold
                : italic ? _italic
                : _regular;
            var font = new SKFont(typeface, size);
            _fonts[key] = font;
            return font;
        }

        private static SKPaint Ink(SKColor color) => new()
        {
            Color = color,
            IsAntialias = true
        };

        public void DrawTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
                return;
            var font = Font(bold: true, italic: false, mono: false, 22f);
            foreach (var line in Wrap(title, font, MaxWidth))
            {
                EnsureSpace(30f);
                _canvas!.DrawText(line, Margin, _y + font.Size, SKTextAlign.Left, font, Ink(SKColors.Black));
                _y += font.Size * 1.35f;
            }
            _y += 10f;
        }

        public void Draw(ExportBlock block)
        {
            switch (block.Kind)
            {
                case ExportBlockKind.Heading1:
                case ExportBlockKind.Heading2:
                case ExportBlockKind.Heading3:
                    DrawHeading(block, block.Kind switch
                    {
                        ExportBlockKind.Heading1 => 18f,
                        ExportBlockKind.Heading2 => 14f,
                        _ => 12.5f
                    });
                    break;
                case ExportBlockKind.Paragraph:
                    DrawRuns(block.Runs, 0f);
                    _y += 4f;
                    break;
                case ExportBlockKind.BulletItem:
                    DrawRuns([new ExportRun("\u2022  "), .. block.Runs], 14f);
                    _y += 3f;
                    break;
                case ExportBlockKind.NumberedItem:
                    DrawRuns([new ExportRun(block.Number + ".  "), .. block.Runs], 14f);
                    _y += 3f;
                    break;
                case ExportBlockKind.Quote:
                    DrawQuote(block);
                    break;
                case ExportBlockKind.Code:
                    DrawCode(block.Text);
                    break;
                case ExportBlockKind.Separator:
                    EnsureSpace(14f);
                    using (var paint = new SKPaint
                           {
                               Color = new SKColor(0xC8, 0xC8, 0xD0),
                               StrokeWidth = 0.8f,
                               IsAntialias = true,
                               Style = SKPaintStyle.Stroke
                           })
                        _canvas!.DrawLine(Margin, _y + 6f, PageWidth - Margin, _y + 6f, paint);
                    _y += 16f;
                    break;
                case ExportBlockKind.Image:
                    DrawImage(block);
                    break;
                case ExportBlockKind.Table:
                    DrawTable(block.Rows);
                    break;
            }
        }

        private void DrawHeading(ExportBlock block, float size)
        {
            _y += 6f;
            var font = Font(bold: true, italic: false, mono: false, size);
            foreach (var line in Wrap(block.Text, font, MaxWidth))
            {
                EnsureSpace(size * 1.5f);
                _canvas!.DrawText(line, Margin, _y + font.Size, SKTextAlign.Left, font, Ink(SKColors.Black));
                _y += font.Size * 1.35f;
            }
            _y += 4f;
        }

        private void DrawRuns(IReadOnlyList<ExportRun> runs, float indent)
        {
            var x = Margin + indent;
            var lineStart = true;
            foreach (var run in runs)
            {
                var size = run.Monospace ? BodySize - 1f : BodySize;
                var font = Font(run.Bold, run.Italic, run.Monospace, size);
                var color = run.Monospace ? new SKColor(0x3A, 0x3A, 0x4A) : SKColors.Black;
                foreach (var token in Tokenize(run.Text))
                {
                    if (token.Length == 0)
                        continue;
                    var width = font.MeasureText(token);
                    var available = PageWidth - Margin - x;
                    if (!lineStart && width > available)
                    {
                        _y += font.Size * LineFactor;
                        x = Margin + indent;
                        lineStart = true;
                        if (token == " ")
                            continue;
                    }
                    if (lineStart && token == " ")
                        continue;
                    EnsureSpace(font.Size * LineFactor);
                    _canvas!.DrawText(token, x, _y + font.Size, SKTextAlign.Left, font, Ink(color));
                    x += width;
                    lineStart = false;
                }
            }
            _y += BodySize * LineFactor;
        }

        private void DrawQuote(ExportBlock block)
        {
            var startY = _y;
            DrawRuns(block.Runs, 16f);
            using var paint = new SKPaint
            {
                Color = new SKColor(0xB8, 0xB8, 0xC4),
                StrokeWidth = 2f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };
            _canvas!.DrawLine(Margin + 5f, startY, Margin + 5f, _y - 4f, paint);
        }

        private void DrawCode(string text)
        {
            var font = Font(bold: false, italic: false, mono: true, BodySize - 1.5f);
            var lines = new List<string>();
            foreach (var raw in text.Replace("\t", "    ").Split('\n'))
                lines.AddRange(Wrap(raw.Length == 0 ? " " : raw, font, MaxWidth - 12f));
            var height = lines.Count * font.Size * 1.35f + 10f;
            EnsureSpace(height);
            using (var background = new SKPaint
                   {
                       Color = new SKColor(0xF2, 0xF2, 0xF7),
                       IsAntialias = true,
                       Style = SKPaintStyle.Fill
                   })
            {
                _canvas!.DrawRoundRect(
                    new SKRect(Margin - 4f, _y - 2f, PageWidth - Margin + 4f, _y + height - 4f), 4f, 4f,
                    background);
            }
            foreach (var line in lines)
            {
                EnsureSpace(font.Size * 1.35f);
                _canvas!.DrawText(line, Margin + 4f, _y + font.Size, SKTextAlign.Left, font,
                    Ink(new SKColor(0x2A, 0x2A, 0x36)));
                _y += font.Size * 1.35f;
            }
            _y += 8f;
        }

        private void DrawImage(ExportBlock block)
        {
            if (block.ImagePath is null || !ExportImageAccess.TryRead(block, out var source))
                return;
            SKBitmap? bitmap = null;
            try
            {
                bitmap = SKBitmap.Decode(source);
                if (bitmap is null)
                    return;
                var scale = Math.Min(1f, MaxWidth / bitmap.Width);
                var width = bitmap.Width * scale;
                var height = bitmap.Height * scale;
                EnsureSpace(height + 8f);
                using var image = SKImage.FromBitmap(bitmap);
                using var paint = new SKPaint { IsAntialias = true };
                _canvas!.DrawImage(image, new SKRect(Margin, _y, Margin + width, _y + height),
                    new SKSamplingOptions(SKFilterMode.Linear), paint);
                _y += height + 8f;
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or
                                               NotSupportedException or InvalidOperationException)
            {
            }
            finally
            {
                bitmap?.Dispose();
            }
        }

        private void DrawTable(IReadOnlyList<List<string>> rows)
        {
            if (rows.Count == 0)
                return;
            var columns = Math.Max(1, rows.Max(row => row.Count));
            var columnWidth = MaxWidth / columns;
            var font = Font(bold: false, italic: false, mono: false, BodySize - 0.5f);
            using var border = new SKPaint
            {
                Color = new SKColor(0xC8, 0xC8, 0xD2),
                StrokeWidth = 0.6f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };
            foreach (var row in rows)
            {
                var cellLines = new List<List<string>>();
                var height = 0f;
                for (var column = 0; column < columns; column++)
                {
                    var text = column < row.Count ? row[column] : string.Empty;
                    var lines = Wrap(text, font, columnWidth - 8f);
                    cellLines.Add(lines);
                    height = Math.Max(height, lines.Count * font.Size * 1.3f + 6f);
                }
                EnsureSpace(height);
                for (var column = 0; column < columns; column++)
                {
                    var left = Margin + column * columnWidth;
                    _canvas!.DrawRect(new SKRect(left, _y, left + columnWidth, _y + height), border);
                    var textY = _y + 3f;
                    foreach (var line in cellLines[column])
                    {
                        _canvas.DrawText(line, left + 4f, textY + font.Size, SKTextAlign.Left, font,
                            Ink(SKColors.Black));
                        textY += font.Size * 1.3f;
                    }
                }
                _y += height;
            }
            _y += 8f;
        }

        private static IEnumerable<string> Tokenize(string text)
        {
            var token = new System.Text.StringBuilder();
            foreach (var character in text)
            {
                if (char.IsWhiteSpace(character))
                {
                    if (token.Length > 0)
                    {
                        yield return token.ToString();
                        token.Clear();
                    }
                    yield return " ";
                }
                else
                {
                    token.Append(character);
                }
            }
            if (token.Length > 0)
                yield return token.ToString();
        }

        private static List<string> Wrap(string text, SKFont font, float maxWidth)
        {
            var lines = new List<string>();
            var current = new System.Text.StringBuilder();
            foreach (var token in Tokenize(text))
            {
                if (token == " " && current.Length == 0)
                    continue;
                var candidate = current + token;
                if (font.MeasureText(candidate.ToString()) <= maxWidth || current.Length == 0)
                {
                    current.Append(token);
                    continue;
                }
                lines.Add(current.ToString().TrimEnd());
                current.Clear();
                if (token != " ")
                    current.Append(token);
            }
            lines.Add(current.ToString().TrimEnd());
            return lines;
        }

        public void Finish()
        {
            if (_canvas is not null)
                _document.EndPage();
            _canvas = null;
            _document.Close();
            foreach (var font in _fonts.Values)
                font.Dispose();
            _fonts.Clear();
        }
    }
}
