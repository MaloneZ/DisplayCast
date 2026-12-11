using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace DisplayCast.Uninstaller;

/// <summary>
/// DisplayCast 卸载程序：清除所有安装信息（进程、注册表自启项、配置数据、生成文件）。
/// 兼容所有版本（旧版本数据位于 %APPDATA%\DisplayCast，新版本另有程序目录下的 playlist/ library/）。
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RunUninstaller();
        Shutdown();
    }

    [STAThread]
    private static void RunUninstaller()
    {
        // 确认
        var confirm = MessageBox.Show(
            "即将卸载 DisplayCast：\n\n" +
            "· 结束所有 DisplayCast 进程\n" +
            "· 移除开机自启注册表项\n" +
            "· 删除配置数据（%APPDATA%\\DisplayCast）\n" +
            "· 删除程序目录下的 playlist/、library/ 文件夹\n\n" +
            "此操作不可恢复，确定继续吗？",
            "DisplayCast 卸载程序",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            MessageBox.Show("已取消卸载。", "DisplayCast 卸载程序", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var results = new List<string>();

        // 1. 结束进程
        results.Add(KillProcesses() ? "✔ 已结束 DisplayCast 进程" : "— 未发现运行中的进程");

        // 2. 移除开机自启
        results.Add(RemoveAutoStart() ? "✔ 已移除开机自启项" : "— 未发现开机自启项");

        // 3. 清理 %APPDATA%\DisplayCast
        var appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DisplayCast");
        results.Add(DeleteDirectory(appDataDir) ? "✔ 已删除配置数据目录" : "— 配置数据目录不存在");

        // 4. 清理程序目录下的 playlist/ library/
        var exeDir = GetExeDir();
        results.Add(DeleteDirectory(Path.Combine(exeDir, "playlist")) ? "✔ 已删除 playlist 文件夹" : "— playlist 文件夹不存在");
        results.Add(DeleteDirectory(Path.Combine(exeDir, "library")) ? "✔ 已删除 library 文件夹" : "— library 文件夹不存在");

        // 5. 清理旧版可能的 media 目录（兼容旧版本）
        results.Add(DeleteDirectory(Path.Combine(exeDir, "media")) ? "✔ 已删除 media 文件夹" : "— media 文件夹不存在");

        MessageBox.Show(
            "卸载完成：\n\n" + string.Join("\n", results) +
            "\n\n提示：程序 exe 与卸载程序本身请手动删除（卸载程序无法删除正在运行的自身）。",
            "DisplayCast 卸载程序",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static bool KillProcesses()
    {
        bool killed = false;
        foreach (var name in new[] { "DisplayCast", "DisplayCast-Uninstall" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.Kill(); p.WaitForExit(3000); killed = true; } catch { }
            }
        }
        // 等待进程完全退出
        Thread.Sleep(500);
        return killed;
    }

    private static bool RemoveAutoStart()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return false;
            if (key.GetValue("DisplayCast") == null) return false;
            key.DeleteValue("DisplayCast", throwOnMissingValue: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool DeleteDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return false;
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetExeDir()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetDirectoryName(baseDir) ?? baseDir;
    }
}
