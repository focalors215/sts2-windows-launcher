using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.Core.Nexus;

/// <summary>Keeps the NexusMods personal API key encrypted (DPAPI on Windows) in the launcher's data folder.</summary>
public sealed class NexusKeyStore(string filePath, ISecretProtector protector) : SecretFile(filePath, protector)
{
    public new string? Load() => base.Load()?.Trim() is { Length: > 0 } key ? key : null;

    public new void Save(string key) => base.Save(key.Trim());
}
