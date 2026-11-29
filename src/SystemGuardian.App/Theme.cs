using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace SystemGuardian.App;

/// <summary>Light/dark theme helper applied per-window (Fluent Design).</summary>
public static class Theme
{
    public static ElementTheme Current { get; private set; } = ElementTheme.Default;

    public static void Apply(Window window, ElementTheme theme)
    {
        Current = theme;
        if (window.Content is FrameworkElement root)
            root.RequestedTheme = theme;
    }

    public static void Toggle(Window window)
    {
        Apply(window, Current == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark);
    }
}
