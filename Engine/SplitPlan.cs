namespace VideoEngine;

public partial class Processor
{
    const int HlsAudioKbps = 160;
    public sealed record SplitVariant(int Height, int Kbps, double MB);
    public sealed record SplitPlan(SplitVariant[] Variants, double SharedAudioMB, double PeakAudioKbps)
    {
        public double TotalMB => Variants.Sum(x => x.MB) + SharedAudioMB;
    }

    public static void CheckHlsCopy(Source source, string audio, bool burn)
    {
        string file = Path.GetFileName(source.Path);
        Check(!burn, "直切无法烧录字幕，请取消烧录或关闭直切。");
        Check(source.Video is { Codec: "h264", PixelFormat: "yuv420p" or "yuvj420p", Rotated: false },
            $"{file} 不支持直切，请使用无旋转的 H.264 8 位 4:2:0 视频或关闭直切。");
        foreach (var track in SelectTracks(source.Audio, audio))
            Check(track is { Codec: "aac", Profile: "LC" },
                $"{file} 音轨 #{track.Index} 不是 AAC-LC，请更换音轨、选择无音轨或关闭直切。");
    }

    // A percentage covers the whole set, including one shared audio group for HLS.
    public static SplitPlan PlanSplit(Source source, long bytes, Slice slice, string format, int[] heights,
        string audio, int quality, int bitrate, int percent, bool copy)
    {
        bool hls = slice is Slice.HlsTs or Slice.HlsMp4;
        double efficiency = (hls ? slice == Slice.HlsTs : format == "ts") ? .90 : .97;
        double seconds = source.Duration;
        Check(seconds > 0 && double.IsFinite(seconds), "无法获取原片时长。");
        Check(heights.Length > 0, "请至少选择一种输出清晰度。");
        var tracks = SelectTracks(source.Audio, audio);
        double MB(double kbps) => kbps * seconds * 1000 / 8 / 1048576 / efficiency;
        double AudioRate(Track t) => copy && t.Kbps > 0 ? t.Kbps : hls ? HlsAudioKbps : AudioKbps;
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

        int Weight(int height) => (height == 0 ? source.Video.Height : height) switch
        {
            <= 240 => 400, <= 360 => 800, <= 480 => 1200, <= 720 => 2800, <= 1080 => 5200,
            <= 1440 => 9500, <= 2160 => 19000, _ => 38000
        };
        var sizes = heights.Distinct().ToArray();
        double weights = sizes.Sum(Weight);
        double videoBudget = totalRate * percent / 100 * efficiency - sound * (hls ? 1 : sizes.Length);
        double factor = quality switch { 18 => 1.5, 28 => .65, 32 => .45, _ => 1 };
        SplitVariant Variant(int height)
        {
            // For ordinary constant-quality output these rates are estimates only.
            double rate = percent > 0 ? videoBudget * Weight(height) / weights :
                bitrate > 0 ? bitrate : Weight(height) * factor;
            Check(double.IsFinite(rate) && rate >= (percent > 0 ? 50 : 1) && rate <= 1000000,
                "目标码率超出范围，请提高输出比例或减少清晰度、音轨数量。");
            int kbps = (int)rate;
            return new(height, kbps, MB(kbps + (hls ? 0 : sound)));
        }
        return new(sizes.Select(Variant).ToArray(), shared, peak);
    }
}
