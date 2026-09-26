using System.IO;
using System.Windows.Media.Imaging;
using DisplayCast.Models;

namespace DisplayCast.ConsoleUI;

/// <summary>读取素材元信息：文件大小、图片分辨率、视频分辨率与时长（尽力而为，失败不阻断导入）。</summary>
public static class MediaInfoReader
{
    /// <summary>填充素材的元信息（文件大小、分辨率、媒体时长）。</summary>
    public static void Fill(MediaItem item)
    {
        if (item.Type == MediaType.Web || string.IsNullOrEmpty(item.FilePath) || !File.Exists(item.FilePath))
            return;

        try
        {
            var info = new FileInfo(item.FilePath);
            item.FileSize = info.Length;
        }
        catch
        {
            // 忽略
        }

        if (item.Type == MediaType.Image)
        {
            FillImageInfo(item);
        }
        else if (item.Type == MediaType.Video)
        {
            FillVideoInfo(item);
        }
    }

    /// <summary>图片：从文件头解析分辨率（避免整图解码，快速且不锁文件）。</summary>
    private static void FillImageInfo(MediaItem item)
    {
        try
        {
            var (w, h) = ReadImageDimension(item.FilePath!);
            if (w > 0 && h > 0) item.Resolution = $"{w} x {h}";
        }
        catch
        {
            // 忽略
        }
    }

    /// <summary>视频：用 WPF MediaElement 无法直接取时长，改用 Shell 属性探测（尽力而为）。</summary>
    private static void FillVideoInfo(MediaItem item)
    {
        try
        {
            // 尝试用 Shell 元数据读取视频时长与帧尺寸（不依赖第三方库）
            var shell = new ShellPropertyReader(item.FilePath!);
            var dur = shell.DurationSeconds;
            if (dur.HasValue && dur.Value > 0)
            {
                item.MediaDurationSeconds = dur.Value;
            }
            var (w, h) = shell.FrameSize;
            if (w > 0 && h > 0)
            {
                item.Resolution = $"{w} x {h}";
            }
        }
        catch
        {
            // 忽略：视频元信息读取失败不影响使用
        }
    }

    /// <summary>从图片文件头读取像素尺寸，支持 PNG / JPEG / GIF / BMP。</summary>
    private static (int w, int h) ReadImageDimension(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> header = stackalloc byte[26];
        int n = fs.Read(header);
        if (n < 24) return (0, 0);

        // PNG：字节 16-23 为宽高（大端）
        if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
        {
            int w = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
            int h = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
            return (w, h);
        }

        // GIF：字节 6-9 为宽高（小端）
        if (header[0] == 'G' && header[1] == 'I' && header[2] == 'F')
        {
            int w = header[6] | (header[7] << 8);
            int h = header[8] | (header[9] << 8);
            return (w, h);
        }

        // BMP：字节 18-25 为宽高（小端，有符号）
        if (header[0] == 'B' && header[1] == 'M')
        {
            int w = header[18] | (header[19] << 8) | (header[20] << 16) | (header[21] << 24);
            int h = header[22] | (header[23] << 8) | (header[24] << 16) | (header[25] << 24);
            return (Math.Abs(w), Math.Abs(h));
        }

        // JPEG：扫描段标记找 SOF0/1/2
        if (header[0] == 0xFF && header[1] == 0xD8)
        {
            return ReadJpegDimension(path);
        }

        // WebP：RIFF....WEBP，VP8/VP8L/VP8X
        if (header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F' &&
            header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P')
        {
            return ReadWebpDimension(path);
        }

        return (0, 0);
    }

    private static (int w, int h) ReadJpegDimension(string path)
    {
        using var fs = File.OpenRead(path);
        var buf = new byte[2];
        // 跳过 SOI (FFD8)
        fs.Read(buf, 0, 2);
        while (fs.Position < fs.Length - 1)
        {
            int b0 = fs.ReadByte();
            if (b0 != 0xFF) continue;
            int marker;
            do { marker = fs.ReadByte(); } while (marker == 0xFF);

            if (marker == 0xD9 || marker == 0xDA) break; // EOI / SOS
            int len = (fs.ReadByte() << 8) | fs.ReadByte();
            if (marker >= 0xC0 && marker <= 0xC3 || marker >= 0xC5 && marker <= 0xC7 ||
                marker >= 0xC9 && marker <= 0xCB || marker >= 0xCD && marker <= 0xCF)
            {
                // SOF：精度(1) + 高(2) + 宽(2) + 分量数(1)
                fs.ReadByte(); // 精度
                int h = (fs.ReadByte() << 8) | fs.ReadByte();
                int w = (fs.ReadByte() << 8) | fs.ReadByte();
                return (w, h);
            }
            fs.Seek(len - 2, SeekOrigin.Current);
        }
        return (0, 0);
    }

    private static (int w, int h) ReadWebpDimension(string path)
    {
        using var fs = File.OpenRead(path);
        fs.Seek(12, SeekOrigin.Begin);
        var fourcc = new byte[4];
        fs.Read(fourcc, 0, 4);
        var tag = System.Text.Encoding.ASCII.GetString(fourcc);

        if (tag == "VP8X")
        {
            // VP8X：24-26 位为 width-1，27-29 位为 height-1（小端 3 字节）
            var b = new byte[6];
            fs.Read(b, 0, 6); // 跳过 flags 等 4 字节后是 3+3 字节宽高
            fs.Read(b, 0, 3);
            int w = 1 + b[0] | (b[1] << 8) | (b[2] << 16);
            fs.Read(b, 0, 3);
            int h = 1 + b[0] | (b[1] << 8) | (b[2] << 16);
            return (w, h);
        }
        if (tag == "VP8L")
        {
            var b = new byte[4];
            fs.Read(b, 0, 4);
            int bits = b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24);
            int w = (bits & 0x3FFF) + 1;
            int h = ((bits >> 14) & 0x3FFF) + 1;
            return (w, h);
        }
        if (tag == "VP8 ")
        {
            var b = new byte[10];
            fs.Read(b, 0, 10);
            int w = b[6] | (b[7] << 8);
            int h = b[8] | (b[9] << 8);
            return (w & 0x3FFF, h & 0x3FFF);
        }
        return (0, 0);
    }
}
