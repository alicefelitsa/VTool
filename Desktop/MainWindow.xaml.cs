using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Microsoft.Win32;
using Serilog;
using VideoEngine;
using Path = System.IO.Path;
using Player = LibVLCSharp.Shared.MediaPlayer;
namespace Studio;

public partial class MainWindow : Window
{
    sealed class Asset(Source source) : System.ComponentModel.INotifyPropertyChanged
    {
        public Source Source { get; } = source;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public Visibility EditorLabel
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(EditorLabel)));
            }
        } = Visibility.Collapsed;
        bool included;
        public bool Included
        {
            get => included;
            set
            {
                if (included == value) return;
                included = value;
                PropertyChanged?.Invoke(this, new(nameof(Included)));
            }
        }
        public Dictionary<(string Format,string Audio),string> CopyResults { get; } = new();
        public Dictionary<int, PageOptions> Settings { get; } = new();
        public string Key { get; } = PathKey(source.Path);
        public long Bytes { get; } = new FileInfo(source.Path).Length;
        public string Name => System.IO.Path.GetFileName(Path);
        public string Path => Source.Path;
        public string Detail { get; } = $"{source.Video.Width}×{source.Video.Height}    {Time(source.Duration)}    {new FileInfo(source.Path).Length / 1048576d:F1} MB";
    }
    readonly ObservableCollection<Asset> assets = [];
    readonly ObservableCollection<Entry> queue = [];
    readonly Processor processor = new();
    readonly Storage store = new();
    readonly LibVLC vlc;
    readonly Player player;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? current;
    bool running, paused, dark, closing, updating;
    static readonly string[] devices = ["auto", "cpu", "nvenc", "qsv", "amf"];
    static readonly string[] labels = ["自动选择", "CPU 软件编码", "NVIDIA NVENC", "Intel QSV", "AMD AMF"];
    static readonly string[] codecs = ["h264", "hevc", "av1"];
    static readonly string[] formats = ["mp4", "mkv", "mov", "ts"];
    const int CaptionTab = 4, QueueTab = 5;
    static readonly string[] titles = ["视频转码", "视频切片", "视频裁剪", "视频合成", "AI 字幕", "任务队列"];
    readonly Dictionary<string, string[]> support = [];
    string[] available = ["auto", "cpu"];
    Mode mode;
    // The queue hides the editor without changing its mode. AI subtitles also
    // use Mode.Encode internally, so keep their page identity separate.
    int EditorTab => editingCaptions ? CaptionTab : (int)mode;
    readonly record struct TaskPage(int Tab, bool Existing)
    {
        public string StartLabel => Tab switch
        {
            (int)Mode.Encode => "开始转码",
            (int)Mode.Split => "开始切片",
            (int)Mode.Trim => "开始裁剪",
            (int)Mode.Compose => "开始合成",
            CaptionTab => Existing ? "开始烧录字幕" : "开始生成字幕",
            _ => throw new ArgumentOutOfRangeException(nameof(Tab))
        };

        public bool Matches(Job job) => Tab == CaptionTab
            ? job.Mode == Mode.Encode && (Existing
                ? job.Captions == null && job.Burn && job.External.Length > 0
                : job.Captions != null)
            : job.Captions == null && (int)job.Mode == Tab;
    }
    TaskPage CurrentPage => new(Nav.SelectedIndex, BurningExisting);
    bool IsCurrentEditor(TaskPage page) => page.Tab is >= 0 and < QueueTab && page == CurrentPage &&
        page.Tab == EditorTab && (!editingCaptions || mode == Mode.Encode);
    const string Videos = "视频文件|*.mp4;*.mkv;*.mov;*.ts;*.m2ts;*.avi;*.webm;*.flv;*.m4v;*.mpg;*.mpeg;*.wmv;*.3gp;*.m3u8|所有文件|*.*";
    static string Time(double sec) => TaskEstimate.Duration(Math.Floor(Math.Max(0, sec)));
    static void ShowIt(UIElement e, bool visible) => e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    static void Init(ComboBox box, params string[] items) { box.ItemsSource = items; box.SelectedIndex = 0; }
    partial void HookSmoke();
    public MainWindow()
    {
        InitializeComponent();
#if DESKTOP_SMOKE
        if (Environment.GetEnvironmentVariable("VTOOL_CAPTION_TEST") is string cache)
            processor = new() { Models = new CaptionModels(cache) };
#endif
        SetupCaptions();
        ConfigureWindow();
        SetSidebar(!store.Load<bool>("sidebarHidden"));
        Log.Logger = new LoggerConfiguration().WriteTo.File(Path.Combine(Storage.Home, "vtool-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7).CreateLogger();
        Core.Initialize();
        vlc = new LibVLC("--no-video-title-show", "--no-metadata-network-access", "--file-caching=800", "--avcodec-hw=any", "-v");
        player = new Player(vlc);
        View.MediaPlayer = player;
        SetupPreview();
        SetupTones();
        Files.ItemsSource = assets;
        foreach (var entry in store.Load<Entry[]>("queue") ?? [])
        {
            if (entry.State == "处理中") { entry.State = "等待中"; entry.Fraction = 0; entry.Info = "上次任务未完成，开始后重新处理"; }
            queue.Add(entry);
        }
        Tasks.ItemsSource = queue;
        Init(Format, "MP4", "MKV", "MOV", "TS");
        Init(CopyFormat, "MP4", "MKV", "MOV", "TS");
        Init(Codec, "H.264", "H.265", "AV1");
        Init(Fps, "跟随源视频", "24", "25", "30", "50", "60");
        Quality.ItemsSource = new object[] { sourceRateOption }.Concat(QualityPresets.Levels.Select(q => $"{QualityPresets.Name(q)} · {q}")).ToArray();
        QualityId = AutoQuality;
        Init(SliceType, "网络播放（HLS）", "普通视频分割");
        Init(HlsFormat, "TS（推荐）", "fMP4");
        Init(SliceMode, "固定时长", "平均分段", "指定切点", "按文件大小（近似）", "按章节");
        SetupCrop();
        RefreshCrop();
        SetupSliceInput(Parameter);
        SetupSliceInput(HlsSeconds);
        Init(LayoutMode, "视频拼接", "批量添加片头片尾", "画中画", "图片水印", "左右拼接", "上下拼接", "四宫格", "替换 / 添加音频", "文字水印");
        Init(Position, "左上", "右上", "左下", "右下");
        Position.SelectedIndex = 3;
        Init(AudioRule, "第一条音轨", "全部音轨", "无音轨", "中文音轨", "英文音轨", "按流编号勾选");
        Init(SubRule, "不保留内嵌字幕", "全部字幕", "第一条字幕", "中文字幕", "英文字幕", "按流编号勾选");
        foreach (int n in new[] { 0, 2160, 1440, 1080, 720, 480 })
            Sizes.Children.Add(new RadioButton { Tag = n, Content = n == 0 ? "原始" : n + "p", IsChecked = n == 0 });
        var output = store.Load<string>("outputDirectory");
        Output.Text = output != null && Path.IsPathFullyQualified(output)
            ? output : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "VTool");
        dark = store.Load<bool>("dark");
        SetupOutputFeedback();
        ApplyPage(pages[mode]);
        ApplyTheme();
        Nav.SelectedIndex = 0;
        foreach (var selector in new System.Windows.Controls.Primitives.Selector[] { Nav, SliceType, HlsFormat, SliceMode, AudioRule, SubRule })
            selector.SelectionChanged += (_, _) => RefreshOptions();
        LayoutMode.SelectionChanged += (_, _) => ChangeLayout();
        Codec.SelectionChanged += async (_, _) => { if (!applyingPage) await Detect(); };
        Fast.Click += (_, _) => RefreshOptions();
        Files.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
            {
                CheckFiles(assets);
                e.Handled = true;
            }
        };
        Files.SelectionChanged += (_, _) =>
        {
            ClearAdded();
            if (ReferenceEquals(previewAsset, Files.SelectedItem))
            {
                UpdateAssetActions();
                if (mode == Mode.Trim) RefreshCrop();
                UpdateRateHint();
                return;
            }
            SaveEditor();
            if (previewAsset != null) previewAsset.EditorLabel = Visibility.Collapsed;
            previewAsset = Files.SelectedItem as Asset;
            SelectFile();
            ApplyPage(EditorOptions(previewAsset));
            RefreshOptions();
            UpdateAssetActions();
        };
        assets.CollectionChanged += (_, _) => { UpdateAssetActions(); RefreshCrop(); };
        UpdateAssetActions();
        timer.Tick += (_, _) =>
        {
            if (Cover.Visibility != Visibility.Visible && !Seek.IsMouseCaptureWithin && !seekDelay.IsEnabled &&
                pendingPausedSeek == null && player.Time >= 0)
            {
                updating = true;
                Seek.Value = player.State == VLCState.Ended ? Seek.Maximum : player.Time / 1000d;
                updating = false;
            }
            SetPlaying(player.IsPlaying);
            Clock.Text = Time(Seek.Value) + " / " + Time(Seek.Maximum);
        };

        RefreshOptions();
        ContentRendered += (_, _) =>
        {
            PortableUpdate.CleanRunner();
#if !DESKTOP_SMOKE
            if (Environment.GetEnvironmentVariable("VTOOL_STATE_DIR") == null)
                _ = Task.Run(DesktopShortcut.EnsureCurrent);
#endif
            if (PortableUpdate.RolledBack) PromptDialog.Notice(this, "已恢复原版本", "新版未能启动，已恢复原版本。");
        };
        Loaded += async (_, _) =>
        {
            await Detect(preferredDevice);
            var args = Environment.GetCommandLineArgs().Skip(1).Where(File.Exists).ToArray();
            if (lifetime.IsCancellationRequested) return;
            bool restoring = args.Length == 0;
            if (restoring) args = (store.Load<string[]>("reopen") ?? []).Where(File.Exists).ToArray();
            store.Save("reopen", Array.Empty<string>());
            if (args.Length > 0) await Import(args, restoring);
#if !DESKTOP_SMOKE
            if (!PortableUpdate.RolledBack && !lifetime.IsCancellationRequested)
                await CheckStartupUpdate(ReleaseUpdate.LatestAsync);
#endif
        };
        var signals = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        bool restartPending = false;
        signals.Tick += (_, _) =>
        {
            var app = (App)Application.Current;
            if (app.ActivateRequested())
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
            }
            if (app.RestartRequested())
            {
                restartPending = true;
                Status.Text = QueueHint.Text = "新版本已准备好，队列处理完毕后自动重启";
            }
            if (!restartPending && pendingUpdate != null && IsActive && !closing)
                TryShowStartupUpdate();
            else if (restartPending && !running && !updateOpen)
            {
                store.Save("reopen", assets.Select(a => a.Path).ToArray());
                Close();
            }
        };
        signals.Start();
        HookSmoke();
        Closing += (_, e) =>
        {
            if (updateOpen) { e.Cancel = true; return; }
            if (running)
            {
                e.Cancel = true;
                if (!closing && PromptDialog.AskToExit(this))
                {
                    if (!running) { Dispatcher.InvokeAsync(Close); return; }
                    closing = true; paused = true; current?.Cancel();
                }
                return;
            }
            addedTimer.Stop(); seekDelay.Stop(); RememberWindow(); signals.Stop(); lifetime.Cancel(); timer.Stop(); SaveSettings(); SaveQueue(); store.Dispose();
            View.MediaPlayer = null; player.Stop(); player.Dispose(); vlc.Dispose(); processor.Dispose(); Log.CloseAndFlush();
        };
    }
    void SaveSettings()
    {
        if (Path.IsPathFullyQualified(Output.Text)) store.Save("outputDirectory", Output.Text);
        store.Save("dark", dark);
        store.Save("preview", new Playback((int)Volume.Value, muted, ForceSoftware.IsChecked != true));
        store.Save("sidebarHidden", Sidebar.Visibility == Visibility.Collapsed);
    }
    IEnumerable<RadioButton> Resolutions => Sizes.Children.Cast<RadioButton>();
    int SelectedHeight => (int)Resolutions.Single(c => c.IsChecked == true).Tag;
    async Task Detect(string? requested=null)
    {
        string codec = codecs[Codec.SelectedIndex];
        int request=++detectionId;
        string previous = requested ?? (Device.SelectedIndex < 0 ? preferredDevice : available[Device.SelectedIndex]);
        preferredDevice=previous;
        available = ["auto", "cpu"]; Init(Device, labels[..2]);
        if (!support.TryGetValue(codec, out var options))
        {
            Device.IsEnabled = false;
            var checks = await Task.WhenAll(devices[2..].Select(d => Processor.Supports(codec, d)));
            options = devices.Where((d, i) => i < 2 || checks[i - 2]).ToArray();
            support[codec] = options;
        }
        if (request!=detectionId || lifetime.IsCancellationRequested || codec != codecs[Codec.SelectedIndex]) return;
        available = options;
        Init(Device, available.Select(d => labels[Array.IndexOf(devices, d)]).ToArray());
        Device.SelectedIndex = Math.Max(0, Array.IndexOf(available, previous));
        Device.IsEnabled = true;
        Status.Text = "可用设备  ·  " + string.Join("   /   ", available.Skip(1).Select(d => labels[Array.IndexOf(devices, d)]));
    }
    bool IsHls => mode == Mode.Split && SliceType.SelectedIndex == 0;
    Slice SelectedSlice => SliceType.SelectedIndex == 0
        ? (HlsFormat.SelectedIndex == 0 ? Slice.HlsTs : Slice.HlsMp4)
        : (Slice)SliceMode.SelectedIndex;

    void RefreshOptions()
    {
        int n = Nav.SelectedIndex;
        if (n < 0 || applyingPage) return;
        if (n != 2) EndCrop();
        TitleText.Text = titles[n];
        ShowIt(Imports, n != QueueTab);
        ShowIt(QueuePage, n == QueueTab);
        ShowIt(Work, n != QueueTab);
        ShowIt(Options, n < CaptionTab);
        ShowIt(CaptionPanel, n == CaptionTab);
        if (n == QueueTab) { if (player.IsPlaying) player.Pause(); return; }
        bool captions = n == CaptionTab;
        if (!captions) StartButton.Content = CurrentPage.StartLabel;
        var nextMode = captions ? Mode.Encode : (Mode)n;
        if (editingCaptions != captions || mode != nextMode)
        {
            SaveEditor();
            // Share the same output controls but keep independent page snapshots.
            if (editingCaptions != captions)
            {
                (editingCaptions ? CaptionOutputHost : OutputHost).Child = null;
                (captions ? CaptionOutputHost : OutputHost).Child = VideoSettings;
            }
            editingCaptions = captions;
            mode = nextMode;
            ApplyPage(EditorOptions(previewAsset));
            if (mode==Mode.Trim) RefreshCrop();
        }
        if (captions) RefreshCaptions();
        ShowIt(ResetEncodeButton,n==0);
        UpdateAssetActions();
        ShowIt(SliceBox, n == 1); ShowIt(TrimBox, n == 2); ShowIt(MixBox, n == 3);
        bool hls = IsHls;
        ShowIt(HlsOptions, hls);
        ShowIt(FileSplitOptions, !hls);
        if (n == 3) Fast.IsChecked = false;
        Fast.Content = !hls ? "无损复制（切点靠近关键帧）" : SelectedSlice == Slice.HlsTs
            ? "原画直切（仅特殊音轨转 AAC）" : "原画直切（视频、音频均不转码）";
        QualityLabel.Text = hls ? "画质预设（按码率）" : "画质预设";
        if (hls) { Codec.SelectedIndex = 0; }
        ShowIt(FormatRow, !hls); ShowIt(HlsNote, hls);
        UpdateRateHint();

        ShowIt(EncodeBox, Fast.IsChecked != true);
        ShowIt(CopyBox, !hls && Fast.IsChecked == true);
        ShowIt(AudioTracks, AudioRule.SelectedIndex == 5); ShowIt(SubTracks, SubRule.SelectedIndex == 5);
        ShowIt(SubBox, n != 3);
        SliceLabel.Text = new[] { "每段时长（秒）", "分段数量", "切点秒数，用逗号分隔，如 10,30", "每段 MB（根据源文件大小估算）", "根据源视频章节分段" }[SliceMode.SelectedIndex];
        ShowIt(Parameter, SelectedSlice != Slice.Chapter);
        ShowIt(Encrypt, hls && SelectedSlice == Slice.HlsTs);
        ShowIt(SliceError, false);
        int l = LayoutMode.SelectedIndex;
        LayoutLabel.Text = new[] { "请勾选至少两个视频，按素材列表顺序拼接", "片头视频（片头或片尾至少填一项）", "叠加视频", "选择透明 PNG 或其他图片", "请勾选两个视频，按列表顺序排列", "请勾选两个视频，按列表顺序排列", "请勾选四个视频，按列表顺序排列", "外部音轨，替换所选素材的原声", "水印文字" }[l];
        ShowIt(ExtraBox, l is 1 or 2 or 3 or 7 or 8); ShowIt(TailBox, l == 1); ShowIt(PlaceBox, l is 2 or 3 or 8);
        ShowIt((UIElement)((DockPanel)Extra.Parent).Children[0], l != 8);
    }
    void ResetSlice(object s, RoutedEventArgs e)
    {
        SliceType.SelectedIndex = HlsFormat.SelectedIndex = SliceMode.SelectedIndex = 0;
        Encrypt.IsChecked = false;
        HlsSeconds.Text = Parameter.Text = "6";
        Prefix.Text = "part";
        ShowIt(SliceError, false);
    }

    void ResetTrim(object s, RoutedEventArgs e)
    {
        Start.Text = "0";
        End.Clear();
        ClearCrop(s,e);
        if (CropDetails.Visibility == Visibility.Visible) ToggleAdvanced(s,e);
    }

    void ResetMix(object s, RoutedEventArgs e)
    {
        LayoutMode.SelectedIndex = 0;
        Position.SelectedIndex = 3;
        Extra.Clear();
        EndClip.Clear();
        Percent.Text = "25";
    }

    void SetSidebar(bool visible)
    {
        ShowIt(Sidebar, visible);
        ToggleRail.ToolTip = visible ? "收起侧栏" : "展开侧栏";
    }
    void ToggleSidebar(object sender, RoutedEventArgs e) => SetSidebar(Sidebar.Visibility != Visibility.Visible);
    void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void ToggleMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    void CloseWindow(object sender, RoutedEventArgs e) => Close();

    void ThemeClick(object sender, RoutedEventArgs e) { dark = !dark; ApplyTheme(); }
    internal bool DarkTheme => dark;
    void ApplyTheme()
    {
        ApplyPalette(dark);
        Theme.Text = dark ? "切换浅色主题" : "切换深色主题";
        ThemeGlyph.Text = dark ? "\uE706" : "\uE708";
    }
    internal static void ApplyPalette(bool dark)
    {
        var keys = new[] { "Bg", "Panel", "Ink", "Sub", "Line", "Soft", "Link", "Tint", "Rail", "Accent", "OnAccent", "Hover", "Thumb" };
        string[] colors = dark ?
            ["#202020", "#242424", "#F3F3F3", "#AEAEAE", "#3C3C3C", "#343434", "#FFFFFF", "#383838", "#1B1B1C", "#F3F3F3", "#191919", "#303030", "#666666"] :
            ["#FFFFFF", "#FFFFFF", "#202020", "#6B6B6B", "#E5E5E5", "#F2F2F2", "#121212", "#E5E5E5", "#FAFAFA", "#202020", "#FFFFFF", "#EDEDED", "#B8B8B8"];
        for (int i = 0; i < keys.Length; i++) Application.Current.Resources[keys[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        void Brush(string name, string light, string night) =>
            Application.Current.Resources[name] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
        Brush("DoneInk", "#405D87", "#AEC4E6");
        Brush("Brand", "#305BDD", "#4168DF");
        Brush("DropIcon", "#4168CA", "#F3F3F3");
        Brush("NavSelected", "#DFE9FF", "#283D60");
        Brush("QueueSelectedLine", "#BDCEFC", "#465F8D");
        Brush("BlueSoft", "#EAF0FF", "#243758"); Brush("BlueInk", "#254FC3", "#A5C3FF");
        Brush("AddedSoft", "#DBDFFF", "#393862"); Brush("AddedInk", "#423DA7", "#D3CFFF");
        Brush("AmberSoft", "#FFF0D5", "#48351D"); Brush("AmberInk", "#854600", "#FFD18B");
        Brush("RedSoft", "#FFECEC", "#4C272F"); Brush("RedInk", "#B32437", "#FFADB4");
    }

    async void AddFiles(object s, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Videos, Multiselect = true };
        if (dialog.ShowDialog() == true) await Import(dialog.FileNames);
    }
    async void AddFolder(object s, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog() == true) await Import([dialog.FolderName]);
    }
    async void Dropped(object s, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await Import(paths);
    }
    async Task Import(string[] paths, bool restoring = false)
    {
        if (Nav.SelectedIndex == QueueTab) Nav.SelectedIndex = EditorTab;
        bool unique = !restoring && (Nav.SelectedIndex == CaptionTab || mode != Mode.Compose);
        var failures = new List<string>();
        int skipped = 0, recovered = 0;
        importsActive++;
        UpdateCopyStatus();
        try
        {
            var ext = Videos.Split('|')[1].Replace("*", "").Split(';');
            var all = await Task.Run(() => paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(f => ext.Contains(Path.GetExtension(f).ToLowerInvariant())).Order() : new[] { p }.AsEnumerable()).ToArray());
            foreach (var file in all)
            {
                if (lifetime.IsCancellationRequested) return;
                string key = PathKey(file);
                bool AlreadyListed() => unique && assets.Any(a => a.Key == key);
                if (AlreadyListed()) { skipped++; continue; }
                Status.Text = "分析中   " + Path.GetFileName(file);
                try
                {
                    var src = await processor.Inspect(file, lifetime.Token);
                    if (lifetime.IsCancellationRequested) return;
                    if (AlreadyListed()) { skipped++; continue; }
                    if (!src.Tracks.Any(t => t.Type == "video")) throw new InvalidDataException("未找到视频轨道。");
                    if (src.Duration <= 0) throw new InvalidDataException("无法读取视频时长。");
                    assets.Add(new(src)); if (Files.SelectedIndex < 0) Files.SelectedIndex = 0;
                    if (src.InputPath != src.Path) recovered++;
                }
                catch (Exception ex)
                {
                    if (lifetime.IsCancellationRequested) return;
                    failures.Add($"{Path.GetFileName(file)}\n{ImportFailure(ex)}");
                    Log.Warning(ex, "分析失败 {File}", file);
                }
            }
            Status.Text = $"已导入 {all.Length - failures.Count - skipped} 项" +
                (recovered == 0 ? "" : $"，已恢复 {recovered} 项 AAC 音轨") +
                (skipped == 0 ? "" : $"，已跳过 {skipped} 项重复素材") +
                (failures.Count == 0 ? "" : $"，{failures.Count} 项导入失败");
            if (failures.Count > 0 && !closing)
                PromptDialog.Notice(this, $"{failures.Count} 项导入失败", string.Join("\n\n", failures));
        }
        catch (Exception ex) { Error(ex); }
        finally { importsActive--; UpdateCopyStatus(); _ = RefreshSubtitleFile(); }
    }
    static string ImportFailure(Exception error)
    {
        string message = error.Message;
        if (error is FileNotFoundException or DirectoryNotFoundException || message.Contains("No such file"))
            return "找不到文件，请检查文件路径。";
        if (error is UnauthorizedAccessException || message.Contains("Permission denied"))
            return "无法访问文件，请检查权限或文件占用情况。";
        if (message.Contains("moov atom not found")) return "缺少视频索引，请确认文件已下载完整。";
        if (message.Contains("decode_pce")) return "AAC 音轨的声道配置不完整。";
        if (error is InvalidDataException) return message.Split('\n')[0].Trim();
        if (error is IOException && (error.HResult & 0xffff) is 39 or 112)
            return "临时目录所在磁盘空间不足。";
        if (error is System.ComponentModel.Win32Exception) return "无法启动媒体检测工具，请检查软件安装。";
        return "无法读取媒体信息，文件可能损坏或格式不受支持。";
    }

    Asset? previewAsset;
    void CheckFiles(IEnumerable<Asset> items)
    {
        var selected = items.ToHashSet();
        foreach (var asset in assets) asset.Included = selected.Contains(asset);
        CheckedFilesChanged();
    }
    bool refreshingChecks;
    void ToggleAllFiles(object sender, RoutedEventArgs e)
    {
        if (!refreshingChecks) CheckFiles(assets.All(a => a.Included) ? [] : assets);
    }

    void ToggleFile(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: Asset asset } box) return;
        if (asset.Included == (box.IsChecked == true)) return;
        asset.Included = box.IsChecked == true;
        if (asset.Included && previewAsset?.Included != true) Files.SelectedItem = asset;
        CheckedFilesChanged();
    }

    void CheckedFilesChanged()
    {
        ClearAdded();
        UpdateAssetActions();
        UpdateRateHint();
    }

    void UpdateAssetActions()
    {
        int count = Files.SelectedItems.Count;
        int included = assets.Count(a => a.Included);
        CheckAllFiles.IsEnabled = assets.Count > 0;
        refreshingChecks = true;
        try { CheckAllFiles.IsChecked = included == 0 ? false : included == assets.Count ? true : null; }
        finally { refreshingChecks = false; }
        RefreshApplyAction();
        ApplyParameters.ToolTip = previewAsset?.Included == true
            ? $"将「{previewAsset.Name}」的本页参数应用到其他 {included - 1} 个已勾选视频。"
            : "请点击一个已勾选视频的文件名，选择参数来源。";
        RefreshAssetHeader(included);
        SliceCount.ToolTip = !Grouped && included > 0 && previewAsset?.Included != true
            ? "当前预览未勾选，不会提交。"
            : "只处理勾选的视频。点击文件名预览和编辑参数。";
        UpdateSubmitActions();
        _ = RefreshSubtitleFile();
        RemoveAssets.IsEnabled = count > 0;
        AssetUp.IsEnabled = count == 1 && Files.SelectedIndex > 0;
        AssetDown.IsEnabled = count == 1 && Files.SelectedIndex < assets.Count - 1;
    }

    void ArrangeAssetHeader(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) RefreshAssetHeader(assets.Count(a => a.Included));
    }

    void RefreshAssetHeader(int included)
    {
        // Keep the select-all checkbox stationary when the batch action appears.
        bool compact = AssetHeader.ActualWidth < 565;
        bool narrow = AssetHeader.ActualWidth < 455;
        bool minimal = AssetHeader.ActualWidth < 400;
        if (previewAsset != null)
            previewAsset.EditorLabel = !compact && !Grouped && included > 1 ? Visibility.Visible : Visibility.Collapsed;
        CheckAllFiles.Content = minimal ? null : "全选";
        AssetUp.Padding = AssetDown.Padding = minimal ? new Thickness(6,5,6,5) : new Thickness(7,5,7,5);
        RemoveAssets.Padding = minimal ? new Thickness(3,5,3,5) : new Thickness(7,5,7,5);
        ApplyParameters.FontSize = minimal ? 12 : 13;
        ShowIt(FileCount, !compact);
        SliceCount.Text = compact ? $"{included}/{assets.Count}" : $"已勾选 {included} / {assets.Count} 项";
        int count = Files.SelectedItems.Count;
        RemoveAssets.Content = count <= 1 || narrow ? "移除" : compact ? $"移除({count})" : $"移除选中 ({count})";
        RemoveAssets.ToolTip = $"移除高亮的 {count} 项，保留原文件和队列任务。Ctrl 多选，Shift 连选，Ctrl+A 勾选全部。";
    }

    void ShowSourceCodecs(Source? source)
    {
        static string Label(string codec) => codec switch
        {
            "h264" => "H.264", "hevc" => "H.265", "aac_latm" => "AAC (LATM)",
            "ac3" => "AC-3", "eac3" => "E-AC-3", "mpeg4" => "MPEG-4",
            "" or "unknown" => "未知", _ => codec.ToUpperInvariant()
        };

        ShowIt(SourceCodecs, source != null);
        if (source == null)
        {
            SourceCodecs.Text = "";
            SourceCodecs.ToolTip = null;
            return;
        }

        var video = Label(source.Video.Codec);
        var audio = source.Audio.Select(t => Label(t.Codec)).ToArray();
        var summary = audio.Length == 0 ? "无音轨" : string.Join(" / ", audio.Distinct());
        SourceCodecs.Text = $"视频 {video}  ·  音频 {summary}";
        SourceCodecs.ToolTip = string.Join(Environment.NewLine, new[] { $"原片视频编码  {video}" }
            .Concat(audio.Select((codec, i) => $"音轨 {i + 1}  {codec}")));
    }

    void SelectFile()
    {
        EndCrop();
        if (assets.Count == 0) ClearCrop(this,new());
        RefreshCrop();
        ClearCover();
        pendingPausedSeek = null;
        seekDelay.Stop(); timer.Stop(); player.Stop(); ShowIt(View, false); ShowIt(Placeholder, true); Seek.Value = 0; Clock.Text = "00:00:00 / 00:00:00"; SetPlaying(false);
        AudioTracks.Children.Clear(); SubTracks.Children.Clear();
        ShowSourceCodecs(previewAsset?.Source);
        Seek.Maximum = previewAsset?.Source.Duration ?? 0;
        Seek.IsEnabled = Seek.Maximum > 0;
        if (Nav.SelectedIndex == CaptionTab) RefreshCaptions();
        if (Files.SelectedItem is not Asset a) { UpdateRateHint(); return; }
        foreach (var t in a.Source.Audio.Concat(a.Source.Subs))
        {
            var box = new CheckBox { Content = t.ToString(), Tag = t.Index, ToolTip = t.ToString() };
            (t.Type == "audio" ? AudioTracks : SubTracks).Children.Add(box);
        }
        UpdateRateHint();
        ShowIt(Placeholder, false);
        LoadCover(a);
        timer.Start();
    }
    void Play(object s, RoutedEventArgs e)
    {
        if (Files.SelectedItem is not Asset a) return;
        if (Cover.Visibility == Visibility.Visible || player.State is VLCState.Ended or VLCState.Error)
        {
            double start = Cover.Visibility == Visibility.Visible || seekDelay.IsEnabled ? Seek.Value : 0;
            OpenPreview(a, start >= Seek.Maximum ? 0 : start, false);
            return;
        }
        if (player.IsPlaying) player.Pause();
        else player.Play();
    }
    void Mark(object s, RoutedEventArgs e) => (s == MarkStart ? Start : End).Text = Seek.Value.ToString("0.###");
    void Manage(object s, RoutedEventArgs e)
    {
        int i = Files.SelectedIndex;
        switch (((Button)s).Tag)
        {
            case "0" when AssetUp.IsEnabled: assets.Move(i, i - 1); break;
            case "1" when AssetDown.IsEnabled: assets.Move(i, i + 1); break;
            case "2" when i >= 0:
                var selected = Files.SelectedItems.Cast<Asset>().ToHashSet(ReferenceEqualityComparer.Instance);
                Files.UnselectAll();
                if (selected.Count == assets.Count) { assets.Clear(); break; }
                int next = i;
                for (int index = assets.Count - 1; index >= 0; index--)
                    if (selected.Contains(assets[index])) { assets.RemoveAt(index); next = index; }
                Files.SelectedIndex = Math.Min(next, assets.Count - 1);
                Files.ScrollIntoView(Files.SelectedItem);
                break;
            case "3": assets.Clear(); break;
        }
    }
    void Browse(object s, RoutedEventArgs e)
    {
        var box = (TextBox)FindName((string)((Button)s).Tag);
        if (box == Output)
        {
            var d = new OpenFolderDialog(); if (d.ShowDialog() == true) Output.Text = d.FolderName;
        }
        else
        {
            var d = new OpenFileDialog { Filter = box == External ? SubtitleFilter + "|所有文件|*.*" : "所有文件|*.*" };
            if (d.ShowDialog() == true) box.Text = d.FileName;
        }
    }
    string Rule(bool audio)
    {
        var selector = audio ? AudioRule : SubRule;
        return TrackRule(audio, selector.SelectedIndex, CheckedIds(audio ? AudioTracks : SubTracks));
    }

    static string TrackRule(bool audio, int index, int[] tracks)
    {
        if (index < 5) return new[] { audio ? "first" : "", "all", audio ? "" : "first", "@chi|zho|zh|Chinese|Mandarin|中文|简体|繁体|国语|普通话", "@eng|en|English|英文|英语" }[index];
        if (tracks.Length == 0) throw new ArgumentException("按流编号模式请勾选轨道，或更换选择规则。");
        return string.Join(",", tracks);
    }

    List<Asset> JobInputs()
    {
        return assets.Where(a => a.Included).ToList();
    }

    async void Enqueue(object sender, RoutedEventArgs e) => await EnqueueVideo(sender == StartButton);

    void SubmissionBlocked(string reason, Asset? asset = null)
    {
        if (closing || lifetime.IsCancellationRequested) return;
        ClearAdded();
        Status.Text = asset == null ? reason : $"{asset.Name} · {reason}";
        string message = asset == null ? reason : $"{asset.Name}\n{reason}";
        PromptDialog.Notice(this, "任务未加入队列", message);
    }

    const string PageMismatch = "当前页面与任务类型不一致，请重新选择左侧功能，确认设置后再提交。";

    async Task EnqueueVideo(bool start, IReadOnlyDictionary<Asset, string>? subtitles = null, bool captions = false)
    {
        try
        {
            if (checkingCopies || closing) return;
            var page = CurrentPage;
            if (!IsCurrentEditor(page) || captions != editingCaptions || page.Existing != (subtitles != null))
            {
                SubmissionBlocked(PageMismatch);
                return;
            }
            if (assets.Count == 0) { SubmissionBlocked("请先添加视频。"); return; }
            var inputs = JobInputs();
            if (inputs.Count == 0) { Status.Text = "请先勾选要处理的视频。"; return; }
            if (previewAsset?.Included == true)
            {
                if (mode == Mode.Split && !ValidateSliceInput()) { SubmissionBlocked(SliceError.Text, previewAsset); return; }
                if (mode == Mode.Trim && !CheckCropBatch()) { SubmissionBlocked(Status.Text); return; }
                if (!editingCaptions && !IsHls && Fast.IsChecked == true && !Fast.IsEnabled) { SubmissionBlocked(CopyStatus.Text, previewAsset); return; }
            }
            if (importsActive > 0) { Status.Text = "正在检测素材，请等待导入完成。"; return; }
            if (!Path.IsPathFullyQualified(Output.Text)) throw new ArgumentException("请选择完整的输出路径。");
            if (Grouped && (inputs.Count < 2 || editorLayout != Layout.Join && inputs.Count != (editorLayout == Layout.Grid ? 4 : 2)))
                throw new ArgumentException(LayoutLabel.Text);
            SaveEditor();
            var options = inputs.Select(EditorOptions).ToArray();
            if (!Grouped && options.Length > 1 && SettingsDiffer(inputs, options))
            {
                int current = inputs.IndexOf(previewAsset!);
                int source = Math.Max(0, current);
                var dialog = PromptDialog.Batch(inputs.Count, inputs[source].Name, inputs[source].Path,
                    inputs.Count == assets.Count, start ? page.StartLabel : "加入队列");
                dialog.Owner = this;
                if (dialog.ShowDialog() != true || closing) return;
                if (!IsCurrentEditor(page)) { SubmissionBlocked(PageMismatch); return; }
                if (dialog.UseShared.IsChecked == true) options = SharedOptions(inputs, inputs[source], options[source]);
            }
            var pending = new List<Job>();
            for (int i = 0; i < inputs.Count; i++)
            {
                var asset = inputs[i];
                try
                {
                    pending.Add(PrepareJob(asset, inputs, options[i], subtitles));
                    if (Grouped) break;
                }
                catch (ArgumentException ex)
                {
                    var failed = Grouped ? null : asset;
                    string hint = failed == null || inputs.Count == 1 ? ex.Message : $"{asset.Name} · {ex.Message}";
                    if (BurningExisting)
                    {
                        SubtitleScope.Text = hint;
                        ShowIt(SubtitleScope, true);
                        CaptionScroll.ScrollToTop();
                    }
                    else RateHint.Text = hint;
                    SubmissionBlocked(ex.Message, failed);
                    return;
                }
            }
            // Only number repeated custom names. Distinct per-video names stay intact.
            var repeated = pending.Where((j,i) => j.OutputName.Length > 0 && !string.IsNullOrWhiteSpace(options[i].Name))
                .GroupBy(j => j.OutputName, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pending.Count; i++)
                if (repeated.Contains(pending[i].OutputName) && !string.IsNullOrWhiteSpace(options[i].Name))
                {
                    var name = $"{pending[i].OutputName}_{i+1:D3}";
                    if (name.Length > 230)
                    {
                        SubmissionBlocked("自动编号后文件名过长，请缩短输出文件名。", inputs[i]);
                        return;
                    }
                    pending[i] = pending[i] with { OutputName = name };
                }
            if (await CheckPendingCopies(inputs, pending))
                SubmitJobs(pending.ToArray(), start, page);
            else SubmissionBlocked(Status.Text);
        }
        catch (ArgumentException ex) { SubmissionBlocked(ex.Message); }
        catch (Exception ex) { Error(ex); }
    }

    Job PrepareJob(Asset asset, IReadOnlyList<Asset> inputs, PageOptions p, IReadOnlyDictionary<Asset,string>? subtitles)
    {
        if (!File.Exists(asset.Path)) throw new ArgumentException("找不到源视频，请重新添加。");
        var captions = editingCaptions && !BurningExisting ? p.Speech : null;
        if (captions != null && !asset.Source.Audio.Skip(captions.Audio).Any())
            throw new ArgumentException("请重新选择识别音轨。");
        if (captions != null && captions.Output != CaptionOutput.Burn)
            return new Job { Files = [asset.Path], Output = Output.Text, Captions = captions };

        bool compose = mode == Mode.Compose, split = mode == Mode.Split, trim = mode == Mode.Trim;
        var layout = compose ? editorLayout : Layout.Join;
        bool fast = !editingCaptions && !compose && p.Fast;
        bool hls = split && p.SliceType == 0;
        var slice = hls ? (p.HlsFormat == 0 ? Slice.HlsTs : Slice.HlsMp4) : (Slice)p.SliceMode;
        string parameter = hls ? p.Seconds : p.Parameter;
        if (split) ValidateSlice(slice, parameter, asset.Source.Duration, error => throw new ArgumentException(error));
        if (trim && p.Crop.Length > 0)
        {
            if (fast) throw new ArgumentException("画面裁剪需要重新编码，请关闭无损复制。");
            CropArea.Parse(p.Crop,asset.Source.Video);
        }
        int percent = 25;
        if (layout is Layout.Pip or Layout.Watermark or Layout.Text &&
            (!int.TryParse(p.Percent, out percent) || percent is < 1 or > 100))
            throw new ArgumentException("相对大小应为 1 到 100。");
        string format = formats[fast ? p.CopyFormat : p.Format];
        string name = OutputStem(p.Name, format, split);
        Processor.CheckOutputName(name);
        string audio = editingCaptions ? "all" : layout == Layout.Audio ? "" : TrackRule(true,p.Audio,p.AudioIds);
        int target = fast ? 0 : targets[p.Target];
        int rate = 0;
        if (!fast && target == 0)
        {
            if (string.IsNullOrWhiteSpace(p.Rate))
            {
                if (p.Quality == AutoQuality) rate = Processor.SourceKbps(asset.Source, asset.Bytes);
            }
            else if (!int.TryParse(p.Rate, out rate) || rate is < 1 or > 1000000)
                throw new ArgumentException("视频码率请填写 1 到 1000000 的整数，或留空。");
        }
        else if (target > 0 && !split) rate = Estimate(asset, audio, p).Rate(target, format);

        var job = new Job
        {
            Files = Grouped ? inputs.Select(a=>a.Path).ToArray() : [asset.Path],
            Output = Output.Text, OutputName = name, Captions = captions,
            Mode = mode, Layout = layout, Slice = slice, Parameter = parameter, Prefix = p.Prefix.Trim(),
            Extra = compose ? p.Extra : "", EndClip = compose ? p.Tail : "", Position = p.Position, Percent = percent,
            Codec = codecs[p.Codec], Device = p.Device, Format = format,
            Fps = p.Fps == 0 ? 0 : int.Parse((string)Fps.Items[p.Fps]),
            Quality = p.Quality == AutoQuality ? 22 : QualityPresets.Levels[p.Quality],
            SplitSizePercent = split ? target : 0,
            Heights = [fast || p.Height == HeightLimit(asset, p) ? 0 : p.Height], LimitToSource = true, Bitrate = rate, Fast = fast, Fallback = p.Fallback,
            Encrypt = hls && slice == Slice.HlsTs && p.Encrypt,
            Start = trim ? TrimTime(p.Start) : 0, End = trim ? TrimTime(p.End) : 0, Crop = trim ? p.Crop : "",
            Audio = audio, Subs = compose || editingCaptions ? "" : TrackRule(false,p.Subs,p.SubIds),
            Burn = editingCaptions ? !BurningExisting : !compose && p.Burn, External = compose || editingCaptions ? "" : p.External
        };
        // Existing sidecars are attached only at submission. Applying parameters validates the encoder alone.
        if (subtitles != null) job = Processor.WithSubtitle(job, subtitles[asset], CaptionOutput.Burn);
        Processor.CheckJobInputs(job);
        if (Grouped)
        {
            foreach (var input in inputs)
            {
                if (!File.Exists(input.Path)) throw new ArgumentException($"找不到源视频 {input.Name}，请重新添加。");
                try { Processor.CheckContainer(job, input.Source); }
                catch (ArgumentException ex) { throw new ArgumentException($"{input.Name} · {ex.Message}", ex); }
            }
            int limit = Processor.CompositeHeightLimit(inputs.Select(a => a.Source.Video), layout);
            if (job.Heights.Any(h => h > limit)) throw new ArgumentException("合成分辨率超出素材范围，请重新选择。");
        }
        else Processor.CheckContainer(job, asset.Source);
        if (split)
            Processor.PlanSplit(asset.Source, asset.Bytes, slice, format, job.Heights, audio, job.Quality, rate, target, fast, false);
        return job;
    }

    void SubmitJobs(Job[] pending, bool start, TaskPage page)
    {
        // Check the entire batch after asynchronous probes, before any queue mutation.
        if (closing || lifetime.IsCancellationRequested) return;
        if (!IsCurrentEditor(page) || !pending.All(page.Matches))
        {
            SubmissionBlocked(PageMismatch);
            return;
        }
        var keys = ActiveJobKeys();
        var additions = pending.Where(item => keys.Add(JobKey(item))).ToArray();
        var byPath = new Dictionary<string, Asset>(StringComparer.Ordinal);
        foreach (var asset in assets) byPath.TryAdd(asset.Path, asset);
        foreach (var item in additions)
        {
            var entry = new Entry(item);
            if (item.Captions?.Output != CaptionOutput.Srt && item.Files.All(byPath.ContainsKey))
            {
                var primary = byPath[item.Files[0]];
                entry.ConvertAudio = item is { Mode: Mode.Split, Slice: Slice.HlsTs, Fast: true } &&
                    Processor.NeedsTsAudioConversion(primary.Source, item.Audio);
                entry.Sizes = VideoSizes.For(item, primary.Source.Video, item.Files.Select(path => byPath[path].Source.Video));
                entry.Rates = Processor.InitialRates(primary.Source, primary.Bytes);
            }
            queue.Add(entry);
        }
        // Extend a selected batch with new arrivals only. Older unrelated jobs stay parked.
        if (running || paused) queueScope?.UnionWith(additions.Select(JobKey));
        if (additions.Length > 0) SaveQueue();
        SaveSettings();
        int skipped = pending.Length - additions.Length;
        Status.Text = additions.Length == 0 ? "任务已在队列中，无需重复添加。" :
            $"已加入 {additions.Length} 项" + (skipped > 0 ? $"，已跳过 {skipped} 项重复任务" :
            $"   ·   {queue.Count(q => q.State == "等待中")} 项等待处理");
        if (page.Tab != CaptionTab) ConfirmAdded(additions.Length, skipped > 0 && start ? Status.Text : "");
        if (start)
        {
            var scope = pending.Select(JobKey).ToHashSet(StringComparer.Ordinal);
            Nav.SelectedIndex = QueueTab;
            RunQueue(scope);
        }
    }
    void SaveQueue()
    {
        store.Save("queue", queue);
        RefreshQueueBadge();
    }
    HashSet<string>? queueScope;
    bool InQueueScope(Entry entry) => queueScope == null || queueScope.Contains(JobKey(entry.Job));
    void StartQueue(object s, RoutedEventArgs e) => RunQueue(null);
    async void RunQueue(HashSet<string>? scope)
    {
        if (closing) return;
        if (!running && !paused) batchFailed = false;
        // An explicit start while paused selects a fresh batch. Resume passes the existing scope back.
        if (!running || paused || scope == null) queueScope = scope;
        else if (scope != queueScope) queueScope?.UnionWith(scope);
        paused = false; RefreshQueueBadge();
        if (running) return;
        running = true;
        declinedModels.Clear();
        bool notify = false;
        Entry? following = null;
        try
        {
            while (!closing && !paused && queue.FirstOrDefault(x => x.State == "等待中" && InQueueScope(x)) is Entry entry)
            {
                if (entry.Rates != null) entry.Rates = entry.Rates with { Target = 0, Average = 0 };
                entry.BeginProcessing(); entry.Refresh();
                try { SaveQueue(); }
                catch
                {
                    // No encoder has started. Leave the task available for another attempt.
                    entry.State = "等待中";
                    entry.Info = "保存队列失败，请检查磁盘空间和写入权限后重试";
                    entry.Refresh();
                    throw;
                }
                if (Tasks.SelectedItems.Count == 0 || (Tasks.SelectedItems.Count == 1 && Tasks.SelectedItem == following))
                    Tasks.SelectedItem = entry;
                following = entry;
                if (Tasks.SelectedItems.Count == 1 && Tasks.SelectedItem == entry) Tasks.ScrollIntoView(entry);
                using var token = new CancellationTokenSource(); current = token;
                var watch = Stopwatch.StartNew();
                var estimate = new TaskEstimate();
                string pipeline = "";
                try
                {
                    var outputs = await processor.RunTask(entry.Job, new Progress<Update>(u =>
                    {
                        if (entry.State != "处理中" || current != token) return;
                        if (u.Diagnostic.Length > 0) Log.Warning("{Status} {Detail}", u.Status, u.Diagnostic);
                        if (u.Pipeline.Length > 0 && pipeline != u.Pipeline)
                        {
                            pipeline = u.Pipeline;
                            Log.Information("视频处理路径 {Pipeline}", pipeline);
                        }
                        var elapsed = watch.Elapsed.TotalSeconds;
                        entry.ReportProgress(u, elapsed, estimate.Remaining(elapsed, u.Fraction));
                        entry.Refresh();
                    }), token.Token);
                    entry.Result = outputs[0];
                    entry.State = "已完成"; entry.Fraction = 1;
                    entry.Info = outputs.Length == 1 ? entry.Result :
                        $"共 {outputs.Length} 个视频 · {entry.Result}";
                    if (pipeline.Length > 0) entry.Info = pipeline + " · " + entry.Info;
                }
                catch (OperationCanceledException) { entry.State = closing ? "等待中" : "已取消"; entry.Info = "重新处理将从头开始"; entry.Fraction = 0; }
                catch (Exception ex) { batchFailed = true; entry.State = "失败"; entry.Info = ex.Message; Log.Error(ex, "任务失败 {Name}", entry.Name); }
                finally { current = null; entry.Refresh(); SaveQueue(); }
                notify = entry.State is "已完成" or "失败";
            }
            if (notify && !paused && !closing) NotifyBatch();
        }
        catch (Exception ex) { Error(ex); }
        finally
        {
            running = false;
            if (!paused) queueScope = null;
            RefreshQueueBadge();
            if (closing) Close();
        }
    }
    void Pause(object s, RoutedEventArgs e)
    {
        if (paused) { RunQueue(queueScope); return; }
        paused = true; RefreshQueueBadge();
    }
    void Cancel(object s, RoutedEventArgs e) => current?.Cancel();
    static bool CanRetry(Entry entry) => entry.State is "已完成" or "已取消" or "失败";
    void Retry(object s, RoutedEventArgs e)
    {
        var keys = ActiveJobKeys();
        var candidates = Tasks.SelectedItems.Cast<Entry>().Where(CanRetry).ToArray();
        var items = candidates.Where(entry => keys.Add(JobKey(entry.Job))).ToArray();
        if (items.Length < candidates.Length)
            ShowQueueNotice($"已跳过 {candidates.Length - items.Length} 项重复任务");
        if (items.Length == 0) return;
        foreach (var entry in items)
        {
            entry.State = "等待中"; entry.Fraction = 0; entry.Result = ""; entry.Info = entry.Job.Output; entry.Refresh();
        }
        SaveQueue();
        StartQueue(s, e);
    }
    void ClearQueue(object s, RoutedEventArgs e) =>
        ClearQueueIfConfirmed(count => {
            var dialog = PromptDialog.ClearTasks(count);
            dialog.Owner = this;
            return dialog.ShowDialog() == true;
        });

    void ClearQueueIfConfirmed(Func<int,bool> confirm)
    {
        if (running || queue.Count == 0 || queue.Any(item => item.State == "处理中")) return;
        if (!confirm(queue.Count)) return;
        queue.Clear();
        ClearAdded();
        SaveQueue();
    }

    void ClearDone(object s, RoutedEventArgs e)
    {
        foreach (var entry in queue.Where(x => x.State == "已完成").ToArray()) queue.Remove(entry); SaveQueue();
    }
    void RemoveTask(object s, RoutedEventArgs e)
    {
        var items = Tasks.SelectedItems.Cast<Entry>().Where(item => item.State != "处理中").ToArray();
        if (items.Length == 0) return;
        foreach (var item in items) queue.Remove(item);
        ClearAdded();
        SaveQueue();
    }
    Entry? ResultTarget(object sender, RoutedEventArgs e)
    {
        if (Tasks.SelectedItems.Count != 1 || Tasks.SelectedItem is not Entry entry) return null;
        if (sender == OpenButton) return entry;
        // ListBox also raises MouseDoubleClick over its scrollbar and empty viewport.
        if (sender != Tasks || e is not MouseButtonEventArgs
            { ChangedButton: MouseButton.Left, OriginalSource: DependencyObject hit }) return null;
        return ItemsControl.ContainerFromElement(Tasks, hit) is ListBoxItem row && row.Content == entry
            ? entry : null;
    }
    void OpenResult(object s, RoutedEventArgs e)
    {
        try
        {
            if (ResultTarget(s, e) is Entry entry)
            {
                string dir = entry.Result == "" ? entry.Job.Output : entry.Result;
                if (File.Exists(dir)) dir = Path.GetDirectoryName(dir)!;
                if (Directory.Exists(dir)) Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
        }
        catch (Exception ex) { Error(ex); }
    }
    void Error(Exception ex) { Log.Error(ex, "操作失败"); PromptDialog.Notice(this, "操作提示", ex.Message); }
}
