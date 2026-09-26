using DisplayCast.Core;
using DisplayCast.Models;

namespace DisplayCast.ConsoleUI;

/// <summary>控制台持久化数据：素材库、节目单、设备分组、设备备注。</summary>
public class ConsoleData
{
    public List<MediaItem> Library { get; set; } = new();
    public List<Playlist> Playlists { get; set; } = new();
    public string ActivePlaylistId { get; set; } = "";
    public Dictionary<string, string> Groups { get; set; } = new();
    /// <summary>设备备注：设备 Id -> 备注文本。</summary>
    public Dictionary<string, string> Remarks { get; set; } = new();
    /// <summary>设备排序：设备 Id 的有序列表（拖动排序结果，持久化）。</summary>
    public List<string> DeviceOrder { get; set; } = new();
    /// <summary>设备当前应用的节目单：设备 Id -> 节目单 Id（下发时记录，用于点击设备高亮节目单）。</summary>
    public Dictionary<string, string> DevicePlaylists { get; set; } = new();
}

/// <summary>控制台数据的读写。</summary>
public class ConsoleStore
{
    private readonly string _path = AppPaths.ConsoleDataPath;

    public ConsoleData Load() => JsonStore.Load<ConsoleData>(_path) ?? new ConsoleData();

    public void Save(ConsoleData data) => JsonStore.Save(_path, data);
}
