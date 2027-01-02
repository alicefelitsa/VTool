using System.Globalization;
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

    static CaptionOptions? EffectiveSpeech(CaptionOptions? speech)
    {
        if (speech == null) return null;
        if (speech.Text == CaptionText.Original) return speech with { Target = "", JapaneseModel = false };
        return speech.Target != "zh" || speech.Language is not ("ja" or "auto")
            ? speech with { JapaneseModel = false } : speech;
    }

    static string CropKey(string crop) => string.Join(",", crop.Split(',', '，').Select(s => s.Trim()));

    static string SliceKey(Slice slice, string parameter)
    {
        if (slice == Slice.Chapter) return "";
        if (slice == Slice.Count) return int.TryParse(parameter, out int count) ? count.ToString() : parameter.Trim();
        static string Seconds(string s)
        {
            var culture = CultureInfo.InvariantCulture;
            if (s.Contains(':') && TimeSpan.TryParse(s, culture, out var time)) return time.TotalSeconds.ToString(culture);
            return double.TryParse(s, NumberStyles.Float, culture, out var value) ? value.ToString(culture) : s.Trim();
        }
        return slice == Slice.Times ? string.Join(",", parameter.Split(',', '，').Select(Seconds)) : Seconds(parameter);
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
            Captions = EffectiveSpeech(job.Captions),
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
            Crop = trim ? CropKey(job.Crop) : "",
            Start = trim ? job.Start : 0,
            End = trim ? job.End : 0,
            Slice = split ? job.Slice : default,
            Prefix = split ? job.Prefix : "",
            Parameter = split ? SliceKey(job.Slice, job.Parameter) : "",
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
