using System.IO;
using System.Text.Json;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    static string PathKey(string path)
    {
        if (path.Length == 0) return "";
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant(); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            // A stale path in a restored job must not block unrelated imports.
            return path;
        }
    }

    // Compare a projection only. Keep the actual job, including original spelling and order, intact.
    static string JobKey(Job job)
    {
        bool split = job.Mode == Mode.Split, trim = job.Mode == Mode.Trim;
        bool hls = split && job.Slice is Slice.HlsTs or Slice.HlsMp4;
        var layout = job.Mode == Mode.Compose ? job.Layout : Layout.Join;
        bool overlay = layout is Layout.Pip or Layout.Watermark or Layout.Text;
        return JsonSerializer.Serialize(job with
        {
            Files = job.Files.Select(PathKey).ToArray(),
            Output = PathKey(job.Output),
            OutputName = split ? "" : job.OutputName.ToUpperInvariant(),
            External = PathKey(job.External),
            Heights = job.Heights.Distinct().Order().ToArray(),
            Format = hls ? "" : job.Format,
            Quality = job.Fast || job.SplitSizePercent > 0 || job.Bitrate > 0 ? 0 : job.Quality,
            Bitrate = job.Fast ? 0 : job.Bitrate,
            Device = job.Fast ? "" : job.Device,
            Fallback = !job.Fast && job.Fallback,
            Codec = job.Fast ? "" : job.Codec,
            Fps = job.Fast ? 0 : job.Fps,
            Crop = trim ? job.Crop.Replace('，', ',').Trim() : "",
            Start = trim ? job.Start : 0,
            End = trim ? job.End : 0,
            Slice = split ? job.Slice : default,
            Prefix = split ? job.Prefix : "",
            Parameter = split && job.Slice != Slice.Chapter ? job.Parameter.Trim() : "",
            Layout = layout,
            Extra = layout switch
            {
                Layout.Text => job.Extra,
                Layout.Intro or Layout.Pip or Layout.Watermark or Layout.Audio => PathKey(job.Extra),
                _ => ""
            },
            EndClip = layout == Layout.Intro ? PathKey(job.EndClip) : "",
            Position = overlay ? job.Position : 0,
            Percent = overlay ? job.Percent : 0
        });
    }

    HashSet<string> ActiveJobKeys() => queue.Where(x => x.State is "等待中" or "处理中")
        .Select(x => JobKey(x.Job)).ToHashSet(StringComparer.Ordinal);
}
