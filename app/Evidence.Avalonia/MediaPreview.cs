using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LibVLCSharp.Shared;

namespace Evidence;

internal static class MediaPreview
{
    public static (Control Content, IDisposable? Disposable, string Name)? Create(string path)
    {
        var source = MediaSource.Open(path);
        if (source is null)
            return null;
        var name = source.Name;
        var extension = Path.GetExtension(name).ToLowerInvariant();
        switch (extension)
        {
            case ".gif":
            {
                try
                {
                    var gif = source.Stream is null
                        ? new GifAnimationView(source.FilePath!)
                        : new GifAnimationView(source.Stream);
                    source.Dispose();
                    return (new Border { Child = gif, Padding = new Thickness(8) }, gif, name);
                }
                catch (Exception exception) when (exception is IOException or ArgumentException or
                                                   NotSupportedException or InvalidOperationException or
                                                   UnauthorizedAccessException)
                {
                    source.Dispose();
                    return null;
                }
            }
            case ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".svg":
            {
                try
                {
                    var bitmap = MediaEmbed.LoadPreviewBitmap(source);
                    if (bitmap is null)
                    {
                        source.Dispose();
                        return null;
                    }
                    source.Dispose();
                    return (new Border
                    {
                        Padding = new Thickness(8),
                        Child = new Image { Source = bitmap, Stretch = Stretch.Uniform }
                    }, bitmap, name);
                }
                catch (Exception exception) when (exception is IOException or ArgumentException or
                                                   NotSupportedException or InvalidOperationException)
                {
                    source.Dispose();
                    return null;
                }
            }
            case ".mp4" or ".m4v" or ".mov" or ".webm":
            {
                var video = new VideoPlayerView(source);
                if (video.Player is null)
                {
                    video.Dispose();
                    return null;
                }
                return (video, video, name);
            }
            case ".mp3" or ".m4a" or ".wav" or ".ogg" or ".flac":
                return CreateAudio(source, name);
            default:
                source.Dispose();
                return null;
        }
    }

    private static (Control Content, IDisposable? Disposable, string Name)? CreateAudio(MediaSource source,
        string name)
    {
        var player = MediaEngine.CreatePlayer();
        if (player is null)
        {
            source.Dispose();
            return null;
        }
        var media = source.CreateMedia();
        var play = new Button
        {
            Content = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M8 5v14l11-7z"),
                Fill = Brushes.White,
                Width = 22,
                Height = 22,
                Stretch = Stretch.Uniform
            },
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            Background = new SolidColorBrush(Color.Parse("#0A84FF")),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var title = new TextBlock
        {
            Text = name,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Brushes.White
        };
        var glyph = (Avalonia.Controls.Shapes.Path)play.Content!;
        play.Click += (_, _) =>
        {
            if (player.IsPlaying)
            {
                player.SetPause(true);
                glyph.Data = Geometry.Parse("M8 5v14l11-7z");
                return;
            }
            if (player.Media is null)
            {
                player.Play(media);
                return;
            }
            player.SetPause(false);
            glyph.Data = Geometry.Parse("M6 5h4v14H6zM14 5h4v14h-4z");
        };
        var content = new StackPanel
        {
            Spacing = 18,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title, play }
        };
        return (content, new PreviewResources(player, media, source), name);
    }

    private sealed class PreviewResources(MediaPlayer player, Media media, MediaSource source) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                player.Stop();
            }
            catch (Exception exception) when (exception is VLCException or ObjectDisposedException)
            {
            }
            player.Dispose();
            media.Dispose();
            source.Dispose();
        }
    }
}
