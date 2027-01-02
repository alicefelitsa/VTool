namespace VideoEngine;

public partial class Processor
{
    internal sealed record Accelerator(string Device, string Frames, string Resize, string Init, string Name = "")
    {
        public static Accelerator? For(string encoder) => encoder switch
        {
            "nvenc" => new("cuda", "cuda", "scale_cuda", "cuda=gpu:0"),
            "qsv" => new("qsv", "qsv", "scale_qsv", "qsv=gpu"),
            "amf" => new("d3d11va", "d3d11", "scale_d3d11", "d3d11va=gpu:,vendor_id=0x1002"),
            _ => null
        };

        public string[] Setup => ["-init_hw_device", Init, "-filter_hw_device", "gpu"];
        public string[] Decode => ["-hwaccel", Device, "-hwaccel_device", "gpu", "-hwaccel_output_format", Frames];

        public string Scale(Track video, int height)
        {
            int width = (int)(((long)video.Width * height + video.Height) / (2 * video.Height)) * 2;
            // Keep the display aspect when the scaled width is rounded to an even number.
            return $"{Resize}={width}:{height}:format=nv12,setsar={video.Width * (long)height}/{video.Height * (long)width}:max=65535";
        }

        public static string Download(Track t) =>
            "hwdownload,format=" + (t.PixelFormat == "yuv420p10le" ? "p010le" : "nv12");

        public async Task<bool> CanDecode(Source source, CancellationToken ct)
        {
            var t = source.Video;
            if (t.Rotated || (t.Width | t.Height) % 2 != 0 ||
                t.PixelFormat is not ("yuv420p" or "yuv420p10le") ||
                t.Codec is not ("h264" or "hevc" or "av1" or "vp9" or "mpeg2video" or "vc1" or "mpeg4" or "vp8"))
                return false;

            // Require an actual hardware frame. Merely listing a decoder does not test the driver or profile.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await Execute("ffmpeg", ["-nostdin", "-v", "error", "-xerror", "-abort_on", "empty_output",
                    .. Setup, .. Decode, "-i", source.InputPath, "-map", "0:" + t.Index, "-frames:v", "1",
                    "-vf", Download(t), "-f", "null", "-"], timeout.Token);
                return true;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or OperationCanceledException or InvalidDataException)
            {
                return false;
            }
        }
    }

    static async Task<Accelerator?> FindQsv(string codec, CancellationToken ct)
    {
        var gpu = Accelerator.For("qsv")!;
        foreach (var card in Adapters.Intel(Adapters.List()))
        {
            var selected = gpu with { Init = $"qsv=gpu:hw,child_device={card.Index},child_device_type=d3d11va", Name = card.Name };
            if (await ProbeEncoder(codec, "qsv", selected.Setup, ct)) return selected;
        }
        return null;
    }

    enum Pipeline { Accelerated, CpuFilters, CpuInput }
    sealed class PipelineFailure(string message) : IOException(message);
}
