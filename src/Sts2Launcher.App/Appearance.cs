using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Sts2Launcher.App;

/// <summary>
/// Follows Windows' appearance: the dark or light palette from "Choose your app mode", or a palette built from the
/// system colours when a contrast theme (high contrast) is on. Palettes are swapped live, so every colour in the XAML
/// must be a DynamicResource. There is deliberately no appearance setting in the launcher itself.
/// </summary>
internal static class Appearance
{
    private const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static ResourceDictionary? _palette;

    public static bool IsDark { get; private set; } = true;

    public static event Action? Changed;

    /// <summary>Loads the palette and the control styles into the application, before any window is created.</summary>
    public static void Install(Application app)
    {
        Apply(app);
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Sts2Launcher;component/Theme.xaml") });

        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color
                or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility)
            {
                app.Dispatcher.InvokeAsync(() => Apply(app));
            }
        };
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast)) app.Dispatcher.InvokeAsync(() => Apply(app));
        };
    }

    /// <summary>Keeps the window's title bar dark or light along with the palette.</summary>
    public static void TrackTitleBar(Window window)
    {
        void Update()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int dark = IsDark && !SystemParameters.HighContrast ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
        }
        window.SourceInitialized += (_, _) => Update();
        Changed += Update;
        window.Closed += (_, _) => Changed -= Update;
    }

    private static void Apply(Application app)
    {
        bool highContrast = SystemParameters.HighContrast;
        IsDark = !highContrast && !UsesLightAppMode();
        var next = highContrast
            ? HighContrastPalette()
            : new ResourceDictionary { Source = new Uri($"pack://application:,,,/Sts2Launcher;component/Palette.{(IsDark ? "Dark" : "Light")}.xaml") };

        var dictionaries = app.Resources.MergedDictionaries;
        int index = _palette == null ? -1 : dictionaries.IndexOf(_palette);
        if (index >= 0) dictionaries[index] = next;
        else dictionaries.Insert(0, next);
        _palette = next;
        Changed?.Invoke();
    }

    private static bool UsesLightAppMode() =>
        Registry.GetValue(PersonalizeKey, "AppsUseLightTheme", 1) is not int value || value != 0;

    /// <summary>Every palette key, mapped onto the contrast theme's own colours so the user's choice wins.</summary>
    private static ResourceDictionary HighContrastPalette()
    {
        Color window = SystemColors.WindowColor, text = SystemColors.WindowTextColor;
        Color highlight = SystemColors.HighlightColor, highlightText = SystemColors.HighlightTextColor;
        var palette = new ResourceDictionary();
        void Set(Color color, params string[] keys)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            foreach (string key in keys) palette[key] = brush;
        }
        Set(window, "InkBrush", "SidebarBrush", "SlateBrush", "InputBrush", "HoverBrush", "NavSelectedBrush");
        Set(text, "TextBrush", "MutedBrush", "StatusBrush", "DangerBrush", "LineBrush", "RuleBrush", "ControlBorderBrush",
            "HoverBorderBrush", "NavBorderBrush", "ThumbBrush", "ThumbHotBrush", "EmberBrush");
        Set(highlight, "BrassBrush", "BrassFillBrush", "BrassHotBrush", "BrassPressedBrush", "SelectionBrush");
        Set(highlightText, "OnBrassBrush");
        Set(Color.FromArgb(0xE6, window.R, window.G, window.B), "ScrimBrush");
        return palette;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
