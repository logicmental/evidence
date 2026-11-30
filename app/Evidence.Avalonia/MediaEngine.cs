using System;
using System.IO;
using LibVLCSharp.Shared;

namespace Evidence;

internal static class MediaEngine
{
    private static readonly object Gate = new();
    private static LibVLC? _instance;
    private static bool _attempted;

        public static string? Failure { get; private set; }

    public static LibVLC? Instance
    {
        get
        {
            lock (Gate)
            {
                if (_attempted)
                    return _instance;
                _attempted = true;
                _instance = CreateCore();
                return _instance;
            }
        }
    }

    public static bool IsAvailable => Instance is not null;

        public static MediaPlayer? CreatePlayer()
    {
        var libVlc = Instance;
        if (libVlc is null)
            return null;
        try
        {
            return new MediaPlayer(libVlc);
        }
        catch (Exception exception) when (exception is InvalidOperationException or
                                           DllNotFoundException or VLCException or TypeInitializationException)
        {
            Failure = exception.Message;
            return null;
        }
    }

    private static LibVLC? CreateCore()
    {
        try
        {
            Core.Initialize();
        }
        catch (Exception exception) when (exception is DllNotFoundException or
                                           InvalidOperationException or FileNotFoundException or
                                           TypeInitializationException)
        {
            
            foreach (var candidate in new[]
                     {
                         Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64"),
                         Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x86"),
                         Path.Combine(AppContext.BaseDirectory, "libvlc")
                     })
            {
                if (!Directory.Exists(candidate))
                    continue;
                try
                {
                    Core.Initialize(candidate);
                    return new LibVLC("--no-video-title-show", "--quiet");
                }
                catch (Exception retry) when (retry is DllNotFoundException or
                                               InvalidOperationException or VLCException or
                                               TypeInitializationException)
                {
                    Failure = retry.Message;
                }
            }
            Failure = exception.Message;
            return null;
        }

        try
        {
            return new LibVLC("--no-video-title-show", "--quiet");
        }
        catch (Exception exception) when (exception is VLCException or InvalidOperationException or
                                           TypeInitializationException)
        {
            Failure = exception.Message;
            return null;
        }
    }
}
