namespace DisplayCast.Core;

/// <summary>应用数据目录与文件路径。</summary>
public static class AppPaths
{
    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DisplayCast");

    /// <summary>程序可执行文件所在目录（单 EXE 发布时即 exe 所在目录）。</summary>
    public static string ExeDir
    {
        get
        {
            // AppContext.BaseDirectory 在单文件发布时就是 EXE 所在目录；
            // 仅去掉尾部分隔符，不能再取 Parent，否则素材目录会落到程序目录的上一级。
            return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    /// <summary>播放端本地素材目录（位于程序同目录下，便于现场直接查看/拷贝）。</summary>
    public static string MediaDir => Path.Combine(DataDir, "media");

    /// <summary>播放端节目单素材文件夹（程序同目录下，切换节目单时清理）。</summary>
    public static string PlaylistDir => Path.Combine(ExeDir, "playlist");

    /// <summary>控制端素材库同步文件夹（程序同目录下，添加/删除素材时同步）。</summary>
    public static string LibraryDir => Path.Combine(ExeDir, "library");

    public static string PlaylistPath => Path.Combine(DataDir, "playlist.json");

    public static string ConsoleDataPath => Path.Combine(DataDir, "console.json");

    public static string ErrorLogPath => Path.Combine(DataDir, "error.log");
}
