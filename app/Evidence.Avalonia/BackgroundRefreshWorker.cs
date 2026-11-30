using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Evidence;

internal sealed class BackgroundRefreshWorker
{
    private readonly Channel<byte> _requests = Channel.CreateUnbounded<byte>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Func<Task> _refreshAsync;
    private readonly TimeSpan _debounce;
    private readonly CancellationToken _cancellationToken;
    private Task? _loop;

    public BackgroundRefreshWorker(Func<Task> refreshAsync, TimeSpan debounce,
        CancellationToken cancellationToken)
    {
        _refreshAsync = refreshAsync;
        _debounce = debounce;
        _cancellationToken = cancellationToken;
    }

    public void Start() => _loop = Task.Run(ConsumeAsync, _cancellationToken);

        public void Request() => _requests.Writer.TryWrite(0);

        public async Task StopAsync()
    {
        _requests.Writer.TryComplete();
        if (_loop is null)
            return;
        try
        {
            await _loop;
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ConsumeAsync()
    {
        try
        {
            while (await _requests.Reader.WaitToReadAsync(_cancellationToken))
            {
                
                
                await Task.Delay(_debounce, _cancellationToken);
                while (_requests.Reader.TryRead(out _))
                {
                }
                await _refreshAsync();
            }
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
        }
    }
}
