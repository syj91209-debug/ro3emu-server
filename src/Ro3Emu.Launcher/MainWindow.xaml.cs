using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace Ro3Emu.Launcher;

/// <summary>
/// Frameless window hosting the HTML page (ui/, embedded) in WebView2:
/// the page talks to an <see cref="ILauncherController"/> (an operator's launcher or RO3Emu's own app) through web messages; window commands, links and the tray icon
/// while the game runs are handled here.
/// </summary>
public partial class MainWindow : Window
{
    const string Origin = "https://launcher.ro3emu/";

    readonly ILauncherController _controller;
    readonly LauncherConfig _config;
    readonly string _exePath;
    TrayIcon? _tray;
    // Development: RO3EMU_LAUNCHER_UI=<folder> serves the page from disk (and enables dev tools).
    readonly string? _uiOverride = Environment.GetEnvironmentVariable("RO3EMU_LAUNCHER_UI");

    public MainWindow(LauncherConfig config, string exePath)
    {
        InitializeComponent();
        _config = config;
        _exePath = exePath;
        Title = config.ServerName;
        _controller = config.IsRo3EmuMode
            ? new Ro3EmuController(config, exePath, Post, PickFolder, OnGameRunningChanged)
            : new LauncherController(config, exePath, Post, PickFolder, OnGameRunningChanged);
        SourceInitialized += (_, _) => RoundCorners();
        Loaded += async (_, _) => await InitializeWebAsync();
        Closing += (_, _) =>
        {
            _controller.Dispose();
            _tray?.Dispose();
            _tray = null;
        };
    }

    // ---------- the tray while the game runs ----------
    // Play hides the launcher to a tray icon; it comes back when the game closes and checks for updates again.
    // The game itself does not need the launcher, so Exit (tray menu) and the close button simply quit.

    void OnGameRunningChanged(bool running)
    {
        if (running)
        {
            bool app = _config.IsRo3EmuMode;
            _tray ??= new TrayIcon(_exePath, ShowFromTray, Close);
            // in the language of the moment: Settings → Language can change it between two games
            _tray.Tip = $"{_config.ServerName} {LauncherTexts.Pick(app, "Launcher", "启动器", "啟動器")}";
            _tray.ShowText = LauncherTexts.Pick(app, "Show launcher", "显示启动器", "顯示啟動器");
            _tray.ExitText = LauncherTexts.Pick(app, "Exit", "退出", "結束");
            _tray.Visible = true;
            Hide();
            _tray.ShowBalloon(_config.ServerName, app && _config.PlayServer == null
                ? LauncherTexts.Pick(app, "RO3Emu waits here while you play. Exiting it stops your server.",
                    "你玩游戏时，RO3Emu 会在这里等候。退出它会停止你的服务器。", "你玩遊戲時，RO3Emu 會在這裡等候。結束它會停止你的伺服器。")
                : LauncherTexts.Pick(app, "The launcher waits here while you play.", "你玩游戏时，启动器会在这里等候。", "你玩遊戲時，啟動器會在這裡等候。"));
        }
        else
        {
            ShowFromTray();
            if (_tray is not null) _tray.Visible = false;
        }
    }

    void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    async Task InitializeWebAsync()
    {
        try
        {
            string userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RO3Emu", "LauncherWebView");
            var environment = await CoreWebView2Environment.CreateAsync(null, userData);
            await Web.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var answer = MessageBox.Show(LauncherTexts.Pick(_config.IsRo3EmuMode,
                    "The launcher needs the Microsoft Edge WebView2 Runtime, which is not installed on this PC.\n\nOpen the download page?",
                    "启动器需要 Microsoft Edge WebView2 Runtime，但这台电脑上没有安装。\n\n要打开下载页面吗？",
                    "啟動器需要 Microsoft Edge WebView2 Runtime，但這台電腦上沒有安裝。\n\n要開啟下載頁面嗎？"),
                _config.ServerName, MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes) OpenExternal("https://go.microsoft.com/fwlink/p/?LinkId=2124703");
            Application.Current.Shutdown();
            return;
        }

        var core = Web.CoreWebView2;
        var settings = core.Settings;
        settings.AreDevToolsEnabled = _uiOverride is not null;
        settings.AreDefaultContextMenusEnabled = _uiOverride is not null;
        settings.AreBrowserAcceleratorKeysEnabled = _uiOverride is not null;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsNonClientRegionSupportEnabled = true; // CSS app-region: drag

        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.WebMessageReceived += async (_, e) => await OnMessageAsync(e.WebMessageAsJson);
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                OpenExternal(e.Uri);
            }
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        };
        core.Navigate(Origin + "index.html");
        LauncherPack.Started();
    }

    void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        string path = Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath.TrimStart('/'));
        if (path.Length == 0) path = "index.html";
        Stream? stream = OpenUiFile(path);
        string type = ContentType(path);
        if (path == "hero-image" && _controller.Hero is { } hero)
        {
            stream = new MemoryStream(hero.Bytes, writable: false);
            type = hero.ContentType;
        }
        var env = Web.CoreWebView2.Environment;
        e.Response = stream is null
            ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
            : env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}\r\nCache-Control: no-store");
    }

    Stream? OpenUiFile(string path)
    {
        if (path.Contains("..")) return null;
        if (_uiOverride is not null)
        {
            string file = Path.Combine(_uiOverride, path.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(file) ? new MemoryStream(File.ReadAllBytes(file)) : null;
        }
        return Assembly.GetExecutingAssembly().GetManifestResourceStream("ui/" + path);
    }

    static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".svg" => "image/svg+xml",
        ".woff2" => "font/woff2",
        _ => "application/octet-stream",
    };

    async Task OnMessageAsync(string json)
    {
        JsonElement message;
        try
        {
            message = JsonDocument.Parse(json).RootElement;
        }
        catch (JsonException)
        {
            return;
        }
        string? cmd = message.TryGetProperty("cmd", out var c) ? c.GetString() : null;
        if (cmd == "window")
        {
            switch (message.TryGetProperty("action", out var a) ? a.GetString() : null)
            {
                case "minimize": WindowState = WindowState.Minimized; break;
                case "close": Close(); break;
                case "drag": BeginDrag(); break;
            }
            return;
        }
        if (cmd == "openUrl")
        {
            if (message.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String && url.GetString() is { } link) OpenExternal(link);
            return;
        }
        if (cmd != null) await _controller.HandleAsync(cmd, message);
    }

    void Post(object message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => Post(message));
            return;
        }
        Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    string? PickFolder(string title)
    {
        // Testing: RO3EMU_LAUNCHER_PICK=<folder> answers the folder dialog.
        if (Environment.GetEnvironmentVariable("RO3EMU_LAUNCHER_PICK") is { Length: > 0 } scripted) return scripted;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    /// <summary>An http(s) address in the player's default browser (the page's links, the Web panel entry).</summary>
    internal static void OpenExternal(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    // Native window plumbing: drag from the page's title strip, Windows 11 rounded corners.

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    void BeginDrag()
    {
        const int WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2;
        ReleaseCapture();
        SendMessage(new WindowInteropHelper(this).Handle, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
    }

    void RoundCorners()
    {
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;
        int preference = DWMWCP_ROUND;
        // Cosmetic: Windows before 11 refuses the attribute and keeps square corners.
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
    }
}
