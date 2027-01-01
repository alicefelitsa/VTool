using VideoEngine;

namespace Studio;

internal static class QualityPresets
{
    public static readonly int[] Levels = [18, 20, 22, 25, 28];

    public static string Name(int quality) => quality switch
    {
        18 => "高画质", 20 => "较高画质", 22 => "标准", 25 => "均衡压缩",
        28 => "高压缩", _ => "画质"
    };

    // Display only. Interpolate within the same bitrate ladder used by the HLS presets.
    internal static string ReferenceLevel(int height, int kbps)
    {
        int upper = Processor.ExampleKbps(height, Levels[0]);
        if (kbps > upper) return $"≤{Levels[0]}";
        for (int i=1; i<Levels.Length; i++)
        {
            int lower = Processor.ExampleKbps(height, Levels[i]);
            if (kbps >= lower)
            {
                double ratio = (double)(upper-kbps)/(upper-lower);
                return $"{Math.Round(Levels[i-1] + ratio*(Levels[i]-Levels[i-1]))}";
            }
            upper = lower;
        }
        return $"≥{Levels[^1]}";
    }
}
