using System.Security.Cryptography;
using DisplayCast.Core;
using DisplayCast.Models;

namespace DisplayCast.Player;

/// <summary>播放端本地素材与节目单存储（断网续播、离线缓存、节目单文件夹）。</summary>
public class MediaStore
{
    public Playlist? LoadPlaylist() => JsonStore.Load<Playlist>(AppPaths.PlaylistPath);

    public void SavePlaylist(Playlist? playlist)
    {
        if (playlist == null)
        {
            if (File.Exists(AppPaths.PlaylistPath)) File.Delete(AppPaths.PlaylistPath);
            return;
        }
        JsonStore.Save(AppPaths.PlaylistPath, playlist);
    }

    /// <summary>把素材保存到节目单文件夹（程序同目录 playlist/），返回完整路径。</summary>
    public string SaveFile(string fileName, byte[] data)
    {
        Directory.CreateDirectory(AppPaths.PlaylistDir);
        var safeName = Path.GetFileName(fileName);
        var path = Path.Combine(AppPaths.PlaylistDir, safeName);
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>分块写入：把一块数据追加到指定临时文件，返回当前临时文件路径。</summary>
    public string SaveChunk(string fileName, int chunkIndex, byte[] chunk)
    {
        Directory.CreateDirectory(AppPaths.PlaylistDir);
        var safeName = Path.GetFileName(fileName);
        // 用 .part 临时文件，全部块写完后校验并改名
        var partPath = Path.Combine(AppPaths.PlaylistDir, safeName + ".part");
        if (chunkIndex == 0 && File.Exists(partPath)) File.Delete(partPath);
        using var fs = new FileStream(partPath, FileMode.Append, FileAccess.Write, FileShare.None);
        fs.Write(chunk, 0, chunk.Length);
        return partPath;
    }

    /// <summary>分块写完后校验哈希并落盘为正式文件，返回最终路径；失败返回 null。</summary>
    public string? FinalizeFile(string fileName, string expectedHash)
    {
        var safeName = Path.GetFileName(fileName);
        var partPath = Path.Combine(AppPaths.PlaylistDir, safeName + ".part");
        var finalPath = Path.Combine(AppPaths.PlaylistDir, safeName);
        if (!File.Exists(partPath)) return null;

        // 校验 SHA256
        var actual = ComputeSha256Hex(partPath);
        if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(partPath); } catch { }
            return null;
        }

        // 落盘为正式文件
        if (File.Exists(finalPath)) File.Delete(finalPath);
        File.Move(partPath, finalPath);
        return finalPath;
    }

    /// <summary>计算文件 SHA256（hex）。</summary>
    public static string ComputeSha256Hex(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        var hash = sha.ComputeHash(fs);
        return Convert.ToHexString(hash);
    }

    /// <summary>判断某素材文件是否存在且哈希匹配（控制端用于增量上传判断）。</summary>
    public bool FileExistsWithHash(string fileName, string hash)
    {
        var safeName = Path.GetFileName(fileName);
        var path = Path.Combine(AppPaths.PlaylistDir, safeName);
        if (!File.Exists(path)) return false;
        try
        {
            return string.Equals(ComputeSha256Hex(path), hash, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>删除单个素材文件（切换节目单时清理）。</summary>
    public bool DeleteFile(string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        var path = Path.Combine(AppPaths.PlaylistDir, safeName);
        var partPath = path + ".part";
        bool deleted = false;
        try { if (File.Exists(path)) { File.Delete(path); deleted = true; } } catch { }
        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
        return deleted;
    }

    /// <summary>清理节目单文件夹中所有不再需要的文件（仅保留给定文件名集合）。</summary>
    public void CleanupFilesExcept(IEnumerable<string> keepFileNames)
    {
        if (!Directory.Exists(AppPaths.PlaylistDir)) return;
        var keep = new HashSet<string>(keepFileNames.Select(Path.GetFileName).Where(n => n != null).Select(n => n!),
            StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(AppPaths.PlaylistDir))
        {
            var name = Path.GetFileName(f);
            if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue; // 未完成的临时文件一并处理
            if (!keep.Contains(name))
            {
                try { File.Delete(f); } catch { }
            }
        }
        // 清理残留 .part 临时文件
        foreach (var f in Directory.GetFiles(AppPaths.PlaylistDir, "*.part"))
        {
            try { File.Delete(f); } catch { }
        }
    }

    /// <summary>列出节目单文件夹中所有素材文件名。</summary>
    public List<string> ListFiles()
    {
        if (!Directory.Exists(AppPaths.PlaylistDir)) return new List<string>();
        return Directory.GetFiles(AppPaths.PlaylistDir)
            .Select(Path.GetFileName)
            .Where(n => n != null && !n.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            .Cast<string>()
            .ToList();
    }

    /// <summary>把节目单中的素材路径修正为节目单文件夹路径（若本地已存在）。</summary>
    public Playlist Normalize(Playlist playlist)
    {
        foreach (var item in playlist.Items)
        {
            if (item.Type != MediaType.Web && !string.IsNullOrEmpty(item.FilePath))
            {
                var local = Path.Combine(AppPaths.PlaylistDir, Path.GetFileName(item.FilePath));
                if (File.Exists(local)) item.FilePath = local;
            }
        }
        return playlist;
    }
}
