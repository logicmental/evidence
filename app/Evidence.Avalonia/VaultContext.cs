using System.IO;

namespace Evidence;

internal sealed class VaultContext
{
    public VaultContext(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Path.Combine(Root, ".evidence"));
    }

    public string Root { get; }
}
