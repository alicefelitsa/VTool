using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace VideoEngine;

public record Track(int Index, string Type, string Language, string Name, string Codec, int Width, int Height)
{
    public int Channels { get; init; }
    public bool UsesAacPce { get; init; }
    public string PixelFormat { get; init; } = "";
    public string Profile { get; init; } = "";
    public bool Rotated { get; init; }
    public double Kbps { get; init; }
    public double DisplayAspect { get; init; }
    public string FrameRate { get; init; } = "";
    public override string ToString() => $"#{Index}   {Language}   {Name}   {Codec}";
}
public record Source(string Path, double Duration, Track[] Tracks, double[] Chapters)
{
    // Keep the original path for identity, queue persistence and output naming.
    [System.Text.Json.Serialization.JsonIgnore]
    public string InputPath => RecoveredPath ?? Path;
    internal bool NeedsChannelMap => RecoveredPath != null && Audio.First().Channels == 6;
    internal string? RecoveredPath { get; init; }
    public Track Video => Tracks.First(t => t.Type == "video");
    public IEnumerable<Track> Audio => Tracks.Where(t => t.Type == "audio");
    public IEnumerable<Track> Subs => Tracks.Where(t => t.Type == "subtitle");
}
public enum Mode { Encode, Split, Trim, Compose }
public enum Layout { Join, Intro, Pip, Watermark, Horizontal, Vertical, Grid, Audio, Text }
public enum Slice { Duration, Count, Times, Size, Chapter, HlsTs, HlsMp4 }
public record Job
{
    public CaptionOptions? Captions { get; init; }
    public required string[] Files { get; init; }
    public string OutputName { get; init; } = "";
    public required string Output { get; init; }
    public Mode Mode { get; init; }
    public Layout Layout { get; init; }
    public Slice Slice { get; init; }
    public string Prefix { get; init; } = "part";
    public string Parameter { get; init; } = "6";
    public string Extra { get; init; } = "";
    public string EndClip { get; init; } = "";
    public string Device { get; init; } = "auto";
    public string Codec { get; init; } = "h264";
    public string Format { get; init; } = "mp4";
    public int[] Heights { get; init; } = [0];
    // Older queued jobs and engine callers retain their explicit scaling policy.
    public bool LimitToSource { get; init; }
    public int Quality { get; init; } = 22;
    public int SplitSizePercent { get; init; }
    public int Bitrate { get; init; }
    public bool ScaleSourceRate { get; init; }
    public int Fps { get; init; }
    public bool Encrypt { get; init; }
    public bool Fast { get; init; }
    public bool Fallback { get; init; } = true;
    public double Start { get; init; }
    public double End { get; init; }
    public string Crop { get; init; } = "";
    public string Audio { get; init; } = "first";
    public string Subs { get; init; } = "";
    public bool Burn { get; init; }
    public string External { get; init; } = "";
    public int Percent { get; init; } = 25;
    public int Position { get; init; } = 3;
}
public record VideoRates(int Source, bool Estimated, int Target, int? Average);
public record VideoSizes(int SourceWidth, int SourceHeight, int OriginalWidth, int OriginalHeight)
{
    // Scale from the unrounded input canvas, including side-by-side compositions.
    public int ScaleWidth { get; init; } = OriginalWidth;
    public int ScaleHeight { get; init; } = OriginalHeight;

    public int WidthAt(int height) => ScaleHeight > 0
        ? (int)(((long)ScaleWidth * height + ScaleHeight) / (2L * ScaleHeight)) * 2 : 0;

    public static VideoSizes For(Job job, Track primary, IEnumerable<Track> inputs)
    {
        var (w, h) = (primary.Width, primary.Height);
        if (job.Fast || job.Captions?.Output == CaptionOutput.Soft) return new(w, h, w, h);
        if (job.Mode == Mode.Compose && job.Layout is Layout.Join or Layout.Horizontal or Layout.Vertical or Layout.Grid)
        {
            int width = (w & ~1) * (job.Layout is Layout.Horizontal or Layout.Grid ? 2 : 1);
            int height = (h & ~1) * (job.Layout is Layout.Vertical or Layout.Grid ? 2 : 1);
            if (!job.LimitToSource) return new(w, h, width, height);
            var size = Processor.CompositeSize(inputs, job.Layout);
            return new(w, h, size.Width, size.Height) { ScaleWidth = width, ScaleHeight = height };
        }
        if (job.Mode == Mode.Trim && job.Crop != "")
        {
            var crop = CropArea.Parse(job.Crop, primary);
            return new(w, h, crop.Width, crop.Height);
        }
        return new(w, h, w & ~1, h & ~1) { ScaleWidth = w, ScaleHeight = h };
    }
}
public record Update(double Fraction, string Status)
{
    public bool? ConvertAudio { get; init; }
    public VideoSizes? Sizes { get; init; }
    public VideoRates? Rates { get; init; }
    public string Pipeline { get; init; } = "";
    public string Device { get; init; } = "";
    public string Adapter { get; init; } = "";
    public string Variant { get; init; } = "";
    public string Speed { get; init; } = "";
    public string Diagnostic { get; init; } = "";
}
public interface IProcessor
{
    Task<Source> Inspect(string file, CancellationToken ct = default);
    Task<string> Run(Job job, IProgress<Update>? progress = null, CancellationToken ct = default);
}

public partial class Processor : IProcessor
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string Num(double value) => value.ToString("0.######", Inv);
    static double Parse(string value) => double.Parse(value, Inv);
    static void Check(bool ok, string message)
    {
        if (!ok) throw new ArgumentException(message);
    }
    // Keep draining stderr even on very long corrupt inputs, without retaining megabytes of repeated messages.
    static async Task<string> ReadErrors(StreamReader stream, Action<string>? diagnostic)
    {
        var summary = new StringBuilder();
        if (diagnostic != null)
        {
            while (await stream.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                diagnostic(line);
                summary.AppendLine(line);
                if (summary.Length > 4096) summary.Remove(1536, summary.Length - 4096);
            }
            return summary.ToString();
        }
        var buffer = new char[2048];
        int n;
        while ((n = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            summary.Append(buffer, 0, n);
            if (summary.Length > 4096) summary.Remove(1536, summary.Length - 4096);
        }
        return summary.ToString();
    }
    sealed class EncoderFailure(string message) : IOException(message);
    static async Task<string> Execute(string tool, IEnumerable<string> args, CancellationToken token, string? dir = null, Action<string>? report = null, Action<string>? diagnostic = null)
    {
        token.ThrowIfCancellationRequested();
        string exe = Path.Combine(AppContext.BaseDirectory, tool + ".exe");
        var info = new ProcessStartInfo(File.Exists(exe) ? exe : tool)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = dir ?? AppContext.BaseDirectory
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info) ?? throw new IOException("无法启动 " + tool);
        using var registration = token.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
        var errors = ReadErrors(p.StandardError, diagnostic);
        string result = "";
        if (report == null) result = await p.StandardOutput.ReadToEndAsync();
        else while (await p.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line) report(line);
        await p.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        CheckExit(tool, p.ExitCode, await errors);
        return result;
    }

    internal static void CheckExit(string tool, int exitCode, string err)
    {
        if (exitCode != 0)
        {
            if (err.Length == 0) err = tool + " 退出码 " + exitCode;
            if (err.Split('\n').Any(s => s.TrimEnd().EndsWith("No space left on device", StringComparison.OrdinalIgnoreCase) ||
                s.TrimEnd().EndsWith("disk full", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("输出磁盘空间不足，请更换输出目录或释放空间。");
            if (err.Contains("corrupt input", StringComparison.OrdinalIgnoreCase) || err.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("文件损坏或数据不完整。\n" + err);
            if (tool == "ffmpeg" && new[] { "hwaccel", "hwdownload", "hwupload", "device creation", "device setup",
                "scale_qsv", "scale_cuda", "scale_d3d11", "hardware device", "cuda", "d3d11", "hardware frame" }
                .Any(term => err.Contains(term, StringComparison.OrdinalIgnoreCase)))
                throw new PipelineFailure(err);
            if (tool == "ffmpeg" && (err.Contains("encoder", StringComparison.OrdinalIgnoreCase) ||
                err.Contains("_qsv") || err.Contains("_amf") || err.Contains("_nvenc") || err.Contains("MFX")))
                throw new EncoderFailure(err);
            throw new IOException(err);
        }
    }
    public async Task<Source> Inspect(string file, CancellationToken ct = default)
    {
        try { return await Inspect(file, ct, false).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or InvalidDataException &&
            e.Message.Contains("decode_pce: Input buffer exhausted", StringComparison.Ordinal)
            && e.Message.Contains("[aac @", StringComparison.Ordinal) && Path.GetExtension(file).ToLowerInvariant() is ".mp4" or ".mov" or ".m4v")
        {
            return await RecoverAac(Path.GetFullPath(file), ct).ConfigureAwait(false);
        }
    }
    static async Task<Source> Inspect(string file, CancellationToken ct, bool generatedEncrypted)
    {
        string[] options = generatedEncrypted ? ["-allowed_extensions", "m3u8,ts,bin"] : [];
        var output = await Execute("ffprobe", ["-v", "error", .. options, "-show_streams", "-show_chapters", "-show_format", "-of", "json", "-i", Path.GetFullPath(file)], ct);
        using var doc = JsonDocument.Parse(output);
        static string Get(JsonElement e, string key, string fallback = "") => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var x) ? x.ToString() : fallback;
        var root = doc.RootElement;
        var tracks = new List<Track>();
        static string FrameRate(JsonElement stream)
        {
            foreach (var key in new[] { "avg_frame_rate", "r_frame_rate" })
                if (Get(stream,key).Split('/') is [var x, var y] &&
                    int.TryParse(x,out int n) && int.TryParse(y,out int d) &&
                    n > 0 && d > 0 && (double)n/d <= 1000) return $"{n}/{d}";
            return "";
        }
        foreach (var t in root.GetProperty("streams").EnumerateArray())
        {
            if (t.TryGetProperty("disposition", out var d) && Get(d, "attached_pic") == "1") continue;
            t.TryGetProperty("tags", out var tags);
            int width = int.Parse(Get(t, "width", "0")), height = int.Parse(Get(t, "height", "0"));
            double aspect = height > 0 ? (double)width / height : 0;
            if (Get(t, "display_aspect_ratio").Split(':') is [var x, var y] &&
                int.TryParse(x, out int dx) && dx > 0 && int.TryParse(y, out int dy) && dy > 0)
                aspect = (double)dx / dy;
            bool rotated = t.TryGetProperty("side_data_list", out var side) && side.EnumerateArray().Any(item =>
                int.TryParse(Get(item, "rotation"), out var rotation) && rotation % 360 != 0);
            if (t.TryGetProperty("side_data_list", out var data) && data.EnumerateArray().Any(d =>
                int.TryParse(Get(d, "rotation"), out var angle) && Math.Abs(angle % 180) == 90))
            {
                (width, height) = (height, width);
                if (aspect > 0) aspect = 1 / aspect;
            }
            int index = t.GetProperty("index").GetInt32();
            int.TryParse(Get(t, "extradata_size"), out int configBytes);
            bool pce = Get(t, "codec_name") == "aac" && Get(t, "profile") == "LC" &&
                (configBytes == 0 || configBytes >= 8) &&
                await ProbeProgramConfig(file, index, configBytes == 0, options, ct).ConfigureAwait(false);
            tracks.Add(new(index, Get(t, "codec_type"), Get(tags, "language", "und"), Get(tags, "title"), Get(t, "codec_name"), width, height) {
                Channels = int.TryParse(Get(t, "channels"), out var channels) ? channels : 0,
                UsesAacPce = pce,
                DisplayAspect = aspect, FrameRate = FrameRate(t), PixelFormat = Get(t, "pix_fmt"), Profile = Get(t, "profile"), Rotated = rotated,
                Kbps = long.TryParse(Get(t, "bit_rate"), out long bits) && bits > 0 ? bits / 1000d :
                    long.TryParse(Get(tags, "BPS", Get(tags, "BPS-eng")), out bits) && bits > 0 ? bits / 1000d : 0
            });
        }
        double.TryParse(Get(root.GetProperty("format"), "duration"), Inv, out double duration);
        return new(Path.GetFullPath(file), duration, tracks.ToArray(), root.GetProperty("chapters").EnumerateArray().Select(c => Parse(Get(c, "start_time"))).Where(n => n > 0).ToArray());
    }

    static string Encoder(string codec, string device) => device == "cpu" ? codec switch { "hevc" => "libx265", "av1" => "libsvtav1", _ => "libx264" } : codec + "_" + device;
    public static async Task<bool> Supports(string codec, string device)
    {
        if (device == "qsv" && await FindQsv(codec, default) != null) return true;
        return await ProbeEncoder(codec, device, [], default);
    }

    static async Task<bool> ProbeEncoder(string codec, string device, string[] setup, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            await Execute("ffmpeg", ["-v", "error", .. setup, "-f", "lavfi", "-i", "color=s=320x240", "-frames:v", "2", "-c:v", Encoder(codec, device), "-f", "null", "-"], timeout.Token);
            return true;
        }
        catch when (!ct.IsCancellationRequested) { return false; }
    }

    static Track[] SelectTracks(IEnumerable<Track> source, string rule)
    {
        var all = source.ToArray();
        if (rule == "all") return all;
        if (rule == "first") return all.Take(1).ToArray();
        if (rule == "") return [];
        var fields = rule.Split(',');
        var selected = all.Where(t => fields.Contains(t.Index.ToString()) ||
            (rule.StartsWith('@') && rule[1..].Split('|', StringSplitOptions.RemoveEmptyEntries).Any(s =>
                t.Language.Split('-', '_')[0].Equals(s, StringComparison.OrdinalIgnoreCase) ||
                (s.All(char.IsAsciiLetter)
                    ? t.Name.Split(' ', '-', '_', '[', ']', '(', ')', '/').Contains(s, StringComparer.OrdinalIgnoreCase)
                    : t.Name.Contains(s, StringComparison.OrdinalIgnoreCase))))).ToArray();
        Check(selected.Length > 0 && (rule.StartsWith('@') || selected.Length == rule.Split(',').Length), "没有匹配的音轨或字幕，请检查轨道选择。");
        return selected;
    }

    public const int AudioKbps = 192;
    public static int AudioCount(Source source, string rule) => SelectTracks(source.Audio, rule).Length;

    internal static bool IsWma(string codec) => codec is "wmav1" or "wmav2" or "wmapro" or "wmalossless" or "wmavoice";

    public static async Task ProbeCopy(Source source, string audio, string format, CancellationToken ct)
    {
        CheckContainer(new Job { Files=[source.Path], Output="", Fast=true, Audio=audio, Format=format }, source);
        string muxer = format switch { "mkv"=>"matroska", "ts"=>"mpegts", "mp4" or "mov"=>format, _=>throw new ArgumentException("未知封装格式") };
        List<string> args = ["-v","error","-nostdin","-y","-i",source.InputPath,"-t","0","-map","0:"+source.Video.Index];
        foreach(var track in SelectTracks(source.Audio,audio)) args.AddRange(["-map","0:"+track.Index]);
        // Exercise the actual muxer header without producing an output file.
        args.AddRange(["-c","copy","-f",muxer,OperatingSystem.IsWindows() ? "NUL" : "/dev/null"]);
        await Execute("ffmpeg",args,ct);
    }

    static void CheckMp4Copy(Source source, string audio)
    {
        var unsupported = new List<string>();
        if (source.Video.Codec is "wmv1" or "wmv2" or "wmv3")
            unsupported.Add(source.Video.Codec.ToUpperInvariant() + " 视频");
        foreach (var codec in SelectTracks(source.Audio, audio).Select(t => t.Codec).Distinct())
            if (IsWma(codec))
                unsupported.Add(codec.ToUpperInvariant() + " 音频");
        if (unsupported.Count > 0)
            throw new ArgumentException($"MP4 不支持直接复制{string.Join("、", unsupported)}。可改选 MKV 无损复制，或转码为 MP4。");
    }

    public static void CheckSubtitles(Source source, string rule, bool external, bool burn, string format)
    {
        var tracks = SelectTracks(source.Subs, rule);
        Check(!burn || tracks.Length + (external ? 1 : 0) == 1, "烧录需要且只能选择一条字幕");
        if (burn || format != "mkv")
            Check(!tracks.Any(t => t.Codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "xsub"),
                "图形字幕请封装到 MKV，或关闭字幕。");
    }

    public static int OutputHeightLimit(Track video, Mode mode, string crop)
    {
        int height = mode == Mode.Trim ? CropArea.Parse(crop, video).Height : video.Height;
        return height & ~1;
    }

    public static int CompositeHeightLimit(IEnumerable<Track> videos, Layout layout) =>
        CompositeSize(videos, layout).Height;

    public static (int Width, int Height) CompositeSize(IEnumerable<Track> videos, Layout layout)
    {
        var tracks = videos.ToArray();
        long w = tracks[0].Width & ~1, h = tracks[0].Height & ~1;
        if (layout == Layout.Horizontal) w *= 2;
        if (layout == Layout.Vertical) h *= 2;
        // Bound the assembled frame on both axes, retaining the first video's canvas ratio.
        int height = (int)Math.Min(tracks.Min(t => t.Height), (tracks.Min(t => t.Width) & ~1) * h / Math.Max(1, w)) & ~1;
        // FFmpeg scale=-2:H rounds the proportional width to the nearest even integer.
        int width = (int)((w * height + h) / Math.Max(1, 2 * h)) * 2;
        return (width, height);
    }

    public static void CheckContainer(Job job, Source source)
    {
        if (job.LimitToSource && !job.Fast)
        {
            int limit = OutputHeightLimit(source.Video, job.Mode, job.Crop);
            Check(job.Heights.All(h => h <= limit), "输出分辨率超出原片或裁剪范围，请重新选择。");
        }
        if (job.Mode == Mode.Trim)
        {
            double end = job.End == 0 ? source.Duration : job.End;
            Check(double.IsFinite(job.Start) && double.IsFinite(end) && job.Start >= 0 &&
                end > job.Start && end <= source.Duration + .1, $"请检查 {Path.GetFileName(source.Path)} 的起止时间。");
        }
        bool hls = job.Mode == Mode.Split && job.Slice is Slice.HlsMp4 or Slice.HlsTs;
        if (job.Mode == Mode.Split && job.Slice == Slice.Chapter)
            Check(source.Chapters.Length > 0, "视频没有可用章节，请改用其他切片方式。");
        if (job.Mode == Mode.Compose && job.Layout is Layout.Join or Layout.Intro)
        {
            if (source.Audio.Any()) Check(AudioCount(source, job.Audio) <= 1, "拼接仅支持每段一条音轨，请选择第一条或指定语言");
        }
        else if (job.Mode != Mode.Compose || job.Files.FirstOrDefault() == source.Path)
            AudioCount(source, job.Audio); // Multi-view output takes audio only from its first source.
        if (hls && job.Fast) CheckHlsCopy(source, job.Audio, job.Burn, job.Slice);
        Check(!job.Fast || !job.Burn, "烧录字幕需要转码，请关闭无损复制。");
        bool generated = job.Captions?.Output == CaptionOutput.Burn;
        CheckSubtitles(source, job.Subs, generated || job.External.Length > 0, job.Burn, hls ? "hls" : job.Format);
        bool softSubs = !job.Burn && (job.Subs.Length>0 || job.External.Length>0);
        if (hls)
        {
            Check(!job.Encrypt || !softSubs, "加密 HLS 请烧录字幕或关闭字幕，避免生成明文字幕。");
            return;
        }
        Check(!job.Fast || job.External == "" || job.Start == 0, "带外挂字幕从中间裁剪时请关闭无损复制");
        Check(job.Format != "ts" || !softSubs, "TS 直出请烧录字幕，保留可选字幕请改用 MKV");
        Check(job.Mode != Mode.Split || !softSubs, "普通分段请使用烧录字幕或关闭字幕");
        if (job.Fast && job.Format == "mp4") CheckMp4Copy(source, job.Audio);
        if (job.Fast && job.Format == "mov")
            Check(!SelectTracks(source.Audio,job.Audio).Any(t=>IsWma(t.Codec)),
                "MOV 无法可靠保留 WMA 音频，请改选 MKV 或转码。");
        string codec = job.Fast ? source.Video.Codec : job.Codec;
        Check(codec != "av1" || job.Format is "mkv" or "mp4",
            "AV1 视频请使用 MP4 或 MKV，MOV 与 TS 无法可靠封装此编码。");
        if (job.Format == "ts" && job.Fast)
        {
            Check(codec is "h264" or "hevc" or "mpeg2video" or "mpeg1video",
                "此视频流不支持无损封装到 TS，请改用 MKV 或重新编码。");
            // The TS muxer accepts unsupported tracks as private data, losing playable audio.
            foreach (var track in SelectTracks(source.Audio, job.Audio))
                Check(track.Codec is "aac" or "aac_latm" or "mp1" or "mp2" or "mp3" or "ac3" or "eac3" or "opus" or "dts" or "truehd" or "s302m",
                    $"TS 无法可靠保留 {track.Codec.ToUpperInvariant()} 音轨。请换音轨、改用 MKV 或转码。");
        }
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> preferred = new();

    public async Task<string> Run(Job job, IProgress<Update>? progress = null, CancellationToken ct = default)
        => job.Captions != null ? Path.GetDirectoryName((await RunTask(job,progress,ct))[0])! : (await RunCore(job, false, progress, ct))[0];

    // The existing engine API returns a dedicated directory. Desktop jobs need the actual file paths.
    public Task<string[]> RunTask(Job job, IProgress<Update>? progress = null, CancellationToken ct = default)
        => job.Captions is { } options ? GenerateCaptions(job, options, progress, ct) : RunCore(job, true, progress, ct);

    async Task<string[]> RunCore(Job job, bool direct, IProgress<Update>? progress, CancellationToken ct)
    {
        if (job.Mode != Mode.Split) CheckOutputName(job.OutputName);
        Check(job.Files.Length > 0, "请添加视频");
        Check(job.Heights.Length > 0 && job.Heights.All(h => h >= 0 && h <= 8192 && h % 2 == 0), "请设置有效的偶数分辨率");
        Check(job.Format is "mp4" or "mkv" or "mov" or "ts", "格式无效");
        var source = await Inspect(job.Files[0], ct);
        Check(source.Tracks.Any(t => t.Type == "video"), "未找到视频流");
        CheckContainer(job, source);
        Accelerator? selected = null;
        string device = job.Device;
        if (job.Fast) device = "cpu";
        if (device == "auto" && preferred.TryGetValue(job.Codec, out var cached)) device = cached;
        if (device == "auto")
        {
            device = "cpu";
            foreach (string candidate in new[] { "nvenc", "qsv", "amf" })
            {
                ct.ThrowIfCancellationRequested();
                if (candidate == "qsv") selected = await FindQsv(job.Codec, ct);
                if (selected != null || await ProbeEncoder(job.Codec, candidate, [], ct))
                {
                    device = candidate;
                    break;
                }
            }
        }
        Check(source.Duration > 0 && double.IsFinite(source.Duration), "视频时长无效");
        var parent = Directory.CreateDirectory(job.Output).FullName;
        string name = Path.GetFileNameWithoutExtension(source.Path) + "_" + job.Mode + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];
        string dir = Directory.CreateDirectory(Path.Combine(parent, $".vtool-{Guid.NewGuid():N}.partial")).FullName;
        try
        {
            try
            {
                if (device == "qsv") selected ??= await FindQsv(job.Codec, ct);
                var gpu = selected ?? Accelerator.For(device);
                var stage = Pipeline.Accelerated;
                while (true)
                {
                    try
                    {
                        await Render(job, source, device, dir, progress, ct, gpu, stage);
                        break;
                    }
                    catch (PipelineFailure ex) when (gpu != null && !ct.IsCancellationRequested)
                    {
                        stage++;
                        if (stage > Pipeline.CpuInput) gpu = null;
                        progress?.Report(new(0, "调整硬件处理路径，保留硬件编码") { Diagnostic = ex.Message });
                        Directory.Delete(dir, true);
                        Directory.CreateDirectory(dir);
                    }
                }
                if (device != "cpu" && job.Device == "auto") preferred[job.Codec] = device;
            }
            catch (IOException e) when ((e is EncoderFailure or PipelineFailure) && device != "cpu" && job.Fallback && !ct.IsCancellationRequested)
            {
                preferred.TryRemove(job.Codec, out _);
                progress?.Report(new(0, "硬件处理失败，切换 CPU") { Diagnostic = e.Message });
                Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                await Render(job, source, "cpu", dir, progress, ct);
            }
            ct.ThrowIfCancellationRequested();
            if (direct) return PublishOutputs(job, dir, parent, Path.GetFileNameWithoutExtension(source.Path), ct);
            Directory.Move(dir, Path.Combine(parent, name));
            return [Path.Combine(parent, name)];
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    public static string OperationName(Mode mode) => mode switch
    {
        Mode.Encode => "转码", Mode.Trim => "裁剪", Mode.Compose => "合成", _ => ""
    };

    public static void CheckOutputName(string name)
    {
        if (name.Length == 0) return;
        Check(name.Length <= 230 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
              name == name.Trim() && !name.EndsWith('.') &&
              !System.Text.RegularExpressions.Regex.IsMatch(name.Split('.')[0].TrimEnd().ToUpperInvariant(),
                  @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])$"),
              "输出文件名无效，请勿使用路径、保留名称或末尾句点。");
    }

    static string[] PublishOutputs(Job job, string dir, string parent, string stem, CancellationToken ct)
    {
        string Move(string path, string basename, string extension, bool folder)
        {
            for (int i = 0; ; i++)
            {
                ct.ThrowIfCancellationRequested();
                string suffix = i == 0 ? "" : $" ({i})";
                string dest = Path.Combine(parent, basename + suffix + extension);
                try
                {
                    if (folder) Directory.Move(path, dest);
                    else File.Move(path, dest);
                    return dest;
                }
                catch (IOException) when (File.Exists(dest) || Directory.Exists(dest)) { }
            }
        }

        bool split = job.Mode == Mode.Split;
        if (!split)
        {
            if (stem.Length > 230) stem = stem[..(char.IsHighSurrogate(stem[229]) ? 229 : 230)];
            stem = job.OutputName.Length > 0 ? job.OutputName : stem + "_" + OperationName(job.Mode);
        }
        if (split && job.Slice is Slice.HlsTs or Slice.HlsMp4)
            return [Move(dir, stem.TrimEnd(' ', '.') + "_HLS", "", true)];

        var files = Directory.GetFiles(dir, "*." + job.Format, SearchOption.AllDirectories).Order().ToArray();
        Check(files.Length > 0, "未找到输出视频。");
        var moved = new List<string>();
        try
        {
            foreach (string file in files)
            {
                string label = Path.GetFileNameWithoutExtension(file);
                string? variant = split ? Path.GetFileName(Path.GetDirectoryName(file)) : label;
                string basename = stem;
                if (split && Path.GetDirectoryName(file) == dir) variant = null;
                if (variant is not (null or "original")) basename += "_" + variant;
                if (split) basename += "_" + label;
                moved.Add(Move(file, basename, Path.GetExtension(file), false));
            }
            return moved.ToArray();
        }
        catch
        {
            for (int i = moved.Count - 1; i >= 0; i--) File.Move(moved[i], files[i]);
            throw;
        }
    }
}
