using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Evidence;

internal static class AttachmentCleanupService
{
        public static IReadOnlyList<string> FindUnusedAttachments(IEnumerable<string> attachmentPaths,
        IEnumerable<string> noteTexts)
    {
        var texts = noteTexts.Where(text => text.Length > 0).ToArray();
        return attachmentPaths
            .Where(path => !IsReferenced(path, texts))
            .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static bool IsReferenced(string path, IReadOnlyList<string> texts)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0)
            return true;
        foreach (var text in texts)
        {
            if (text.Contains(name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
