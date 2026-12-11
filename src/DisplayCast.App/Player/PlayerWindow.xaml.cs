using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DisplayCast.Core;
using DisplayCast.Models;
using DisplayCast.Net;
using Microsoft.Web.WebView2.Core;

namespace DisplayCast.Player;

/// <summary>播放端主窗口：全屏无边框，负责播放引擎与网络服务生命周期。</summary>
public partial class PlayerWindow : Window
{
    private readonly AppSettings _settings;
    private readonly MediaStore _store = new();
    private PlaybackEngine _engine = null!;
    private PlayerServer? _server;
    private DiscoveryListener? _discovery;
    private DispatcherTimer? _previewTimer;
    private DispatcherTimer? _scheduleTimer;
    private byte[]? _lastPreview;
    private int _volume;
    private bool _screenOn = true;
    private bool _forceFullscreen = true;
    private bool _wasOffBySchedule;
    private DateTime _lastScheduleCheck = DateTime.MinValue;

    public PlayerWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _volume = Math.Clamp(settings.Volume, 0, 100);
        _forceFullscreen = settings.ForceFullscreen;
        VideoPlayer.Volume = _volume / 100.0;

        ApplyScreenBounds();

        _engine = new PlaybackEngine(ImagePlayer, VideoPlayer, WebPlayer, Placeholder);
        _engine.CurrentItemChanged += name => DeviceCurrentItem = name;

        // 载入本地缓存的节目单（离线续播）
        var playlist = _store.LoadPlaylist();
        if (playlist != null)
            _engine.SetPlaylist(_store.Normalize(playlist));
    }

    // ---------- 供服务层读取的状态 ----------
    public string DeviceId => _settings.DeviceId;
    public string DeviceName => _settings.DeviceName;
    public string? DeviceCurrentItem { get; private set; }
    public int Volume => _volume;
    public bool ScreenOn => _screenOn;
    public bool ForceFullscreen => _forceFullscreen;
    public int PreviewIntervalSeconds => _settings.PreviewIntervalSeconds;
    public int TcpPort => _settings.TcpPort;

    private void ApplyScreenBounds()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var idx = Math.Clamp(_settings.TargetScreen, 0, screens.Length - 1);
        var s = screens[idx];
        Left = s.Bounds.Left;
        Top = s.Bounds.Top;
        Width = s.Bounds.Width;
        Height = s.Bounds.Height;
        WindowState = WindowState.Normal;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _engine.Start();
        StartNetwork();
        StartScheduleTimer();

        // 预初始化 WebView2（网页播放依赖；失败则网页项显示占位）
        try { await WebPlayer.EnsureCoreWebView2Async(); }
        catch { }
    }

    private void StartNetwork()
    {
        _server = new PlayerServer(_settings.TcpPort, this);
        _server.Start();

        _discovery = new DiscoveryListener(this);
        _discovery.Start();

        if (_settings.PreviewIntervalSeconds > 0)
        {
            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_settings.PreviewIntervalSeconds) };
            _previewTimer.Tick += async (_, _) => await CapturePreviewAsync();
            _previewTimer.Start();
        }
    }

    private void StartScheduleTimer()
    {
        if (string.IsNullOrWhiteSpace(_settings.ScreenOnTime) && string.IsNullOrWhiteSpace(_settings.ScreenOffTime))
            return;
        _scheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _scheduleTimer.Tick += (_, _) => ApplySchedule();
        _scheduleTimer.Start();
        ApplySchedule();
    }

    private void ApplySchedule()
    {
        var now = DateTime.Now.TimeOfDay;
        if (TryParseTime(_settings.ScreenOffTime, out var off))
        {
            var onParsed = TryParseTime(_settings.ScreenOnTime, out var on);
            // 当天是否处于「关屏时段」
            bool inOff;
            if (onParsed && off <= on)
                inOff = now >= off && now < on;
            else if (onParsed)
                inOff = now >= off || now < on; // 跨午夜
            else
                inOff = now >= off; // 只关不自动开（仅当刚跨过关屏点时触发一次）

            if (inOff && !_wasOffBySchedule)
            {
                SetScreen(false);
                _wasOffBySchedule = true;
            }
            else if (!inOff && _wasOffBySchedule)
            {
                SetScreen(true);
                _wasOffBySchedule = false;
            }
        }
    }

    private static bool TryParseTime(string? hhmm, out TimeSpan t)
    {
        t = default;
        if (string.IsNullOrWhiteSpace(hhmm)) return false;
        return TimeSpan.TryParse(hhmm.Trim(), out t);
    }

    // ---------- 实时预览 ----------

    /// <summary>
    /// 抓取一帧预览。
    /// 网页内容（WebView2 为独立 Chromium 子窗口 HWND，不在 WPF 视觉树内）用
    /// RenderTargetBitmap 抓取会得到纯黑画面，因此改用 WebView2 原生 CapturePreview；
    /// 其余场景仍沿用 WPF 渲染管线抓屏。
    /// </summary>
    private async Task<byte[]?> CapturePreviewAsync()
    {
        try
        {
            byte[]? jpg = null;
            if (_screenOn && _engine.IsWebVisible)
                jpg = await CaptureWebPreviewAsync();
            jpg ??= ScreenCapture.CaptureJpeg(this);
            _lastPreview = jpg;
            return jpg;
        }
        catch
        {
            _lastPreview = null;
            return null;
        }
    }

    /// <summary>通过 WebView2 CapturePreview 抓取网页画面，等比缩略到 640 宽并压缩为 JPEG（与整体预览规格一致）。</summary>
    private async Task<byte[]?> CaptureWebPreviewAsync()
    {
        try
        {
            var web = WebPlayer;
            if (web?.CoreWebView2 == null) return null;
            using var ms = new MemoryStream();
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
            if (ms.Length == 0) return null;

            ms.Position = 0;
            var frame = BitmapFrame.Create(ms);
            int w = frame.PixelWidth, h = frame.PixelHeight;
            if (w <= 0 || h <= 0) return null;

            double scale = w > 640 ? 640.0 / w : 1.0;
            int tw = Math.Max(1, (int)Math.Round(w * scale));
            int th = Math.Max(1, (int)Math.Round(h * scale));
            var transform = new ScaleTransform(tw / (double)w, th / (double)h);
            transform.Freeze();
            var scaled = new TransformedBitmap(frame, transform);

            var encoder = new JpegBitmapEncoder { QualityLevel = 55 };
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            using var outMs = new MemoryStream();
            encoder.Save(outMs);
            return outMs.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>立即抓取一帧并返回（远程操作网页时用于获得实时画面）。</summary>
    public Task<byte[]?> CaptureAndGetPreviewAsync() => CapturePreviewAsync();

    // ---------- 供 PlayerServer 调用的操作（UI 线程） ----------

    public void ApplyPlaylist(Playlist playlist)
    {
        // 素材路径修正为节目单文件夹路径（程序同目录 playlist/）
        foreach (var it in playlist.Items)
        {
            if (it.Type != MediaType.Web && !string.IsNullOrEmpty(it.FilePath))
                it.FilePath = Path.Combine(AppPaths.PlaylistDir, Path.GetFileName(it.FilePath));
        }

        // 切换节目单时，清理节目单文件夹中不在新节目单内的旧素材
        var keepNames = playlist.Items
            .Where(it => it.Type != MediaType.Web && !string.IsNullOrEmpty(it.FilePath))
            .Select(it => Path.GetFileName(it.FilePath)!);
        _store.CleanupFilesExcept(keepNames);

        _store.SavePlaylist(playlist);
        _engine.SetPlaylist(playlist);
    }

    public string? SaveUploadedFile(string fileName, byte[] data) => _store.SaveFile(fileName, data);

    public string? SaveChunk(string fileName, int chunkIndex, byte[] chunk) => _store.SaveChunk(fileName, chunkIndex, chunk);

    public string? FinalizeFile(string fileName, string expectedHash) => _store.FinalizeFile(fileName, expectedHash);

    public bool FileExistsWithHash(string? fileName, string hash) =>
        !string.IsNullOrEmpty(fileName) && _store.FileExistsWithHash(fileName, hash);

    public bool DeleteFile(string? fileName) =>
        !string.IsNullOrEmpty(fileName) && _store.DeleteFile(fileName);

    public List<string> ListFiles() => _store.ListFiles();

    public void RemoteNext() => _engine.Next();

    public void RemotePrev() => _engine.Prev();

    public void SetScreen(bool on)
    {
        _screenOn = on;
        ScreenOffOverlay.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 设置强制全屏显示：关闭时仅隐藏播放窗口（进程与播放引擎继续运行），
    /// 不结束播放端进程，可随时唤醒并恢复显示。
    /// </summary>
    public void SetForceFullscreen(bool on)
    {
        _forceFullscreen = on;
        _settings.ForceFullscreen = on;

        if (on)
        {
            Show();
            WindowState = WindowState.Normal;
            Topmost = true;
            Activate();
        }
        else
        {
            Hide();
        }
    }

    /// <summary>唤醒并恢复显示（供强制全屏恢复或用户手动唤醒使用）。</summary>
    public void WakeUp()
    {
        _forceFullscreen = true;
        _settings.ForceFullscreen = true;
        Show();
        WindowState = WindowState.Normal;
        Topmost = true;
        Activate();
    }

    public void SetVolume(int value)
    {
        _volume = Math.Clamp(value, 0, 100);
        VideoPlayer.Volume = _volume / 100.0;
    }

    public void RemoteRestart()
    {
        var path = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(path))
        {
            try { Process.Start(path); } catch { }
        }
        Application.Current.Shutdown();
    }

    public void ShowEmergency(string? text, int seconds)
    {
        var win = new EmergencyWindow(text, seconds, Left, Top, Width, Height);
        win.Show();
    }

    /// <summary>处理控制端发来的网页远程操作。</summary>
    public void HandleWebAction(string? action, double x, double y, string? text)
    {
        switch (action)
        {
            case "click": _engine.WebClick(x, y); break;
            case "input": _engine.WebInput(text ?? ""); break;
            case "key": _engine.WebKey(text ?? "Enter"); break;
            case "reload": _engine.WebReload(); break;
            case "back": _engine.WebBack(); break;
            case "forward": _engine.WebForward(); break;
            case "js": _engine.WebJs(text ?? ""); break;
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _engine.Dispose();
        _server?.Stop();
        _discovery?.Stop();
    }
}
