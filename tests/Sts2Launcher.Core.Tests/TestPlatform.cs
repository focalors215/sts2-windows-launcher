using System.Runtime.CompilerServices;
using Sts2Launcher.Core;

namespace Sts2Launcher.Core.Tests;

internal static class TestPlatform
{
    /// <summary>
    /// Tests build Windows-style fake games unless they ask for macOS, so they mean the same on every machine they run on.
    /// </summary>
    [ModuleInitializer]
    internal static void Initialize() => GamePlatform.SetDefault(GamePlatform.Windows);
}
