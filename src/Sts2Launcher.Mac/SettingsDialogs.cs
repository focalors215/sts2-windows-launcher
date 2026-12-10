using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Sts2Launcher.Core.Llm;

namespace Sts2Launcher.App;

/// <summary>Small input windows for secrets and AI settings. Secrets go straight from a password field to encrypted storage.</summary>
public static class SettingsDialogs
{
    public static string? AskSecret(string title, string label, string hint)
    {
        var box = new TextBox { PasswordChar = '•', MinWidth = 340 };
        var panel = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children = { new TextBlock { Text = label }, box, Hint(hint) },
        };
        var window = Dialogs.NewForm(title, panel, "确定", out var ok);
        ok.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(box.Text)) window.Close(true);
        };
        window.Opened += (_, _) => box.Focus();
        return Dialogs.ShowModal<bool?>(window) == true ? box.Text : null;
    }

    /// <summary>Edits the AI service settings. Returns the new key only when one was typed (null keeps the stored key).</summary>
    public static (LlmConfig Config, string? NewKey)? AskAi(LlmConfig current, bool hasKey)
    {
        var url = new TextBox { Text = current.BaseUrl, MinWidth = 380 };
        var model = new TextBox { Text = current.Model };
        var effort = new TextBox { Text = current.ReasoningEffort, Watermark = "low / medium / high，或留空" };
        var key = new TextBox { PasswordChar = '•' };
        var panel = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "服务地址（OpenAI 兼容接口）" },
                url,
                new TextBlock { Text = "模型名称" },
                model,
                new TextBlock { Text = "推理强度（可选，不支持的模型请留空）" },
                effort,
                new TextBlock { Text = hasKey ? "API 密钥（已保存；留空表示不修改）" : "API 密钥（本地模型可以不填）" },
                key,
                Hint("例如 DeepSeek：https://api.deepseek.com ，模型 deepseek-chat；本机 Ollama：http://localhost:11434/v1 。"
                    + "模型需要支持工具调用（tools）。分析时会把日志片段发给这个服务。密钥加密保存在本机。"),
            },
        };
        var window = Dialogs.NewForm("AI 日志分析设置", panel, "确定", out var ok);

        LlmConfig Read() => new()
        {
            BaseUrl = (url.Text ?? "").Trim(),
            Model = (model.Text ?? "").Trim(),
            ReasoningEffort = (effort.Text ?? "").Trim(),
        };

        ok.Click += (_, _) =>
        {
            try
            {
                Read().Validate(key.Text ?? "");
                window.Close(true);
            }
            catch (LlmException ex)
            {
                Dialogs.Error(ex.Message);
            }
        };
        if (Dialogs.ShowModal<bool?>(window) != true) return null;
        return (Read(), string.IsNullOrEmpty(key.Text) ? null : key.Text);
    }

    private static TextBlock Hint(string text) => new() { Text = text, Opacity = 0.65, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
}
