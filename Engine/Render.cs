using System.Text;
using System.Security.Cryptography;
namespace VideoEngine;

public partial class Processor
{
    static double Seconds(string value)
    {
        var v = value.Contains(':') ? TimeSpan.Parse(value, Inv).TotalSeconds : Parse(value);
        Check(double.IsFinite(v) && v > 0, "时间或数量必须大于零");
        return v;
    }
    static double[] Points(Source src, Job job)
    {
        double[] values;
        if (job.Slice == Slice.Chapter) values = src.Chapters;
        else if (job.Slice == Slice.Times) values = job.Parameter.Replace('，', ',').Split(',').Select(Seconds).ToArray();
        else
        {
            double count = job.Slice == Slice.Count ? int.Parse(job.Parameter) : Math.Ceiling(new FileInfo(src.Path).Length / (Seconds(job.Parameter) * 1048576));
            if (job.Slice == Slice.Size && count == 1) return [];
            Check(count >= 2 && count <= 10000, "分段数需在 2 到 10000 之间");
            values = Enumerable.Range(1, (int)count - 1).Select(i => src.Duration * i / count).ToArray();
        }
        Check(values.Length > 0 && values.SequenceEqual(values.Distinct().Order()) && values.Last() < src.Duration, "没有有效切点，切点必须递增且小于总时长");
        return values;
    }

    // FFmpeg's progress bitrate includes audio and mux overhead, and is absent for HLS.
    // Count video packets before muxing, allowing for out-of-order B-frame timestamps.
    sealed class VideoMeter
    {
        long bytes, count;
        double first = double.PositiveInfinity, last = double.NegativeInfinity;

        public void Packet(ReadOnlySpan<char> data)
        {
            int split = data.IndexOf(' ');
            if (split < 1 || !int.TryParse(data[..split], out int size) || size <= 0 ||
                !double.TryParse(data[(split + 1)..], Inv, out double time) || !double.IsFinite(time)) return;
            bytes += size;
            count++;
            first = Math.Min(first, time);
            last = Math.Max(last, time);
        }

        public int Average => count < 2 || last - first < .5 ? 0 :
            (int)Math.Round(bytes * .008 / (last - first) * (count - 1) / count);
    }

    // Shared by desktop preflight and execution, including jobs restored from disk.
    public static void CheckJobInputs(Job j)
    {
        if (j.External != "") Check(File.Exists(j.External), "找不到外挂字幕文件，请重新选择。");
        if (j.Mode == Mode.Split)
        {
            Check(j.Prefix.Length is > 0 and <= 64 && j.Prefix.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'), "切片前缀仅可使用字母、数字、中文、短横线和下划线，最多 64 字");
            if (j.Slice is Slice.HlsTs or Slice.HlsMp4) Check(j.Codec == "h264", "HLS 请使用 H.264");
        }
        if (j.Mode != Mode.Compose) return;
        switch (j.Layout)
        {
            case Layout.Pip or Layout.Watermark or Layout.Audio:
                Check(File.Exists(j.Extra), "请选择叠加素材或音频");
                break;
            case Layout.Text:
                Check(!string.IsNullOrWhiteSpace(j.Extra), "请输入水印文字");
                break;
            case Layout.Intro:
                Check(j.Extra != "" || j.EndClip != "", "请至少选择一个片头或片尾视频。");
                Check(j.Extra == "" || File.Exists(j.Extra), "找不到片头视频，请重新选择。");
                Check(j.EndClip == "" || File.Exists(j.EndClip), "找不到片尾视频，请重新选择。");
                break;
        }
    }

    async Task Render(Job j, Source src, string dev, string dir, IProgress<Update>? progress, CancellationToken ct,
        Accelerator? gpu = null, Pipeline stage = Pipeline.Accelerated)
    {
        bool split = j.Mode == Mode.Split, trim = j.Mode == Mode.Trim, compose = j.Mode == Mode.Compose;
        bool hls = split && j.Slice is Slice.HlsTs or Slice.HlsMp4;
        bool join = compose && j.Layout is Layout.Join or Layout.Intro;
        bool mix = compose && j.Layout is Layout.Horizontal or Layout.Vertical or Layout.Grid;
        bool overlay = compose && j.Layout is Layout.Pip or Layout.Watermark;
        bool audioOnly = compose && j.Layout == Layout.Audio;
        bool text = compose && j.Layout == Layout.Text;
        bool mp4 = j.Slice == Slice.HlsMp4;
        CheckJobInputs(j);
        string pattern = j.Prefix + "_%05d.";
        Check(!j.Fast || (!compose && !j.Burn && (!trim || j.Crop == "")), "此操作需要重新编码，请关闭无损复制");
        var audio = join ? Array.Empty<Track>() : SelectTracks(src.Audio, j.Audio);
        var subs = SelectTracks(src.Subs, j.Subs);
        Check(!compose || subs.Length == 0 && j.External == "", "合成请先关闭字幕，完成后可重新封装");

        double start = trim ? j.Start : 0, end = trim && j.End > 0 ? j.End : src.Duration;
        double length = end - start;
        var sources = new List<Source> { src };
        if (join || mix)
        {
            var paths = j.Layout == Layout.Intro ? new[] { j.Extra, src.Path, j.EndClip }.Where(x => x != "").ToArray() : j.Files;
            Check(paths.Length >= 2 && (!mix || paths.Length == (j.Layout == Layout.Grid ? 4 : 2)), "请按合成模式添加正确数量的视频");
            sources.Clear();
            foreach (var file in paths) sources.Add(file == src.Path ? src : await Inspect(file, ct));
            length = join ? sources.Sum(s => s.Duration) : sources.Min(s => s.Duration);
        }
        Track?[] joinTracks = [];
        bool joinSound = false;
        if (join)
        {
            joinTracks = sources.Select(s =>
            {
                if (!s.Audio.Any() || j.Audio == "") return null;
                var selection = SelectTracks(s.Audio, j.Layout == Layout.Intro && s.Path != src.Path ? "first" : j.Audio);
                Check(selection.Length <= 1, "拼接仅支持每段一条音轨，请选择第一条或指定语言");
                return selection.FirstOrDefault();
            }).ToArray();
            joinSound = joinTracks.Any(t => t != null);
        }
        if (text)
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "label.txt"), j.Extra, ct);
        }
        string Esc(string path) => path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "'\\\\\\''");
        string burn = j.External != "" ? j.External : src.InputPath;
        string subtitleFilter = $"subtitles=filename='{Esc(burn)}'" + (j.External != "" ? "" : ":si=" + Array.IndexOf(src.Subs.ToArray(), subs.FirstOrDefault()));
        var heights = j.Fast ? [0] : j.Heights.Distinct().ToArray();
        var sizes = VideoSizes.For(j, src.Video, sources.Select(s => s.Video));
        int canvasLimit = 0;
        if (j.LimitToSource && (mix || j.Layout == Layout.Join && compose))
        {
            canvasLimit = sizes.OriginalHeight;
            Check(canvasLimit > 0 && heights.All(n => n <= canvasLimit), "合成分辨率超出素材范围，请重新选择。");
        }
        var plan = split ? PlanSplit(src, new FileInfo(src.Path).Length, j.Slice, j.Format, heights,
            j.Audio, j.Quality, j.Bitrate, j.SplitSizePercent, j.Fast, j.ScaleSourceRate) : null;
        double period = split && (hls || j.Slice == Slice.Duration) ? Seconds(j.Parameter) : 0;
        string points = split && period == 0 ? string.Join(",", Points(src, j).Select(Num)) : "";
        var master = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:" + (mp4 ? 7 : 3) + "\n");
        bool flatTs = hls && !mp4 && heights.Length == 1 && audio.Length <= 1
            && (j.Burn || subs.Length == 0 && j.External == "");
        bool separate = hls && !flatTs;
        bool ConvertTsAudio(Track t) => hls && !mp4 && t.UsesAacPce;
        bool audioCompatibility = j.Fast && audio.Any(ConvertTsAudio);
        void HlsAudio(List<string> a, Track track)
        {
            bool convert = ConvertTsAudio(track);
            if (j.Fast && !convert) { a.AddRange(["-c:a", "copy"]); return; }
            int kbps = j.Fast ? CompatibleKbps(track) : HlsAudioKbps;
            a.AddRange(["-c:a", "aac", "-b:a", kbps + "k"]);
            if (convert)
            {
                string layout = StandardLayout(track.Channels) ??
                    throw new ArgumentException($"音轨 #{track.Index} 无法保留声道数，请改用 fMP4 或更换音轨。");
                a.AddRange(["-channel_layout:a", layout]);
            }
            if (src.NeedsChannelMap) a.AddRange(["-af", RecoveredChannels]);
            else if (IsWma(track.Codec)) a.AddRange(["-af", "aresample=async=1"]);
        }
        string groups = "";
        List<string> Base() => ["-nostdin", "-hide_banner", "-v", "error", "-xerror", "-abort_on", "empty_output", "-progress", "pipe:1", "-nostats", "-n"];
        void AddHls(List<string> a)
        {
            a.AddRange(["-f", "hls", "-hls_time", Num(period), "-hls_playlist_type", "vod", "-hls_flags", "independent_segments"]);
            if (mp4) a.AddRange(["-hls_segment_type", "fmp4"]);
            if (j.Encrypt) a.AddRange(["-hls_key_info_file", flatTs ? "keyinfo" : "../keyinfo"]);
            a.AddRange(["-hls_segment_filename", pattern + (mp4 ? "m4s" : "ts"), "index.m3u8"]);
        }
        if (hls)
        {
            if (j.Encrypt)
            {
                Check(!mp4, "AES-128 请使用 TS 切片");
                await File.WriteAllBytesAsync(Path.Combine(dir, "key.bin"), RandomNumberGenerator.GetBytes(16), ct);
                string keyPath = flatTs ? "key.bin" : "../key.bin";
                await File.WriteAllTextAsync(Path.Combine(dir, "keyinfo"), $"{keyPath}\n{keyPath}\n", ct);
            }
            async Task Rendition(string type, int id, string language, string path, int index)
            {
                bool sound = type == "AUDIO";
                string folder = type.ToLowerInvariant() + id;
                string subdir = Directory.CreateDirectory(Path.Combine(dir, folder)).FullName;
                var a = Base();
                a.AddRange(["-i", path, "-map", "0:" + index]);
                if (sound)
                {
                    HlsAudio(a, audio[id]);
                    AddHls(a);
                }
                else a.AddRange(["-c:s", "webvtt", "captions.vtt"]);
                progress?.Report(new(0, "生成 " + folder));
                await Execute("ffmpeg", a, ct, subdir);
                if (!sound) await File.WriteAllTextAsync(Path.Combine(subdir, "index.m3u8"), $"#EXTM3U\n#EXT-X-TARGETDURATION:{Math.Ceiling(length)}\n#EXTINF:{Num(length)},\ncaptions.vtt\n#EXT-X-ENDLIST\n", ct);
                string lang = new(language.Where(char.IsAsciiLetterOrDigit).ToArray());
                master.AppendLine($"#EXT-X-MEDIA:TYPE={type},GROUP-ID=\"{type}\",NAME=\"{lang}-{id}\",LANGUAGE=\"{lang}\",DEFAULT={(id == 0 && sound ? "YES" : "NO")},AUTOSELECT=YES,URI=\"{folder}/index.m3u8\"");
                if (id == 0) groups += $",{type}=\"{type}\"";
            }
            if (separate)
                for (int k = 0; k < audio.Length; k++) await Rendition("AUDIO", k, audio[k].Language, src.InputPath, audio[k].Index);
            if (!j.Burn)
            {
                for (int k = 0; k < subs.Length; k++) await Rendition("SUBTITLES", k, subs[k].Language, src.InputPath, subs[k].Index);
                if (j.External != "") await Rendition("SUBTITLES", subs.Length, "und", j.External, 0);
            }
        }
        var hardware = new bool[sources.Count];
        if (gpu != null && stage != Pipeline.CpuInput)
            for (int k = 0; k < sources.Count; k++)
                hardware[k] = await gpu.CanDecode(sources[k], ct);
        string Download(int k) => hardware[k] ? Accelerator.Download(sources[k].Video) + "," : "";
        bool simple = stage == Pipeline.Accelerated && gpu != null && !join && !mix && !overlay &&
            !text && !j.Burn && (!trim || j.Crop == "") && (src.Video.PixelFormat == "yuv420p" || !hardware[0]) &&
            !src.Video.Rotated && (src.Video.Width | src.Video.Height) % 2 == 0 &&
            Math.Abs(src.Video.DisplayAspect * src.Video.Height - src.Video.Width) < .01;
        var original = InitialRates(src, src.Video.Kbps > 0 ? 0 : new FileInfo(src.Path).Length);
        for (int i = 0; i < heights.Length; i++)
        {
            int height = heights[i], w = src.Video.Width / 2 * 2, h = src.Video.Height / 2 * 2;
            string variant = height == 0 ? "original" : height + "p";
            string wd = separate || split && heights.Length > 1 ? Directory.CreateDirectory(Path.Combine(dir, variant)).FullName : dir;
            var args = Base();
            // ASF may flag concealed WMV3 frames even when decoding succeeds.
            // Retain a zero tolerance for failed decodes and verify the entire timeline.
            bool checkWmv = !j.Fast && sources.Any(s=>s.Video.Codec=="wmv3");
            if (checkWmv)
            {
                args.Remove("-xerror");
                args.AddRange(["-max_error_rate","0"]);
            }
            if (j.Fast && start > 0) args.AddRange(["-ss", Num(start)]);
            if (gpu != null) args.AddRange(gpu.Setup);
            for (int k = 0; k < sources.Count; k++)
            {
                if (hardware[k]) args.AddRange(gpu!.Decode);
                args.AddRange(["-i", sources[k].InputPath]);
            }
            if (overlay || audioOnly) args.AddRange(["-i", j.Extra]);
            if (j.External != "" && !j.Burn && !hls) args.AddRange(["-i", j.External]);
            if (!j.Fast && start > 0) args.AddRange(["-ss", Num(start)]);
            if (trim || mix || audioOnly || overlay) args.AddRange(["-t", Num(length)]);
            // With reordered pictures -t checks DTS and can include packets from the next GOP.
            // At the first keyframe at/after the requested end, drop it and the rest of that GOP.
            if (trim && j.Fast && j.End > 0 && end < src.Duration)
                args.AddRange(["-bsf:v", $"noise=amount=0:drop='st(0,max(ld(0),key*gte(pts*tb,{Num(length - .000001)})))'"]);
            string video = "0:" + src.Video.Index;
            var filters = new List<string>();
            var maps = new List<string>();
            if (join || mix)
            {
                var graph = new StringBuilder();
                string fps = j.Fps > 0 ? j.Fps.ToString(Inv) : src.Video.FrameRate is "" ? "30" : src.Video.FrameRate;
                string pins = "";
                for (int k = 0; k < sources.Count; k++)
                {
                    var s = sources[k];
                    graph.Append($"[{k}:{s.Video.Index}]{Download(k)}scale={w}:{h}:force_original_aspect_ratio=decrease:reset_sar=1:force_divisible_by=2,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,fps={fps},format=yuv420p,setpts=PTS-STARTPTS[v{k}];");
                    pins += $"[v{k}]";
                    if (join && joinSound)
                    {
                        var track = joinTracks[k];
                        string channels = s.NeedsChannelMap ? RecoveredChannels + "," : "";
                        graph.Append(track == null ? $"anullsrc=r=48000:cl=stereo,atrim=duration={Num(s.Duration)}" : $"[{k}:{track.Index}]{channels}aresample=48000{(IsWma(track.Codec) ? ":async=1" : "")},aformat=channel_layouts=stereo");
                        graph.Append($",asetpts=PTS-STARTPTS[a{k}];");
                        pins += $"[a{k}]";
                    }
                }
                string op = join ? $"concat=n={sources.Count}:v=1:a={(joinSound ? 1 : 0)}" : j.Layout switch { Layout.Grid => "xstack=inputs=4:layout=0_0|w0_0|0_h0|w0_h0", Layout.Vertical => "vstack", _ => "hstack" };
                filters.Add(graph + pins + op + "[assembled]" + (join && joinSound ? "[sound]" : ""));
                video = "[assembled]";
                if (join && joinSound) maps.Add("[sound]");
            }
            string x = j.Position % 2 == 0 ? "12" : "W-w-12", y = j.Position < 2 ? "12" : "H-h-12";
            if (overlay)
            {
                filters.Add($"[1:v:0]scale={Math.Max(2, w * j.Percent / 200 * 2)}:-2[logo];[{video}]{Download(0)}null[base];[base][logo]overlay={x}:{y}:eof_action={(j.Layout == Layout.Pip ? "pass" : "repeat")}[combined]");
                video = "[combined]";
            }
            var vf = new List<string>();
            // Resample by presentation timestamp. Output -r can shift frames by two ticks
            // while leaving audio untouched. Joined/stacked inputs already use fps above.
            if (!j.Fast && j.Fps > 0 && !join && !mix) vf.Add($"fps={j.Fps}");

            bool gpuScale = simple && height > 0 && height != h;
            bool directFrames = simple && (hardware[0] || gpuScale);
            if (!directFrames && !join && !mix && !overlay && hardware[0])
                vf.Add(Accelerator.Download(src.Video));
            if (text) vf.Add($"drawtext=fontfile='C\\:/Windows/Fonts/msyh.ttc':textfile=label.txt:expansion=none:fontcolor=white:borderw=2:fontsize={Math.Max(12, h * j.Percent / 500)}:x={x.Replace("W-w", "w-text_w")}:y={y.Replace("H-h", "h-text_h")}");
            if (trim && j.Crop != "")
            {
                var crop = CropArea.Parse(j.Crop, src.Video);
                vf.Add($"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}");
            }
            if (j.Burn) vf.Add(subtitleFilter);
            if (!j.Fast)
            {
                int outputHeight = height == 0 ? canvasLimit : height;
                if (directFrames)
                {
                    if (!hardware[0]) vf.Add("format=nv12,hwupload");
                    vf.Add(gpuScale ? gpu!.Scale(src.Video, outputHeight) : "null");
                }
                else
                {
                    vf.Add(outputHeight > 0 ? $"scale=-2:{outputHeight}" : "scale=trunc(iw/2)*2:trunc(ih/2)*2");
                    vf.Add("format=yuv420p");
                }
                filters.Add((video.StartsWith('[') ? video : "[" + video + "]") + string.Join(',', vf) + "[out]");
                video = "[out]";
                args.AddRange(["-filter_complex", string.Join(';', filters)]);
            }
            args.AddRange(["-map", video]);
            if (!separate && !join)
            {
                if (audioOnly) maps.Add("1:a:0");
                else maps.AddRange(audio.Select(t => "0:" + t.Index));
            }
            foreach (var m in maps) args.AddRange(["-map", m]);
            if (!hls && !j.Burn)
            {
                foreach (var s in subs) args.AddRange(["-map", "0:" + s.Index]);
                if (j.External != "") args.AddRange(["-map", "1:s:0"]);
                if (subs.Length > 0 || j.External != "")
                {
                    args.AddRange(["-c:s", j.Format == "mkv" ? "copy" : "mov_text"]);
                    for (int k = 0; k < subs.Length; k++)
                        if (j.Format == "mkv" && subs[k].Codec == "mov_text") args.AddRange(["-c:s:" + k, "srt"]);
                }
            }
            int rate = plan?.Variants[i].Kbps ?? j.Bitrate;
            bool useTarget = !j.Fast && (j.Bitrate > 0 || hls || split && j.SplitSizePercent > 0);
            VideoMeter? meter = !j.Fast && progress != null ? new VideoMeter() : null;
            int statsIndex = args.Count;
            if (meter != null)
                args.AddRange(["-stats_mux_pre:v:0", "pipe:1", "-stats_mux_pre_fmt:v:0", "vb={size} {t}"]);
            if (checkWmv) args.AddRange(["-fps_mode:v","cfr"]);
            string enc = j.Fast ? "copy" : Encoder(j.Codec, dev);
            args.AddRange(["-c:v", enc, "-map_chapters", "-1"]);
            if (flatTs && audio.Length > 0) HlsAudio(args, audio[0]);
            else if (!hls) args.AddRange(["-c:a", j.Fast ? "copy" : "aac"]);
            if (!j.Fast)
            {
                // WMA packets in ASF can overlap. Align decoded samples before AAC encoding.
                if (!join && !audioOnly && !hls)
                    for (int k=0;k<audio.Length;k++)
                        if (src.NeedsChannelMap) args.AddRange(["-filter:a:"+k, RecoveredChannels]);
                        else if (IsWma(audio[k].Codec)) args.AddRange(["-filter:a:"+k,"aresample=async=1"]);
                if (!hls && maps.Count > 0) args.AddRange(["-b:a", AudioKbps + "k"]);
                if (useTarget)
                {
                    args.AddRange(["-b:v", rate + "k"]);
                    // SVT-AV1 rejects a max bitrate in target-bitrate mode.
                    if (enc != "libsvtav1")
                        args.AddRange(["-maxrate", rate * 12 / 10 + "k", "-bufsize", rate * 2 + "k"]);
                }
                else if (dev == "amf") args.AddRange(["-rc", "cqp", "-qp_i", j.Quality.ToString(), "-qp_p", j.Quality.ToString()]);
                else args.AddRange([dev switch { "qsv" => "-global_quality", "nvenc" => "-cq", _ => "-crf" }, j.Quality.ToString()]);
                // Hardware encoders can emit non-IDR I frames that the HLS muxer cannot cut on.
                if (hls && dev is "qsv" or "amf" or "nvenc")
                    args.AddRange([dev == "nvenc" ? "-forced-idr" : "-forced_idr", "1"]);
                if (split && (period > 0 || points != ""))
                {
                    // Add seek points inside default HLS segments. Keep custom cut boundaries exact.
                    double keyframePeriod = hls && period == 6 ? 2 : period;
                    args.AddRange(["-force_key_frames", period > 0 ? $"expr:gte(t,n_forced*{Num(keyframePeriod)})" : points]);
                }
            }
            if (hls)
            {
                if (mp4 && j.Fast) args.AddRange(["-hls_segment_options", "movie_timescale=90000"]);
                AddHls(args);
            }
            else if (split)
            {
                if (j.Format is "mp4" or "mov") args.AddRange(["-segment_format_options", "movflags=+faststart"]);
                args.AddRange(["-f", "segment", "-reset_timestamps", "1", period > 0 || points == "" ? "-segment_time" : "-segment_times", period > 0 ? Num(period) : points == "" ? Num(length + 1) : points, pattern + j.Format]);
            }
            else
            {
                if (j.Format is "mp4" or "mov") args.AddRange(["-movflags", "+faststart"]);
                args.Add(variant + "." + j.Format);
            }
            string decoder = !hardware.Any(x => x) ? "CPU" : gpu!.Device + (hardware.All(x => x) ? "" : "+CPU");
            string card = gpu?.Name is { Length: > 0 } name ? name + " · " : "";
            string pipeline = audioCompatibility ? "视频直切 · 特殊音轨转 AAC" :
                j.Fast ? "copy" : $"{card}{decoder} 解码 → {enc}";
            string detail = pipeline + (gpuScale ? " · GPU 缩放" : "");
            string rendition = heights.Length == 1 ? "" : height == 0 ? $"原始({sizes.OriginalHeight}p)" : variant;
            if (rendition.Length > 0) detail += " · " + rendition;
            double fraction = 0;
            void Report(string speed = "") => progress?.Report(new((i + fraction) / heights.Length,
                speed.Length == 0 ? detail : $"{detail} · {speed}")
            {
                Pipeline = pipeline,
                ConvertAudio = audioCompatibility,
                Device = j.Fast ? "copy" : dev,
                Adapter = gpu?.Name ?? "",
                Speed = speed,
                Variant = rendition,
                Sizes = sizes,
                Rates = original with { Target = useTarget ? rate : 0, Average = meter?.Average }
            });
            void ReadProgress(string line)
            {
                if (line.StartsWith("vb=", StringComparison.Ordinal)) meter?.Packet(line.AsSpan(3));
                else if (line.StartsWith("out_time_us=") && double.TryParse(line[12..], Inv, out double us))
                    fraction = Math.Clamp(us / 1e6 / length, 0, 1);
                else if (line.StartsWith("speed=")) Report(line[6..].Trim());
            }
            Report();
            try
            {
                try { await Execute("ffmpeg", args, ct, wd, ReadProgress); }
                catch (IOException ex) when (meter != null &&
                    ex.Message.Contains("Unrecognized option 'stats_mux_pre"))
                {
                    // Older external FFmpeg builds may not expose per-packet statistics.
                    meter = null;
                    args.RemoveRange(statsIndex, 4);
                    Report();
                    await Execute("ffmpeg", args, ct, wd, ReadProgress);
                }
            }
            catch (IOException ex) when ((hardware.Any(x => x) || gpuScale) &&
                (ex is EncoderFailure || ex.Message.Contains("Impossible to convert between the formats") ||
                 ex.Message.Contains("Error reinitializing filters")))
            {
                // A hardware frame negotiation failure can be reported by the encoder.
                throw new PipelineFailure(ex.Message);
            }
            if (checkWmv && j.Mode==Mode.Encode && j.Format=="mp4")
            {
                var result = await Inspect(Path.Combine(wd,variant+".mp4"),ct);
                Check(result.Tracks.Any(t=>t.Type=="video") && result.Audio.Count()==maps.Count &&
                    Math.Abs(result.Duration-src.Duration)<=2, "WMV 转码后轨道或时长异常，请检查原片。");
            }
            if (hls && j.Fast)
            {
                string playlist = Path.Combine(wd, "index.m3u8");
                var lines = await File.ReadAllLinesAsync(playlist, ct);
                if (AlignSeekBoundaries(lines)) await File.WriteAllLinesAsync(playlist, lines, ct);
            }
            if (separate)
            {
                var info = await Inspect(Path.Combine(wd, "index.m3u8"), ct, j.Encrypt);
                master.AppendLine($"#EXT-X-STREAM-INF:BANDWIDTH={rate * 1350L + (audio.Length == 0 ? 0 : (long)Math.Ceiling(plan!.PeakAudioKbps * 1375))},RESOLUTION={info.Video.Width}x{info.Video.Height}{groups}\n{variant}/index.m3u8");
            }
        }
        if (separate) await File.WriteAllTextAsync(Path.Combine(dir, "index.m3u8"), master.ToString(), ct);
        File.Delete(Path.Combine(dir, "label.txt"));
        File.Delete(Path.Combine(dir, "keyinfo"));
    }
}
