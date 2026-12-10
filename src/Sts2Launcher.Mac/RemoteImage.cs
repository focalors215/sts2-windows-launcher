using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace Sts2Launcher.App;

/// <summary>Shows a preview picture from an https address (Avalonia's Image cannot load one by itself).</summary>
public sealed class RemoteImage
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MaxBytes };

    public static readonly AttachedProperty<string?> UrlProperty =
        AvaloniaProperty.RegisterAttached<RemoteImage, Image, string?>("Url");

    static RemoteImage() => UrlProperty.Changed.AddClassHandler<Image>((image, e) => _ = Load(image, e.NewValue as string));

    public static string? GetUrl(Image image) => image.GetValue(UrlProperty);

    public static void SetUrl(Image image, string? value) => image.SetValue(UrlProperty, value);

    private static async Task Load(Image image, string? url)
    {
        image.Source = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            byte[] data = await Http.GetByteArrayAsync(uri);
            // The selection may have moved on while this was downloading.
            if (GetUrl(image) == url) image.Source = new Bitmap(new MemoryStream(data));
        }
        catch (Exception)
        {
            // A missing or unreadable preview is not worth reporting.
        }
    }
}
