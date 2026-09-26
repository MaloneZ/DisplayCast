using System.Diagnostics;
using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using DisplayCast.ConsoleUI;
using DisplayCast.Core;
using DisplayCast.Models;
using DisplayCast.Player;
using DisplayCast.Setup;

namespace DisplayCast;

public partial class App : Application
{
    private AppSettingsService _settingsService = null!;
    private Mutex? _mutex;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private AppSettings _settings = null!;
    private Window? _mainWindow;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        _settingsService = new AppSettingsService();
        _settings = _settingsService.Load();

        // 首次运行：弹出角色引导
        if (!_settings.IsConfigured)
        {
            var setup = new SetupWindow(_settingsService, _settings);
            setup.ShowDialog();
            if (!_settings.IsConfigured)
            {
                Shutdown();
                return;
            }
        }

        var role = ParseRoleFromArgs(e.Args) ?? _settings.Role;

        // 角色级单实例互斥（允许同一台机器同时跑播放端与控制台，便于调试）
        string mutexName = role == AppRole.Player ? "DisplayCast.Player" : "DisplayCast.Console";
        _mutex = new Mutex(true, mutexName, out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("程序已在运行中（当前角色）。", "DisplayCast",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        AutoStartHelper.SetAutoStart(_settings.AutoStartEnabled);

        Window mainWindow = role == AppRole.Player
            ? new PlayerWindow(_settings)
            : new ConsoleWindow(_settings, _settingsService);

        _mainWindow = mainWindow;
        MainWindow = mainWindow;
        mainWindow.Show();

        // 初始化系统托盘图标（右键菜单：设置 / 退出）
        SetupTrayIcon(role);
    }

    /// <summary>初始化系统托盘图标。</summary>
    private void SetupTrayIcon(AppRole role)
    {
        try
        {
            _trayIcon = new System.Windows.Forms.NotifyIcon
            {
                Icon = LoadTrayIcon(),
                Text = role == AppRole.Player ? "DisplayCast 播放端" : "DisplayCast 控制台",
                Visible = true
            };

            var menu = new System.Windows.Forms.ContextMenuStrip();

            var settingsItem = new System.Windows.Forms.ToolStripMenuItem("设置(&S)…");
            settingsItem.Click += (_, _) => OpenSettingsWindow(role);
            menu.Items.Add(settingsItem);

            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            var exitItem = new System.Windows.Forms.ToolStripMenuItem("退出(&X)");
            exitItem.Click += (_, _) => ExitApplication();
            menu.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (_, _) => OpenSettingsWindow(role);
        }
        catch
        {
            // 托盘创建失败不影响主功能
        }
    }

    private Icon LoadTrayIcon()
    {
        try
        {
            // 优先从嵌入资源加载 app.ico
            var stream = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
            if (stream != null) return new Icon(stream);
        }
        catch
        {
            // 回退到默认图标
        }
        return System.Drawing.SystemIcons.Application;
    }

    private void OpenSettingsWindow(AppRole role)
    {
        if (_isExiting) return;
        var win = new SettingsWindow(_settings, _settingsService);
        win.Owner = _mainWindow;
        win.ShowDialog();
        // 设置保存后，同步开机自启
        AutoStartHelper.SetAutoStart(_settings.AutoStartEnabled);
    }

    private void ExitApplication()
    {
        _isExiting = true;
        try { _trayIcon?.Dispose(); } catch { }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _trayIcon?.Dispose(); } catch { }
        base.OnExit(e);
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError(e.Exception);
        e.Handled = true;
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex) LogError(ex);
        // 播放端崩溃自动重启（看门狗）
        try
        {
            var settings = _settingsService.Load();
            if (settings.Role == AppRole.Player)
                Restart();
        }
        catch
        {
            // 忽略
        }
    }

    private static void LogError(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.AppendAllText(AppPaths.ErrorLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n");
        }
        catch
        {
            // 忽略日志失败
        }
    }

    private static void Restart()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path))
                Process.Start(path);
        }
        catch
        {
            // 忽略
        }
    }

    private static AppRole? ParseRoleFromArgs(string[] args)
    {
        foreach (var a in args)
        {
            if (a.Equals("--role=player", StringComparison.OrdinalIgnoreCase)) return AppRole.Player;
            if (a.Equals("--role=console", StringComparison.OrdinalIgnoreCase)) return AppRole.Console;
        }
        return null;
    }
}
