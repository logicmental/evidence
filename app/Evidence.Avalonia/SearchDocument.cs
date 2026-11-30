using System;

namespace Evidence;

internal sealed record SearchDocument(
    string Path,
    string Title,
    string Tags,
    long LastWriteUtcTicks,
    long Length,
    Func<string> ReadContent);
