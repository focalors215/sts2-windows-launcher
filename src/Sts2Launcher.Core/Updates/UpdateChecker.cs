using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace Sts2Launcher.Core.Updates;

public sealed record LauncherRelease(string Tag, Version Version, string PageUrl, string Notes, DateTimeOffset? PublishedAt);

/// <summary>
/// Looks up the newest release of this launcher on GitHub (public API, no account). Only reads; downloading and
/// replacing the exe is left to the user through the release page.
/// </summary>
public sealed class UpdateChecker(HttpMessageHandler? handler = null)
{
    public const string Repository = "focalors215/sts2-windows-launcher";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases";

    private readonly HttpClient _http = new(handler ?? new HttpClientHandler(), disposeHandler: handler == null)
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    public static Version CurrentVersion
    {
        get
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(UpdateChecker).Assembly;
            string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return ParseVersion(informational) ?? assembly.GetName().Version ?? new Version(0, 0);
        }
    }

    /// <summary>The latest non-draft, non-prerelease release, or null when there is none.</summary>
    public async Task<LauncherRelease?> LatestAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Sts2Launcher", CurrentVersion.ToString()));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = json.RootElement;
        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var version = ParseVersion(tag);
        if (version == null) return null;
        string page = root.TryGetProperty("html_url", out var u) && u.GetString() is { } url
            && url.StartsWith("https://github.com/" + Repository + "/", StringComparison.Ordinal) ? url : ReleasesPage;
        string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        DateTimeOffset? published = root.TryGetProperty("published_at", out var p) && p.TryGetDateTimeOffset(out var d) ? d : null;
        return new LauncherRelease(tag, version, page, notes, published);
    }

    /// <summary>The latest release if it is newer than this build.</summary>
    public async Task<LauncherRelease?> NewerAsync(CancellationToken cancellationToken = default)
    {
        var latest = await LatestAsync(cancellationToken);
        return latest != null && latest.Version > Normalize(CurrentVersion) ? latest : null;
    }

    /// <summary>"v0.5.0", "0.5.0+abc", "0.5.0-beta" → 0.5.0.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string core = text.Trim().TrimStart('v', 'V');
        int cut = core.IndexOfAny(['+', '-', ' ']);
        if (cut >= 0) core = core[..cut];
        return Version.TryParse(core, out var version) ? Normalize(version) : null;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
