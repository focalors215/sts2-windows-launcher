using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.Core.IO;

/// <summary>Downloads a URL to a file with progress and a size cap.</summary>
public static class HttpDownload
{
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;

    internal static readonly HttpClient Client = CreateClient();

    public static async Task ToFileAsync(
        string url, IReadOnlyDictionary<string, string>? headers, string destination, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new SteamDownloadException("下载地址无效：" + url);
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>()) request.Headers.TryAddWithoutValidation(name, value);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new SteamDownloadException($"下载失败：HTTP {(int)response.StatusCode}");

        long? length = response.Content.Headers.ContentLength;
        if (length > MaxBytes) throw new SteamDownloadException("文件太大，已拒绝下载。");
        ulong total = (ulong)(length ?? 0);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long done = 0;
        var lastReport = DateTime.MinValue;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            done += read;
            if (done > MaxBytes) throw new SteamDownloadException("文件太大，已拒绝下载。");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(200))
            {
                lastReport = DateTime.UtcNow;
                progress?.Report(new DownloadProgress("正在下载…", (ulong)done, total, 0, 1));
            }
        }
        progress?.Report(new DownloadProgress("下载完成", (ulong)done, Math.Max(total, (ulong)done), 1, 1));
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Sts2WindowsLauncher/{typeof(HttpDownload).Assembly.GetName().Version?.ToString(3) ?? "0"}");
        return client;
    }
}
