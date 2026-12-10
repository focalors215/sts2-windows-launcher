using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using QRCoder;
using SteamKit2.Authentication;

namespace Sts2Launcher.App;

/// <summary>Sign-in windows for Steam.</summary>
public static class SteamDialogs
{
    /// <summary>Asks for account name and password. The password never leaves this call except to Steam.</summary>
    public static (string Account, string Password)? AskCredentials(string? account)
    {
        var accountBox = new TextBox { Text = account ?? "", MinWidth = 300 };
        var passwordBox = new TextBox { PasswordChar = '•' };
        var panel = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Steam 账号名（不是邮箱或昵称）" },
                accountBox,
                new TextBlock { Text = "密码" },
                passwordBox,
                new TextBlock
                {
                    Text = "密码只发给 Steam，启动器不会保存。登录成功后只在本机保存加密的登录凭据。",
                    Opacity = 0.65, TextWrapping = TextWrapping.Wrap, MaxWidth = 300,
                },
            },
        };
        var window = Dialogs.NewForm("登录 Steam", panel, "登录", out var ok);
        ok.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(accountBox.Text) && !string.IsNullOrEmpty(passwordBox.Text)) window.Close(true);
        };
        window.Opened += (_, _) => (string.IsNullOrEmpty(accountBox.Text) ? accountBox : passwordBox).Focus();
        return Dialogs.ShowModal<bool?>(window) == true ? (accountBox.Text!.Trim(), passwordBox.Text!) : null;
    }

    /// <summary>Shows a QR code for the Steam mobile app. Closing the window cancels the sign-in.</summary>
    public sealed class QrWindow
    {
        private readonly Window _window;
        private readonly Image _image = new() { Width = 280, Height = 280 };
        private bool _closedByCode;

        public QrWindow(CancellationTokenSource cancel)
        {
            _window = Dialogs.NewWindow("扫码登录 Steam", new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "用手机 Steam App 扫描二维码登录", FontWeight = FontWeight.SemiBold },
                    // The code needs a light background in dark mode too.
                    new Border { Background = Brushes.White, Child = _image },
                    new TextBlock
                    {
                        Text = "Steam App → 右下角盾牌（Steam 令牌）→ 扫描二维码。关闭此窗口可取消。",
                        Opacity = 0.65, TextWrapping = TextWrapping.Wrap, MaxWidth = 280,
                    },
                },
            });
            _window.Closed += (_, _) =>
            {
                if (!_closedByCode) cancel.Cancel();
            };
        }

        public void Show() => _window.Show();

        public void SetChallenge(string url) => Dialogs.OnUiThread(() => _image.Source = Render(url));

        public void Close()
        {
            _closedByCode = true;
            Dialogs.OnUiThread(_window.Close);
        }

        private static Bitmap Render(string url)
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.L);
            return new Bitmap(new MemoryStream(new PngByteQRCode(data).GetGraphic(8)));
        }
    }

    /// <summary>Asks for Steam Guard codes on the UI thread when SteamKit needs one.</summary>
    public sealed class GuardPrompt(Action<string> status) : IAuthenticator
    {
        public Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect) => Ask(
            (previousCodeWasIncorrect ? "验证码不对，请重新输入。\n" : "") + "请输入手机 Steam 令牌上的 5 位验证码：");

        public Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) => Ask(
            (previousCodeWasIncorrect ? "验证码不对，请重新输入。\n" : "") + $"Steam 往 {email} 发了一封邮件，请输入里面的验证码：");

        public Task<bool> AcceptDeviceConfirmationAsync()
        {
            status("请在手机 Steam App 里点“批准”确认这次登录，或者等待改用验证码…");
            return Task.FromResult(true);
        }

        private static async Task<string> Ask(string message) =>
            await Dispatcher.UIThread.InvokeAsync(() =>
                Dialogs.Prompt(message) ?? throw new OperationCanceledException("已取消登录。"));
    }
}
