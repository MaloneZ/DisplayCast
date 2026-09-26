using System.Text.Json.Serialization;

namespace DisplayCast.Models;

/// <summary>素材类型。</summary>
public enum MediaType
{
    Image,
    Video,
    Web
}

/// <summary>节目单中的一条素材（图片 / 视频 / 网页）。</summary>
public class MediaItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public MediaType Type { get; set; }

    /// <summary>图片/视频的本地路径（网页素材为空）。</summary>
    public string? FilePath { get; set; }

    /// <summary>网页地址（网页素材使用）。</summary>
    public string? Url { get; set; }

    /// <summary>播放时长（秒），图片默认 15s，视频 0 = 播放到结束。</summary>
    public int DurationSeconds { get; set; } = 15;

    /// <summary>显示名称。</summary>
    public string? Name { get; set; }

    /// <summary>文件大小（字节），图片/视频素材使用，由控制台导入时填充。</summary>
    public long FileSize { get; set; }

    /// <summary>分辨率（宽 x 高），图片/视频素材使用，由控制台导入时填充。</summary>
    public string? Resolution { get; set; }

    /// <summary>媒体实际时长（秒），视频素材使用，由控制台导入时探测填充。</summary>
    public double? MediaDurationSeconds { get; set; }

    [JsonIgnore]
    public string TypeLabel => Type switch
    {
        MediaType.Image => "图片",
        MediaType.Video => "视频",
        MediaType.Web => "网页",
        _ => "?"
    };

    /// <summary>文件大小的人类可读格式（如 "2.3 MB"）。</summary>
    [JsonIgnore]
    public string FileSizeLabel
    {
        get
        {
            if (FileSize <= 0) return "";
            if (FileSize < 1024) return $"{FileSize} B";
            if (FileSize < 1024 * 1024) return $"{FileSize / 1024.0:F1} KB";
            if (FileSize < 1024L * 1024 * 1024) return $"{FileSize / 1024.0 / 1024.0:F1} MB";
            return $"{FileSize / 1024.0 / 1024.0 / 1024.0:F2} GB";
        }
    }

    /// <summary>媒体实际时长的人类可读格式（如 "01:23"）。</summary>
    [JsonIgnore]
    public string MediaDurationLabel
    {
        get
        {
            if (MediaDurationSeconds == null || MediaDurationSeconds <= 0) return "";
            var ts = TimeSpan.FromSeconds(MediaDurationSeconds.Value);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes}:{ts.Seconds:D2}";
        }
    }

    [JsonIgnore]
    public string DisplayName =>
        !string.IsNullOrEmpty(Name) ? Name! :
        Type == MediaType.Web ? (Url ?? "网页") :
        !string.IsNullOrEmpty(FilePath) ? Path.GetFileName(FilePath) : "未命名素材";
}
