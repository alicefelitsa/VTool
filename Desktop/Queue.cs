using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using VideoEngine;

namespace Studio;

public class Entry(Job job) : INotifyPropertyChanged
{
    public Job Job { get; } = job;
    public string Name => $"{new[] { "转码", "切片", "裁剪", "合成" }[(int)Job.Mode]}   ·   {Path.GetFileName(Job.Files[0])}";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Settings
    {
        get
        {
            bool hls = Job.Mode == Mode.Split && Job.Slice is Slice.HlsTs or Slice.HlsMp4;
            string format = hls ? "HLS" : Job.Format.ToUpperInvariant();
            if (Job.Fast) return hls ? "HLS   ·   原画直切" : $"{format}   ·   无损复制";
            string heights = string.Join(" / ", Job.Heights.Select(n => n == 0 ? "原始" : $"{n}p"));
            string quality = Job.SplitSizePercent > 0 ? $"合计约原片的 {Job.SplitSizePercent}%" :
                Job.Bitrate > 0 ? $"{Job.Bitrate} kbps" : Job.Quality switch
            {
                18 => "高画质 18", 22 => "标准 22", 28 => "高压缩 28", 32 => "小体积 32", _ => $"画质 {Job.Quality}"
            };
            return $"{format}   ·   {Job.Codec.ToUpperInvariant()}   ·   {heights}   ·   {quality}";
        }
    }
    public string State { get; set; } = "等待中";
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
