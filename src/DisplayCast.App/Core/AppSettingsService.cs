using System.IO;
using System.Text.Json;
using DisplayCast.Models;

namespace DisplayCast.Core;

/// <summary>应用配置的读写（JSON 存储于 %APPDATA%\DisplayCast\settings.json）。</summary>
public class AppSettingsService
{
    private static readonly string SettingsPath = Path.Combine(AppPaths.DataDir, "settings.json");

    public AppSettings Load()
    {
        AppSettings? settings = null;
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                settings = JsonSerializer.Deserialize<AppSettings>(json, JsonStore.Options);
            }
        }
        catch
        {
            // 配置损坏时回退到默认值
        }

        settings ??= new AppSettings();

        // 确保设备 ID 稳定（首次运行时生成并持久化）
        if (string.IsNullOrWhiteSpace(settings.DeviceId))
        {
            settings.DeviceId = Guid.NewGuid().ToString("N");
            Save(settings);
        }

        // 确保设备码稳定：根据「安装时间戳 + 随机数」生成唯一设备码，与设备名解耦。
        // 首次安装时生成并持久化；之后改名不影响设备码，避免与控制端同步冲突。
        if (string.IsNullOrWhiteSpace(settings.DeviceCode))
        {
            settings.DeviceCode = GenerateDeviceCode();
            Save(settings);
        }
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        var json = JsonSerializer.Serialize(settings, JsonStore.Options);
        File.WriteAllText(SettingsPath, json);
    }

    /// <summary>
    /// 生成唯一设备码：格式「DC + 安装时间戳(yyMMddHHmmss) + 随机后缀」。
    /// 基于安装时间戳，保证同一次部署生成的设备码具有可读性且全局唯一，与设备名分开管理。
    /// </summary>
    private static string GenerateDeviceCode()
    {
        var stamp = DateTime.Now.ToString("yyMMddHHmmss");
        var random = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        return $"DC{stamp}{random}";
    }
}
