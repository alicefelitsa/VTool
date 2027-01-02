using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using VideoEngine;

namespace Studio;

sealed class TaskEstimate
{
    double start, baseline, previous;

    public static string Duration(double seconds) =>
        $"{(long)seconds / 3600:00}:{(long)seconds / 60 % 60:00}:{(long)seconds % 60:00}";

    public string Remaining(double elapsed, double fraction)
    {
        // Skip setup and restart the estimate when a hardware attempt falls back to CPU.
        if (previous <= 0 || fraction < previous)
        {
            start = elapsed;
            baseline = fraction;
        }
        previous = fraction;
        if (fraction >= 1) return "正在收尾…";
        if (fraction <= baseline || elapsed - start < 1) return "正在估算剩余时间…";
        double seconds = (elapsed - start) * (1 - fraction) / (fraction - baseline);
        if (!double.IsFinite(seconds) || seconds >= long.MaxValue) return "正在估算剩余时间…";
        return $"预计剩余 {Duration(Math.Max(1, Math.Round(seconds)))}";
    }
}

public class Entry(Job job) : INotifyPropertyChanged
{
    public Job Job { get; } = job;
    public bool ConvertAudio { get; set; }
    bool ExistingBurn => Job.Mode == Mode.Encode && Job.Burn && Job.External.Length > 0 && Job.Captions == null;
    bool SubtitleOnly => Job.Captions?.Output == CaptionOutput.Srt;
    bool Copy => Job.Fast || Job.Captions?.Output == CaptionOutput.Soft;
    string Kind => Job.Captions != null ? "AI 字幕" : ExistingBurn ? "已有字幕烧录" :
        Job.Mode switch { Mode.Split => "切片", Mode.Trim => "裁剪", Mode.Compose => "合成", _ => "转码" };
    public string Name => $"{Kind}  ·  {Path.GetFileName(Job.Files[0])}";

    [JsonIgnore]
    public string Settings => $"{Parameters}\n{SourceText}{OutputText}";

    [JsonIgnore]
    public string SourceText
    {
        get
        {
            if (SubtitleOnly) return CaptionDetails;
            if (Sizes is not { SourceWidth: > 0, SourceHeight: > 0 } size) return "";
            string label = Job.Mode == Mode.Compose ? "主视频" : "原片";
            return $"{label} {size.SourceWidth}×{size.SourceHeight}{SourceQuality(size)}";
        }
    }

    [JsonIgnore]
    public string OutputText
    {
        get
        {
            if (SubtitleOnly) return "";
            string arrow = Sizes is { SourceWidth: > 0, SourceHeight: > 0 } ? "  →  " : "";
            if (Copy) return arrow + (ConvertAudio ? "视频沿用原片" : "输出沿用原片");
            string output = string.Join(" / ", Job.Heights.Select(Resolution));
            string average = Job.Heights.Length == 1 && State is "处理中" or "已完成" ? Rates?.Average switch
            {
                > 0 => $"  ·  平均 {Rates.Average} kbps",
                0 when State == "处理中" => "  ·  码率统计中…",
                _ => ""
            } : "";
            return $"{arrow}输出 {output}  ·  {OutputQuality()}{average}";
        }
    }

    public VideoRates? Rates { get; set; }
    public VideoSizes? Sizes { get; set; }

    string SourceQuality(VideoSizes size)
    {
        if (Rates is not { Source: > 0 } rates) return "  ·  码率未知";
        var level = QualityPresets.ReferenceLevel(size.SourceHeight, rates.Source);
        return $"  ·  参考画质 {level}  ·  {(rates.Estimated ? "约 " : "")}{rates.Source} kbps";
    }

    string Resolution(int height)
    {
        if (Sizes is not { OriginalWidth: > 0, OriginalHeight: > 0 } size)
            return height == 0 ? "原始" : $"{height}p";
        return height == 0 ? $"{size.OriginalWidth}×{size.OriginalHeight}" :
            $"{size.WidthAt(height)}×{height}";
    }

    string OutputQuality()
    {
        int target = Rates is { Target: > 0 } rates && Job.Heights.Length == 1 ? rates.Target : Job.Bitrate;
        string label = Job.SplitSizePercent > 0 ? $"合计约原片的 {Job.SplitSizePercent}%" :
            Job.ScaleSourceRate && Job.Heights.Length > 1 ? $"原片 {Job.Bitrate} kbps · 自动分档" :
            Job.Bitrate > 0 ? "" : $"{QualityPresets.Name(Job.Quality)} {Job.Quality}";
        if (target <= 0 || Job.ScaleSourceRate && Job.Heights.Length > 1) return label;
        if (Job.Heights is [var height] && Sizes is { OriginalHeight: > 0 } size &&
            (Job.Bitrate > 0 || Job.SplitSizePercent > 0))
        {
            var level = QualityPresets.ReferenceLevel(height == 0 ? size.OriginalHeight : height, target);
            label = (label.Length > 0 ? label + "  ·  " : "") + $"参考画质 {level}";
        }
        return (label.Length > 0 ? label + "  ·  " : "") + $"目标 {target} kbps";
    }

    string CaptionDetails
    {
        get
        {
            if (Job.Captions is not { } opt) return "";
            var language = Processor.Languages.GetValueOrDefault(opt.Language, "自动识别");
            var text = opt.Text == CaptionText.Original ? "原文" :
                Processor.TargetName(opt.Target) + (opt.Text == CaptionText.Bilingual ? "双语" : "");
            var model = opt.Recognition switch
            {
                SpeechModel.Fusion => "智能融合",
                SpeechModel.LargeV2 => "large-v2",
                _ => "Turbo"
            };
            return $"{model} · {language} → {text} · 音轨 {opt.Audio+1}";
        }
    }

    [JsonIgnore]
    public string Parameters
    {
        get
        {
            if (SubtitleOnly) return "SRT";
            if (Job.Captions?.Output == CaptionOutput.Soft) return $"MKV · 可开关字幕 · {CaptionDetails}";
            bool hls = Job.Mode == Mode.Split && Job.Slice is Slice.HlsTs or Slice.HlsMp4;
            string format = hls ? "HLS" : Job.Format.ToUpperInvariant();
            if (Job.Fast && hls) return ConvertAudio ? "HLS · 原画直切 · 特殊音轨转 AAC" : "HLS · 原画直切";
            if (Job.Fast) return $"{format} · 无损复制";
            string codec = Job.Codec switch { "h264" => "H.264", "hevc" => "HEVC", _ => Job.Codec.ToUpperInvariant() };
            string burn = Job.Captions != null ? $" · 烧录 · {CaptionDetails}" :
                Job.Burn && !ExistingBurn ? " · 字幕烧录" : "";
            return $"{format} · {codec}{burn}";
        }
    }

    [JsonIgnore] public string Activity { get; private set; } = "";
    [JsonIgnore] public string Timing { get; private set; } = "";
    [JsonIgnore] public string Notice => State == "失败" || State == "等待中" && Info != Job.Output ? Info : "";

    internal void BeginProcessing()
    {
        State = "处理中";
        Fraction = 0;
        Activity = Info = "正在准备";
        Timing = "";
    }

    internal void ReportProgress(Update update, double elapsed, string remaining)
    {
        Fraction = update.Fraction;
        if (update.Rates != null) Rates = update.Rates;
        if (update.Sizes != null) Sizes = update.Sizes;
        if (update.ConvertAudio is bool convert) ConvertAudio = convert;
        string stage = update.Device switch
        {
            "cpu" => "CPU",
            "qsv" => update.Adapter.Length == 0 ? "Intel QSV" :
                update.Adapter.Replace("(R)", "").Replace("(TM)", "").Replace("UHD Graphics ", "UHD ") + " · QSV",
            "nvenc" => "NVIDIA NVENC",
            "amf" => "AMD AMF",
            "copy" => ConvertAudio ? "视频直切 · 音频转 AAC" : "直接复制",
            _ => update.Status
        };
        if (update.Variant.Length > 0) stage += " · " + update.Variant;
        if (update.Speed is not ("" or "N/A")) stage += "  ·  " + update.Speed;
        Activity = stage;
        string used = TaskEstimate.Duration(elapsed);
        Timing = $"已用 {used}    {remaining.Replace("预计剩余", "剩余")}";
        Info = $"{Fraction:P1}    {update.Status}    已用 {used}    {remaining}";
    }

    public string State { get; set; } = "等待中";
    string waitingHint = "";
    [JsonIgnore]
    public string StateLabel => State == "等待中" && waitingHint.Length > 0 ? $"{State} · {waitingHint}" : State;
    internal void SetWaitingHint(string value)
    {
        if (waitingHint == value) return;
        waitingHint = value;
        PropertyChanged?.Invoke(this, new(nameof(StateLabel)));
    }
    public string Info { get; set; } = job.Output;
    public double Fraction { get; set; }
    public string Result { get; set; } = "";
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new(null));
}

sealed class Storage : IDisposable
{
    public static readonly string Home = Directory.CreateDirectory(Environment.GetEnvironmentVariable("VTOOL_STATE_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTool")).FullName;
    readonly SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Home, "state.db") }.ToString());
    public Storage()
    {
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS settings (k TEXT PRIMARY KEY, data TEXT NOT NULL)";
        cmd.ExecuteNonQuery();
    }
    public void Save(string key, object obj)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO settings VALUES ($k,$value)";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$value", JsonSerializer.Serialize(obj));
        cmd.ExecuteNonQuery();
    }
    public T? Load<T>(string key)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM settings WHERE k=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() is string value ? JsonSerializer.Deserialize<T>(value) : default;
    }
    public void Dispose() => db.Dispose();
}
