using System.Collections.Generic;

namespace Evidence;

internal sealed record EncryptedNotePayload(string Title, string Content,
    IReadOnlyList<string> Tags, IReadOnlyDictionary<string, string>? Metadata = null)
{
    public static EncryptedNotePayload Create(string title, string content, IEnumerable<string> tags,
        IReadOnlyDictionary<string, string>? metadata = null) =>
        new(title, content, [.. tags], metadata);
}
