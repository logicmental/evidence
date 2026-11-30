using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Evidence.Avalonia.Tests;

public sealed class AsyncIOTests
{
    [Fact]
    public async Task WriteAtomicAsyncWritesAndReplacesFile()
    {
        var directory = Path.Combine(Path.GetTempPath(),
            "evidence-async-" + Guid.NewGuid().ToString("N"));
        try
        {
            var file = Path.Combine(directory, "nested", "note.md");
            await VaultFileService.WriteAtomicAsync(file, "first"u8.ToArray());
            Assert.Equal("first", await File.ReadAllTextAsync(file));

            await VaultFileService.WriteAtomicAsync(file, "second"u8.ToArray());
            Assert.Equal("second", await File.ReadAllTextAsync(file));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task BackgroundRefreshWorkerCoalescesBurst()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new BackgroundRefreshWorker(
            () =>
            {
                Interlocked.Increment(ref calls);
                completed.TrySetResult();
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(60), cancellation.Token);
        worker.Start();
        try
        {
            for (var index = 0; index < 30; index++)
                worker.Request();
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            
            await Task.Delay(150);
            Assert.Equal(1, Volatile.Read(ref calls));
        }
        finally
        {
            await worker.StopAsync();
        }
    }

    [Fact]
    public async Task SearchIndexAsyncSearchMatchesSynchronousResult()
    {
        var directory = Path.Combine(Path.GetTempPath(),
            "evidence-index-" + Guid.NewGuid().ToString("N"));
        try
        {
            var index = new SearchIndex(Path.Combine(directory, ".evidence", "search-index.sqlite3"));
            SearchDocument[] documents =
            [
                new("alpha.md", "Alpha note", string.Empty, 1, 10, () => "alpha body"),
                new("beta.md", "Beta note", string.Empty, 2, 10, () => "beta body")
            ];
            await index.SynchronizeAsync(documents, null);
            Assert.True(index.IsReady);

            var synchronous = index.Search("alpha");
            var asynchronous = await index.SearchAsync("alpha");
            Assert.Equal(synchronous, asynchronous);
            Assert.Contains("alpha.md", asynchronous);
            Assert.DoesNotContain("beta.md", asynchronous);
        }
        finally
        {
            
            SqliteConnection.ClearAllPools();
            for (var attempt = 0; attempt < 10 && Directory.Exists(directory); attempt++)
            {
                try
                {
                    Directory.Delete(directory, true);
                    break;
                }
                catch (IOException)
                {
                    await Task.Delay(50);
                }
            }
        }
    }
}
