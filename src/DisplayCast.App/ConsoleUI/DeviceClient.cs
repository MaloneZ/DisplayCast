using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DisplayCast.Models;
using DisplayCast.Net;

namespace DisplayCast.ConsoleUI;

/// <summary>单个文件的实际上传进度（字节数与平均速度）。</summary>
public sealed record UploadProgress(long BytesSent, long TotalBytes, double BytesPerSecond);

/// <summary>控制台到播放端的 TCP 客户端。</summary>
public class DeviceClient
{
    private readonly string _ip;
    private readonly int _port;

    /// <summary>1MB 分块：大文件可细粒度回报进度，且不会超单帧上限。</summary>
    private const int ChunkSize = 1024 * 1024;

    public DeviceClient(string ip, int port)
    {
        _ip = ip;
        _port = port;
    }

    private async Task<NetMsg> RequestAsync(NetMsg request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(_ip, _port);
        using var stream = client.GetStream();
        await Framing.WriteAsync(stream, JsonBytes(request));
        return await ReadResponseAsync(stream);
    }

    private static async Task<NetMsg> ReadResponseAsync(Stream stream)
    {
        var respBytes = await Framing.ReadAsync(stream);
        try
        {
            return JsonSerializer.Deserialize<NetMsg>(Encoding.UTF8.GetString(respBytes))
                ?? new NetMsg { Ok = false, Error = "空响应" };
        }
        catch
        {
            return new NetMsg { Ok = false, Error = "响应解析失败" };
        }
    }

    public Task<NetMsg> GetStatusAsync() => RequestAsync(new NetMsg { Type = MsgType.GetStatus });

    public async Task<List<string>> ListFilesAsync()
    {
        var resp = await RequestAsync(new NetMsg { Type = MsgType.ListFiles });
        return resp.Files ?? new List<string>();
    }

    public Task<NetMsg> SetPlaylistAsync(Playlist playlist) =>
        RequestAsync(new NetMsg { Type = MsgType.SetPlaylist, Playlist = playlist });

    /// <summary>计算源文件 SHA256，供增量判断与传输后完整性校验共用。</summary>
    public static async Task<string> ComputeFileHashAsync(string sourcePath)
    {
        using var sha = SHA256.Create();
        await using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await sha.ComputeHashAsync(fs);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// 流式上传单个文件：同一 TCP 连接内逐块发送并逐块确认，避免整文件占内存。
    /// 每块收到播放端确认后回报真实字节数与平均速度。
    /// </summary>
    public async Task<NetMsg> UploadFileAsync(
        string fileName,
        string sourcePath,
        string fileHash,
        Action<UploadProgress>? progress = null)
    {
        try
        {
            long fileLength = new FileInfo(sourcePath).Length;
            int chunkCount = Math.Max(1, (int)Math.Ceiling(fileLength / (double)ChunkSize));

            using var client = new TcpClient();
            await client.ConnectAsync(_ip, _port);
            using var stream = client.GetStream();
            await using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

            var watch = Stopwatch.StartNew();
            long sent = 0;
            for (int i = 0; i < chunkCount; i++)
            {
                int expected = (int)Math.Min(ChunkSize, fileLength - sent);
                var chunk = new byte[Math.Max(0, expected)];
                int read = 0;
                while (read < expected)
                {
                    int n = await fs.ReadAsync(chunk.AsMemory(read, expected - read));
                    if (n <= 0) break;
                    read += n;
                }
                if (read != expected)
                    return new NetMsg { Ok = false, Error = "源文件读取不完整，可能正在被修改", FileName = fileName };

                await Framing.WriteAsync(stream, JsonBytes(new NetMsg
                {
                    Type = MsgType.UploadFile,
                    FileName = fileName,
                    FileLength = fileLength,
                    FileHash = fileHash,
                    ChunkIndex = i,
                    ChunkCount = chunkCount
                }));
                await Framing.WriteAsync(stream, chunk);

                var resp = await ReadResponseAsync(stream);
                if (!resp.Ok)
                    return new NetMsg { Ok = false, Error = resp.Error ?? $"第 {i + 1}/{chunkCount} 块传输失败", FileName = fileName };

                sent += read;
                double speed = sent / Math.Max(0.001, watch.Elapsed.TotalSeconds);
                progress?.Invoke(new UploadProgress(sent, fileLength, speed));
            }

            return new NetMsg { Ok = sent == fileLength, FileName = fileName,
                Error = sent == fileLength ? null : "上传字节数与源文件不一致" };
        }
        catch (Exception ex)
        {
            return new NetMsg { Ok = false, Error = ex.Message, FileName = fileName };
        }
    }

    /// <summary>询问播放端某文件是否存在且哈希匹配（用于增量上传判断）。</summary>
    public async Task<bool> FileExistsWithHashAsync(string fileName, string fileHash)
    {
        var resp = await RequestAsync(new NetMsg
        {
            Type = MsgType.FileExists,
            FileName = fileName,
            FileHash = fileHash
        });
        return resp.Ok;
    }

    /// <summary>删除播放端素材文件。</summary>
    public Task<NetMsg> DeleteFileAsync(string fileName) =>
        RequestAsync(new NetMsg { Type = MsgType.DeleteFile, FileName = fileName });

    public async Task<byte[]?> GetPreviewAsync()
    {
        using var client = new TcpClient();
        await client.ConnectAsync(_ip, _port);
        using var stream = client.GetStream();
        await Framing.WriteAsync(stream, JsonBytes(new NetMsg { Type = MsgType.GetPreview }));
        var headerBytes = await Framing.ReadAsync(stream);
        NetMsg? header;
        try { header = JsonSerializer.Deserialize<NetMsg>(Encoding.UTF8.GetString(headerBytes)); }
        catch { header = null; }
        if (header == null || !header.Ok || header.PreviewLength <= 0) return null;
        return await Framing.ReadAsync(stream);
    }

    public Task<NetMsg> ControlAsync(string action, int value = 0) =>
        RequestAsync(new NetMsg { Type = MsgType.Control, ControlAction = action, Value = value });

    public Task<NetMsg> SetForceFullscreenAsync(bool on) =>
        ControlAsync(on ? "fullscreen_on" : "fullscreen_off");

    public Task<NetMsg> EmergencyAsync(string text, int seconds) =>
        RequestAsync(new NetMsg { Type = MsgType.Emergency, EmergencyText = text, EmergencyDurationSeconds = seconds });

    public Task<NetMsg> WebActionAsync(string action, double x = 0, double y = 0, string? text = null) =>
        RequestAsync(new NetMsg { Type = MsgType.WebAction, WebAction = action, WebX = x, WebY = y, WebText = text });

    private static byte[] JsonBytes(NetMsg m) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(m));
}
