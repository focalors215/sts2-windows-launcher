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
/// <para>
/// Glass: on Windows 11 22H2 and later the main window gets the system Acrylic backdrop, and only the functional layer
/// (sidebar, title bar, the first-run guide panel) is translucent over it; content stays opaque. Turning off
/// "Transparency effects", or a contrast theme, swaps in opaque brushes. The glass brushes are generated here from the
/// palette, so the palettes themselves stay opaque.
/// </para>
/// </summary>
internal static class Appearance
{
    private const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static ResourceDictionary? _palette;
    private static ResourceDictionary? _glass;

    /// <summary>Windows 11 22H2 added DWMWA_SYSTEMBACKDROP_TYPE.</summary>
    private static bool BackdropSupported => Environment.OSVersion.Version.Build >= 22621;

    /// <summary>True when the translucent glass layer is in use (supported, transparency on, no contrast theme).</summary>
    public static bool Glass { get; private set; }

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

    /// <summary>
    /// Keeps the window's title bar dark or light along with the palette, and gives it the Acrylic backdrop behind
    /// the glass layer. The window's own background must be WindowBackdropBrush for the backdrop to show.
    /// </summary>
    public static void TrackWindow(Window window)
    {
        void Update()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int dark = IsDark && !SystemParameters.HighContrast ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
            if (!BackdropSupported) return;

            int backdrop = Glass ? 3 /* DWMSBT_TRANSIENTWINDOW: Acrylic */ : 1 /* DWMSBT_NONE */;
            _ = DwmSetWindowAttribute(handle, 38 /* DWMWA_SYSTEMBACKDROP_TYPE */, ref backdrop, sizeof(int));
            var margins = Glass ? new Margins(-1) : new Margins(0);
            _ = DwmExtendFrameIntoClientArea(handle, ref margins);
            if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target)
            {
                target.BackgroundColor = Glass ? Colors.Transparent : SystemColors.WindowColor;
            }
        }
        window.SourceInitialized += (_, _) => Update();
        Changed += Update;
        window.Closed += (_, _) => Changed -= Update;
    }

    private static void Apply(Application app)
    {
        bool highContrast = SystemParameters.HighContrast;
        IsDark = !highContrast && !UsesLightAppMode();
        Glass = BackdropSupported && !highContrast && TransparencyEnabled();
        var next = highContrast
            ? HighContrastPalette()
            : new ResourceDictionary { Source = new Uri($"pack://application:,,,/Sts2Launcher;component/Palette.{(IsDark ? "Dark" : "Light")}.xaml") };

        var dictionaries = app.Resources.MergedDictionaries;
        int index = _palette == null ? -1 : dictionaries.IndexOf(_palette);
        if (index >= 0) dictionaries[index] = next;
        else dictionaries.Insert(0, next);
        _palette = next;

        var glass = GlassBrushes(next);
        index = _glass == null ? -1 : dictionaries.IndexOf(_glass);
        if (index >= 0) dictionaries[index] = glass;
        else dictionaries.Insert(1, glass);
        _glass = glass;
        Changed?.Invoke();
    }

    private static bool TransparencyEnabled() =>
        Registry.GetValue(PersonalizeKey, "EnableTransparency", 1) is not int value || value != 0;

    /// <summary>
    /// The functional layer's surfaces. With glass: the sidebar at 72% and the guide panel at 85% of their opaque
    /// colours (thick enough that text keeps its contrast whatever is behind), a hairline highlight on their edges,
    /// and a lighter scrim so the blurred page shows through. Without: the same opaque colours as before.
    /// </summary>
    private static ResourceDictionary GlassBrushes(ResourceDictionary palette)
    {
        Color Of(string key) => ((SolidColorBrush)palette[key]).Color;
        static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        var brushes = new ResourceDictionary();
        void Set(string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            brushes[key] = brush;
        }
        Set("WindowBackdropBrush", Glass ? Colors.Transparent : Of("InkBrush"));
        Set("SidebarSurfaceBrush", Glass ? Alpha(Of("SidebarBrush"), 0xB8) : Of("SidebarBrush"));
        Set("GlassPanelBrush", Glass ? Alpha(Of("SlateBrush"), 0xD9) : Of("SlateBrush"));
        Set("GlassEdgeBrush", Glass ? (IsDark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)) : Of("NavBorderBrush"));
        Set("OverlayScrimBrush", Glass ? Alpha(Of("InkBrush"), 0x8C) : Of("ScrimBrush"));
        return brushes;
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

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Margins(int all)
    {
        public readonly int Left = all, Right = all, Top = all, Bottom = all;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
}
