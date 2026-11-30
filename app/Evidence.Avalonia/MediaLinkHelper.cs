using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Evidence;

internal static class MediaLinkHelper
{
    public static string Escape(string url)
    {
        var decoded = url;
        if (url.Contains('%'))
        {
            try
            {
                decoded = Uri.UnescapeDataString(url);
            }
            catch (UriFormatException)
            {
                decoded = url;
            }
        }

        return string.Join('/', decoded.Split('/').Select(Uri.EscapeDataString));
    }

        public static string NormalizeReference(string line, string noteDirectory, string fullPath)
    {
        
        var match = Regex.Match(line, @"\]\((?<target><[^>]+>|.+)\)$");
        if (!match.Success)
            return line;
        var target = match.Groups["target"].Value.Trim('<', '>');
        try
        {
            var decoded = target.Contains('%') ? Uri.UnescapeDataString(target) : target;
            var resolved = Path.GetFullPath(Path.Combine(
                noteDirectory, decoded.Replace('/', Path.DirectorySeparatorChar)));
            if (!string.Equals(resolved, fullPath, StringComparison.OrdinalIgnoreCase))
                return line;
            var relative = Path.GetRelativePath(noteDirectory, fullPath).Replace('\\', '/');
            return line[..match.Index] + "](<" + Escape(relative) + ">)" +
                   line[(match.Index + match.Length)..];
        }
        catch (Exception exception) when (exception is UriFormatException or ArgumentException or
                                           NotSupportedException or PathTooLongException)
        {
            return line;
        }
    }
}
