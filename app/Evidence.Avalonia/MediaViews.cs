using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibVLCSharp.Shared;
using SkiaSharp;

namespace Evidence;

internal sealed class VideoPlayerView : Grid, IDisposable
{
    private readonly Image _screen = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch
    };

    private readonly MediaPlayer? _player;
    private readonly Media? _media;
    private readonly MediaSource? _source;
    private readonly object _gate = new();
    private WriteableBitmap? _frameBitmap;
    private byte[]? _copyBuffer;
    private IntPtr _buffer;
    private int _width;
    private int _height;
    private int _pitch;
    private bool _framePending;
    private bool _disposed;

        public VideoPlayerView(MediaSource source, string? stateKey = null)
    {
        ClipToBounds = true;
        Background = Brushes.Black;
        Children.Add(_screen);
        _source = source;
        _player = MediaEngine.CreatePlayer();
        if (_player is null)
        {
            Children.Add(BuildFallback(source.Name));
            return;
        }

        _player.SetVideoFormatCallbacks(OnFormat, null);
        _player.SetVideoCallbacks(OnLock, null, OnDisplay);

        
        
        var storeKey = stateKey ?? source.Name;
        MediaPlaybackState? saved = MediaPlaybackStore.TryGet(storeKey, out var stored) ? stored : null;
        PositionRestored = saved is null || saved.Value.Position <= 0;
        if (saved is { } state)
        {
            _player.Volume = (int)Math.Clamp(Math.Round(state.Volume * 100), 0, 100);
            _player.Mute = state.Muted;
            var restored = false;
            _player.Playing += (_, _) =>
            {
                if (restored)
                    return;
                restored = true;
                RestorePosition(state);
            };
        }

        _media = source.CreateMedia();
        
        
        if (saved is { Position: > 0 } start)
            _media.AddOption(":start-time=" + start.Position.ToString(CultureInfo.InvariantCulture));
        _player.Play(_media);
    }

    public MediaPlayer? Player => _player;

        public bool PositionRestored { get; private set; }

    private void RestorePosition(MediaPlaybackState saved)
    {
        if (_player is null)
            return;
        try
        {
            if (saved.Position > 0)
                _player.Time = (long)(saved.Position * 1000);
            _player.SetPause(!saved.Playing);
        }
        catch (Exception exception) when (exception is VLCException or ObjectDisposedException)
        {
        }
        finally
        {
            PositionRestored = true;
        }
    }

        private uint OnFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height,
        ref uint pitches, ref uint lines)
    {
        var chromaBytes = System.Text.Encoding.ASCII.GetBytes("RV32\0");
        Marshal.Copy(chromaBytes, 0, chroma, 4);
        var pitch = (int)(width * 4);
        lock (_gate)
        {
            if (_buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(_buffer);
            _width = (int)width;
            _height = (int)height;
            _pitch = pitch;
            _buffer = Marshal.AllocHGlobal(pitch * _height);
            pitches = (uint)pitch;
            lines = height;
        }
        return 0;
    }

    private IntPtr OnLock(IntPtr opaque, IntPtr planes)
    {
        lock (_gate)
        {
            if (_buffer != IntPtr.Zero)
                Marshal.WriteIntPtr(planes, _buffer);
            return _buffer;
        }
    }

    private void OnDisplay(IntPtr opaque, IntPtr picture)
    {
        lock (_gate)
        {
            if (_framePending || _disposed || _buffer == IntPtr.Zero)
                return;
            _framePending = true;
        }
        Dispatcher.UIThread.Post(PaintFrame, DispatcherPriority.Render);
    }

    private void PaintFrame()
    {
        int width;
        int height;
        int pitch;
        IntPtr buffer;
        lock (_gate)
        {
            _framePending = false;
            if (_disposed || _buffer == IntPtr.Zero)
                return;
            width = _width;
            height = _height;
            pitch = _pitch;
            buffer = _buffer;
            if (_frameBitmap is null || _frameBitmap.PixelSize.Width != width ||
                _frameBitmap.PixelSize.Height != height)
            {
                _frameBitmap?.Dispose();
                _frameBitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Opaque);
                _screen.Source = _frameBitmap;
            }
            using var locked = _frameBitmap.Lock();
            var frameBytes = pitch * height;
            if (_copyBuffer is null || _copyBuffer.Length < frameBytes)
                _copyBuffer = new byte[frameBytes];
            Marshal.Copy(buffer, _copyBuffer, 0, frameBytes);
            var rowLength = width * 4;
            if (locked.RowBytes == rowLength)
            {
                Marshal.Copy(_copyBuffer, 0, locked.Address, frameBytes);
            }
            else
            {
                for (var row = 0; row < height; row++)
                {
                    Marshal.Copy(_copyBuffer, row * pitch, IntPtr.Add(locked.Address, row * locked.RowBytes),
                        rowLength);
                }
            }
        }
        _screen.InvalidateVisual();
    }

    private static Control BuildFallback(string name) => new Border
    {
        Background = new SolidColorBrush(Color.Parse("#1C1C1E")),
        Child = new TextBlock
        {
            Text = name,
            FontSize = 11,
            Foreground = Brushes.White,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        }
    };

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
        }
        try
        {
            _player?.Stop();
        }
        catch (Exception exception) when (exception is VLCException or ObjectDisposedException)
        {
        }
        _player?.Dispose();
        _media?.Dispose();
        _source?.Dispose();
        _frameBitmap?.Dispose();
        _frameBitmap = null;
    }
}

internal sealed class GifAnimationView : Grid, IDisposable
{
    
    
    private const int MaxFrames = 48;
    private const long MemoryBudgetBytes = 40L * 1024 * 1024;
    private const int BytesPerPixel = 4;
    private readonly List<Bitmap> _frames = [];
    private readonly List<int> _delays = [];
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly DispatcherTimer _timer = new();
    private int _index;
    private bool _disposed;

    public GifAnimationView(string path)
    {
        Children.Add(_image);
        try
        {
            using var stream = File.OpenRead(path);
            Load(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _frames.Clear();
        }
        InitializePlayback();
    }

        public GifAnimationView(Stream stream)
    {
        Children.Add(_image);
        Load(stream);
        InitializePlayback();
    }

    private void InitializePlayback()
    {
        if (_frames.Count == 0)
            return;
        _image.Source = _frames[0];
        if (_frames.Count == 1)
            return;
        _timer.Tick += (_, _) =>
        {
            
            
            if (_disposed || _frames.Count == 0)
                return;
            
            _index = (_index + 1) % _frames.Count;
            _image.Source = _frames[_index];
            _timer.Interval = TimeSpan.FromMilliseconds(_delays[_index]);
        };
        _timer.Interval = TimeSpan.FromMilliseconds(_delays[0]);
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!_disposed && _frames.Count > 1)
            _timer.Start();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => _timer.Stop();

    public int FrameCount => _frames.Count;

    private void Load(Stream stream)
    {
        
        
        try
        {
            using var codec = SKCodec.Create(stream);
            if (codec is null)
                return;
            var count = Math.Clamp(codec.FrameCount, 1, MaxFrames);
            var scale = FrameScale(codec.Info.Width, codec.Info.Height, count);
            var width = Math.Max(1, (int)Math.Ceiling(codec.Info.Width * scale));
            var height = Math.Max(1, (int)Math.Ceiling(codec.Info.Height * scale));
            var info = new SKImageInfo(width, height);
            
            
            
            using var canvas = new SKBitmap(info);
            using var snapshot = new SKBitmap(info);
            for (var index = 0; index < count; index++)
            {
                var options = index == 0 ? new SKCodecOptions(0) : new SKCodecOptions(index, index - 1);
                var result = codec.GetPixels(info, canvas.GetPixels(), options);
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                    break;
                canvas.CopyTo(snapshot);
                using var image = SKImage.FromBitmap(snapshot);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                if (data is null)
                    break;
                using var frameStream = data.AsStream();
                _frames.Add(new Bitmap(frameStream));
                var duration = index < codec.FrameInfo.Length ? codec.FrameInfo[index].Duration : 100;
                _delays.Add(Math.Clamp(duration <= 0 ? 100 : duration, 20, 1000));
            }
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or
                                           NotSupportedException or InvalidOperationException or
                                           UnauthorizedAccessException)
        {
            _frames.Clear();
        }
    }

        private static double FrameScale(int width, int height, int frames)
    {
        var pixels = (double)Math.Max(1, width) * Math.Max(1, height);
        var budgetPixels = MemoryBudgetBytes / (double)(BytesPerPixel * Math.Max(1, frames));
        return pixels <= budgetPixels ? 1 : Math.Sqrt(budgetPixels / pixels);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        AttachedToVisualTree -= OnAttached;
        DetachedFromVisualTree -= OnDetached;
        
        _image.Source = null;
        foreach (var frame in _frames)
            frame.Dispose();
        _frames.Clear();
        _delays.Clear();
    }
}
