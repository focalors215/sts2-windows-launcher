using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;
using SteamKit2.Authentication;

namespace Sts2Launcher.App;

/// <summary>Sign-in windows for Steam.</summary>
public static class SteamDialogs
{
    /// <summary>Asks for account name and password. The password never leaves this call except to Steam.</summary>
    public static (string Account, string Password)? AskCredentials(string? account)
    {
        var accountBox = new TextBox { Text = account ?? "", Margin = new Thickness(0, 4, 0, 10), MinWidth = 300 };
        var passwordBox = new PasswordBox { Margin = new Thickness(0, 4, 0, 10) };
        var ok = new Button { Content = "登录", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Steam 账号名（不是邮箱或昵称）" });
        panel.Children.Add(accountBox);
        panel.Children.Add(new TextBlock { Text = "密码" });
        panel.Children.Add(passwordBox);
        panel.Children.Add(new TextBlock
        {
            Text = "密码只发给 Steam，启动器不会保存。登录成功后只在本机保存加密的登录凭据。",
            Foreground = (Brush)Application.Current.FindResource("MutedBrush"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300, Margin = new Thickness(0, 0, 0, 12),
        });
        panel.Children.Add(buttons);

        var window = NewWindow("登录 Steam", panel);
        ok.Click += (_, _) =>
        {
            if (accountBox.Text.Trim().Length > 0 && passwordBox.Password.Length > 0) window.DialogResult = true;
        };
        window.Loaded += (_, _) => (accountBox.Text.Length == 0 ? (Control)accountBox : passwordBox).Focus();
        return window.ShowDialog() == true ? (accountBox.Text.Trim(), passwordBox.Password) : null;
    }

    /// <summary>Shows a QR code for the Steam mobile app. Closing the window cancels the sign-in.</summary>
    public sealed class QrWindow
    {
        private readonly Window _window;
        private readonly Image _image = new() { Width = 280, Height = 280, Margin = new Thickness(0, 8, 0, 8) };
        private bool _closedByCode;

        public QrWindow(CancellationTokenSource cancel)
        {
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = "用手机 Steam App 扫描二维码登录", FontWeight = FontWeights.SemiBold });
            panel.Children.Add(_image);
            panel.Children.Add(new TextBlock
            {
                Text = "Steam App → 右下角盾牌（Steam 令牌）→ 扫描二维码。关闭此窗口可取消。",
                Foreground = (Brush)Application.Current.FindResource("MutedBrush"), TextWrapping = TextWrapping.Wrap, MaxWidth = 280,
            });
            _window = NewWindow("扫码登录 Steam", panel);
            _window.Closed += (_, _) =>
            {
                if (!_closedByCode) cancel.Cancel();
            };
        }

        public void Show() => _window.Show();

        public void SetChallenge(string url) => _window.Dispatcher.Invoke(() => _image.Source = Render(url));

        public void Close()
        {
            _closedByCode = true;
            _window.Dispatcher.Invoke(_window.Close);
        }

        private static BitmapImage Render(string url)
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.L);
            byte[] png = new PngByteQRCode(data).GetGraphic(8);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(png);
            image.EndInit();
            image.Freeze();
            return image;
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

        private static Task<string> Ask(string message) =>
            Application.Current.Dispatcher.InvokeAsync(() =>
                Dialogs.Prompt(message) ?? throw new OperationCanceledException("已取消登录。")).Task;
    }

    private static Window NewWindow(string title, UIElement content) => new()
    {
        Title = title,
        Content = content,
        SizeToContent = SizeToContent.WidthAndHeight,
        ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Owner = Application.Current.MainWindow is { IsLoaded: true } owner ? owner : null,
    };
}
