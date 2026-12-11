using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DisplayCast.Models;
using DisplayCast.Net;

namespace DisplayCast.ConsoleUI;

/// <summary>控制台到播放端的 TCP 客户端。</summary>
public class DeviceClient
{
    private readonly string _ip;
    private readonly int _port;

    /// <summary>分块大小（8MB），既避免单帧过大，又保证传输效率。</summary>
    private const int ChunkSize = 8 * 1024 * 1024;

    public DeviceClient(string ip, int port)
    {
        _ip = ip;
        _port = port;
    }

    private async Task<NetMsg> RequestAsync(NetMsg request, Func<Stream, Task>? extraSend = null)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(_ip, _port);
        using var stream = client.GetStream();
        await Framing.WriteAsync(stream, JsonBytes(request));
        if (extraSend != null) await extraSend(stream);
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

    /// <summary>上传单个文件（分块传输 + SHA256 校验），返回最终结果。</summary>
    public async Task<NetMsg> UploadFileAsync(string fileName, byte[] data)
    {
        var hash = ComputeSha256Hex(data);
        var chunkCount = Math.Max(1, (int)Math.Ceiling(data.Length / (double)ChunkSize));

        for (int i = 0; i < chunkCount; i++)
        {
            int offset = i * ChunkSize;
            int len = Math.Min(ChunkSize, data.Length - offset);
            var chunk = new byte[len];
            Array.Copy(data, offset, chunk, 0, len);

            var resp = await RequestAsync(new NetMsg
            {
                Type = MsgType.UploadFile,
                FileName = fileName,
                FileLength = data.Length,
                FileHash = hash,
                ChunkIndex = i,
                ChunkCount = chunkCount
            }, s => Framing.WriteAsync(s, chunk));

            if (!resp.Ok)
            {
                return new NetMsg { Ok = false, Error = resp.Error ?? $"第 {i + 1}/{chunkCount} 块传输失败", FileName = fileName };
            }
        }
        return new NetMsg { Ok = true, FileName = fileName };
    }

    /// <summary>询问播放端某文件是否存在且哈希匹配（用于增量上传判断）。</summary>
    public async Task<bool> FileExistsWithHashAsync(string fileName, byte[] data)
    {
        var hash = ComputeSha256Hex(data);
        var resp = await RequestAsync(new NetMsg
        {
            Type = MsgType.FileExists,
            FileName = fileName,
            FileHash = hash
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

    private static string ComputeSha256Hex(byte[] data)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(data));
    }

    private static byte[] JsonBytes(NetMsg m) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(m));
}
