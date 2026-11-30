using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace Evidence;

internal sealed class SearchIndex
{
    public const int MinimumNotes = 100;

    private readonly string _databasePath;
    private int _revision;

    public SearchIndex(string databasePath)
    {
        SQLitePCL.Batteries_V2.Init();
        _databasePath = Path.GetFullPath(databasePath);
    }

    public bool IsReady { get; private set; }

    public void MarkDirty()
    {
        IsReady = false;
        Interlocked.Increment(ref _revision);
    }

    public Task SynchronizeAsync(IReadOnlyList<SearchDocument> documents, IProgress<int>? progress,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Synchronize(documents, progress, cancellationToken), cancellationToken);

        public Task<IReadOnlySet<string>> SearchAsync(string queryText,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Search(queryText), cancellationToken);

    public IReadOnlySet<string> Search(string queryText)
    {
        var words = Regex.Split(queryText, @"[^\p{L}\p{N}_-]+", RegexOptions.CultureInvariant)
            .Where(word => word.Length > 0).ToArray();
        if (words.Length == 0)
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path FROM notes_fts WHERE notes_fts MATCH $query ORDER BY rank";
        command.Parameters.AddWithValue("$query", string.Join(" AND ",
            words.Select(word => $"\"{word.Replace("\"", "\"\"", StringComparison.Ordinal)}\"*")));
        using var reader = command.ExecuteReader();
        var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
            matches.Add(reader.GetString(0));
        return matches;
    }

    private void Synchronize(IReadOnlyList<SearchDocument> documents, IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var revision = Volatile.Read(ref _revision);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        using var connection = OpenConnection();
        using (var schema = connection.CreateCommand())
        {
            schema.CommandText = """
                PRAGMA secure_delete = ON;
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS documents (
                    path TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    tags TEXT NOT NULL,
                    modified_ticks INTEGER NOT NULL,
                    length INTEGER NOT NULL
                );
                CREATE VIRTUAL TABLE IF NOT EXISTS notes_fts USING fts5(path, title, content, tags);
                """;
            schema.ExecuteNonQuery();
        }

        var indexed = new Dictionary<string, (string Title, string Tags, long ModifiedTicks, long Length)>(
            StringComparer.OrdinalIgnoreCase);
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT path, title, tags, modified_ticks, length FROM documents";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                indexed[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2),
                    reader.GetInt64(3), reader.GetInt64(4));
        }

        using var transaction = connection.BeginTransaction();
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            INSERT INTO documents(path, title, tags, modified_ticks, length)
            VALUES($path, $title, $tags, $modified, $length)
            ON CONFLICT(path) DO UPDATE SET title=excluded.title, tags=excluded.tags,
                modified_ticks=excluded.modified_ticks, length=excluded.length;
            """;
        var pathParameter = update.Parameters.Add("$path", SqliteType.Text);
        var titleParameter = update.Parameters.Add("$title", SqliteType.Text);
        var tagsParameter = update.Parameters.Add("$tags", SqliteType.Text);
        var modifiedParameter = update.Parameters.Add("$modified", SqliteType.Integer);
        var lengthParameter = update.Parameters.Add("$length", SqliteType.Integer);

        using var removeFts = connection.CreateCommand();
        removeFts.Transaction = transaction;
        removeFts.CommandText = "DELETE FROM notes_fts WHERE path = $path";
        var removePathParameter = removeFts.Parameters.Add("$path", SqliteType.Text);
        using var insertFts = connection.CreateCommand();
        insertFts.Transaction = transaction;
        insertFts.CommandText =
            "INSERT INTO notes_fts(path, title, content, tags) VALUES($path, $title, $content, $tags)";
        var ftsPathParameter = insertFts.Parameters.Add("$path", SqliteType.Text);
        var ftsTitleParameter = insertFts.Parameters.Add("$title", SqliteType.Text);
        var contentParameter = insertFts.Parameters.Add("$content", SqliteType.Text);
        var ftsTagsParameter = insertFts.Parameters.Add("$tags", SqliteType.Text);

        var currentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < documents.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var document = documents[index];
            currentPaths.Add(document.Path);
            var hasCurrent = indexed.TryGetValue(document.Path, out var previous);
            if (!hasCurrent || previous.Title != document.Title || previous.Tags != document.Tags ||
                previous.ModifiedTicks != document.LastWriteUtcTicks || previous.Length != document.Length)
            {
                var content = document.ReadContent();
                pathParameter.Value = document.Path;
                titleParameter.Value = document.Title;
                tagsParameter.Value = document.Tags;
                modifiedParameter.Value = document.LastWriteUtcTicks;
                lengthParameter.Value = document.Length;
                update.ExecuteNonQuery();

                removePathParameter.Value = document.Path;
                removeFts.ExecuteNonQuery();
                ftsPathParameter.Value = document.Path;
                ftsTitleParameter.Value = document.Title;
                contentParameter.Value = content;
                ftsTagsParameter.Value = document.Tags;
                insertFts.ExecuteNonQuery();
            }
            progress?.Report((index + 1) * 100 / Math.Max(1, documents.Count));
        }

        foreach (var obsolete in indexed.Keys.Where(path => !currentPaths.Contains(path)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var remove = connection.CreateCommand();
            remove.Transaction = transaction;
            remove.CommandText = "DELETE FROM documents WHERE path = $path";
            remove.Parameters.AddWithValue("$path", obsolete);
            remove.ExecuteNonQuery();
            removePathParameter.Value = obsolete;
            removeFts.ExecuteNonQuery();
        }

        transaction.Commit();
        IsReady = revision == Volatile.Read(ref _revision);
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString());
        connection.Open();
        return connection;
    }
}
