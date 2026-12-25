using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace VideoEngine;

public record Track(int Index, string Type, string Language, string Name, string Codec, int Width, int Height)
{
    public override string ToString() => $"#{Index}   {Language}   {Name}   {Codec}";
}
public record Source(string Path, double Duration, Track[] Tracks, double[] Chapters)
{
    public Track Video => Tracks.First(t => t.Type == "video");
    public IEnumerable<Track> Audio => Tracks.Where(t => t.Type == "audio");
    public IEnumerable<Track> Subs => Tracks.Where(t => t.Type == "subtitle");
}
public enum Mode { Encode, Split, Trim, Compose }
public enum Layout { Join, Intro, Pip, Watermark, Horizontal, Vertical, Grid, Audio, Text }
public enum Slice { Duration, Count, Times, Size, Chapter, HlsTs, HlsMp4 }
public record Job
{
    public required string[] Files { get; init; }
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
    public int Quality { get; init; } = 22;
    public int Bitrate { get; init; }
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
public record Update(double Fraction, string Status);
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
    static async Task<string> Execute(string tool, IEnumerable<string> args, CancellationToken token, string? dir = null, Action<string>? report = null)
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
        var errors = p.StandardError.ReadToEndAsync();
        string result = "";
        if (report == null) result = await p.StandardOutput.ReadToEndAsync();
        else while (await p.StandardOutput.ReadLineAsync() is string line) report(line);
        await p.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        string err = await errors;
        if (p.ExitCode != 0) throw new IOException(err.Length > 2000 ? err[..2000] : err.Length == 0 ? tool + " 退出码 " + p.ExitCode : err);
        return result;
    }
    public Task<Source> Inspect(string file, CancellationToken ct = default) => Inspect(file, ct, false);
    static async Task<Source> Inspect(string file, CancellationToken ct, bool generatedEncrypted)
    {
        var output = await Execute("ffprobe", ["-v", "error", .. (generatedEncrypted ? new[] { "-allowed_extensions", "m3u8,ts,bin" } : Array.Empty<string>()), "-show_streams", "-show_chapters", "-show_format", "-of", "json", "-i", Path.GetFullPath(file)], ct);
        using var doc = JsonDocument.Parse(output);
        static string Get(JsonElement e, string key, string fallback = "") => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var x) ? x.ToString() : fallback;
        var root = doc.RootElement;
        var tracks = new List<Track>();
        foreach (var t in root.GetProperty("streams").EnumerateArray())
        {
            if (t.TryGetProperty("disposition", out var d) && Get(d, "attached_pic") == "1") continue;
            t.TryGetProperty("tags", out var tags);
            tracks.Add(new(t.GetProperty("index").GetInt32(), Get(t, "codec_type"), Get(tags, "language", "und"), Get(tags, "title"), Get(t, "codec_name"), int.Parse(Get(t, "width", "0")), int.Parse(Get(t, "height", "0"))));
        }
        double.TryParse(Get(root.GetProperty("format"), "duration"), Inv, out double duration);
        return new(Path.GetFullPath(file), duration, tracks.ToArray(), root.GetProperty("chapters").EnumerateArray().Select(c => Parse(Get(c, "start_time"))).Where(n => n > 0).ToArray());
    }

    static string Encoder(string codec, string device) => device == "cpu" ? codec switch { "hevc" => "libx265", "av1" => "libsvtav1", _ => "libx264" } : codec + "_" + device;
    public static async Task<bool> Supports(string codec, string device)
    {
        using var timeout = new CancellationTokenSource(12000);
        try
        {
            await Execute("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "color=s=320x240", "-frames:v", "2", "-c:v", Encoder(codec, device), "-f", "null", "-"], timeout.Token);
            return true;
        }
        catch { return false; }
    }

    static Track[] SelectTracks(IEnumerable<Track> source, string rule)
    {
        var all = source.ToArray();
        if (rule == "all") return all;
        if (rule == "first") return all.Take(1).ToArray();
        if (rule == "") return [];
        var selected = all.Where(t => rule.Split(',').Contains(t.Index.ToString()) ||
            (rule.StartsWith('@') && rule[1..].Split('|').Any(s => t.Language.Equals(s, StringComparison.OrdinalIgnoreCase) || t.Name.Contains(s, StringComparison.OrdinalIgnoreCase)))).ToArray();
        Check(selected.Length > 0 && (rule.StartsWith('@') || selected.Length == rule.Split(',').Length), "没有匹配的音轨或字幕，请检查轨道选择。");
        return selected;
    }

    public async Task<string> Run(Job job, IProgress<Update>? progress = null, CancellationToken ct = default)
    {
        Check(job.Files.Length > 0, "请添加视频");
        Check(job.Heights.Length > 0 && job.Heights.All(h => h >= 0 && h <= 8192 && h % 2 == 0), "请设置有效的偶数分辨率");
        Check(job.Format is "mp4" or "mkv" or "mov" or "ts", "格式无效");
        var source = await Inspect(job.Files[0], ct);
        Check(source.Tracks.Any(t => t.Type == "video"), "未找到视频流");
        string device = job.Device;
        if (job.Fast) device = "cpu";
        if (device == "auto")
        {
            device = "cpu";
            foreach (string candidate in new[] { "nvenc", "qsv", "amf" })
            {
                ct.ThrowIfCancellationRequested();
                if (await Supports(job.Codec, candidate)) { device = candidate; break; }
            }
        }
        var parent = Directory.CreateDirectory(job.Output).FullName;
        string name = Path.GetFileNameWithoutExtension(source.Path) + "_" + job.Mode + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];
        string dir = Directory.CreateDirectory(Path.Combine(parent, "." + name + ".partial")).FullName;
        try
        {
            try { await Render(job, source, device, dir, progress, ct); }
            catch (IOException) when (device != "cpu" && job.Fallback && !ct.IsCancellationRequested)
            {
                progress?.Report(new(0, "硬件处理失败，切换 CPU"));
                Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                await Render(job, source, "cpu", dir, progress, ct);
            }
            ct.ThrowIfCancellationRequested();
            Directory.Move(dir, Path.Combine(parent, name));
            return Path.Combine(parent, name);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
