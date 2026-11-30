using System;
using System.Runtime.Versioning;
using Avalonia.Threading;
using Microsoft.Win32;

namespace Evidence;

internal sealed class IdleLockService : IDisposable
{
    private readonly Action _onLock;
    private readonly DispatcherTimer _idleTimer = new();
    private bool _lockOnMinimize;
    private bool _lockOnSessionSwitch;
    private bool _sessionSubscribed;
    private bool _disposed;

    public IdleLockService(Action onLock)
    {
        _onLock = onLock;
        _idleTimer.Tick += (_, _) => Lock();
    }

    public bool IsIdleTimerEnabled => _idleTimer.IsEnabled;

        public void Configure(int minutes, bool lockOnMinimize, bool lockOnSessionSwitch)
    {
        _lockOnMinimize = lockOnMinimize;
        _lockOnSessionSwitch = lockOnSessionSwitch && OperatingSystem.IsWindows();
        _idleTimer.Stop();
        if (minutes is 5 or 10 or 30)
        {
            _idleTimer.Interval = TimeSpan.FromMinutes(minutes);
            _idleTimer.Start();
        }
        UpdateSessionSubscription();
    }

        public void NotifyActivity()
    {
        if (!_idleTimer.IsEnabled)
            return;
        _idleTimer.Stop();
        _idleTimer.Start();
    }

    public void NotifyMinimized()
    {
        if (_lockOnMinimize)
            Lock();
    }

        public void LockNow() => Lock();

    private void Lock()
    {
        if (_disposed)
            return;
        _idleTimer.Stop();
        _onLock();
    }

    private void UpdateSessionSubscription()
    {
        if (!OperatingSystem.IsWindows())
            return;
        if (_lockOnSessionSwitch && !_sessionSubscribed)
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            _sessionSubscribed = true;
        }
        else if (!_lockOnSessionSwitch && _sessionSubscribed)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _sessionSubscribed = false;
        }
    }

    [SupportedOSPlatform("windows")]
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or
            SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            Lock();
    }

    public void Dispose()
    {
        _disposed = true;
        _idleTimer.Stop();
        if (_sessionSubscribed && OperatingSystem.IsWindows())
            SystemEvents.SessionSwitch -= OnSessionSwitch;
        _sessionSubscribed = false;
    }
}
