using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Sts2Launcher.Core.Llm;

namespace Sts2Launcher.App;

/// <summary>Small input windows for secrets and AI settings. Secrets go straight from a PasswordBox to encrypted storage.</summary>
public static class SettingsDialogs
{
    public static string? AskSecret(string title, string label, string hint)
    {
        var box = new PasswordBox { Margin = new Thickness(0, 4, 0, 8), MinWidth = 320 };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(box);
        panel.Children.Add(Hint(hint));
        var window = NewWindow(title, panel, out var ok);
        ok.Click += (_, _) =>
        {
            if (box.Password.Length > 0) window.DialogResult = true;
        };
        window.Loaded += (_, _) => box.Focus();
        return window.ShowDialog() == true ? box.Password : null;
    }

    /// <summary>Edits the AI service settings. Returns the new key only when one was typed (null keeps the stored key).</summary>
    public static (LlmConfig Config, string? NewKey)? AskAi(LlmConfig current, bool hasKey)
    {
        var url = new TextBox { Text = current.BaseUrl, Margin = new Thickness(0, 4, 0, 8), MinWidth = 360 };
        var model = new TextBox { Text = current.Model, Margin = new Thickness(0, 4, 0, 8) };
        var effort = new ComboBox { Margin = new Thickness(0, 4, 0, 8), IsEditable = true, Text = current.ReasoningEffort };
        foreach (string e in new[] { "", "low", "medium", "high" }) effort.Items.Add(e);
        var key = new PasswordBox { Margin = new Thickness(0, 4, 0, 8) };

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "服务地址（OpenAI 兼容接口）" });
        panel.Children.Add(url);
        panel.Children.Add(new TextBlock { Text = "模型名称" });
        panel.Children.Add(model);
        panel.Children.Add(new TextBlock { Text = "推理强度（可选，不支持的模型请留空）" });
        panel.Children.Add(effort);
        panel.Children.Add(new TextBlock { Text = hasKey ? "API 密钥（已保存；留空表示不修改）" : "API 密钥（本地模型可以不填）" });
        panel.Children.Add(key);
        panel.Children.Add(Hint("例如 DeepSeek：https://api.deepseek.com ，模型 deepseek-chat；本机 Ollama：http://localhost:11434/v1 。"
            + "模型需要支持工具调用（tools）。分析时会把日志片段发给这个服务。密钥加密保存在本机。"));
        var window = NewWindow("AI 日志分析设置", panel, out var ok);
        ok.Click += (_, _) =>
        {
            var config = new LlmConfig { BaseUrl = url.Text.Trim(), Model = model.Text.Trim(), ReasoningEffort = effort.Text.Trim() };
            try
            {
                config.Validate(key.Password);
                window.DialogResult = true;
            }
            catch (LlmException ex)
            {
                Dialogs.Error(ex.Message);
            }
        };
        if (window.ShowDialog() != true) return null;
        var result = new LlmConfig { BaseUrl = url.Text.Trim(), Model = model.Text.Trim(), ReasoningEffort = effort.Text.Trim() };
        return (result, key.Password.Length > 0 ? key.Password : null);
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text, Foreground = (Brush)Application.Current.FindResource("MutedBrush"), TextWrapping = TextWrapping.Wrap, MaxWidth = 360, Margin = new Thickness(0, 0, 0, 12),
    };

    private static Window NewWindow(string title, StackPanel panel, out Button ok)
    {
        ok = new Button { Content = "确定", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        return new Window
        {
            Title = title,
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current.MainWindow is { IsLoaded: true } owner ? owner : null,
        };
    }
}
