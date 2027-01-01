using System.ComponentModel;
using System.IO;
using System.Text.Json;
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
    public string Name => Job.Captions != null ? $"AI 字幕   ·   {Path.GetFileName(Job.Files[0])}" : $"{new[] { "转码", "切片", "裁剪", "合成" }[(int)Job.Mode]}   ·   {Path.GetFileName(Job.Files[0])}";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Settings
    {
        get
        {
            if (Job.Captions?.Output == CaptionOutput.Srt) return Parameters;
            var copy = Job.Fast || Job.Captions?.Output == CaptionOutput.Soft;
            string output = copy ? Resolution(0) : string.Join(" / ", Job.Heights.Select(Resolution));
            string quality = copy ? "输出沿用原片" : OutputQuality();
            string average = !copy && Job.Heights.Length == 1 && State is "处理中" or "已完成" ? Rates?.Average switch
            {
                > 0 => $"   ·   输出平均 {Rates.Average} kbps",
                0 when State == "处理中" => "   ·   输出平均 统计中…",
                _ => ""
            } : "";
            string source = Sizes is { SourceWidth: > 0, SourceHeight: > 0 } size
                ? $"{(Job.Mode == Mode.Compose ? "主视频" : "原片")}   {size.SourceWidth}×{size.SourceHeight}{SourceQuality(size)}\n" : "";
            return $"{Parameters}\n{source}输出   {output}   ·   {quality}{average}";
        }
    }

    public VideoRates? Rates { get; set; }
    public VideoSizes? Sizes { get; set; }

    string SourceQuality(VideoSizes size)
    {
        if (Rates is not { Source: > 0 } rates) return "   ·   视频码率未知";
        var level = QualityPresets.ReferenceLevel(size.SourceHeight, rates.Source);
        return $"   ·   参考画质 {level}   ·   {(rates.Estimated ? "约 " : "")}{rates.Source} kbps";
    }

    string Resolution(int height)
    {
        if (Sizes is not { OriginalWidth: > 0, OriginalHeight: > 0 } size)
            return height == 0 ? "原始" : $"{height}p";
        return height == 0 ? $"{size.OriginalWidth}×{size.OriginalHeight}（原始）" :
            $"{size.WidthAt(height)}×{height}（{height}p）";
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
            label = (label.Length > 0 ? label + "   ·   " : "") + $"参考画质 {level}";
        }
        return (label.Length > 0 ? label + "   ·   " : "") + $"目标 {target} kbps";
    }

    string Parameters
    {
        get
        {
            string prefix = Job.Burn && Job.External.Length > 0 ? "已有字幕烧录   ·   " : "";
            if (Job.Captions is { } opt)
            {
                var language = Processor.Languages.GetValueOrDefault(opt.Language,"自动识别");
                var text = opt.Text == CaptionText.Original ? "原文" :
                    Processor.TargetName(opt.Target) + (opt.Text == CaptionText.Bilingual ? "双语" : "");
                var model = opt.Recognition switch
                {
                    SpeechModel.Fusion => "智能融合",
                    SpeechModel.LargeV2 => "large-v2",
                    _ => "Turbo"
                };
                prefix = $"{model}   ·   {language} → {text}   ·   音轨 {opt.Audio+1}   ·   ";
                if (opt.Output != CaptionOutput.Burn) return prefix + (opt.Output == CaptionOutput.Soft ? "可开关字幕 MKV" : "SRT");
                prefix += "烧录 ";
            }
            bool hls = Job.Mode == Mode.Split && Job.Slice is Slice.HlsTs or Slice.HlsMp4;
            string format = hls ? "HLS" : Job.Format.ToUpperInvariant();
            if (Job.Fast) return hls ? "HLS   ·   原画直切" : $"{format}   ·   无损复制";
            return $"{prefix}{format}   ·   {Job.Codec.ToUpperInvariant()}";
        }
    }
    public string State { get; set; } = "等待中";
    string waitingHint = "";
    [System.Text.Json.Serialization.JsonIgnore]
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
