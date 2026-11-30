using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Evidence;

internal sealed class VaultTemplateService
{
    private readonly string _directory;

    public VaultTemplateService(VaultContext context) =>
        _directory = Path.Combine(context.Root, ".evidence", "templates");

    public IReadOnlyList<string> GetNames()
    {
        if (!Directory.Exists(_directory))
            return [];
        return Directory.EnumerateFiles(_directory, "*.md")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public string Read(string name)
    {
        var path = Path.Combine(_directory, SafeName(name) + ".md");
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
    }

    public bool Save(string name, string content, string? oldName = null)
    {
        var safeName = SafeName(name);
        if (safeName.Length == 0)
            return false;
        Directory.CreateDirectory(_directory);
        VaultFileService.WriteAtomic(Path.Combine(_directory, safeName + ".md"),
            new UTF8Encoding(false).GetBytes(content));
        if (!string.IsNullOrWhiteSpace(oldName) &&
            !oldName.Equals(safeName, StringComparison.OrdinalIgnoreCase))
            File.Delete(Path.Combine(_directory, SafeName(oldName) + ".md"));
        return true;
    }

    public void Delete(string name) =>
        File.Delete(Path.Combine(_directory, SafeName(name) + ".md"));

    private static string SafeName(string name) =>
        string.Join('_', name.Trim().Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
}
