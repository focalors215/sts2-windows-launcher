using System.Runtime.InteropServices;
using System.Text;

namespace Sts2Launcher.App;

/// <summary>
/// nxm:// links from NexusMods' "Mod Manager Download" button. The app bundle's Info.plist declares the scheme; this
/// makes the bundle the default handler. macOS itself keeps a single instance and hands links to it.
/// </summary>
public static class NxmProtocol
{
    /// <summary>Must match CFBundleIdentifier in Info.plist.</summary>
    public const string BundleId = "io.github.focalors215.sts2launcher";

    private const string CoreServices = "/System/Library/Frameworks/CoreServices.framework/CoreServices";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8 = 0x08000100;

    public static string? FindLink(IEnumerable<string> args) =>
        args.FirstOrDefault(a => a.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase));

    public static bool IsRegistered()
    {
        if (!OperatingSystem.IsMacOS()) return false;
        IntPtr scheme = CreateString("nxm");
        try
        {
            IntPtr handler = LSCopyDefaultHandlerForURLScheme(scheme);
            if (handler == IntPtr.Zero) return false;
            try
            {
                var buffer = new byte[512];
                if (!CFStringGetCString(handler, buffer, buffer.Length, Utf8)) return false;
                int end = Array.IndexOf(buffer, (byte)0);
                return Encoding.UTF8.GetString(buffer, 0, Math.Max(0, end)).Equals(BundleId, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                CFRelease(handler);
            }
        }
        finally
        {
            CFRelease(scheme);
        }
    }

    public static void Register()
    {
        if (!OperatingSystem.IsMacOS() || !AppContext.BaseDirectory.Contains(".app/Contents/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("请从打包好的 .app 运行启动器后再设置。");
        }
        IntPtr scheme = CreateString("nxm"), bundle = CreateString(BundleId);
        try
        {
            int status = LSSetDefaultHandlerForURLScheme(scheme, bundle);
            if (status != 0) throw new InvalidOperationException($"系统没有接受这项设置（错误 {status}）。把启动器放进“应用程序”文件夹后再试一次。");
        }
        finally
        {
            CFRelease(scheme);
            CFRelease(bundle);
        }
    }

    private static IntPtr CreateString(string text) => CFStringCreateWithCString(IntPtr.Zero, Encoding.UTF8.GetBytes(text + "\0"), Utf8);

    [DllImport(CoreServices)]
    private static extern int LSSetDefaultHandlerForURLScheme(IntPtr scheme, IntPtr bundleId);

    [DllImport(CoreServices)]
    private static extern IntPtr LSCopyDefaultHandlerForURLScheme(IntPtr scheme);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, byte[] text, uint encoding);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFStringGetCString(IntPtr value, byte[] buffer, nint size, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);
}
