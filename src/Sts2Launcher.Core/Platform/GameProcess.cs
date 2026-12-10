using System.Diagnostics;

namespace Sts2Launcher.Core;

public static class GameProcess
{
    /// <summary>The running game, or null. The caller disposes the result.</summary>
    public static Process? Find()
    {
        Process? found = null;
        foreach (string name in GamePlatform.Current.ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                if (found == null) found = process;
                else process.Dispose();
            }
        }
        return found;
    }

    public static bool IsRunning()
    {
        using var process = Find();
        return process != null;
    }
}
