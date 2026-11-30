using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using CodeWF.Avalonia.Markdown.Controls;
using CodeWF.Avalonia.Markdown.Rendering;
using LibVLCSharp.Shared;
using Markdig.Syntax;
using SkiaSharp;
using Svg.Skia;

namespace Evidence;

internal readonly record struct MediaEmbedSize(double Width, double Height);

internal static class MediaEmbed
{
        private static readonly Regex SingleLinkPattern = new(
        @"^\s*!?\[(?<label>[^\]]*)\]\(\s*(?:<(?<target>[^>]+)>|(?<plain>[^)\s]+))\s*\)\s*$",
        RegexOptions.Compiled);

    private static string LinkTarget(Match match) =>
        (match.Groups["target"].Success ? match.Groups["target"].Value
            : match.Groups["plain"].Value).Trim();

    private static readonly HashSet<string> AudioExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".wav", ".ogg", ".flac" };

        private static readonly HashSet<string> VideoExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".webm" };

        private static readonly Dictionary<string, Bitmap> Bitmaps = new(StringComparer.OrdinalIgnoreCase);

    private static Func<string, Task>? _openPreview;
    private static Func<string, Task>? _removeMedia;
    private static Func<string>? _removeLabel;
    private static Func<string, MediaEmbedSize?>? _getSize;
    private static Action<string, MediaEmbedSize>? _setSize;
    private static Func<string, PixelPoint, Task>? _moveMedia;

    public static void Register(Func<string, Task> openPreview, Func<string, Task> removeMedia,
        Func<string> removeLabel, Func<string, MediaEmbedSize?>? getSize = null,
        Action<string, MediaEmbedSize>? setSize = null, Func<string, PixelPoint, Task>? moveMedia = null)
    {
        _openPreview = openPreview;
        _removeMedia = removeMedia;
        _removeLabel = removeLabel;
        _getSize = getSize;
        _setSize = setSize;
        _moveMedia = moveMedia;
        MarkdownViewer.RegisterImageControlFactory(CreateImageControl);
        MarkdownViewer.RegisterBlockRenderer(new MediaBlockRenderer());
    }

    private static Control CreateImageControl(IMarkdownRenderContext context, string url, string alt)
    {
        var path = ResolveLocalPath(context.ImageBasePath, url);
        using var media = path is null ? null : MediaSource.Open(path);
        if (media is null)
        {
            var chip = BuildChip(string.IsNullOrWhiteSpace(alt) ? FileNameOf(url) : alt, "Image", path,
                play: false);
            MakeMediaInteractive(chip, path, openPreview: true, allowDrag: true);
            return chip;
        }
        
        
        if (IsGifName(media.Name) &&
            BuildAnimatedGif(string.IsNullOrWhiteSpace(alt) ? media.Name : alt, path!, media) is { } gif)
            return gif;
        if (LoadBitmap(path!, media) is not { } bitmap)
        {
            var chip = BuildChip(string.IsNullOrWhiteSpace(alt) ? FileNameOf(url) : alt, "Image", path,
                play: false);
            MakeMediaInteractive(chip, path, openPreview: true, allowDrag: true);
            return chip;
        }

        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            MaxHeight = 360,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var stored = GetStoredSize(path!);
        if (stored is { } size)
        {
            image.Width = size.Width;
            image.Height = size.Height;
            image.MaxHeight = double.PositiveInfinity;
        }

        
        
        var layer = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        layer.Children.Add(image);
        layer.Children.Add(BuildRemoveArea(path));
        var resize = BuildResizeGrip(path!,
            () => image.Bounds.Width > 0 && image.Bounds.Height > 0
                ? image.Bounds.Size
                : stored is { } fallback ? new Size(fallback.Width, fallback.Height) : new Size(320, 200),
            (width, height) =>
            {
                image.Width = width;
                image.Height = height;
                image.MaxHeight = double.PositiveInfinity;
            }, minWidth: 64, minHeight: 48);
        ToolTip.SetTip(resize, "Resize");
        layer.Children.Add(resize);
        var frame = new Border
        {
            Classes = { "embed-image" },
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = layer
        };
        ToolTip.SetTip(frame, string.IsNullOrWhiteSpace(alt) ? Path.GetFileName(path) : alt);
        MakeMediaInteractive(image, path, openPreview: true, allowDrag: true);
        return frame;
    }

        private sealed class MediaBlockRenderer : IMarkdownBlockRenderer
    {
        public Control? TryRender(Block block, string? sourceMarkdown, IMarkdownRenderContext context)
        {
            if (block is not ParagraphBlock || sourceMarkdown is null)
                return null;
            var match = SingleLinkPattern.Match(sourceMarkdown);
            if (!match.Success)
                return null;
            var target = LinkTarget(match);
            var path = ResolveLocalPath(context.ImageBasePath, target);
            if (path is null)
                return null;
            var media = MediaSource.Open(path);
            if (media is null)
                return null;
            
            
            var extension = Path.GetExtension(media.Name);
            var isVideo = VideoExtensions.Contains(extension) || VideoExtensions.Contains(Path.GetExtension(target));
            var isAudio = AudioExtensions.Contains(extension) || AudioExtensions.Contains(Path.GetExtension(target));
            if (!isVideo && !isAudio)
            {
                
                
                media.Dispose();
                return null;
            }
            if (!MediaEngine.IsAvailable)
            {
                media.Dispose();
                return BuildUnavailableCard(media.Name, path, MediaEngine.Failure);
            }
            var label = match.Groups["label"].Value;
            var name = string.IsNullOrWhiteSpace(label) ? media.Name : label;
            return isVideo ? BuildVideoPlayer(name, path, media) : BuildAudioPlayer(name, path, media);
        }
    }

    private static Control BuildUnavailableCard(string name, string path, string? reason)
    {
        var chip = BuildChip(name, "Media", path, play: true);
        if (!string.IsNullOrWhiteSpace(reason))
            ToolTip.SetTip(chip, reason);
        MakeMediaInteractive(chip, path, openPreview: true, allowDrag: false);
        return chip;
    }

        private static Control BuildVideoPlayer(string name, string path, MediaSource media)
    {
        var view = new VideoPlayerView(media, path);
        if (view.Player is not { } player)
        {
            view.Dispose();
            return BuildUnavailableCard(name, path, MediaEngine.Failure);
        }
        var transport = BuildTransport(player, path, TimeSpan.FromMilliseconds(300),
            positionRestored: () => view.PositionRestored);
        var stored = GetStoredSize(path);
        var pager = new StackPanel
        {
            Children =
            {
                BuildPlayerHeader(name, path),
                new Border
                {
                    Height = 270,
                    Background = Brushes.Black,
                    Child = view
                },
                transport
            }
        };
        Border? frame = null;
        var height = stored?.Height ?? 320;
        var resize = BuildResizeGrip(path,
            () => new Size(frame?.Bounds.Width is > 0 ? frame.Bounds.Width : 520,
                height > 0 ? height : 320),
            (width, newHeight) =>
            {
                if (frame is not null)
                    frame.Width = width;
                ((Border)pager.Children[1]).Height = Math.Max(160, newHeight - 60);
                height = newHeight;
            }, minWidth: 320, minHeight: 200);
        ToolTip.SetTip(resize, "Resize");
        var header = (Grid)pager.Children[0];
        Grid.SetColumn(resize, 2);
        header.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto");
        header.Children.Add(resize);
        frame = new Border
        {
            Classes = { "embed-video" },
            Width = stored?.Width ?? 520,
            HorizontalAlignment = HorizontalAlignment.Left,
            ClipToBounds = true,
            Child = pager
        };
        ToolTip.SetTip(frame, name);
        MakeMediaInteractive(pager.Children[0], path, openPreview: false, allowDrag: true);
        
        frame.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) => ScrollNoteOver(frame, e),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        
        view.DetachedFromVisualTree += (_, _) =>
        {
            SavePlayerState(player, path);
            view.Dispose();
        };
        var shell = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        shell.Children.Add(frame);
        shell.Children.Add(BuildRemoveArea(path));
        return shell;
    }

    private static Control BuildPlayerHeader(string name, string path)
    {
        var title = new TextBlock
        {
            Text = name,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 420,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brushes.White
        };
        var header = new Grid
        {
            Classes = { "embed-drag" },
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            Height = 30,
            Margin = new Thickness(12, 0, 8, 0)
        };
        header.Children.Add(title);
        return header;
    }

        private static Control BuildAudioPlayer(string name, string path, MediaSource source)
    {
        var player = MediaEngine.CreatePlayer();
        if (player is null)
        {
            source.Dispose();
            return BuildUnavailableCard(name, path, MediaEngine.Failure);
        }
        var restored = MediaPlaybackStore.TryGet(path, out var savedState) ? savedState : (MediaPlaybackState?)null;
        
        var positionApplied = restored is null || restored.Value.Position <= 0;
        var media = source.CreateMedia();
        
        media.AddOption(":start-paused");
        
        
        if (restored is { Position: > 0 } saved)
            media.AddOption(":start-time=" + saved.Position.ToString(CultureInfo.InvariantCulture));
        if (restored is { } state)
        {
            var applied = false;
            player.Playing += (_, _) =>
            {
                if (applied)
                    return;
                applied = true;
                try
                {
                    if (state.Position > 0)
                        player.Time = (long)(state.Position * 1000);
                    
                    player.SetPause(!state.Playing);
                }
                catch (Exception exception) when (exception is ObjectDisposedException or VLCException)
                {
                }
                finally
                {
                    positionApplied = true;
                }
            };
        }
        player.Play(media);

        var title = new TextBlock
        {
            Text = name,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            MaxWidth = 250,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var meta = new PathIcon
        {
            Data = Geometry.Parse("M12 3v10.55A4 4 0 1 0 14 17V7h4V3h-6z"),
            Width = 14,
            Height = 14,
            Classes = { "audio-meta-icon" },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 1)
        };
        ToolTip.SetTip(meta, "Audio");

        var transport = BuildTransport(player, path, TimeSpan.FromMilliseconds(300), compact: true,
            positionRestored: () => positionApplied);
        var textGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Margin = new Thickness(0, 9, 6, 0)
        };
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        titleRow.Children.Add(title);
        Grid.SetColumn(meta, 1);
        titleRow.Children.Add(meta);
        textGrid.Children.Add(titleRow);
        Grid.SetRow(transport, 1);
        textGrid.Children.Add(transport);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto")
        };
        grid.Children.Add(textGrid);
        Grid.SetColumn(textGrid, 1);

        var card = new Border
        {
            Classes = { "embed-audio" },
            Width = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = grid
        };
        ToolTip.SetTip(card, name);
        MakeMediaInteractive(textGrid, path, openPreview: false, allowDrag: true);

        var shell = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        shell.Children.Add(card);
        shell.Children.Add(BuildRemoveArea(path));
        card.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) => ScrollNoteOver(card, e),
            RoutingStrategies.Tunnel, handledEventsToo: true);

        card.DetachedFromVisualTree += (_, _) =>
        {
            SavePlayerState(player, path);
            player.Dispose();
            media.Dispose();
            source.Dispose();
        };
        return shell;
    }

        private static Control BuildTransport(MediaPlayer player, string path, TimeSpan interval,
        bool compact = false, Func<bool>? positionRestored = null)
    {
        var playGlyph = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M8 5v14l11-7z"),
            Fill = compact ? Brushes.White : Brushes.White,
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var playButton = new Button
        {
            Classes = { compact ? "audio-play" : "video-play" },
            Content = playGlyph,
            Margin = compact ? new Thickness(12, 13, 12, 13) : new Thickness(10, 6, 10, 6)
        };
        ToolTip.SetTip(playButton, "Play");

        var time = new TextBlock
        {
            Text = "0:00 / 0:00",
            Classes = { "audio-time" },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        };
        if (!compact)
            time.Foreground = Brushes.White;

        var seekFill = new Border { Classes = { "audio-fill" }, Width = 0 };
        var seekKnob = new Border
        {
            Classes = { "audio-knob" },
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        var seekTrack = new Border { Classes = { "audio-track" } };
        var seekArea = new Panel
        {
            Height = 18,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        seekArea.Children.Add(seekTrack);
        seekArea.Children.Add(seekFill);
        seekArea.Children.Add(seekKnob);

        var progress = new Panel { Margin = new Thickness(0, 0, 0, 9) };
        progress.Children.Add(seekArea);

        var playing = false;
        var seeking = false;
        var duration = 0d;
        var position = 0d;

        void PaintSeek(double ratio)
        {
            ratio = Math.Clamp(ratio, 0, 1);
            if (seekArea.Bounds.Width <= 0)
                return;
            var width = seekArea.Bounds.Width;
            seekFill.Width = width * ratio;
            seekKnob.Margin = new Thickness(Math.Clamp(width * ratio - 4.5, 0, Math.Max(0, width - 9)), 0, 0, 0);
        }

        void PaintTime(double current, double total)
        {
            time.Text = FormatDuration(current) + " / " + FormatDuration(total);
        }

        void PaintPlay(bool isPlaying)
        {
            playing = isPlaying;
            playGlyph.Data = Geometry.Parse(isPlaying ? "M6 5h4v14H6zM14 5h4v14h-4z" : "M8 5v14l11-7z");
            ToolTip.SetTip(playButton, isPlaying ? "Pause" : "Play");
        }

        playButton.Click += (_, _) =>
        {
            if (playing)
            {
                player.SetPause(true);
                return;
            }
            if (player.Time == 0 && MediaPlaybackStore.TryGet(path, out var saved) && saved.Position > 0)
                player.Time = (long)(saved.Position * 1000);
            player.SetPause(false);
        };

        void Seek(Point point)
        {
            var total = player.Length;
            if (total <= 0 || seekArea.Bounds.Width <= 0)
                return;
            var ratio = Math.Clamp(point.X / seekArea.Bounds.Width, 0, 1);
            PaintSeek(ratio);
            PaintTime(ratio * total / 1000, total / 1000);
            player.Time = (long)(ratio * total);
        }

        seekArea.PointerEntered += (_, _) => seekKnob.IsVisible = true;
        seekArea.PointerExited += (_, _) =>
        {
            if (!seeking)
                seekKnob.IsVisible = false;
        };
        seekArea.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(seekArea).Properties.IsLeftButtonPressed)
                return;
            seeking = true;
            e.Pointer.Capture(seekArea);
            Seek(e.GetPosition(seekArea));
            e.Handled = true;
        };
        seekArea.PointerMoved += (_, e) =>
        {
            if (!seeking)
                return;
            Seek(e.GetPosition(seekArea));
            e.Handled = true;
        };
        seekArea.PointerReleased += (_, e) =>
        {
            seeking = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        seekArea.PointerCaptureLost += (_, _) =>
        {
            seeking = false;
            seekKnob.IsVisible = false;
        };
        seekArea.SizeChanged += (_, _) => PaintSeek(duration > 0 ? position / duration : 0);

        var timer = new Avalonia.Threading.DispatcherTimer { Interval = interval };
        var polling = false;
        var released = false;
        timer.Tick += (_, _) =>
        {
            if (polling || released)
                return;
            polling = true;
            try
            {
                duration = Math.Max(0, player.Length) / 1000d;
                if (!seeking)
                {
                    position = Math.Max(0, player.Time) / 1000d;
                    PaintSeek(duration > 0 ? position / duration : 0);
                    PaintTime(position, duration);
                }
                var isPlaying = player.IsPlaying;
                if (isPlaying != playing)
                    PaintPlay(isPlaying);
                
                
                if ((positionRestored is null || positionRestored()) &&
                    (duration > 0 || position > 0 ||
                     !MediaPlaybackStore.TryGet(path, out var existing) || existing.Position <= 0))
                {
                    MediaPlaybackStore.Save(path, new MediaPlaybackState(position, duration, playing,
                        Math.Clamp(player.Volume / 100d, 0, 1), player.Mute));
                }
            }
            catch (Exception exception) when (exception is ObjectDisposedException or VLCException)
            {
                timer.Stop();
            }
            finally
            {
                polling = false;
            }
        };
        var row = new Grid
        {
            ColumnDefinitions = compact
                ? new ColumnDefinitions("Auto,*,Auto")
                : new ColumnDefinitions("Auto,*,Auto,Auto"),
            Margin = compact ? new Thickness(0) : new Thickness(10, 4, 12, 8)
        };
        row.Children.Add(playButton);
        Grid.SetColumn(progress, 1);
        row.Children.Add(progress);
        Grid.SetColumn(time, 2);
        row.Children.Add(time);
        if (!compact)
        {
            var muteGlyph = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(
                    "M3 9v6h4l5 5V4L7 9H3zm11.5 3A4.5 4.5 0 0 0 12 7.97v8.06A4.5 4.5 0 0 0 14.5 12zM12 3.23v2.06a7 7 0 0 1 0 13.42v2.06a9 9 0 0 0 0-17.54z"),
                Width = 15,
                Height = 15,
                Stretch = Stretch.Uniform,
                Fill = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var muteButton = new Button
            {
                Classes = { "audio-volume" },
                Content = muteGlyph
            };
            ToolTip.SetTip(muteButton, "Mute");
            muteButton.Click += (_, _) =>
            {
                player.Mute = !player.Mute;
                muteGlyph.Opacity = player.Mute ? 0.35 : 1;
                ToolTip.SetTip(muteButton, player.Mute ? "Unmute" : "Mute");
            };
            Grid.SetColumn(muteButton, 3);
            row.Children.Add(muteButton);
        }

        if (MediaPlaybackStore.TryGet(path, out var restored))
        {
            duration = restored.Duration;
            position = restored.Position;
            PaintTime(restored.Position, restored.Duration);
            PaintSeek(restored.Duration > 0 ? restored.Position / restored.Duration : 0);
            player.Volume = (int)Math.Clamp(Math.Round(restored.Volume * 100), 0, 100);
            player.Mute = restored.Muted;
        }

        row.AttachedToVisualTree += (_, _) =>
        {
            if (!released)
                timer.Start();
        };
        
        
        row.DetachedFromVisualTree += (_, _) =>
        {
            released = true;
            timer.Stop();
        };
        return row;
    }

    private static void SavePlayerState(MediaPlayer player, string path)
    {
        try
        {
            var duration = Math.Max(0, player.Length) / 1000d;
            var position = Math.Max(0, player.Time) / 1000d;
            
            
            if (!(position <= 0 && MediaPlaybackStore.TryGet(path, out var current) && current.Position > 0))
            {
                MediaPlaybackStore.Save(path,
                    new MediaPlaybackState(position, duration, player.IsPlaying,
                        Math.Clamp(player.Volume / 100d, 0, 1), player.Mute));
            }
            player.Stop();
        }
        catch (Exception exception) when (exception is ObjectDisposedException or VLCException)
        {
        }
    }

    private static void ScrollNoteOver(Control control, PointerWheelEventArgs e)
    {
        var scroller = control.FindAncestorOfType<ScrollViewer>();
        if (scroller is null)
            return;
        var max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        var offset = Math.Clamp(scroller.Offset.Y - e.Delta.Y * 60, 0, max);
        scroller.Offset = new Vector(scroller.Offset.X, offset);
        e.Handled = true;
    }

    private static bool IsGifName(string name) =>
        name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

        private static Control? BuildAnimatedGif(string name, string path, MediaSource media)
    {
        GifAnimationView gif;
        try
        {
            gif = media.Stream is null
                ? new GifAnimationView(media.FilePath!)
                : new GifAnimationView(CopyStream(media.Stream));
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or
                                           NotSupportedException or InvalidOperationException)
        {
            return null;
        }
        if (gif.FrameCount == 0)
        {
            gif.Dispose();
            return null;
        }

        var stored = GetStoredSize(path);
        var frame = new Border
        {
            Classes = { "embed-image" },
            HorizontalAlignment = HorizontalAlignment.Left,
            ClipToBounds = true,
            Child = gif
        };

        void Apply(double width, double height)
        {
            
            
            frame.Width = width;
            frame.Height = height;
            gif.Width = width;
            gif.Height = height;
        }

        if (stored is { } size)
            Apply(size.Width, size.Height);
        else
            Apply(360, 240);

        var resize = BuildResizeGrip(path,
            () => new Size(frame.Bounds.Width > 0 ? frame.Bounds.Width : 360,
                gif.Bounds.Height > 0 ? gif.Bounds.Height : 240),
            Apply, minWidth: 64, minHeight: 48);
        ToolTip.SetTip(resize, "Resize");
        var layer = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        layer.Children.Add(frame);
        layer.Children.Add(resize);
        layer.Children.Add(BuildRemoveArea(path));
        ToolTip.SetTip(frame, name);
        MakeMediaInteractive(frame, path, openPreview: true, allowDrag: true);
        frame.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) => ScrollNoteOver(frame, e),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        layer.DetachedFromVisualTree += (_, _) => gif.Dispose();
        return layer;
    }

    private static Control BuildChip(string name, string kind, string? path, bool play)
    {
        var badge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.Parse("#0A84FF")),
            VerticalAlignment = VerticalAlignment.Center,
            Child = play
                ? new Avalonia.Controls.Shapes.Polygon
                {
                    Points = [new Point(10, 8), new Point(19, 14), new Point(10, 20)],
                    Fill = Brushes.White
                }
                : new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse("M8 9h12v10H8z"),
                    Stroke = Brushes.White,
                    StrokeThickness = 1.6
                }
        };
        var info = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = name,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    MaxWidth = 230,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                new TextBlock { Text = kind, FontSize = 10, Classes = { "tertiary" } }
            }
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(12, 0, 30, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { badge, info }
        };
        var chipRow = new Grid();
        chipRow.Children.Add(row);
        chipRow.Children.Add(BuildRemoveArea(path));
        var chip = new Border
        {
            Classes = { "embed-player" },
            Height = 58,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = chipRow
        };
        if (path is not null)
            ToolTip.SetTip(chip, Path.GetFileName(path));
        return chip;
    }

        private static Control BuildRemoveArea(string? fullPath)
    {
        var cross = new TextBlock
        {
            Text = "\u00d7",
            FontSize = 19,
            FontWeight = FontWeight.Medium,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = new DropShadowEffect
            {
                BlurRadius = 5,
                Color = Colors.Black,
                OffsetX = 0,
                OffsetY = 1,
                Opacity = 0.9
            }
        };
        var button = new Button
        {
            Classes = { "embed-remove" },
            Content = cross,
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, _removeLabel?.Invoke() ?? "Remove from note");
        button.Click += async (_, e) =>
        {
            e.Handled = true;
            if (fullPath is null || _removeMedia is null)
                return;
            await _removeMedia(fullPath);
        };
        var zone = new Border
        {
            Width = 30,
            Height = 30,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent,
            Child = button
        };
        zone.PointerEntered += (_, _) => button.IsVisible = true;
        zone.PointerExited += (_, _) => button.IsVisible = false;
        return zone;
    }

    private static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
            seconds = 0;
        var span = TimeSpan.FromSeconds(Math.Floor(seconds));
        return span.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{span.Minutes}:{span.Seconds:00}");
    }

        private static Control BuildResizeGrip(string fullPath, Func<Size> current,
        Action<double, double> apply, double minWidth, double minHeight)
    {
        
        
        
        var grip = new Button
        {
            Classes = { "embed-resize-hit" },
            Cursor = new Cursor(StandardCursorType.BottomRightCorner),
            Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 2, 2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Content = new Border { Classes = { "embed-resize" } }
        };
        Point? origin = null;
        Size start = default;
        var resizing = false;
        
        
        grip.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
                return;
            origin = e.GetPosition(null);
            start = current();
            resizing = true;
            e.Pointer.Capture(grip);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        grip.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (!resizing || origin is not { } from)
                return;
            var point = e.GetPosition(null);
            var width = Math.Clamp(start.Width + point.X - from.X, minWidth, 1600);
            var height = Math.Clamp(start.Height + point.Y - from.Y, minHeight, 1200);
            apply(width, height);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        grip.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (!resizing)
                return;
            resizing = false;
            origin = null;
            e.Pointer.Capture(null);
            e.Handled = true;
            var size = current();
            if (size.Width > 0 && size.Height > 0)
                _setSize?.Invoke(fullPath, new MediaEmbedSize(size.Width, size.Height));
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        grip.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) =>
        {
            resizing = false;
            origin = null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        return grip;
    }

        private static void MakeMediaInteractive(Control target, string? fullPath, bool openPreview, bool allowDrag)
    {
        Point? start = null;
        var dragging = false;
        var suppressPreview = false;
        var lastPreview = DateTime.MinValue;
        
        
        var buttonTarget = target as Button;
        async Task OpenPreview()
        {
            if (fullPath is null || !openPreview || _openPreview is null)
                return;
            if ((DateTime.Now - lastPreview).TotalMilliseconds < 500)
                return;
            lastPreview = DateTime.Now;
            await _openPreview(fullPath);
        }
        target.Cursor = new Cursor(allowDrag ? StandardCursorType.SizeAll : StandardCursorType.Hand);
        target.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(target).Properties.IsLeftButtonPressed)
                return;
            
            
            if (e.Source is Visual pressed)
            {
                if (IsResizeGrip(pressed))
                    return;
                if (pressed.FindAncestorOfType<Button>(true) is { } button &&
                    !ReferenceEquals(button, target))
                    return;
            }
            start = e.GetPosition(null);
            dragging = false;
            suppressPreview = false;
            
            if (buttonTarget is null)
                e.Pointer.Capture(target);
            e.Handled = buttonTarget is null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        target.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (start is not { } from || !allowDrag)
                return;
            var point = e.GetPosition(null);
            if (!dragging && Math.Abs(point.X - from.X) + Math.Abs(point.Y - from.Y) > 6)
            {
                dragging = true;
                target.Opacity = 0.6;
            }
            e.Handled = buttonTarget is null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        target.AddHandler(InputElement.PointerReleasedEvent, async (_, e) =>
        {
            if (start is null)
                return;
            var dropped = dragging;
            var screenPoint = target.PointToScreen(e.GetPosition(target));
            start = null;
            dragging = false;
            target.Opacity = 1;
            if (buttonTarget is null)
                e.Pointer.Capture(null);
            e.Handled = buttonTarget is null;
            if (dropped && allowDrag && _moveMedia is not null && fullPath is not null)
            {
                suppressPreview = true;
                await _moveMedia(fullPath, screenPoint);
            }
            else if (buttonTarget is null)
                await OpenPreview();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        target.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) =>
        {
            start = null;
            dragging = false;
            target.Opacity = 1;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (buttonTarget is not null)
        {
            buttonTarget.Click += async (_, _) =>
            {
                if (!suppressPreview)
                    await OpenPreview();
            };
        }
    }

    private static MediaEmbedSize? GetStoredSize(string fullPath) => _getSize?.Invoke(fullPath);

    private static bool IsResizeGrip(Visual source)
    {
        for (Visual? current = source; current is not null; current = current.GetVisualParent())
        {
            if (current is StyledElement element &&
                (element.Classes.Contains("embed-resize") || element.Classes.Contains("embed-resize-hit")))
                return true;
        }
        return false;
    }

        internal static bool LooksLikeMediaReference(string? line) =>
        !string.IsNullOrWhiteSpace(line) && SingleLinkPattern.IsMatch(line.Trim());

        public static bool TryMatchReference(string line, string? basePath, out string fullPath)
    {
        fullPath = string.Empty;
        var match = SingleLinkPattern.Match(line);
        if (!match.Success)
            return false;
        var resolved = ResolveLocalPath(basePath, LinkTarget(match));
        if (resolved is null)
            return false;
        fullPath = resolved;
        return true;
    }

        internal static Bitmap? LoadPreviewBitmap(MediaSource media) =>
        LoadBitmap(media.FilePath ?? media.Name, media);

    private static Bitmap? LoadBitmap(string path, MediaSource media)
    {
        if (Bitmaps.TryGetValue(path, out var cached))
            return cached;
        try
        {
            var bitmap = media.Name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                ? LoadSvgBitmap(media)
                : LoadRasterBitmap(media);
            if (bitmap is null)
                return null;
            Bitmaps[path] = bitmap;
            return bitmap;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or
                                           NotSupportedException or UnauthorizedAccessException or
                                           InvalidOperationException)
        {
            return null;
        }
    }

        private static Stream CopyStream(Stream source)
    {
        source.Position = 0;
        var copy = new MemoryStream();
        source.CopyTo(copy);
        copy.Position = 0;
        return copy;
    }

    private static Bitmap? LoadRasterBitmap(MediaSource media)
    {
        if (media.FilePath is not null)
            return new Bitmap(media.FilePath);
        media.Stream!.Position = 0;
        return new Bitmap(media.Stream);
    }

        private static Bitmap? LoadSvgBitmap(MediaSource media)
    {
        try
        {
            using var svg = new SKSvg();
            var picture = media.FilePath is not null
                ? svg.Load(media.FilePath)
                : LoadSvgFromStream(svg, media.Stream!);
            if (picture is null)
                return null;
            var bounds = picture.CullRect;
            var width = Math.Clamp((int)Math.Ceiling(bounds.Width), 1, 4096);
            var height = Math.Clamp((int)Math.Ceiling(bounds.Height), 1, 4096);
            using var bitmap = new SKBitmap(width, height);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Translate(-bounds.Left, -bounds.Top);
                canvas.DrawPicture(picture);
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            if (data is null)
                return null;
            using var stream = data.AsStream();
            return new Bitmap(stream);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or
                                           InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static SKPicture? LoadSvgFromStream(SKSvg svg, Stream stream)
    {
        stream.Position = 0;
        return svg.Load(stream);
    }

        private static string? ResolveLocalPath(string? basePath, string url)
    {
        if (url.Length == 0 || url.Contains("://", StringComparison.Ordinal))
            return null;
        try
        {
            
            var full = ResolveCandidate(basePath, url);
            if (full is not null)
                return full;
            var decoded = Uri.UnescapeDataString(url);
            return string.Equals(decoded, url, StringComparison.Ordinal)
                ? null : ResolveCandidate(basePath, decoded);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or
                                           PathTooLongException or IOException)
        {
            return null;
        }
    }

    private static string? ResolveCandidate(string? basePath, string target)
    {
        var full = Path.IsPathRooted(target) ? target : Path.Combine(basePath ?? string.Empty, target);
        full = Path.GetFullPath(full);
        return File.Exists(full) ? full : null;
    }

    private static string FileNameOf(string url)
    {
        var name = Path.GetFileName(url);
        if (name.Contains('%'))
        {
            try
            {
                var decoded = Path.GetFileName(Uri.UnescapeDataString(url));
                if (decoded.Length > 0 && !File.Exists(name) && File.Exists(decoded))
                    return decoded;
            }
            catch (UriFormatException)
            {
            }
        }
        return name;
    }
}
