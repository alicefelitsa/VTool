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
    public string Settings => Rates is { } rates ? $"{Parameters}   ·   {RateText(rates)}" : Parameters;

    internal VideoRates? Rates { get; set; }
    string RateText(VideoRates rates)
    {
        string source = Job.Mode == Mode.Compose ? "主视频码率" : "原片视频码率";
        string original = rates.Source > 0 ? $"{(rates.Estimated ? "约 " : "")}{rates.Source} kbps" : "未知";
        if (Job.Fast || Job.Captions?.Output == CaptionOutput.Soft)
            return $"{source} {original}   ·   输出沿用原片";
        string target = rates.Target > 0 && (Job.Bitrate == 0 || Job.ScaleSourceRate)
            ? $"目标 {rates.Target} kbps   ·   " : "";
        string average = rates.Average switch { null => "不可用", 0 => "统计中…", _ => $"{rates.Average} kbps" };
        return $"{source} {original}   ·   {target}输出平均 {average}";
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
            string heights = string.Join(" / ", Job.Heights.Select(n => n == 0 ? "原始" : $"{n}p"));
            string quality = Job.SplitSizePercent > 0 ? $"合计约原片的 {Job.SplitSizePercent}%" :
                Job.ScaleSourceRate ? $"原片 {Job.Bitrate} kbps · 自动分档" :
                Job.Bitrate > 0 ? $"目标 {Job.Bitrate} kbps" : Job.Quality switch
            {
                18 => "高画质 18", 22 => "标准 22", 28 => "高压缩 28", 32 => "小体积 32", _ => $"画质 {Job.Quality}"
            };
            return $"{prefix}{format}   ·   {Job.Codec.ToUpperInvariant()}   ·   {heights}   ·   {quality}";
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
