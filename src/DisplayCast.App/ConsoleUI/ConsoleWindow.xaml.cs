using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DisplayCast.Core;
using DisplayCast.Models;
using DisplayCast.Net;
using Microsoft.VisualBasic;
using Microsoft.Win32;

namespace DisplayCast.ConsoleUI;

/// <summary>控制台主窗口：设备管理、素材库、节目单编排、一键下发、远程控制。</summary>
public partial class ConsoleWindow : Window
{
    private readonly AppSettings _settings;
    private readonly AppSettingsService _settingsService;
    private readonly ConsoleStore _store = new();
    private ConsoleData _data = new();
    private DiscoveryService? _discovery;
    private readonly ObservableCollection<DeviceViewModel> _devices = new();
    private ObservableCollection<MediaItem> _library = new();
    private ObservableCollection<MediaItem> _playlistItems = new();
    private Playlist? _currentPlaylist;
    private DispatcherTimer? _refreshTimer;
    private bool _refreshing;
    // 设备拖动排序相关
    private DeviceViewModel? _draggedDevice;
    private System.Windows.Point _dragStartPoint;
    // 下发任务队列（保证不因切换设备/节目单而中断）
    private readonly Queue<PushTask> _pushQueue = new();
    private bool _pushRunning;

    private static readonly string[] ImageExts = { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };

    public ConsoleWindow(AppSettings settings, AppSettingsService settingsService)
    {
        InitializeComponent();
        _settings = settings;
        _settingsService = settingsService;

        _data = _store.Load();
        _library = new ObservableCollection<MediaItem>(_data.Library);
        LibraryList.ItemsSource = _library;
        DevicesList.ItemsSource = _devices;

        // 打开时检测素材库文件有效性：失效文件自动从素材库删除
        ValidateLibrary();
    }

    /// <summary>检测素材库中所有素材文件的有效性，失效者自动删除（含本地文件与同步文件夹）。</summary>
    private void ValidateLibrary()
    {
        Directory.CreateDirectory(AppPaths.LibraryDir);
        var removed = new List<MediaItem>();
        foreach (var m in _library)
        {
            if (m.Type == MediaType.Web) continue; // 网页素材不涉及文件
            bool valid = !string.IsNullOrEmpty(m.FilePath) && File.Exists(m.FilePath);
            if (!valid)
            {
                removed.Add(m);
            }
        }

        if (removed.Count > 0)
        {
            foreach (var m in removed) _library.Remove(m);
            SaveData();
            UpdateStatusBar($"已自动移除 {removed.Count} 个失效素材");
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // 载入节目单
        LoadPlaylists();

        // 启动设备发现
        _discovery = new DiscoveryService();
        _discovery.DeviceAnnounced += OnDeviceAnnounced;
        _discovery.Start();
        _ = _discovery.DiscoverAsync();

        // 定时刷新设备状态与预览
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _refreshTimer.Tick += RefreshTimer_Tick;
        _refreshTimer.Start();

        // 密码锁定
        if (!string.IsNullOrWhiteSpace(_settings.ControlPassword))
        {
            LockOverlay.Visibility = Visibility.Visible;
            LockPasswordBox.Focus();
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveData();
        _discovery?.Dispose();
        _refreshTimer?.Stop();
    }

    // ================= 节目单管理 =================

    private void LoadPlaylists()
    {
        if (_data.Playlists.Count == 0)
        {
            _data.Playlists.Add(new Playlist { Name = "默认节目单" });
        }
        if (string.IsNullOrEmpty(_data.ActivePlaylistId) ||
            _data.Playlists.All(p => p.Id != _data.ActivePlaylistId))
            _data.ActivePlaylistId = _data.Playlists[0].Id;

        PlaylistCombo.ItemsSource = _data.Playlists;
        PlaylistCombo.DisplayMemberPath = "Name";
        PlaylistCombo.SelectedItem = _data.Playlists.First(p => p.Id == _data.ActivePlaylistId);
    }

    private void PlaylistCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var p = PlaylistCombo.SelectedItem as Playlist;
        if (p == null) return;
        _currentPlaylist = p;
        _data.ActivePlaylistId = p.Id;
        _playlistItems = new ObservableCollection<MediaItem>(p.Items);
        PlaylistBox.ItemsSource = _playlistItems;
        OrderModeCombo.SelectedIndex = (int)p.Order;
    }

    private void OrderModeCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_currentPlaylist == null || OrderModeCombo.SelectedIndex < 0) return;
        _currentPlaylist.Order = (PlayOrder)OrderModeCombo.SelectedIndex;
        SaveData();
    }

    private void NewPlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        var p = new Playlist { Name = $"节目单 {_data.Playlists.Count + 1}" };
        _data.Playlists.Add(p);
        _data.ActivePlaylistId = p.Id;
        PlaylistCombo.ItemsSource = null;
        PlaylistCombo.ItemsSource = _data.Playlists;
        PlaylistCombo.SelectedItem = p;
        SaveData();
    }

    private void DeletePlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        if (_data.Playlists.Count <= 1)
        {
            UpdateStatusBar("至少保留一个节目单");
            return;
        }
        var p = PlaylistCombo.SelectedItem as Playlist;
        if (p == null) return;
        _data.Playlists.Remove(p);
        _data.ActivePlaylistId = _data.Playlists[0].Id;
        PlaylistCombo.ItemsSource = null;
        PlaylistCombo.ItemsSource = _data.Playlists;
        PlaylistCombo.SelectedItem = _data.Playlists[0];
        SaveData();
    }

    private void RenamePlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        var p = PlaylistCombo.SelectedItem as Playlist;
        if (p == null) return;
        var name = Interaction.InputBox("请输入节目单新名称：", "重命名节目单", p.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        p.Name = name.Trim();
        // 刷新 ComboBox 显示
        PlaylistCombo.ItemsSource = null;
        PlaylistCombo.ItemsSource = _data.Playlists;
        PlaylistCombo.SelectedItem = p;
        SaveData();
        UpdateStatusBar($"已重命名为「{p.Name}」");
    }

    /// <summary>点击设备时，自动跳选并高亮该设备当前应用的节目单。</summary>
    private void DevicesList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var d = DevicesList.SelectedItem as DeviceViewModel;
        if (d == null) return;
        var pid = FindAppliedPlaylistId(d);
        if (string.IsNullOrEmpty(pid)) return;
        var p = _data.Playlists.FirstOrDefault(x => x.Id == pid);
        if (p != null && !ReferenceEquals(PlaylistCombo.SelectedItem, p))
        {
            PlaylistCombo.SelectedItem = p;
            HighlightPlaylist(p);
        }
    }

    /// <summary>查找某设备当前应用的节目单 ID（优先读取本地缓存的设备-节目单映射）。</summary>
    private string? FindAppliedPlaylistId(DeviceViewModel device)
    {
        if (_data.DevicePlaylists.TryGetValue(device.Id, out var pid))
            return pid;
        return null;
    }

    /// <summary>高亮当前节目单（视觉提示）。</summary>
    private void HighlightPlaylist(Playlist p)
    {
        PlaylistCombo.BorderBrush = System.Windows.Media.Brushes.Orange;
        PlaylistCombo.BorderThickness = new System.Windows.Thickness(1.5);
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200);
            _ = Dispatcher.BeginInvoke(() =>
            {
                PlaylistCombo.BorderBrush = System.Windows.Media.Brushes.Gray;
                PlaylistCombo.BorderThickness = new System.Windows.Thickness(1);
            });
        });
        UpdateStatusBar($"设备应用的节目单：{p.Name}");
    }

    // ================= 素材库 =================

    private void AddMediaButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "媒体文件|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp;*.mp4;*.mkv;*.avi;*.mov;*.wmv|图片|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp|视频|*.mp4;*.mkv;*.avi;*.mov;*.wmv"
        };
        if (dlg.ShowDialog() != true) return;

        foreach (var f in dlg.FileNames)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            bool isImage = ImageExts.Contains(ext);
            var item = new MediaItem
            {
                Type = isImage ? MediaType.Image : MediaType.Video,
                FilePath = f,
                Name = Path.GetFileName(f),
                DurationSeconds = isImage ? 15 : 0
            };
            // 填充元信息（文件大小、分辨率、视频时长）
            MediaInfoReader.Fill(item);
            _library.Add(item);

            // 同步保存到软件同目录素材库文件夹
            SyncFileToLibrary(f);
        }
        SaveData();
        UpdateStatusBar($"已导入 {dlg.FileNames.Length} 个素材");
    }

    private void AddWebButton_Click(object sender, RoutedEventArgs e)
    {
        var url = Interaction.InputBox("请输入网页地址（含 http:// 或 https://）：", "添加网页", "https://");
        if (string.IsNullOrWhiteSpace(url)) return;
        var name = Interaction.InputBox("请输入显示名称（可选）：", "网页名称", url.Trim());
        _library.Add(new MediaItem
        {
            Type = MediaType.Web,
            Url = url.Trim(),
            Name = string.IsNullOrWhiteSpace(name) ? url.Trim() : name.Trim(),
            DurationSeconds = 30
        });
        SaveData();
        UpdateStatusBar("已添加网页素材");
    }

    private void RemoveMediaButton_Click(object sender, RoutedEventArgs e)
    {
        var sel = LibraryList.SelectedItems.Cast<MediaItem>().ToList();
        foreach (var m in sel)
        {
            _library.Remove(m);
            // 同步删除素材库文件夹中的副本
            RemoveFileFromLibrary(m);
        }
        SaveData();
        UpdateStatusBar($"已删除 {sel.Count} 个素材");
    }

    /// <summary>把源文件同步复制到软件同目录的素材库文件夹（library/）。</summary>
    private void SyncFileToLibrary(string sourcePath)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LibraryDir);
            var dest = Path.Combine(AppPaths.LibraryDir, Path.GetFileName(sourcePath));
            if (string.Equals(sourcePath, dest, StringComparison.OrdinalIgnoreCase)) return;
            File.Copy(sourcePath, dest, overwrite: true);
        }
        catch
        {
            // 同步失败不阻断导入主流程
        }
    }

    /// <summary>从素材库文件夹删除素材副本。</summary>
    private void RemoveFileFromLibrary(MediaItem item)
    {
        try
        {
            if (item.Type == MediaType.Web || string.IsNullOrEmpty(item.FilePath)) return;
            var name = Path.GetFileName(item.FilePath);
            var dest = Path.Combine(AppPaths.LibraryDir, name);
            if (File.Exists(dest)) File.Delete(dest);
        }
        catch
        {
            // 忽略
        }
    }

    private void AddToPlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        var sel = LibraryList.SelectedItems.Cast<MediaItem>().ToList();
        if (sel.Count == 0)
        {
            UpdateStatusBar("请先在素材库选中要加入的素材");
            return;
        }
        foreach (var m in sel) _playlistItems.Add(JsonStore.Clone(m));
        SaveData();
        UpdateStatusBar($"已加入 {sel.Count} 个素材到节目单");
    }

    private void LibraryList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (LibraryList.SelectedItem is MediaItem m) ShowPreview(m);
    }

    private void ShowPreview(MediaItem m)
    {
        PreviewVideo.Stop();
        PreviewVideo.Source = null;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewVideo.Visibility = Visibility.Collapsed;
        PreviewHint.Visibility = Visibility.Visible;

        if (m.Type == MediaType.Image && !string.IsNullOrEmpty(m.FilePath) && File.Exists(m.FilePath))
        {
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(m.FilePath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                PreviewImage.Source = bmp;
                PreviewImage.Visibility = Visibility.Visible;
                PreviewHint.Visibility = Visibility.Collapsed;
            }
            catch { }
        }
        else if (m.Type == MediaType.Video && !string.IsNullOrEmpty(m.FilePath) && File.Exists(m.FilePath))
        {
            PreviewVideo.Source = new Uri(m.FilePath, UriKind.Absolute);
            PreviewVideo.Visibility = Visibility.Visible;
            PreviewVideo.Play();
            PreviewHint.Visibility = Visibility.Collapsed;
        }
        else if (m.Type == MediaType.Web)
        {
            PreviewHint.Text = $"网页素材：{m.Url}\n（网页在播放端全屏显示）";
        }
        else
        {
            PreviewHint.Text = "素材文件不存在";
        }
    }

    // ================= 节目单编辑 =================

    private void PlaylistUpButton_Click(object sender, RoutedEventArgs e) => MoveItem(-1);

    private void PlaylistDownButton_Click(object sender, RoutedEventArgs e) => MoveItem(1);

    private void MoveItem(int delta)
    {
        int i = PlaylistBox.SelectedIndex;
        if (i < 0) return;
        int j = i + delta;
        if (j < 0 || j >= _playlistItems.Count) return;
        (_playlistItems[i], _playlistItems[j]) = (_playlistItems[j], _playlistItems[i]);
        PlaylistBox.SelectedIndex = j;
        SaveData();
    }

    private void PlaylistRemoveButton_Click(object sender, RoutedEventArgs e)
    {
        var sel = PlaylistBox.SelectedItems.Cast<MediaItem>().ToList();
        foreach (var m in sel) _playlistItems.Remove(m);
        SaveData();
    }

    private void PlaylistClearButton_Click(object sender, RoutedEventArgs e)
    {
        _playlistItems.Clear();
        SaveData();
    }

    private void ApplyDurationButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(DurationBox.Text.Trim(), out int sec) || sec < 0)
        {
            UpdateStatusBar("请输入合法的时长（秒，0=视频播完）");
            return;
        }
        var sel = PlaylistBox.SelectedItems.Cast<MediaItem>().ToList();
        if (sel.Count == 0) sel = _playlistItems.ToList();
        foreach (var m in sel) m.DurationSeconds = sec;
        PlaylistBox.Items.Refresh();
        SaveData();
    }

    // ================= 设备发现 =================

    private void OnDeviceAnnounced(NetMsg msg)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var id = msg.Id ?? "";
            var vm = _devices.FirstOrDefault(d => d.Id == id);
            if (vm == null)
            {
                vm = new DeviceViewModel { Id = id };
                _devices.Add(vm);
                // 新发现的设备追加到持久化排序末尾
                if (!_data.DeviceOrder.Contains(id)) _data.DeviceOrder.Add(id);
                SaveData();
                // 应用持久化排序（保证重启后顺序一致）
                ApplyPersistedDeviceOrder();
            }
            if (!string.IsNullOrEmpty(msg.Name)) vm.Name = msg.Name;
            if (!string.IsNullOrEmpty(msg.Ip)) vm.Ip = msg.Ip;
            if (msg.TcpPort > 0) vm.TcpPort = msg.TcpPort;
            vm.CurrentItem = msg.CurrentItem;
            vm.Volume = msg.Volume;
            vm.ScreenOn = msg.ScreenOn;
            vm.ForceFullscreen = msg.ForceFullscreen;
            vm.LastSeen = DateTime.UtcNow;
            vm.Status = "在线";
            if (_data.Groups.TryGetValue(id, out var g)) vm.Group = g;
            if (_data.Remarks.TryGetValue(id, out var r)) vm.Remark = r;
        });
    }

    private void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        _ = _discovery?.DiscoverAsync();
        UpdateStatusBar("正在扫描局域网设备…");
    }

    private async void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        if (_refreshing) return;
        _refreshing = true;
        try { await RefreshDevicesAsync(); }
        finally { _refreshing = false; }
    }

    private async Task RefreshDevicesAsync()
    {
        var online = _devices.Where(d => d.Status == "在线").ToList();
        var tasks = online.Select(async d =>
        {
            try
            {
                var client = new DeviceClient(d.Ip, d.TcpPort);
                var status = await client.GetStatusAsync();
                if (status.Ok)
                {
                    d.LastSeen = DateTime.UtcNow;
                    d.CurrentItem = status.CurrentItem;
                    d.Volume = status.Volume;
                    d.ScreenOn = status.ScreenOn;
                    d.ForceFullscreen = status.ForceFullscreen;
                    var jpg = await client.GetPreviewAsync();
                    if (jpg != null) d.SetPreview(jpg);
                }
                else
                {
                    d.Status = "离线";
                }
            }
            catch
            {
                d.Status = "离线";
            }
        });
        await Task.WhenAll(tasks);

        var now = DateTime.UtcNow;
        foreach (var d in _devices)
        {
            if (d.Status == "在线" && (now - d.LastSeen).TotalSeconds > 45)
                d.Status = "离线";
        }
    }

    // ================= 下发 =================

    private async void PushButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = DevicesList.SelectedItems.Cast<DeviceViewModel>().ToList();
        if (selected.Count == 0)
        {
            UpdateStatusBar("请先在设备列表选择要下发的设备");
            return;
        }
        if (_currentPlaylist == null || _playlistItems.Count == 0)
        {
            UpdateStatusBar("节目单为空，请先添加素材");
            return;
        }

        // 深拷贝节目单与素材列表，避免下发过程中用户编辑节目单/素材库导致数据错乱。
        // 关键：节目单条目与待上传素材必须来自同一份当前列表快照，
        // 否则可能出现新素材已上传、实际下发的却仍是旧节目单的情况。
        var playlistSnapshot = JsonStore.Clone(_currentPlaylist);
        var itemsSnapshot = _playlistItems.Select(JsonStore.Clone).ToList();
        playlistSnapshot.Items = itemsSnapshot.Select(JsonStore.Clone).ToList();

        // 入队：每台设备一个下发任务
        foreach (var d in selected)
        {
            _pushQueue.Enqueue(new PushTask(d, playlistSnapshot, itemsSnapshot));
        }

        UpdateStatusBar($"已加入下发队列：{selected.Count} 台设备");
        _ = ProcessPushQueueAsync();
    }

    /// <summary>下发任务：绑定设备 + 快照节目单，独立执行不因界面操作中断。</summary>
    private sealed class PushTask
    {
        public DeviceViewModel Device { get; }
        public Playlist Playlist { get; }
        public List<MediaItem> Items { get; }
        public PushTask(DeviceViewModel device, Playlist playlist, List<MediaItem> items)
        {
            Device = device;
            Playlist = playlist;
            Items = items;
        }
    }

    /// <summary>顺序处理下发队列，避免并发上传同一播放端导致协议错乱。</summary>
    private async Task ProcessPushQueueAsync()
    {
        if (_pushRunning) return;
        _pushRunning = true;
        try
        {
            while (_pushQueue.Count > 0)
            {
                var task = _pushQueue.Dequeue();
                await PushToDeviceAsync(task);
            }
        }
        finally
        {
            _pushRunning = false;
            _ = Dispatcher.BeginInvoke(() =>
            {
                PushProgressPanel.Visibility = Visibility.Collapsed;
                PushButton.IsEnabled = true;
            });
        }
    }

    /// <summary>向单台设备下发节目单（上传素材 + 校验 + 设置节目单）。</summary>
    private async Task PushToDeviceAsync(PushTask task)
    {
        var d = task.Device;
        var wire = JsonStore.Clone(task.Playlist);
        // 上传与节目单始终使用同一份素材快照，防止多素材只下发旧条目。
        wire.Items = task.Items.Select(JsonStore.Clone).ToList();
        foreach (var it in wire.Items)
        {
            if (it.Type != MediaType.Web && !string.IsNullOrEmpty(it.FilePath))
                it.FilePath = Path.GetFileName(it.FilePath);
        }

        try
        {
            var client = new DeviceClient(d.Ip, d.TcpPort);

            // 收集需要上传的文件（非网页素材）
            var filesToUpload = new List<MediaItem>();
            foreach (var it in task.Items)
            {
                if (it.Type == MediaType.Web || string.IsNullOrEmpty(it.FilePath)) continue;
                if (!File.Exists(it.FilePath)) continue;
                filesToUpload.Add(it);
            }

            // 按全部素材的总字节数计算进度（而非按文件个数），实现 1% 粒度。
            var fileSizes = filesToUpload.ToDictionary(it => it, it => new FileInfo(it.FilePath!).Length);
            long totalBytes = fileSizes.Values.Sum();
            long completedBytes = 0;
            int lastPercent = -1;
            DateTime lastSpeedRefresh = DateTime.MinValue;

            foreach (var it in filesToUpload)
            {
                var fn = Path.GetFileName(it.FilePath!);
                long fileSize = fileSizes[it];
                int Percent(long bytes) => totalBytes > 0
                    ? Math.Clamp((int)(bytes * 100.0 / totalBytes), 0, 100)
                    : 100;

                UpdatePushProgress(d.Name, fn, Percent(completedBytes), "校验源文件…");
                string hash = await DeviceClient.ComputeFileHashAsync(it.FilePath!);

                // 增量判断：文件已存在且哈希匹配则跳过
                bool exists = await client.FileExistsWithHashAsync(fn, hash);
                if (exists)
                {
                    completedBytes += fileSize;
                    lastPercent = Percent(completedBytes);
                    UpdatePushProgress(d.Name, fn, lastPercent, "已存在，跳过");
                    continue;
                }

                var up = await client.UploadFileAsync(fn, it.FilePath!, hash, p =>
                {
                    long overallBytes = completedBytes + p.BytesSent;
                    int percent = Percent(overallBytes);
                    var now = DateTime.UtcNow;
                    // 百分比每变化 1% 必更新；同百分比内每 0.5 秒刷新一次速度。
                    if (percent != lastPercent || now - lastSpeedRefresh >= TimeSpan.FromMilliseconds(500))
                    {
                        lastPercent = percent;
                        lastSpeedRefresh = now;
                        UpdatePushProgress(d.Name, fn, percent, "传输中…", p.BytesPerSecond);
                    }
                });
                if (!up.Ok)
                {
                    UpdateStatusBar($"{d.Name}：文件 {fn} 上传失败 - {up.Error}");
                    UpdatePushProgress(d.Name, fn, Percent(completedBytes), "上传失败");
                    return; // 关键文件失败，中止本设备下发，避免下发残缺节目单
                }

                completedBytes += fileSize;
                lastPercent = Percent(completedBytes);
                UpdatePushProgress(d.Name, fn, lastPercent, "已完成");
            }

            // 素材全部就绪后，再设置节目单
            UpdatePushProgress(d.Name, "", 100, "设置节目单…");
            var set = await client.SetPlaylistAsync(wire);
            if (set.Ok)
            {
                if (_currentPlaylist != null) _data.DevicePlaylists[d.Id] = task.Playlist.Id;
                SaveData();
                UpdateStatusBar($"{d.Name}：下发成功（{filesToUpload.Count} 个素材）");
                UpdatePushProgress(d.Name, "", 100, "下发完成");
            }
            else
            {
                UpdateStatusBar($"{d.Name}：下发失败 {set.Error}");
                UpdatePushProgress(d.Name, "", 100, "下发失败");
            }
        }
        catch (Exception ex)
        {
            UpdateStatusBar($"{d.Name}：下发异常 {ex.Message}");
            UpdatePushProgress(d.Name, "", 0, $"下发失败：{ex.Message}");
        }
    }

    /// <summary>更新下发进度条、文本与传输速度。</summary>
    private void UpdatePushProgress(string deviceName, string fileName, int percent, string stage,
        double? bytesPerSecond = null)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            PushProgressPanel.Visibility = Visibility.Visible;
            PushButton.IsEnabled = false;
            PushProgressBar.Value = Math.Clamp(percent, 0, 100);
            PushProgressPercent.Text = $"{Math.Clamp(percent, 0, 100)}%";
            PushProgressSpeed.Text = bytesPerSecond.HasValue ? FormatSpeed(bytesPerSecond.Value) : "";
            var filePart = string.IsNullOrEmpty(fileName) ? "" : $" · {fileName}";
            PushProgressText.Text = $"{deviceName}{filePart} - {stage}";
        });
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        if (bytesPerSecond >= 1024 * 1024 * 1024) return $"{bytesPerSecond / (1024 * 1024 * 1024):F2} GB/s";
        if (bytesPerSecond >= 1024 * 1024) return $"{bytesPerSecond / (1024 * 1024):F1} MB/s";
        if (bytesPerSecond >= 1024) return $"{bytesPerSecond / 1024:F1} KB/s";
        return $"{bytesPerSecond:F0} B/s";
    }

    // ================= 远程控制 =================

    private DeviceViewModel? SelectedDevice() => DevicesList.SelectedItem as DeviceViewModel;

    private async void DeviceNextButton_Click(object sender, RoutedEventArgs e)
    {
        var d = SelectedDevice();
        if (d != null) await new DeviceClient(d.Ip, d.TcpPort).ControlAsync("next");
    }

    private async void DevicePrevButton_Click(object sender, RoutedEventArgs e)
    {
        var d = SelectedDevice();
        if (d != null) await new DeviceClient(d.Ip, d.TcpPort).ControlAsync("prev");
    }

    private async void DeviceScreenToggleButton_Click(object sender, RoutedEventArgs e)
    {
        var d = SelectedDevice();
        if (d == null) return;
        var r = await new DeviceClient(d.Ip, d.TcpPort).ControlAsync(d.ScreenOn ? "screen_off" : "screen_on");
        if (r.Ok) d.ScreenOn = !d.ScreenOn;
    }

    private async void DeviceFullscreenToggleButton_Click(object sender, RoutedEventArgs e)
    {
        var d = SelectedDevice();
        if (d == null) return;
        var target = !d.ForceFullscreen;
        var r = await new DeviceClient(d.Ip, d.TcpPort).SetForceFullscreenAsync(target);
        if (r.Ok)
        {
            d.ForceFullscreen = target;
            UpdateStatusBar(target
                ? $"已强制 {d.Name} 全屏显示"
                : $"已关闭 {d.Name} 强制全屏（进程保持运行，可随时唤醒）");
        }
        else
        {
            UpdateStatusBar($"设置 {d.Name} 强制全屏失败 {r.Error}");
        }
    }

    private async void VolumeDownButton_Click(object sender, RoutedEventArgs e) => await AdjustVolume(-10);

    private async void VolumeUpButton_Click(object sender, RoutedEventArgs e) => await AdjustVolume(10);

    private async Task AdjustVolume(int delta)
    {
        var d = SelectedDevice();
        if (d == null) return;
        var v = Math.Clamp(d.Volume + delta, 0, 100);
        var r = await new DeviceClient(d.Ip, d.TcpPort).ControlAsync("volume", v);
        if (r.Ok) d.Volume = v;
    }

    private async void DeviceRestartButton_Click(object sender, RoutedEventArgs e)
    {
        var d = SelectedDevice();
        if (d == null) return;
        var r = MessageBox.Show($"确定要重启播放端「{d.Name}」吗？", "重启", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.OK)
            await new DeviceClient(d.Ip, d.TcpPort).ControlAsync("restart");
    }

    private async void EmergencyButton_Click(object sender, RoutedEventArgs e)
    {
        var d = SelectedDevice();
        if (d == null)
        {
            UpdateStatusBar("请先选择一个设备");
            return;
        }
        var text = Interaction.InputBox("请输入要插播的消息内容：", "紧急插播", "");
        if (string.IsNullOrWhiteSpace(text)) return;
        await new DeviceClient(d.Ip, d.TcpPort).EmergencyAsync(text.Trim(), 15);
        UpdateStatusBar($"已向 {d.Name} 发送紧急消息");
    }

    // ================= 分组 =================

    private void ApplyGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var group = GroupBox.Text.Trim();
        foreach (var d in DevicesList.SelectedItems.Cast<DeviceViewModel>())
        {
            d.Group = group;
            if (string.IsNullOrEmpty(group)) _data.Groups.Remove(d.Id);
            else _data.Groups[d.Id] = group;
        }
        SaveData();
    }

    // ================= 设备备注 =================

    private void DeviceRemarkButton_Click(object sender, RoutedEventArgs e)
    {
        var d = SelectedDevice();
        if (d == null)
        {
            UpdateStatusBar("请先选择一个设备");
            return;
        }
        var remark = Interaction.InputBox(
            $"请输入设备「{d.Name}」的备注（用于识别对应播放屏，可留空清除）：",
            "编辑设备备注", d.Remark);
        if (remark == null) return; // 用户取消
        remark = remark.Trim();
        d.Remark = remark;
        if (string.IsNullOrEmpty(remark)) _data.Remarks.Remove(d.Id);
        else _data.Remarks[d.Id] = remark;
        SaveData();
        UpdateStatusBar($"已更新 {d.Name} 的备注");
    }

    private void DeviceRemoteButton_Click(object sender, RoutedEventArgs e)
    {
        var d = SelectedDevice();
        if (d == null)
        {
            UpdateStatusBar("请先选择一个设备");
            return;
        }
        if (d.Status != "在线")
        {
            UpdateStatusBar("设备离线，无法远程操作");
            return;
        }
        var win = new WebControlWindow(d);
        win.Owner = this;
        win.Show();
    }

    // ================= 设置 / 锁定 =================

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_settings, _settingsService);
        win.Owner = this;
        win.ShowDialog();

        // 设置变更后重新评估锁定
        if (!string.IsNullOrWhiteSpace(_settings.ControlPassword))
        {
            LockOverlay.Visibility = Visibility.Visible;
            LockPasswordBox.Clear();
        }
        else
        {
            LockOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        if (LockPasswordBox.Password == _settings.ControlPassword)
        {
            LockOverlay.Visibility = Visibility.Collapsed;
            LockHint.Text = "";
            LockPasswordBox.Clear();
        }
        else
        {
            LockHint.Text = "密码错误，请重试";
        }
    }

    private void LockPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) UnlockButton_Click(sender, e);
    }

    // ================= 工具 =================

    private void SaveData()
    {
        _data.Library = _library.ToList();
        if (_currentPlaylist != null) _currentPlaylist.Items = _playlistItems.ToList();
        _store.Save(_data);
    }

    private void UpdateStatusBar(string text)
    {
        StatusText.Text = $"{DateTime.Now:HH:mm:ss}  {text}";
    }

    // ================= 设备列表拖动排序 =================

    private void DevicesList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        var item = FindAncestor<ListViewItem>((System.Windows.DependencyObject)e.OriginalSource);
        _draggedDevice = item?.DataContext as DeviceViewModel;
    }

    private void DevicesList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedDevice == null) return;
        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        // 开始拖拽
        var data = new DataObject(typeof(DeviceViewModel), _draggedDevice);
        DragDrop.DoDragDrop(DevicesList, data, DragDropEffects.Move);
        _draggedDevice = null;
    }

    private void DevicesList_Drop(object sender, DragEventArgs e)
    {
        var dropped = e.Data.GetData(typeof(DeviceViewModel)) as DeviceViewModel;
        var target = FindAncestor<ListViewItem>((System.Windows.DependencyObject)e.OriginalSource)?.DataContext as DeviceViewModel;
        if (dropped == null || target == null || dropped.Id == target.Id) return;

        int oldIndex = _devices.IndexOf(dropped);
        int newIndex = _devices.IndexOf(target);
        if (oldIndex < 0 || newIndex < 0) return;

        _devices.Move(oldIndex, newIndex);

        // 持久化排序结果
        _data.DeviceOrder = _devices.Select(d => d.Id).ToList();
        SaveData();
        UpdateStatusBar("设备排序已保存");
    }

    private static T? FindAncestor<T>(System.Windows.DependencyObject current) where T : System.Windows.DependencyObject
    {
        while (current != null)
        {
            if (current is T t) return t;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    /// <summary>按持久化排序恢复设备列表顺序（载入时调用）。</summary>
    private void ApplyPersistedDeviceOrder()
    {
        if (_data.DeviceOrder.Count == 0) return;
        var orderMap = new Dictionary<string, int>();
        for (int i = 0; i < _data.DeviceOrder.Count; i++)
            orderMap[_data.DeviceOrder[i]] = i;

        var sorted = _devices
            .OrderBy(d => orderMap.TryGetValue(d.Id, out var idx) ? idx : int.MaxValue)
            .ToList();

        // 用 Move 保持 ObservableCollection 的顺序，避免重建 ItemsSource
        for (int i = 0; i < sorted.Count; i++)
        {
            int cur = _devices.IndexOf(sorted[i]);
            if (cur != i) _devices.Move(cur, i);
        }
    }
}
