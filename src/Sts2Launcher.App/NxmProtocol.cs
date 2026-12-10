using System.IO;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;

namespace Sts2Launcher.App;

/// <summary>
/// nxm:// links from NexusMods' "Mod Manager Download" button. Registers this exe as the handler for the current
/// Windows user, and forwards a link to the already running launcher instead of opening a second window.
/// </summary>
public static class NxmProtocol
{
    private const string PipeName = "Sts2WindowsLauncher.nxm";
    private const string MutexName = "Sts2WindowsLauncher.SingleInstance";
    private const string ClassesKey = @"Software\Classes\nxm";
    private static Mutex? _instanceMutex;

    /// <summary>Sent by a second launcher started without a link: bring the existing window forward.</summary>
    public const string ActivateMessage = "activate";

    private static string ExePath => Environment.ProcessPath ?? throw new InvalidOperationException("找不到启动器自身的路径。");

    public static bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ClassesKey + @"\shell\open\command");
            return key?.GetValue(null) is string command && command.Contains(ExePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Points nxm:// at this exe for the current user only (HKCU), no admin rights needed.</summary>
    public static void Register()
    {
        using var root = Registry.CurrentUser.CreateSubKey(ClassesKey);
        root.SetValue(null, "URL:NXM Protocol");
        root.SetValue("URL Protocol", "");
        using (var icon = root.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{ExePath}\",0");
        using var command = root.CreateSubKey(@"shell\open\command");
        command.SetValue(null, $"\"{ExePath}\" \"%1\"");
    }

    public static string? FindLink(IEnumerable<string> args) =>
        args.FirstOrDefault(a => a.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when this process is the first launcher instance.</summary>
    public static bool ClaimSingleInstance()
    {
        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool created);
        return created;
    }

    /// <summary>Sends a link (or <see cref="ActivateMessage"/>) to the running instance. Returns false if it could not be reached.</summary>
    public static bool SendToRunningInstance(string link)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            byte[] data = Encoding.UTF8.GetBytes(link);
            pipe.Write(data, 0, data.Length);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Listens for links from later instances; <paramref name="onLink"/> runs on a background thread.</summary>
    public static void Listen(Action<string> onLink, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string text = (await reader.ReadToEndAsync(ct)).Trim();
                    if (text == ActivateMessage || (text.Length < 4096 && text.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase)))
                    {
                        onLink(text);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    // A client went away mid-message; keep listening.
                }
            }
        }, ct);
    }
}
