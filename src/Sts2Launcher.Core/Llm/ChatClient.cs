using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sts2Launcher.Core.Llm;

/// <summary>Any OpenAI-compatible Chat Completions service (OpenAI, DeepSeek, a local Ollama, …).</summary>
public sealed class LlmConfig
{
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";

    /// <summary>Optional reasoning_effort (low / medium / high) for models that support it.</summary>
    public string ReasoningEffort { get; set; } = "";

    /// <summary>The full .../chat/completions address; a bare host gets /v1/chat/completions.</summary>
    public Uri Endpoint()
    {
        if (!Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new LlmException("服务地址必须是不带账号、查询参数的 http(s) 地址，例如 https://api.deepseek.com/v1");
        }
        string path = uri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith("/chat/completions", StringComparison.Ordinal)) path = (path.Length == 0 ? "/v1" : path) + "/chat/completions";
        return new UriBuilder(uri) { Path = path }.Uri;
    }

    public void Validate(string? apiKey)
    {
        Endpoint();
        if (Model.Trim().Length == 0) throw new LlmException("请填写模型名称。");
        if (apiKey != null && (apiKey.Contains('\n') || apiKey.Contains('\r'))) throw new LlmException("API 密钥不能含换行。");
    }
}

public sealed class LlmException(string message) : Exception(message);

public interface IChatTools
{
    string SystemPrompt { get; }
    JsonArray Definitions();
    JsonObject Execute(string name, JsonObject arguments, CancellationToken ct);
    string Summary(string name, JsonObject result);
}

/// <summary>
/// One conversation: question → (tool calls → tool results)* → answer. History is kept in memory only;
/// a failed or cancelled question is rolled back so the next one starts clean.
/// </summary>
public sealed class ChatSession
{
    private const int MaxRounds = 24;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    private readonly LlmConfig _config;
    private readonly string? _apiKey;
    private readonly IChatTools _tools;
    private readonly HttpMessageInvoker _http;
    private readonly JsonArray _messages;

    public ChatSession(LlmConfig config, string? apiKey, IChatTools tools, HttpMessageInvoker? http = null)
    {
        config.Validate(apiKey);
        _config = config;
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _tools = tools;
        _http = http ?? Http;
        _messages = [new JsonObject { ["role"] = "system", ["content"] = tools.SystemPrompt }];
    }

    public async Task<string> AskAsync(string question, Action<string>? toolStatus, CancellationToken ct)
    {
        int checkpoint = _messages.Count;
        bool committed = false;
        try
        {
            _messages.Add(new JsonObject { ["role"] = "user", ["content"] = question });
            var definitions = _tools.Definitions();
            for (int round = 0; round < MaxRounds; round++)
            {
                var message = await CompleteAsync(definitions, ct);
                var calls = message["tool_calls"] as JsonArray;
                string? content = message["content"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
                var assistant = new JsonObject { ["role"] = "assistant", ["content"] = content };
                if (message["reasoning_content"] is { } reasoning) assistant["reasoning_content"] = reasoning.DeepClone();
                if (calls == null || calls.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(content)) throw new LlmException("模型没有给出回答。请确认这个模型支持工具调用（tools）。");
                    _messages.Add(assistant);
                    committed = true;
                    return content;
                }
                assistant["tool_calls"] = calls.DeepClone();
                _messages.Add(assistant);
                foreach (var call in calls)
                {
                    ct.ThrowIfCancellationRequested();
                    string id = call?["id"]?.GetValue<string>() ?? throw new LlmException("服务返回的工具调用缺少 id。");
                    string name = call["function"]?["name"]?.GetValue<string>() ?? "";
                    JsonObject result;
                    try
                    {
                        var args = JsonNode.Parse(call["function"]?["arguments"]?.GetValue<string>() ?? "{}") as JsonObject ?? [];
                        result = await Task.Run(() => _tools.Execute(name, args, ct), ct);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
                    {
                        result = new JsonObject { ["error"] = "工具参数不是有效的 JSON 对象" };
                    }
                    _messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = result.ToJsonString() });
                    toolStatus?.Invoke(_tools.Summary(name, result));
                }
            }
            throw new LlmException("模型调用工具的次数太多，已停止。可以换个问法再试。");
        }
        finally
        {
            if (!committed)
            {
                while (_messages.Count > checkpoint) _messages.RemoveAt(_messages.Count - 1);
            }
        }
    }

    private async Task<JsonObject> CompleteAsync(JsonArray definitions, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = _config.Model.Trim(),
            ["messages"] = _messages.DeepClone(),
            ["tools"] = definitions.DeepClone(),
            ["tool_choice"] = "auto",
            ["stream"] = false,
        };
        if (_config.ReasoningEffort.Trim().Length > 0) body["reasoning_effort"] = _config.ReasoningEffort.Trim();
        using var request = new HttpRequestMessage(HttpMethod.Post, _config.Endpoint())
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (_apiKey != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new LlmException("连不上 AI 服务：" + ex.Message);
        }
        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                string detail = TryErrorMessage(text);
                throw new LlmException($"AI 服务返回 HTTP {(int)response.StatusCode}" + (detail.Length > 0 ? "：" + detail : "") + "。请检查地址、密钥、模型名，以及模型是否支持工具调用。");
            }
            try
            {
                var root = JsonNode.Parse(text);
                return root?["choices"]?[0]?["message"] as JsonObject ?? throw new LlmException("AI 服务的回答格式不对（缺少 choices[0].message）。");
            }
            catch (JsonException)
            {
                throw new LlmException("AI 服务的回答不是 JSON。请确认地址是 OpenAI 兼容的 Chat Completions 接口。");
            }
        }
    }

    private static string TryErrorMessage(string text)
    {
        try
        {
            string? message = JsonNode.Parse(text)?["error"]?["message"]?.GetValue<string>();
            return message == null ? "" : message.Length > 300 ? message[..300] + "…" : message;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return "";
        }
    }
}
