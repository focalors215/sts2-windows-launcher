namespace Sts2Launcher.Core.Steam.Cloud;

/// <summary>A file in Steam Cloud. <see cref="LocalPath"/> is relative to the account's save folder, with '/' separators.</summary>
public sealed record RemoteCloudFile(string RemotePath, string LocalPath, long Size, DateTimeOffset Timestamp, string Sha1, string Machine);

/// <summary>A local save file that Steam Cloud would sync.</summary>
public sealed record LocalCloudFile(string LocalPath, long Size, string Sha1, DateTimeOffset Modified);

/// <summary>What both sides looked like right after the last successful sync, per file.</summary>
public sealed record BaselineEntry(string LocalSha1, string RemoteSha1);

public sealed class CloudConflictException(IReadOnlyList<string> paths)
    : Exception("本地和云端都改过这些文件，不知道该保留哪一边：\n" + string.Join("\n", paths))
{
    public IReadOnlyList<string> Paths { get; } = paths;
}

public enum CloudFileState
{
    Same,
    OnlyLocal,
    OnlyCloud,
    LocalNewer,
    CloudNewer,
    Conflict,
}

/// <summary>One row of the comparison the UI shows.</summary>
public sealed record CloudFileStatus(string LocalPath, LocalCloudFile? Local, RemoteCloudFile? Remote, CloudFileState State)
{
    public string StateText => State switch
    {
        CloudFileState.Same => "一致",
        CloudFileState.OnlyLocal => "只在本地",
        CloudFileState.OnlyCloud => "只在云端",
        CloudFileState.LocalNewer => "本地有改动",
        CloudFileState.CloudNewer => "云端有改动",
        _ => "两边都改过",
    };
}

/// <summary>The cloud side, so sync logic can be tested without Steam.</summary>
public interface ICloudRemote
{
    Task<IReadOnlyList<RemoteCloudFile>> ListAsync(CancellationToken ct);

    /// <summary>Downloads one file to <paramref name="destination"/>, checking size and SHA-1.</summary>
    Task DownloadAsync(RemoteCloudFile file, string destination, CancellationToken ct);

    /// <summary>Uploads files as one batch. Each item is (remote path, local file).</summary>
    Task UploadAsync(IReadOnlyList<(string RemotePath, string LocalFile)> files, CancellationToken ct);
}
