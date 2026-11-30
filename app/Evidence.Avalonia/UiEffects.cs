using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Evidence;

public sealed class UiEffects
{
    public static readonly AttachedProperty<BoxShadows> ShadowProperty =
        AvaloniaProperty.RegisterAttached<UiEffects, Control, BoxShadows>("Shadow");

    public static void SetShadow(Control control, BoxShadows value) =>
        control.SetValue(ShadowProperty, value);

    public static BoxShadows GetShadow(Control control) =>
        control.GetValue(ShadowProperty);
}
