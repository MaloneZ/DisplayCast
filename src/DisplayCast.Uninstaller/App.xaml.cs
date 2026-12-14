using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace DisplayCast.Uninstaller;

/// <summary>
/// DisplayCast 卸载程序：逐步展示清理过程，清除进程、注册表、配置数据、素材和程序文件。
/// 任何删除失败都会明确记录并汇总报错；卸载程序不会结束自身进程。
/// </summary>
public partial class App : Application
{
    private static readonly string ExeDir =
        Path.GetDirectoryName(Environment.ProcessPath) ??
        AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private TextBox _logBox = null!;
    private TextBlock _statusText = null!;
    private Button _closeButton = null!;
    private Window _window = null!;
    private bool _running;
    private bool _canDeleteSelf;
    private readonly List<string> _errors = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        BuildWindow();
        MainWindow = _window;
        _window.Show();
        _ = RunUninstallerAsync();
    }

    private void BuildWindow()
    {
        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 13,
            Padding = new Thickness(10),
            Background = new SolidColorBrush(Color.FromRgb(250, 250, 250))
        };
        _statusText = new TextBlock
        {
            Text = "等待确认…",
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        _closeButton = new Button
        {
            Content = "关闭",
            Width = 100,
            Padding = new Thickness(8),
            IsEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _closeButton.Click += (_, _) =>
        {
            if (_canDeleteSelf) ScheduleSelfDelete();
            Shutdown();
        };

        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock
        {
            Text = "DisplayCast 卸载程序",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        Grid.SetRow(title, 0);
        Grid.SetRow(_logBox, 1);
        Grid.SetRow(_statusText, 2);
        Grid.SetRow(_closeButton, 3);
        _closeButton.Margin = new Thickness(0, 12, 0, 0);
        grid.Children.Add(title);
        grid.Children.Add(_logBox);
        grid.Children.Add(_statusText);
        grid.Children.Add(_closeButton);

        _window = new Window
        {
            Title = "DisplayCast 卸载程序",
            Width = 760,
            Height = 580,
            MinWidth = 600,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = grid
        };
        _window.Closing += (_, args) =>
        {
            if (_running) args.Cancel = true;
        };
    }

    private async Task RunUninstallerAsync()
    {
        var confirm = MessageBox.Show(
            _window,
            "即将卸载 DisplayCast，并清除：\n\n" +
            "· DisplayCast 播放端/控制端进程\n" +
            "· 开机自启注册表项（当前用户及系统级）\n" +
            "· 配置、日志和缓存目录\n" +
            "· playlist、library、media 素材目录\n" +
            "· DisplayCast 主程序与本卸载程序\n\n" +
            "此操作不可恢复，确定继续吗？",
            "确认卸载",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            Log("已取消卸载，未做任何修改。");
            _statusText.Text = "已取消";
            _closeButton.IsEnabled = true;
            return;
        }

        _running = true;
        _closeButton.IsEnabled = false;
        Log($"卸载程序目录：{ExeDir}");
        Log($"开始时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        await RunStep("结束 DisplayCast 进程", KillPlayerProcesses);
        await RunStep("删除旧版节目单引用的素材文件", DeleteReferencedPlaylistFiles);
        await RunStep("清除开机自启注册表项", RemoveAutoStartEntries);
        await RunStep("删除配置与缓存目录", DeleteDataDirectories);
        await RunStep("删除程序目录下的素材与 WebView2 缓存", DeleteGeneratedDirectories);
        await RunStep("删除主程序及旧版卸载文件", DeleteProgramFiles);

        _running = false;
        if (_errors.Count == 0)
        {
            _canDeleteSelf = true;
            _statusText.Text = "卸载完成。点击“完成”后，卸载程序将自动删除自身。";
            _statusText.Foreground = new SolidColorBrush(Color.FromRgb(46, 125, 50));
            _closeButton.Content = "完成";
            Log("[完成] 所有项目均已处理成功。点击“完成”退出并删除卸载程序自身。");
            MessageBox.Show(_window, "DisplayCast 已卸载完成。\n\n点击“完成”后，卸载程序会自动删除自身。",
                "卸载完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            _statusText.Text = $"卸载过程中有 {_errors.Count} 项失败。请查看上方错误日志；可修复问题后重新运行。";
            _statusText.Foreground = new SolidColorBrush(Color.FromRgb(198, 40, 40));
            Log($"[失败] 共 {_errors.Count} 项操作失败。卸载程序已保留，便于修复问题后重试。");
            MessageBox.Show(_window,
                $"有 {_errors.Count} 项内容未能删除：\n\n{string.Join("\n", _errors.Take(8))}\n\n" +
                "完整原因请查看日志。卸载程序已保留，修复占用或权限问题后可重新运行。",
                "卸载未完全成功", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        _closeButton.IsEnabled = true;
    }

    private async Task RunStep(string title, Action action)
    {
        Log($"\n[开始] {title}");
        try
        {
            await Task.Run(action);
            Log($"[完成] {title}");
        }
        catch (Exception ex)
        {
            Fail(title, ex);
        }
    }

    private void KillPlayerProcesses()
    {
        int currentPid = Environment.ProcessId;
        var processes = Process.GetProcessesByName("DisplayCast");
        if (processes.Length == 0)
        {
            Log("未发现运行中的 DisplayCast 进程。");
            return;
        }
        foreach (var process in processes)
        {
            try
            {
                if (process.Id == currentPid) continue;
                Log($"正在结束进程：{process.ProcessName} (PID {process.Id})");
                process.Kill(entireProcessTree: true);
                if (!process.WaitForExit(5000))
                    throw new TimeoutException("等待进程退出超时（5 秒）");
                Log("进程已结束。");
            }
            catch (Exception ex)
            {
                Fail($"结束进程 PID {process.Id}", ex);
            }
            finally
            {
                process.Dispose();
            }
        }
        // 注意：绝不按 DisplayCast-Uninstall 名称杀进程，避免卸载程序结束自身。
    }

    private void RemoveAutoStartEntries()
    {
        string[] keyPaths =
        {
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\RunOnce"
        };
        string[] valueNames = { "DisplayCast", "DisplayCast.App", "DisplayCast.Player", "DisplayCast.Console" };
        RemoveRegistryValues(Registry.CurrentUser, "HKEY_CURRENT_USER", keyPaths, valueNames);
        RemoveRegistryValues(Registry.LocalMachine, "HKEY_LOCAL_MACHINE", keyPaths, valueNames);
    }

    private void RemoveRegistryValues(RegistryKey root, string rootName, string[] keyPaths, string[] valueNames)
    {
        foreach (var keyPath in keyPaths)
        {
            foreach (var valueName in valueNames)
            {
                try
                {
                    using var key = root.OpenSubKey(keyPath, writable: true);
                    if (key?.GetValue(valueName) == null) continue;
                    Log($"正在删除注册表值：{rootName}\\{keyPath}\\{valueName}");
                    key.DeleteValue(valueName, throwOnMissingValue: false);
                    Log("注册表值已删除。");
                }
                catch (Exception ex)
                {
                    Fail($"删除注册表 {rootName}\\{keyPath}\\{valueName}", ex);
                }
            }
        }
        Log($"{rootName} 的 DisplayCast 自启项检查完毕。");
    }

    private void DeleteDataDirectories()
    {
        DeleteDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DisplayCast"));
        DeleteDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCast"));
    }

    private void DeleteGeneratedDirectories()
    {
        string[] names =
        {
            "playlist", "library", "media",
            "DisplayCast.exe.WebView2", "DisplayCast-Uninstall.exe.WebView2"
        };
        foreach (var name in names) DeleteDirectory(Path.Combine(ExeDir, name));
    }

    private void DeleteProgramFiles()
    {
        string[] files =
        {
            "DisplayCast.exe", "DisplayCast.pdb", "uninstall.bat",
            "Microsoft.Web.WebView2.Core.xml", "Microsoft.Web.WebView2.WinForms.xml",
            "Microsoft.Web.WebView2.Wpf.xml"
        };
        foreach (var name in files) DeleteFile(Path.Combine(ExeDir, name));
    }

    /// <summary>
    /// v0.4.0 曾把节目单目录错误地定位到 EXE 的上一级。先读取播放端 playlist.json，
    /// 仅删除其中明确引用的播放端素材副本，避免误删用户其他同名目录。
    /// </summary>
    private void DeleteReferencedPlaylistFiles()
    {
        var playlistJson = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DisplayCast", "playlist.json");
        if (!File.Exists(playlistJson))
        {
            Log("未发现旧版 playlist.json，无需额外清理。");
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(playlistJson));
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("filePath", out var pathElement)) continue;
                var path = pathElement.GetString();
                if (string.IsNullOrWhiteSpace(path)) continue;
                var directory = Path.GetDirectoryName(path);
                if (!string.Equals(Path.GetFileName(directory), "playlist", StringComparison.OrdinalIgnoreCase))
                    continue;
                DeleteFile(path);
                DeleteFile(path + ".part");
                try
                {
                    if (directory != null && Directory.Exists(directory) &&
                        !Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        Log($"正在删除为空的旧版节目单目录：{directory}");
                        Directory.Delete(directory);
                    }
                }
                catch (Exception ex)
                {
                    Fail($"删除旧版节目单目录 {directory}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            Fail("解析旧版 playlist.json", ex);
        }
    }

    private void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            Log($"目录不存在，跳过：{path}");
            return;
        }
        try
        {
            Log($"正在删除目录及全部内容：{path}");
            Directory.Delete(path, recursive: true);
            Log("目录已删除。");
        }
        catch (Exception ex)
        {
            Fail($"删除目录 {path}", ex);
        }
    }

    private void DeleteFile(string path)
    {
        if (!File.Exists(path))
        {
            Log($"文件不存在，跳过：{path}");
            return;
        }
        try
        {
            Log($"正在删除文件：{path}");
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            Log("文件已删除。");
        }
        catch (Exception ex)
        {
            Fail($"删除文件 {path}", ex);
        }
    }

    private void Fail(string operation, Exception ex)
    {
        var message = $"{operation}：{ex.GetType().Name} - {ex.Message}";
        _errors.Add(message);
        Log($"[错误] {message}");
    }

    private void Log(string message)
    {
        void Append()
        {
            _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            _logBox.ScrollToEnd();
            _statusText.Text = message;
        }
        if (Dispatcher.CheckAccess()) Append();
        else _ = Dispatcher.BeginInvoke(Append);
    }

    private static void ScheduleSelfDelete()
    {
        try
        {
            var self = Environment.ProcessPath;
            if (string.IsNullOrEmpty(self)) return;
            // 不生成 bat 文件：由隐藏的 cmd 等待本进程退出后删除卸载 EXE。
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                Arguments = $"/c ping 127.0.0.1 -n 3 > nul & del /f /q \"{self}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(startInfo);
        }
        catch
        {
            // 主卸载工作已完成；自身删除失败不影响其他清理结果。
        }
    }
}
