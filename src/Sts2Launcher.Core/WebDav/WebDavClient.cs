using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Sts2Launcher.Core.WebDav;

public sealed class WebDavException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>A file on the server. <see cref="Path"/> is relative to the folder that was listed, with '/' separators.</summary>
public sealed record WebDavResource(string Path, long Size, DateTimeOffset? Modified, string ETag);

/// <summary>
/// Minimal WebDAV (PROPFIND / GET / PUT / MKCOL) with Basic authentication.
/// Redirects are not followed, so the password is never sent to a host other than the one configured.
/// </summary>
public sealed class WebDavClient : IDisposable
{
    private const int MaxDepth = 8;
    private const int MaxListBytes = 16 * 1024 * 1024;
    private const int MaxFiles = 10000;
    private const string ListBody =
        "<?xml version=\"1.0\" encoding=\"utf-8\" ?><propfind xmlns=\"DAV:\"><prop><resourcetype/><getcontentlength/><getlastmodified/><getetag/></prop></propfind>";
    private static readonly XNamespace Dav = "DAV:";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Uri _base;
    private readonly AuthenticationHeaderValue? _auth;

    public WebDavClient(string baseUrl, string? username, string? password, HttpMessageHandler? handler = null)
    {
        _base = ParseBaseUrl(baseUrl);
        if (!string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password))
        {
            _auth = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes((username ?? "") + ":" + (password ?? ""))));
        }
        _ownsHttp = handler == null;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }, disposeHandler: _ownsHttp)
        {
            Timeout = TimeSpan.FromMinutes(2),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Sts2WindowsLauncher");
    }

    /// <summary>Checks the address and accepts only http(s) without embedded credentials, query or fragment.</summary>
    public static Uri ParseBaseUrl(string baseUrl)
    {
        if (!Uri.TryCreate((baseUrl ?? "").Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new WebDavException("WebDAV 地址无效。请填写以 https:// 开头的完整地址，例如 https://dav.jianguoyun.com/dav/");
        }
        string text = uri.GetLeftPart(UriPartial.Path);
        return new Uri(text.EndsWith('/') ? text : text + "/");
    }

    public Uri BaseUrl => _base;

    /// <summary>Checks the address and the account by listing the root folder.</summary>
    public async Task TestAsync(CancellationToken ct)
    {
        using var response = await SendAsync(Propfind("", depth: 0), ct);
        await EnsureSuccess(response, "连接");
    }

    /// <summary>Every file below <paramref name="folder"/> (recursively). A missing folder is empty.</summary>
    public async Task<IReadOnlyList<WebDavResource>> ListFilesAsync(string folder, CancellationToken ct)
    {
        string root = NormalizeFolder(folder);
        var result = new List<WebDavResource>();
        var pending = new Queue<(string Folder, int Depth)>();
        pending.Enqueue((root, 0));
        while (pending.Count > 0)
        {
            var (current, depth) = pending.Dequeue();
            using var response = await SendAsync(Propfind(current, depth: 1), ct);
            if (response.StatusCode == HttpStatusCode.NotFound) continue;
            await EnsureSuccess(response, "读取文件列表");
            string xml = await ReadLimitedAsync(response, MaxListBytes, ct);
            foreach (var item in ParsePropfind(xml, Resolve(current)))
            {
                if (item.Name.Length == 0) continue;
                string relative = current[root.Length..] + item.Name;
                if (item.IsFolder)
                {
                    if (depth + 1 < MaxDepth) pending.Enqueue((current + item.Name + "/", depth + 1));
                }
                else
                {
                    result.Add(new WebDavResource(relative, item.Size, item.Modified, item.ETag));
                    if (result.Count > MaxFiles) throw new WebDavException("WebDAV 文件夹里的文件太多。");
                }
            }
        }
        return result;
    }

    /// <summary>Reads a small file, or null when it does not exist.</summary>
    public async Task<byte[]?> ReadBytesAsync(string path, int maxBytes, CancellationToken ct)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, Resolve(path)), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccess(response, "下载");
        using var memory = new MemoryStream();
        await CopyLimitedAsync(response, memory, maxBytes, ct);
        return memory.ToArray();
    }

    public async Task DownloadAsync(string path, string destination, long maxBytes, CancellationToken ct)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, Resolve(path)), ct);
        await EnsureSuccess(response, "下载 " + path);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        await CopyLimitedAsync(response, output, maxBytes, ct);
    }

    public async Task UploadAsync(string path, byte[] content, CancellationToken ct)
    {
        await EnsureFolderAsync(ParentOf(path), ct);
        var request = new HttpRequestMessage(HttpMethod.Put, Resolve(path)) { Content = new ByteArrayContent(content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await SendAsync(request, ct);
        await EnsureSuccess(response, "上传 " + path);
    }

    /// <summary>Creates a folder and its parents. Existing folders are fine.</summary>
    public async Task EnsureFolderAsync(string folder, CancellationToken ct)
    {
        string path = "";
        foreach (string part in NormalizeFolder(folder).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path += part + "/";
            using var response = await SendAsync(new HttpRequestMessage(new HttpMethod("MKCOL"), Resolve(path)), ct);
            // 405: already exists. Some servers answer 409/301 for existing folders too; a real problem shows up on the PUT.
            if (response.IsSuccessStatusCode || response.StatusCode is HttpStatusCode.MethodNotAllowed) continue;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) await EnsureSuccess(response, "创建文件夹");
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }

    internal sealed record PropfindItem(string Name, bool IsFolder, long Size, DateTimeOffset? Modified, string ETag);

    /// <summary>
    /// Parses a Depth: 1 PROPFIND answer for <paramref name="folderUrl"/> into its direct children.
    /// DTDs are refused, and hrefs outside the folder or more than one level deep are ignored.
    /// </summary>
    internal static List<PropfindItem> ParsePropfind(string xml, Uri folderUrl)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        XDocument document;
        using (var reader = XmlReader.Create(new StringReader(xml), settings))
        {
            document = XDocument.Load(reader);
        }
        string folderPath = Uri.UnescapeDataString(folderUrl.AbsolutePath);
        if (!folderPath.EndsWith('/')) folderPath += "/";
        var result = new List<PropfindItem>();
        foreach (var response in document.Descendants(Dav + "response"))
        {
            string href = response.Element(Dav + "href")?.Value.Trim() ?? "";
            if (href.Length == 0) continue;
            string hrefPath = Uri.TryCreate(href, UriKind.Absolute, out var absolute) && absolute.Scheme.StartsWith("http", StringComparison.Ordinal)
                ? absolute.AbsolutePath
                : href;
            hrefPath = Uri.UnescapeDataString(hrefPath);
            if (!hrefPath.StartsWith(folderPath, StringComparison.Ordinal)) continue;
            string name = hrefPath[folderPath.Length..].TrimEnd('/');
            if (name.Length == 0) continue;
            if (name.Contains('/') || name is "." or ".." || name.Contains('\\')) continue;

            var props = response.Elements(Dav + "propstat")
                .Where(p => (p.Element(Dav + "status")?.Value ?? "200").Contains(" 200", StringComparison.Ordinal) || p.Element(Dav + "status") == null)
                .Select(p => p.Element(Dav + "prop"))
                .FirstOrDefault(p => p != null);
            bool folder = props?.Element(Dav + "resourcetype")?.Element(Dav + "collection") != null || hrefPath.EndsWith('/');
            long size = long.TryParse(props?.Element(Dav + "getcontentlength")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long s) ? s : -1;
            DateTimeOffset? modified = DateTimeOffset.TryParse(props?.Element(Dav + "getlastmodified")?.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var m) ? m : null;
            string etag = (props?.Element(Dav + "getetag")?.Value ?? "").Trim().Replace("W/", "", StringComparison.Ordinal).Trim('"');
            result.Add(new PropfindItem(name, folder, size, modified, etag));
        }
        return result;
    }

    internal Uri Resolve(string path)
    {
        string clean = (path ?? "").Replace('\\', '/').TrimStart('/');
        var parts = clean.Split('/');
        if (parts.Any(p => p is "." or "..")) throw new WebDavException("WebDAV 路径无效：" + path);
        string escaped = string.Join("/", parts.Select(Uri.EscapeDataString));
        return new Uri(_base, escaped);
    }

    private static string NormalizeFolder(string folder)
    {
        string clean = (folder ?? "").Replace('\\', '/').Trim('/');
        return clean.Length == 0 ? "" : clean + "/";
    }

    private static string ParentOf(string path)
    {
        string clean = path.Replace('\\', '/').Trim('/');
        int slash = clean.LastIndexOf('/');
        return slash < 0 ? "" : clean[..slash];
    }

    private HttpRequestMessage Propfind(string folder, int depth)
    {
        var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), Resolve(folder))
        {
            Content = new StringContent(ListBody, Encoding.UTF8, "application/xml"),
        };
        request.Headers.Add("Depth", depth.ToString(CultureInfo.InvariantCulture));
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            request.Headers.Authorization = _auth;
            try
            {
                return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException ex)
            {
                throw new WebDavException("连不上 WebDAV 服务器：" + ex.Message);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new WebDavException("WebDAV 服务器响应超时。");
            }
        }
    }

    private static Task EnsureSuccess(HttpResponseMessage response, string action)
    {
        if (response.IsSuccessStatusCode) return Task.CompletedTask;
        int code = (int)response.StatusCode;
        string message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "WebDAV 用户名或密码不对（坚果云等服务要填“应用密码”，不是登录密码）。",
            HttpStatusCode.Forbidden => "WebDAV 服务器拒绝访问（403），请检查账号权限和地址。",
            HttpStatusCode.NotFound => "WebDAV 地址不存在（404），请检查地址。",
            HttpStatusCode.InsufficientStorage => "WebDAV 空间已满。",
            _ when code is >= 300 and < 400 => $"WebDAV 地址被重定向到 {response.Headers.Location}。为了不把密码发给别的地址，请直接填写那个地址。",
            HttpStatusCode.TooManyRequests => "WebDAV 请求太频繁，请稍后再试。",
            _ => $"WebDAV {action}失败：HTTP {code} {response.ReasonPhrase}",
        };
        throw new WebDavException(message, response.StatusCode);
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        using var memory = new MemoryStream();
        await CopyLimitedAsync(response, memory, maxBytes, ct);
        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    private static async Task CopyLimitedAsync(HttpResponseMessage response, Stream output, long maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > maxBytes) throw new WebDavException("WebDAV 文件太大。");
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new WebDavException("WebDAV 文件太大。");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }
}
