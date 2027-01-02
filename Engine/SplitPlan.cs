namespace VideoEngine;

public partial class Processor
{
    const int HlsAudioKbps = 160;
    // The TS muxer writes an AAC program config only at stream start. A player
    // opening a later ADTS segment must be able to use its channel field alone.
    internal static string? StandardLayout(int channels) => channels switch
    {
        1 => "mono", 2 => "stereo", 3 => "3.0", 4 => "4.0",
        5 => "5.0", 6 => "5.1", 8 => "7.1", _ => null
    };
    static int CompatibleKbps(Track track) => Math.Max(HlsAudioKbps, 64 * track.Channels);
    public static bool NeedsTsAudioConversion(Source source, string audio) =>
        SelectTracks(source.Audio, audio).Any(t => t.UsesAacPce);

    // A rounded EXTINF sum can land just after the first keyframe DTS. Some
    // demuxers then discard that entire GOP on seek. Move interior boundaries
    // back once, not per segment. Keep total duration and all media PTS intact.
    internal static bool AlignSeekBoundaries(string[] lines)
    {
        const string tag = "#EXTINF:";
        const string target = "#EXT-X-TARGETDURATION:";
        const decimal margin = .001m;
        static bool IsDuration(string s) => s.StartsWith(tag, StringComparison.Ordinal);
        int first = Array.FindIndex(lines, IsDuration), last = Array.FindLastIndex(lines, IsDuration);
        if (first == last) return false;
        static decimal Duration(string line) => decimal.Parse(line.AsSpan(tag.Length, line.IndexOf(',') - tag.Length), Inv);
        decimal start = Duration(lines[first]), end = Duration(lines[last]) + margin;
        if (start <= margin) return false;
        lines[first] = tag + (start - margin).ToString("F6", Inv) + ",";
        lines[last] = tag + end.ToString("F6", Inv) + ",";
        int index = Array.FindIndex(lines, s => s.StartsWith(target, StringComparison.Ordinal));
        if (index >= 0 && decimal.Floor(end + .5m) > int.Parse(lines[index].AsSpan(target.Length), Inv))
            lines[index] = target + decimal.Ceiling(end).ToString(Inv);
        return true;
    }
    static int StandardKbps(int height) => height switch
    {
        <= 240 => 400, <= 360 => 800, <= 480 => 1200, <= 720 => 2800, <= 1080 => 5200,
        <= 1440 => 9500, <= 2160 => 19000, _ => 38000
    };

    // Keep the old 32 target for jobs already in the queue.
    public static int ExampleKbps(int height, int quality) =>
        (int)(StandardKbps(height) * (quality switch { 18 => 1.5, 20 => 1.25, 25 => .825, 28 => .65, 32 => .45, _ => 1 }));
    public sealed record SplitVariant(int Height, int Kbps, double MB);
    public sealed record SplitPlan(SplitVariant[] Variants, double SharedAudioMB, double PeakAudioKbps)
    {
        public double TotalMB => Variants.Sum(x => x.MB) + SharedAudioMB;
    }

    public static void CheckHlsCopy(Source source, string audio, bool burn, Slice slice = Slice.HlsTs)
    {
        if (HlsCopyIssue(source, audio, burn, slice) is string reason)
            throw new ArgumentException($"{Path.GetFileName(source.Path)} · {reason}");
    }

    public static string? HlsCopyIssue(Source source, string audio, bool burn, Slice slice = Slice.HlsTs)
    {
        if (burn) return "直切无法烧录字幕，请取消字幕烧录。";
        var video = source.Video;
        if (video.Codec != "h264") return $"视频编码为 {video.Codec.ToUpperInvariant()}，直切需要 H.264。";
        if (video.Rotated) return "视频带有旋转标记，无法直接切片。";
        if (video.PixelFormat is not ("yuv420p" or "yuvj420p")) return "直切需要 8 位 4:2:0 视频。";
        Track[] selected;
        try { selected = SelectTracks(source.Audio, audio); }
        catch (ArgumentException) { return "未找到匹配的音轨，请更换音轨选择规则。"; }
        foreach (var track in selected)
            if (track is not { Codec: "aac", Profile: "LC" })
                return $"音轨 #{track.Index} 不是 AAC-LC，请更换音轨或选择无音轨。";
            else if (slice == Slice.HlsTs && track.UsesAacPce && StandardLayout(track.Channels) == null)
                return $"音轨 #{track.Index} 无法安全转换为标准 TS 声道配置，请改用 fMP4 或更换音轨。";
        return null;
    }

    // A percentage covers the whole set, including one shared audio group for HLS.
    public static int SourceKbps(Source source, long bytes)
    {
        double rate = source.Video.Kbps;
        if (rate <= 0 && source.Duration > 0)
            rate = bytes * 8d / source.Duration / 1000 - source.Audio.Sum(t => t.Kbps > 0 ? t.Kbps : AudioKbps);
        Check(double.IsFinite(rate) && rate >= 1 && rate <= 1000000,
            "无法识别有效的原片视频码率，请手动填写或选择其他画质预设。");
        return (int)Math.Round(rate);
    }

    public static VideoRates InitialRates(Source source, long bytes)
    {
        try { return new(SourceKbps(source, bytes), source.Video.Kbps <= 0, 0, 0); }
        catch (ArgumentException) { return new(0, false, 0, 0); }
    }

    public static SplitPlan PlanSplit(Source source, long bytes, Slice slice, string format, int[] heights,
        string audio, int quality, int bitrate, int percent, bool copy, bool scaleSourceRate=false)
    {
        bool hls = slice is Slice.HlsTs or Slice.HlsMp4;
        double efficiency = (hls ? slice == Slice.HlsTs : format == "ts") ? .90 : .97;
        double seconds = source.Duration;
        Check(seconds > 0 && double.IsFinite(seconds), "无法获取原片时长。");
        Check(heights.Length > 0, "请至少选择一种输出分辨率。");
        var tracks = SelectTracks(source.Audio, audio);
        double MB(double kbps) => kbps * seconds * 1000 / 8 / 1048576 / efficiency;
        double AudioRate(Track t) => copy && slice == Slice.HlsTs && t.UsesAacPce ? CompatibleKbps(t) :
            copy && t.Kbps > 0 ? t.Kbps : hls ? HlsAudioKbps : AudioKbps;
        double sound = tracks.Sum(AudioRate);
        double totalRate = bytes * 8d / seconds / 1000;
        double shared = hls ? MB(sound) : 0;
        double peak = tracks.Select(AudioRate).DefaultIfEmpty().Max();
        if (copy)
        {
            double video = source.Video.Kbps > 0 ? source.Video.Kbps :
                Math.Max(1, totalRate - source.Audio.Sum(AudioRate));
            return new([new(0, (int)Math.Ceiling(video), MB(video + (hls ? 0 : sound)))], shared, peak);
        }

        int ActualHeight(int height) => height == 0 ? source.Video.Height : height;
        int Weight(int height) => StandardKbps(ActualHeight(height));
        var sizes = heights.Distinct().ToArray();
        double weights = sizes.Sum(Weight);
        double videoBudget = totalRate * percent / 100 * efficiency - sound * (hls ? 1 : sizes.Length);
        SplitVariant Variant(int height)
        {
            // For ordinary constant-quality output these rates are estimates only.
            double rate = percent > 0 ? videoBudget * Weight(height) / weights :
                scaleSourceRate && bitrate > 0 && sizes.Length > 1 ?
                    Math.Max(1, Math.Round(bitrate * Math.Min(1d, (double)ActualHeight(height) / source.Video.Height))) :
                bitrate > 0 ? bitrate : ExampleKbps(ActualHeight(height), quality);
            Check(double.IsFinite(rate) && rate >= (percent > 0 ? 50 : 1) && rate <= 1000000,
                "目标码率超出范围，请提高输出比例或减少分辨率档数或音轨数量。");
            int kbps = (int)rate;
            return new(height, kbps, MB(kbps + (hls ? 0 : sound)));
        }
        return new(sizes.Select(Variant).ToArray(), shared, peak);
    }
}
