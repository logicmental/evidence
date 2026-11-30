using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Evidence;

internal static class EditorSpaceMarkers
{
    private static readonly HashSet<TextBox> Attached = new();

    public static void Attach(TextBox input)
    {
        if (!Attached.Add(input))
            return;
        input.TextChanged += (_, _) => Refresh(input);
        input.GotFocus += (_, _) => Refresh(input);
        input.LostFocus += (_, _) => Refresh(input);
        input.LayoutUpdated += (_, _) => Refresh(input);
        input.KeyUp += (_, _) => Refresh(input);
        input.DetachedFromVisualTree += (_, _) => Detach(input);
        Dispatcher.UIThread.Post(() => Refresh(input), DispatcherPriority.Loaded);
    }

    private static void Detach(TextBox input)
    {
        Attached.Remove(input);
        var layer = AdornerLayer.GetAdornerLayer(input);
        if (layer is not null)
            AdornerLayer.SetAdorner(input, null);
    }

    private static void Refresh(TextBox input)
    {
        var layer = AdornerLayer.GetAdornerLayer(input);
        if (layer is null)
            return;
        if (AdornerLayer.GetAdorner(input) is not SpaceAdorner adorner)
        {
            adorner = new SpaceAdorner(input);
            AdornerLayer.SetAdorner(input, adorner);
        }
        adorner.Refresh();
    }

        private sealed class SpaceAdorner : Border
    {
        private readonly TextBox _owner;
        private readonly TextBlock _text = new()
        {
            IsHitTestVisible = false,
            Foreground = Brushes.Transparent
        };

        public SpaceAdorner(TextBox owner)
        {
            _owner = owner;
            Child = _text;
            Background = null;
            BorderThickness = new Thickness(0);
            IsHitTestVisible = false;
        }

        public void Refresh()
        {
            IsVisible = _owner.IsFocused;
            if (!IsVisible || _owner.Bounds.Width <= 0)
                return;

            _text.FontFamily = _owner.FontFamily;
            _text.FontSize = _owner.FontSize;
            _text.FontStyle = _owner.FontStyle;
            _text.FontWeight = _owner.FontWeight;
            _text.TextWrapping = _owner.TextWrapping;
            _text.LineHeight = _owner.LineHeight;
            _text.TextAlignment = _owner.TextAlignment;
            var left = _owner.Padding.Left + _owner.BorderThickness.Left;
            var top = _owner.Padding.Top + _owner.BorderThickness.Top;
            var right = _owner.Padding.Right + _owner.BorderThickness.Right;
            _text.Margin = new Thickness(left, top, right, 0);
            _text.Width = Math.Max(0, _owner.Bounds.Width - left - right);

            var value = _owner.Text ?? string.Empty;
            var inlines = _text.Inlines!;
            inlines.Clear();
            var start = 0;
            for (var index = 0; index < value.Length; index++)
            {
                if (value[index] != ' ')
                    continue;
                if (index > start)
                    inlines.Add(new Run(value[start..index]) { Foreground = Brushes.Transparent });
                inlines.Add(new Run(" ")
                {
                    Foreground = new SolidColorBrush(Color.FromArgb(120, 120, 150, 190)),
                    TextDecorations = TextDecorations.Underline
                });
                start = index + 1;
            }
            if (start < value.Length)
                inlines.Add(new Run(value[start..]) { Foreground = Brushes.Transparent });
        }
    }
}
