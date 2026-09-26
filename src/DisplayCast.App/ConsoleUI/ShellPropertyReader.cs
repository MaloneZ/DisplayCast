using System.IO;
using System.Runtime.InteropServices;

namespace DisplayCast.ConsoleUI;

/// <summary>通过 Windows Shell 属性系统读取视频元数据（时长、帧尺寸），不依赖第三方库。</summary>
public sealed class ShellPropertyReader
{
    private readonly string _path;

    public ShellPropertyReader(string path) => _path = path;

    /// <summary>视频时长（秒），读取失败返回 null。</summary>
    public double? DurationSeconds
    {
        get
        {
            try
            {
                var ms = ReadIntProperty(PropertyKeys.SystemMediaDuration);
                if (ms.HasValue && ms.Value > 0)
                    return ms.Value / 10_000_000.0; // 100ns 单位转秒
                return null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>帧尺寸（宽、高），读取失败返回 (0,0)。</summary>
    public (int w, int h) FrameSize
    {
        get
        {
            try
            {
                int w = ReadIntProperty(PropertyKeys.SystemVideoFrameWidth) ?? 0;
                int h = ReadIntProperty(PropertyKeys.SystemVideoFrameHeight) ?? 0;
                return (w, h);
            }
            catch
            {
                return (0, 0);
            }
        }
    }

    private int? ReadIntProperty(PropertyKey key)
    {
        if (!File.Exists(_path)) return null;
        var init = new PropVariant();
        try
        {
            var guid = typeof(IPropertyStore).GUID;
            SHGetPropertyStoreFromParsingName(_path, IntPtr.Zero, GETPROPERTYSTOREFLAGS.GPS_DEFAULT,
                ref guid, out var store);
            if (store == null) return null;
            store.GetValue(ref key, out init);
            if (init.vt == (ushort)VarEnum.VT_UI8 || init.vt == (ushort)VarEnum.VT_I8)
                return (int)init.lVal;
            if (init.vt == (ushort)VarEnum.VT_UI4)
                return (int)init.uiVal;
            return null;
        }
        finally
        {
            PropVariantClear(ref init);
        }
    }

    // ---- P/Invoke ----

    private enum GETPROPERTYSTOREFLAGS : uint
    {
        GPS_DEFAULT = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    private static class PropertyKeys
    {
        // {64440490-4C8B-11D1-8B70-080036B11A03} 3 = System.Media.Duration（100ns 单位）
        public static readonly PropertyKey SystemMediaDuration = new()
        {
            fmtid = new Guid("64440490-4C8B-11D1-8B70-080036B11A03"),
            pid = 3
        };
        // {64440491-4C8B-11D1-8B70-080036B11A03} 3 = System.Video.FrameWidth
        public static readonly PropertyKey SystemVideoFrameWidth = new()
        {
            fmtid = new Guid("64440491-4C8B-11D1-8B70-080036B11A03"),
            pid = 3
        };
        // {64440491-4C8B-11D1-8B70-080036B11A03} 4 = System.Video.FrameHeight
        public static readonly PropertyKey SystemVideoFrameHeight = new()
        {
            fmtid = new Guid("64440491-4C8B-11D1-8B70-080036B11A03"),
            pid = 4
        };
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public long lVal;
        [FieldOffset(8)] public uint uiVal;

        public void Clear() { }
    }

    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        GETPROPERTYSTOREFLAGS flags,
        ref Guid riid,
        out IPropertyStore? store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PropertyKey pkey);
        int GetValue(ref PropertyKey key, out PropVariant pv);
        int SetValue(ref PropertyKey key, ref PropVariant pv);
        int Commit();
    }
}
