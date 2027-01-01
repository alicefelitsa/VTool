using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using VideoEngine;

static class Acceptance
{
    static string Tool(string tool, params string[] args)
    {
        var info = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var p = Process.Start(info)!;
        var errors = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(900000)) { p.Kill(true); throw new TimeoutException(tool); }
        if (p.ExitCode != 0) throw new Exception(errors.Result);
        return output.Result + errors.Result;
    }
    static void FF(params string[] args) => Tool("ffmpeg", ["-nostdin", "-n", "-v", "error", "-xerror", .. args]);
    static void Decode(string file) => FF("-i", file, "-map", "0:v", "-map", "0:a?", "-f", "null", "-");
    static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void CheckHlsTiming(string playlist, int keyframeStep, params double[] segments)
    {
        var durations = File.ReadLines(playlist).Where(line => line.StartsWith("#EXTINF:"))
            .Select(line => double.Parse(line.Split(':')[1].Split(',')[0], CultureInfo.InvariantCulture)).ToArray();
        Require(durations.Length == segments.Length && durations.Zip(segments).All(pair => Math.Abs(pair.First - pair.Second) < .001),
            $"Unexpected segments in {playlist}: {string.Join(",", durations)}");
        string[] extensions = File.ReadAllText(playlist).Contains("METHOD=AES-128")
            ? ["-allowed_extensions", "m3u8,ts,bin"] : [];
        string frames = Tool("ffprobe", ["-v", "error", .. extensions, "-select_streams", "v:0",
            "-show_frames", "-show_entries", "frame=key_frame", "-of", "csv=p=0", playlist]);
        var flags = frames.Split(['\r', '\n']).Where(line => line is "0" or "1" || line.StartsWith("1,") || line.StartsWith("0,"))
            .Select(line => line[0] == '1').ToArray();
        Require(flags.Length == 325, $"Unexpected frame count in {playlist}: {flags.Length}");
        for (int i = 0; i < flags.Length; i += keyframeStep)
            Require(flags[i], $"Missing keyframe {i} in {playlist}");
    }
    static void CheckFastStart(string file)
    {
        using var stream = File.OpenRead(file);
        Span<byte> header = stackalloc byte[8];
        bool index = false;
        while (stream.Position < stream.Length)
        {
            long offset = stream.Position;
            stream.ReadExactly(header);
            long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header);
            if (header[4..].SequenceEqual("moov"u8)) index = true;
            if (header[4..].SequenceEqual("mdat"u8))
            {
                Require(index, "moov must precede mdat: " + file);
                return;
            }
            if (size == 1)
            {
                stream.ReadExactly(header);
                size = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(header);
            }
            Require(size >= stream.Position-offset && size <= stream.Length-offset, "invalid box size");
            stream.Position = offset + size;
        }
        throw new InvalidDataException("Missing mdat");
    }
    static string Hash(string file) { using var f = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(f)); }
    sealed class Callback(Action<Update> action) : IProgress<Update> { public void Report(Update item) => action(item); }

    public static async Task<int> Run(string[] args)
    {
        var clock = Stopwatch.StartNew();
        var processor = new Processor();
        var dir = Directory.CreateDirectory(Path.GetFullPath("work/qa-" + Guid.NewGuid().ToString("N"))).FullName;
        string PathIn(string name) => Path.Combine(dir, name);
        Console.WriteLine(dir);
        var video = Path.GetFullPath("work/验证 素材/双音轨.mkv");
        var silent = Path.GetFullPath("work/验证 素材/静音.mp4");
        var j = new Job { Files = [video], Output = dir, Device = "cpu", Fallback = false };
        int failures = 0;
        async Task Test(string name, Func<Task> action)
        {
            try { await action(); Console.WriteLine($"PASS {name} {clock.Elapsed.TotalSeconds:F1}s"); }
            catch (Exception e) { failures++; Console.WriteLine($"FAIL {name}: {e.Message}"); }
        }
        async Task<string> Single(Job task)
        {
            var output = await processor.Run(task);
            string file = Directory.GetFiles(output).Single();
            Decode(file);
            if (task.Format is "mp4" or "mov") CheckFastStart(file);
            return file;
        }
        async Task Reject(Job task)
        {
            var output = PathIn(Guid.NewGuid().ToString("N"));
            try { await processor.Run(task with { Output = output }); }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException)
            {
                Require(!Directory.Exists(output) || !Directory.EnumerateFileSystemEntries(output).Any(), "failed job left output"); return;
            }
            throw new Exception("invalid job succeeded");
        }
        if (args[0] == "real")
        {
            foreach (var path in args.Skip(1))
            {
                string input = Path.GetFullPath(path);
                var src = await processor.Inspect(input);
                var hash = Hash(input);
                await Test("full-" + src.Video.Height, async () =>
                {
                    var converted = await Single(j with { Files = [input], Device = "qsv", Heights = [720] });
                    var probe = await processor.Inspect(converted);
                    var durations = Tool("ffprobe", "-v", "error", "-show_entries", "stream=duration", "-of", "csv=p=0", converted).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    Console.WriteLine($"source={src.Duration:F3}s video={durations[0]:F3}s audio={durations[1]:F3}s drift={Math.Abs(durations[0] - durations[1]):F3}s");
                    Require(probe.Video.Height == 720 && probe.Audio.Count() == 1 && Math.Abs(probe.Duration - src.Duration) < .16 && Math.Abs(durations[0] - durations[1]) < .15, "audio/video time mismatch");
                    string Frames(string path) => Tool("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=nb_frames", "-of", "csv=p=0", path).Trim();
                    var count = Frames(input);
                    Require(count == Frames(converted), "frame count changed");
                    // Compare corresponding decoded frames, independent of MP4 timebase rounding at seek points.
                    var log = Tool("ffmpeg", "-hide_banner", "-nostats", "-xerror", "-i", input, "-i", converted, "-filter_complex", "[0:v]scale=-2:720,settb=1/30,setpts=N[r];[1:v]settb=1/30,setpts=N[d];[r][d]ssim", "-an", "-f", "null", "-");
                    var score = double.Parse(Regex.Match(log, @"All:([0-9.]+)").Groups[1].Value);
                    Console.WriteLine($"SSIM {count} frames {score:F5}"); Require(score > .82, "low similarity");
                });
                Require(Hash(input) == hash, "changed original");
            }
        }
        else if (args[0] == "large")
        {
            Require(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace > 55_000_000_000, "free space too low for large test");
            string path = PathIn("large.nut");
            try
            {
                FF("-f", "lavfi", "-i", "color=s=1920x1080:r=30:d=240", "-c:v", "rawvideo", "-pix_fmt", "yuv420p", path);
                Console.WriteLine($"large input={new FileInfo(path).Length} bytes");
                await Test("large-raw-full", async () =>
                {
                    var output = await Single(j with { Files = [path], Device = "qsv", Heights = [360] });
                    var frames = Tool("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=nb_frames", "-of", "csv=p=0", output).Trim();
                    Require(frames == "7200", "frame loss: " + frames);
                });
            }
            finally { File.Delete(path); }
        }
        else if (args[0] == "regress")
        {
            await Test("hls-keyframes", async () =>
            {
                string source = PathIn("gop.mp4");
                FF("-f", "lavfi", "-i", "testsrc2=s=640x360:r=25:d=13", "-c:v", "libx264", "-g", "100", "-sc_threshold", "0", source);
                var task = j with { Files = [source], Mode = Mode.Split, Slice = Slice.HlsTs };
                var ts = await processor.Run(task);
                CheckHlsTiming(Path.Combine(ts, "index.m3u8"), 50, 6, 6, 1);
                var encrypted = await processor.Run(task with { Encrypt = true, Heights = [180, 360] });
                foreach (var variant in new[] { "180p", "360p" })
                    CheckHlsTiming(Path.Combine(encrypted, variant, "index.m3u8"), 50, 6, 6, 1);
                var mp4 = await processor.Run(task with { Slice = Slice.HlsMp4 });
                CheckHlsTiming(Path.Combine(mp4, "original", "index.m3u8"), 50, 6, 6, 1);
                var copy = await processor.Run(task with { Fast = true });
                CheckHlsTiming(Path.Combine(copy, "index.m3u8"), 100, 8, 4, 1);
                var custom = await processor.Run(task with { Parameter = "3" });
                CheckHlsTiming(Path.Combine(custom, "index.m3u8"), 75, 3, 3, 3, 3, 1);
                if (await Processor.Supports("h264", "qsv"))
                {
                    var qsv = await processor.Run(task with { Device = "qsv", Encrypt = true });
                    CheckHlsTiming(Path.Combine(qsv, "index.m3u8"), 50, 6, 6, 1);
                }
            });
            await Test("direct-copy-collision", async () =>
            {
                string original = PathIn("原片.mkv");
                File.Copy(video, original);
                var copy = j with { Files = [original], Format = "mkv", Fast = true };
                var first = (await processor.RunTask(copy with {OutputName="原片"})).Single();
                var second = (await processor.RunTask(copy with {OutputName="原片"})).Single();
                Require(first == PathIn("原片 (1).mkv") && second == PathIn("原片 (2).mkv") &&
                    File.ReadAllBytes(video).SequenceEqual(File.ReadAllBytes(original)), "source or duplicate overwritten");
                Decode(first);
                Decode(second);
            });
            await Test("direct-variants-and-parts", async () =>
            {
                var job = j with { Output = PathIn("直接输出"), Heights = [180, 240] };
                var outputs = await processor.RunTask(job);
                Require(outputs.Select(Path.GetFileName).SequenceEqual(new[]{"双音轨_转码_180p.mp4","双音轨_转码_240p.mp4"}), "variant names");
                var parts = await processor.RunTask(job with { Mode = Mode.Split, Slice = Slice.Duration, Parameter = "2", Prefix = "片段" });
                Require(parts.Length == 4 && parts.Contains(Path.Combine(job.Output,"双音轨_180p_片段_00000.mp4")) &&
                    !Directory.EnumerateDirectories(job.Output).Any(), "unexpected segment folders or names");
                foreach (string path in outputs.Concat(parts)) Decode(path);
            });
            foreach (var slice in new[]{Slice.HlsTs, Slice.HlsMp4})
            {
                await Test("stream-copy-"+slice,async () =>
                {
                    var task=j with { Mode=Mode.Split, Slice=slice, Parameter="2", Fast=true, Audio="all" };
                    string result=(await processor.RunTask(task)).Single();
                    Decode(Path.Combine(result,"index.m3u8"));
                    string HashStream(string file,string map,bool audio) => Tool("ffmpeg","-v","error","-i",file,"-map",map,
                        "-c","copy",audio?"-bsf:a":"-bsf:v",audio?"aac_adtstoasc":"h264_mp4toannexb,filter_units=pass_types=1-5",
                        "-f","streamhash","-");
                    Require(HashStream(video,"0:v:0",false)==HashStream(Path.Combine(result,"original","index.m3u8"),"0:v:0",false),"video payload changed");
                    for(int i=0;i<2;i++)
                        Require(HashStream(video,$"0:a:{i}",true)==HashStream(Path.Combine(result,$"audio{i}","index.m3u8"),"0:a:0",true),"audio payload changed");
                    if (slice==Slice.HlsTs)
                    {
                        string flat=(await processor.RunTask(task with { Audio="first" })).Single();
                        string entry=Path.Combine(flat,"index.m3u8");
                        Require(!Directory.EnumerateDirectories(flat).Any() && Directory.EnumerateFiles(flat).All(p=>p==entry || p.EndsWith(".ts")), "unexpected TS output");
                        Decode(entry);
                        foreach (bool sound in new[]{false,true})
                        {
                            string map=sound?"0:a:0":"0:v:0";
                            Require(HashStream(video,map,sound)==HashStream(entry,map,sound),"flat copy payload changed");
                        }
                    }
                    await Reject(task with { Burn=true, Subs="first" });
                });
            }
            await Test("direct-compatibility",async () =>
            {
                string pcm=PathIn("pcm.mkv"), incompatible=PathIn("mpeg4.mp4");
                FF("-i",video,"-map","0:v","-map","0:a:0","-c:v","copy","-c:a","pcm_s16le",pcm);
                FF("-i",video,"-map","0:v","-c:v","mpeg4",incompatible);
                var copy=j with {Mode=Mode.Split, Slice=Slice.HlsTs, Fast=true, Files=[pcm]};
                await Reject(copy);
                await Reject(copy with {Files=[incompatible],Audio=""});
                string result=(await processor.RunTask(copy with {Audio=""})).Single();
                Decode(Path.Combine(result,"index.m3u8"));
                Require(!Directory.EnumerateDirectories(result).Any() && !(await processor.Inspect(Path.Combine(result,"index.m3u8"))).Audio.Any(),"unselected audio converted");
            });
            await Test("hls-presets",async () =>
            {
                long previous=long.MaxValue;
                foreach(int q in new[]{18,20,22,25,28,32})
                {
                    var task=j with {Mode=Mode.Split, Slice=Slice.HlsTs, Parameter="2", Quality=q, Audio=""};
                    string result=(await processor.RunTask(task)).Single();
                    Decode(Path.Combine(result,"index.m3u8"));
                    long length=Directory.GetFiles(result,"*.ts",SearchOption.AllDirectories).Sum(f=>new FileInfo(f).Length);
                    Require(length<previous,"preset did not change TS size");
                    previous=length;
                }
            });
            await Test("split-budget",async () =>
            {
                var source=await processor.Inspect(video);
                long bytes=new FileInfo(video).Length;
                foreach(var slice in new[]{Slice.Duration, Slice.HlsTs, Slice.HlsMp4})
                {
                    var task=j with { Mode=Mode.Split, Slice=slice, Parameter="2", Heights=[240,360], SplitSizePercent=70, Audio="" };
                    var budget=Processor.PlanSplit(source,bytes,slice,"mp4",task.Heights,"",22,0,70,false);
                    Require(Math.Abs(budget.TotalMB*1048576/bytes-.70)<.01 && budget.Variants[0].Kbps<budget.Variants[1].Kbps,"invalid split total");
                    var paths=await processor.RunTask(task);
                    if(slice==Slice.Duration) { Require(paths.Length==4,"missing files"); foreach(var path in paths) Decode(path); }
                    else
                    {
                        string master=Path.Combine(paths.Single(),"index.m3u8");
                        Decode(master);
                        foreach(var v in budget.Variants) Require(File.ReadAllText(master).Contains($"BANDWIDTH={v.Kbps*1350},"),"wrong HLS rate");
                    }
                }
            });
            await Test("separate-hls-directories", async () =>
            {
                var task = j with { Mode = Mode.Split, Slice = Slice.HlsTs, Parameter = "2" };
                string ts = (await processor.RunTask(task)).Single();
                string mp4 = (await processor.RunTask(task with { Slice = Slice.HlsMp4 })).Single();
                Require(ts != mp4 && !File.Exists(PathIn("index.m3u8")), "HLS collision");
                Decode(Path.Combine(ts,"index.m3u8"));
                Decode(Path.Combine(mp4,"index.m3u8"));
            });
            var join = j with { Mode = Mode.Compose, Layout = Layout.Join, Files = [silent, video] };
            await Test("silent-first", async () =>
            {
                var result = await processor.Inspect(await Single(join));
                Require(result.Audio.Any() && result.Duration > 7.9, "later audio lost");
            });
            await Test("thirds", async () =>
            {
                string folder = await processor.Run(j with { Mode = Mode.Split, Slice = Slice.Count, Parameter = "3" });
                var parts = Directory.GetFiles(folder);
                Require(parts.Length == 3, $"wrong count {parts.Length}");
                foreach (var part in parts) { Decode(part); Require(Math.Abs((await processor.Inspect(part)).Duration - 1.34) < .19, "wrong duration"); }
            });
            await Test("small-file", async () => { await Single(j with { Mode = Mode.Split, Fast = true, Slice = Slice.Size, Parameter = "20" }); });
            await Test("negative-end", () => Reject(j with { Mode = Mode.Trim, End = -1 }));
            await Test("crop-overflow", () => Reject(j with { Mode = Mode.Trim, Crop = "2147483646,0,64,64" }));
            await Test("detect-portrait-and-rotated", async () =>
            {
                string path=PathIn("portrait.mp4"), turn=PathIn("turned.mp4");
                FF("-f","lavfi","-i","color=white:s=180x320:r=10:d=3","-c:v","libx264",path);
                var source=await processor.Inspect(path);
                Require(await Processor.DetectBorders(source,0,0,default)==CropArea.Full(source.Video),"cropped unpadded portrait");
                string bars=PathIn("bars.mp4");
                FF("-i",path,"-vf","pad=240:400:30:40:black","-c:v","libx264",bars);
                FF("-display_rotation","90","-i",bars,"-c","copy",turn);
                var area=await Processor.DetectBorders(await processor.Inspect(turn),.2,2.6,default);
                Require(area==new CropArea(40,30,320,180),"rotation "+area);
                var output=await processor.Inspect(await Single(j with {Files=[turn],Mode=Mode.Trim,Crop=area.ToString()}));
                Require(output.Video.Width==320 && output.Video.Height==180,"rotated output");
            });
            await Test("detect-black-and-varying",async () =>
            {
                string path=PathIn("changing.mp4");
                FF("-f","lavfi","-i","color=black:s=320x240:r=10:d=6",
                    "-vf","drawbox=x=0:y=30:w=320:h=180:c=white:t=fill:enable='gte(t,2)',drawbox=c=white:t=fill:enable='gte(t,4)'",
                    "-c:v","libx264",path);
                var src=await processor.Inspect(path);
                try { await Processor.DetectBorders(src,0,1.9,default); throw new Exception("black should be inconclusive"); }
                catch (ArgumentException) { }
                Require(await Processor.DetectBorders(src,2,4,default)==new CropArea(0,30,320,180),"range");
                Require(await Processor.DetectBorders(src,2,6,default)==CropArea.Full(src.Video),"variable borders");
            });
            await Test("rotated-crop", async () =>
            {
                string path = PathIn("rotate.mp4");
                FF("-display_rotation", "90", "-i", silent, "-c", "copy", path);
                var r = await processor.Inspect(await Single(j with { Files = [path], Mode = Mode.Trim, Crop = "10,100,300,500" }));
                Require(r.Video.Width == 300 && r.Video.Height == 500, "rotation");
            });
            await Test("truncated", async () =>
            {
                var path = PathIn("truncated.mp4");
                FF("-i", video, "-map", "0:v", "-map", "0:a:0", "-c", "copy", "-movflags", "+faststart", path);
                using (var fs = File.OpenWrite(path)) fs.SetLength(fs.Length / 2);
                await Reject(j with { Files = [path] });
            });
            await Test("empty-file", async () =>
            {
                var path = PathIn("empty.mp4"); File.WriteAllBytes(path, []); await Reject(j with { Files = [path] });
            });
            await Test("missing-track", () => Reject(j with { Audio = "88" }));
            await Test("language-false-positive", async () =>
            {
                var path = PathIn("fr.mkv");
                FF("-i", video, "-map", "0:v", "-map", "0:a:0", "-metadata:s:a:0", "title=French", "-metadata:s:a:0", "language=fra", "-c", "copy", path);
                await Reject(j with { Files = [path], Audio = "@eng|en|英文|英语" });
            });
            await Test("disk-write-error", async () =>
            {
                string collision = PathIn("regular.file"); File.WriteAllText(collision, "original");
                try { await processor.Run(j with { Output = collision }); throw new Exception("accepted file as directory"); }
                catch (IOException) { Require(File.ReadAllText(collision) == "original", "modified other file"); }
            });
            await Test("cancel-active", async () =>
            {
                using var token = new CancellationTokenSource();
                string output = PathIn("cancel");
                try
                {
                    await processor.Run(j with { Output = output, Heights = [1080, 1440] }, new Callback(u => { if (u.Fraction > 0) token.Cancel(); }), token.Token);
                    throw new Exception("cancel ignored");
                }
                catch (OperationCanceledException) { Require(!Directory.EnumerateFileSystemEntries(output).Any(), "partial remains"); }
            });
        }
        else if (args[0] == "details")
        {
            await Test("hour-file", async () =>
            {
                var f = PathIn("1h.mp4");
                FF("-f", "lavfi", "-i", "color=c=navy:s=320x180:r=10:d=3600", "-c:v", "libx264", "-preset", "ultrafast", "-g", "100", f);
                string output = await Single(j with { Files = [f], Device = "cpu" });
                Require(Math.Abs((await processor.Inspect(output)).Duration - 3600) < .12, "hour duration");
                var last = await Single(j with { Files = [f], Mode = Mode.Trim, Start = 3597.5, End = 3600 });
                Require(Math.Abs((await processor.Inspect(last)).Duration - 2.5) < .12, "last seconds");
            });
            var reference = await Single(j with { Audio = "" });
            string VideoHash(string path) => Tool("ffmpeg", "-v", "error", "-i", path, "-map", "0:v", "-f", "hash", "-");
            var clean = VideoHash(reference);
            var positions = new HashSet<string>();
            foreach (int pos in new[] { 0, 1, 2, 3 })
                await Test("watermark-" + pos, async () =>
                {
                    var stamped = await Single(j with { Mode = Mode.Compose, Layout = Layout.Text, Extra = "VTool 100% 测试", Position = pos, Audio = "" });
                    var mark = VideoHash(stamped);
                    Require(mark != clean && positions.Add(mark), "text watermark absent or duplicated");
                });
            foreach (var layout in new[] { Layout.Horizontal, Layout.Vertical, Layout.Grid })
                await Test("canvas-" + layout, async () =>
                {
                    var task = j with { Mode = Mode.Compose, Layout = layout, Files = layout == Layout.Grid ? [video, silent, silent, video] : [video, silent] };
                    var v = (await processor.Inspect(await Single(task))).Video;
                    Require(v.Width == (layout == Layout.Vertical ? 640 : 1280) && v.Height == (layout == Layout.Horizontal ? 360 : 720), "wrong canvas");
                });
            await Test("replace-audio", async () =>
            {
                var audio = PathIn("alt.wav");
                FF("-f", "lavfi", "-i", "sine=f=713:d=4", audio);
                string path = await Single(j with { Mode = Mode.Compose, Layout = Layout.Audio, Extra = audio });
                string stats = Tool("ffmpeg", "-hide_banner", "-i", path, "-vn", "-af", "astats=metadata=0:reset=0", "-f", "null", "-");
                var crossings = double.Parse(Regex.Match(stats, @"Zero crossings rate: ([0-9.]+)").Groups[1].Value);
                Require(Math.Abs(crossings * 44100 / 2 - 713) < 10, "wrong audio");
            });
            await Test("retained-audio-after-silence", async () =>
            {
                var f = await Single(j with { Files = [silent, video], Mode = Mode.Compose, Layout = Layout.Join });
                string stats = Tool("ffmpeg", "-hide_banner", "-i", f, "-vn", "-af", "silencedetect=n=-50dB:d=1", "-f", "null", "-");
                Require(Math.Abs(double.Parse(Regex.Match(stats, @"silence_end: ([0-9.]+)").Groups[1].Value) - 4) < .1, "wrong audio onset");
            });
            await Test("bitrate-target", async () =>
            {
                var output = await Single(j with { Bitrate = 450 });
                int bps = int.Parse(Tool("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=bit_rate", "-of", "csv=p=0", output));
                Console.WriteLine($"bitrate={bps}"); Require(bps > 300000 && bps < 600000, "bitrate outside tolerance");
            });
            await Test("subtitle-pixels", async () =>
            {
                var stamped = await Single(j with { Burn = true, Subs = "first", Audio = "" });
                Require(VideoHash(stamped) != clean, "no subtitle overlay");
            });
            await Test("image-overlay", async () =>
            {
                var stamped = await Single(j with { Mode = Mode.Compose, Layout = Layout.Watermark, Extra = Path.Combine(Path.GetDirectoryName(video)!, "图标.png"), Audio = "" });
                Require(VideoHash(stamped) != clean, "no image overlay");
            });
            await Test("pip-pixels", async () =>
            {
                var stamped = await Single(j with { Mode = Mode.Compose, Layout = Layout.Pip, Extra = silent, Audio = "" });
                Require(VideoHash(stamped) != clean, "no picture in picture");
            });
            await Test("encrypted-mismatch", () => Reject(j with { Mode = Mode.Split, Slice = Slice.HlsTs, Encrypt = true, Subs = "all" }));
            await Test("disk-full-report", async () =>
            {
                // Exercise the actual stderr classifier without filling a user's disk.
                var path = PathIn("No space left on device.mp4");
                try { await processor.Inspect(path); throw new Exception("expected missing input"); }
                catch (IOException ex) { Require(!ex.Message.Contains("磁盘空间不足"), "false ENOSPC"); }
                try { Processor.CheckExit("ffmpeg", -28, "[out#0/mp4] Error writing trailer: No space left on device\n"); throw new Exception("expected ENOSPC"); }
                catch (IOException ex) { Require(ex.Message.Contains("磁盘空间不足"), "ENOSPC handling"); }
            });
        }
        else if (args[0] == "matrix")
        {
            var quick = j with { Mode = Mode.Trim, End = .64, Heights = [180] };
            foreach (string format in new[] { "mp4", "mov" })
                await Test("faststart-" + format, async () =>
                {
                    await Single(j with { Format = format });
                    var dir = await processor.Run(j with { Mode = Mode.Split, Format = format, Parameter = "2" });
                    var parts = Directory.GetFiles(dir, "*." + format);
                    Require(parts.Length == 2, "expected two independent segments");
                    foreach (var part in parts) { CheckFastStart(part); Decode(part); }
                });
            foreach (string codec in new[] { "h264", "hevc", "av1" })
                foreach (string format in new[] { "mp4", "mkv", "mov", "ts" })
                    await Test(codec + "-" + format, async () =>
                    {
                        var task = quick with { Codec = codec, Format = format };
                        if (codec == "av1" && format is "mov" or "ts") { await Reject(task); return; }
                        var output = await Single(task);
                        var result = await processor.Inspect(output);
                        Require(result.Video.Codec == codec && result.Audio.Single().Codec == "aac", "codec mismatch");
                    });
            await Test("av1-cpu-bitrate", async () =>
            {
                var output = await Single(quick with { Codec="av1", Device="cpu", Bitrate=750 });
                Require((await processor.Inspect(output)).Video.Codec=="av1", "SVT-AV1 bitrate mode");
            });
            foreach (int height in new[] { 240, 360, 480, 720, 1080, 1440, 2160, 4320 })
                await Test("scale-" + height, async () =>
                {
                    var output = await Single(quick with { Heights = [height], End = height > 1080 ? .16 : .6 });
                    var result = await processor.Inspect(output);
                    Require(result.Video.Height == height && Math.Abs(result.Video.Width - height * 16 / 9d) <= 1, "scale");
                });
            foreach (int fps in new[] { 24, 25, 30, 50, 60 })
                await Test("fps-" + fps, async () =>
                {
                    var file = await Single(j with { Fps = fps, Bitrate = 750 });
                    var rate = Tool("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=r_frame_rate", "-of", "csv=p=0", file).Trim();
                    Require(rate == fps + "/1", rate);
                });
            long prev = long.MaxValue;
            foreach (int q in new[] { 18, 20, 22, 25, 28, 32 })
                await Test("quality-" + q, async () =>
                {
                    var file = await Single(j with { Quality = q });
                    long size = new FileInfo(file).Length;
                    Require(size < prev, "quality does not affect size"); prev = size;
                });
            await Test("qsv-hevc", async () =>
            {
                if (!await Processor.Supports("hevc", "qsv")) throw new Exception("device unavailable");
                await Single(j with { Codec = "hevc", Device = "qsv" });
            });
            foreach (string resolution in new[] { "3840x2160", "7680x4320" })
                await Test("10bit-" + resolution, async () =>
                {
                    var input = PathIn(resolution + ".mkv");
                    FF("-f", "lavfi", "-i", $"color=c=orange:s={resolution}:r=10:d=0.5,format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc", "-pix_fmt", "yuv420p10le", "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "pools=4:frame-threads=1:log-level=error:colorprim=9:transfer=16:colormatrix=9", "-color_primaries", "bt2020", "-color_trc", "smpte2084", "-colorspace", "bt2020nc", input);
                    var copy = await Single(j with { Files = [input], Format = "mkv", Fast = true });
                    var stats = Tool("ffprobe", "-v", "error", "-show_entries", "stream=pix_fmt,color_transfer", "-of", "compact", copy);
                    Require(stats.Contains("yuv420p10le") && stats.Contains("smpte2084"), "HDR copy");
                    var scaled = await processor.Inspect(await Single(j with { Files = [input], Heights = [720] }));
                    Require(scaled.Video.Height == 720, "HDR scaling");
                });
            await Test("all-variants", async () =>
            {
                var dir2 = await processor.Run(j with { Heights = [0, 240, 360, 480] });
                Require(Directory.GetFiles(dir2).Length == 4, "variants");
                foreach (string f in Directory.GetFiles(dir2)) Decode(f);
            });
            await Test("copy-audio-video", async () =>
            {
                var output = await Single(j with { Audio = "all", Format = "mkv", Fast = true, Subs = "all" });
                string HashStreams(string path) => Tool("ffmpeg", "-v", "error", "-i", path, "-map", "0:v", "-map", "0:a", "-c", "copy", "-f", "streamhash", "-hash", "sha256", "-");
                Require(HashStreams(video) == HashStreams(output), "different packets");
            });
            await Test("audio-none", async () => Require(!(await processor.Inspect(await Single(j with { Audio = "" }))).Audio.Any(), "unexpected audio"));
            await Test("stream-index", async () => Require((await processor.Inspect(await Single(j with { Audio = "2", Subs = "3" }))).Audio.Single().Language == "chi", "selection"));
            foreach (var slice in new[] { Slice.HlsTs, Slice.HlsMp4 })
            foreach (bool external in new[] { false, true })
            await Test($"{slice}-second-audio-burn-{(external ? "external" : "embedded")}", async () =>
            {
                var black = PathIn($"{slice}-{external}.mkv");
                FF("-f", "lavfi", "-i", "color=black:s=640x360:r=25:d=4", "-i", video,
                    "-map", "0:v", "-map", "1:a", "-map", "1:s", "-c", "copy", "-c:v", "libx264", black);
                var folder = await processor.Run(j with
                {
                    Files = [black], Mode = Mode.Split, Slice = slice, Parameter = "1", Audio = "2",
                    Burn = true, Subs = external ? "" : "first",
                    External = external ? Path.Combine(Path.GetDirectoryName(video)!, "字幕.srt") : ""
                });
                var entry = Path.Combine(folder, "index.m3u8");
                var master = File.ReadAllText(entry);
                Require(Regex.Matches(master, "TYPE=AUDIO").Count == (slice==Slice.HlsTs ? 0 : 1) && !master.Contains("TYPE=SUBTITLES"), "unexpected tracks");
                // Measure the steady tone away from AAC priming and end padding.
                var stats = Tool("ffmpeg", "-hide_banner", "-xerror", "-i", entry,
                    "-map", "0:v:0", "-map", "0:a:0", "-af", "atrim=start=1:end=3,aresample=44100,astats",
                    "-vf", "fps=1,signalstats,metadata=print:key=lavfi.signalstats.YMAX", "-f", "null", "-");
                var rate = double.Parse(Regex.Match(stats, @"Zero crossings rate: ([0-9.]+)").Groups[1].Value);
                Require(Math.Abs(rate * 44100 / 2 - 880) < 25, "expected second tone at 880 Hz");
                var peaks = Regex.Matches(stats, @"YMAX=(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToArray();
                Require(peaks.Length >= 4 && peaks[0] > 150 && peaks[1] > 150 && peaks[3] < 40,
                    "expected white subtitles across segment boundary then black, got " + string.Join(",", peaks));
            });
            await Test("external-burn", async () =>
            {
                var path = PathIn("Tom's [字幕],你好.srt");
                File.Copy(Path.Combine(Path.GetDirectoryName(video)!, "字幕.srt"), path);
                await Single(j with { Burn = true, External = path });
            });
            await Test("srt-convert-movtext", async () =>
            {
                var path = await Single(j with { Subs = "all" });
                var back = await processor.Inspect(await Single(j with { Files = [path], Format = "mkv", Fast = true, Subs = "all" }));
                Require(back.Subs.Single().Codec == "subrip", "subtitle copy");
            });
            await Test("no-such-media", () => Reject(j with { Files = [PathIn("gone.mp4")] }));
            await Test("hls-invalid-encryption", () => Reject(j with { Mode = Mode.Split, Slice = Slice.HlsMp4, Encrypt = true }));
            await Test("hls-invalid-name", () => Reject(j with { Mode = Mode.Split, Prefix = "../outside" }));
            await Test("invalid-time-order", () => Reject(j with { Mode = Mode.Split, Slice = Slice.Times, Parameter = "3,2" }));
            await Test("invalid-quality", () => Reject(j with { Heights = [321] }));
            await Test("invalid-crop", () => Reject(j with { Mode = Mode.Trim, Crop = "1,2,50,50" }));
            await Test("short-input-join", async () =>
            {
                var output = await processor.Inspect(await Single(j with { Mode = Mode.Compose, Layout = Layout.Intro, Extra = silent, EndClip = silent }));
                Require(Math.Abs(output.Duration - 12) < .25, "intro or tail missing");
            });
            await Test("fast-trim", async () =>
            {
                string path = await Single(j with { Mode = Mode.Trim, Fast = true, Start = 1, End = 3 });
                var output = await processor.Inspect(path);
                Require(Math.Abs(output.Duration - 2) < .06, "fast trim");
                string reference = Tool("ffmpeg", "-v", "error", "-ss", "1", "-i", video, "-t", "2", "-map", "0:v", "-f", "hash", "-");
                Require(reference == Tool("ffmpeg", "-v", "error", "-i", path, "-map", "0:v", "-f", "hash", "-"), "frame content mismatch");
            });
            foreach (var type in new[] { Slice.HlsTs, Slice.HlsMp4 })
                await Test("vod-" + type, async () =>
                {
                    var path = await processor.Run(j with { Mode = Mode.Split, Slice = type, Heights = [180, 360], Prefix = "测试片段", Audio = "all", Subs = "all", Parameter = "1" });
                    var master = Path.Combine(path, "index.m3u8");
                    Require(Directory.GetFiles(path, "*.m3u8").Single() == master, "unexpected HLS entry point");
                    Decode(master);
                    var text = File.ReadAllText(master);
                    Require(text.Contains("RESOLUTION=640x360") && text.Contains("RESOLUTION=320x180") && text.Contains("SUBTITLES="), "bad master");
                    foreach (var f in Directory.GetFiles(path, "index.m3u8", SearchOption.AllDirectories))
                    {
                        if (f == master) continue;
                        Require(File.ReadAllText(f).Contains("#EXT-X-ENDLIST"), "VOD");
                        if (f.Contains("subtitles")) continue;
                        Require(File.ReadAllText(f).Contains("测试片段_00000"), "prefix");
                        if (f.Contains("180p") || f.Contains("360p")) Require(File.ReadAllLines(f).Count(x => x.StartsWith("#EXTINF")) == 4, "bad slice count");
                    }
                });
        }
        else throw new ArgumentException("unknown suite");
        return failures;
    }
}
