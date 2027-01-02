using VideoEngine;
using System.Diagnostics;
using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["caption-models", var cache])
{
    var models = new CaptionModels(cache);
    foreach (var translate in new[] {false,true})
        await models.Install(new(),translate,Console.WriteLine,default);
    await models.Install(new(Recognition:SpeechModel.LargeV2),false,Console.WriteLine,default);
    await models.Install(new(Language:"ja"),true,Console.WriteLine,default);
    return 0;
}
if (args is ["caption-timing"])
{
    CaptionTests.Timing();
    return await CaptionTests.AudioTiming();
}
if (args is ["captions", var samples]) return await CaptionTests.Run(samples);
if (args.Length > 0) return await Acceptance.Run(args);
var root = Directory.CreateDirectory(Path.GetFullPath("work/验证 素材")).FullName;
string video = Path.Combine(root, "双音轨.mkv"), sub = Path.Combine(root, "字幕.srt"), other = Path.Combine(root, "静音.mp4"), png = Path.Combine(root, "图标.png");
void FF(params string[] args)
{
    var si = new ProcessStartInfo("ffmpeg") { UseShellExecute = false };
    foreach (var a in new[] { "-y", "-v", "error", "-xerror" }.Concat(args)) si.ArgumentList.Add(a);
    using var p = Process.Start(si)!; p.WaitForExit(); if (p.ExitCode != 0) throw new Exception("解码失败");
}
File.WriteAllText(sub, "1\n00:00:00,200 --> 00:00:02,500\n示例字幕\n");
FF("-f", "lavfi", "-i", "testsrc2=s=640x360:r=25:d=4", "-f", "lavfi", "-i", "sine=d=4", "-f", "lavfi", "-i", "sine=f=880:d=4", "-i", sub, "-map", "0", "-map", "1", "-map", "2", "-map", "3", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=chi", "-c:v", "libx264", "-g", "25", "-c:a", "aac", "-c:s", "srt", video);
FF("-i", video, "-an", "-sn", "-c:v", "copy", other);
FF("-i", video, "-frames:v", "1", png);
var e = new Processor();
var j = new Job { Files = [video], Output = root, Device = "cpu", Fallback = false };
var split = j with { Mode = Mode.Split, Parameter = "1" };
var mix = j with { Mode = Mode.Compose, Files = [video, other] };
int fail = 0;
async Task Test(string name, Job task, Func<Source, bool>? check = null, int n = 1, string? expected = null)
{
    try
    {
        var trace = new TraceProgress();
        var dir = await e.Run(task, trace);
        if (expected != null)
        {
            Console.WriteLine(name + " " + trace.Last);
            if (!trace.Last.Contains(expected)) throw new Exception("unexpected processing path");
        }
        var files = Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories).Where(x => (x.EndsWith(".mp4") && !x.EndsWith("init.mp4")) || x.EndsWith(".mkv") || x == Path.Combine(dir, "index.m3u8")).ToArray();
        if (files.Length != n) throw new Exception("文件数量 " + files.Length);
        foreach (var file in files)
        {
            FF([.. (task.Encrypt ? new[] { "-allowed_extensions", "m3u8,ts,bin" } : Array.Empty<string>()), "-i", file, "-map", "0:v", "-map", "0:a?", "-f", "null", "-"]);
            if (check != null && !check(await e.Inspect(file))) throw new Exception("输出参数错误");
        }
        Console.WriteLine("PASS " + name);
    }
    catch (Exception ex) { fail++; Console.WriteLine("FAIL " + name + " " + ex.Message); }
}
void RejectBeforeQueue(string name, Job job, Source source)
{
    try { Processor.CheckContainer(job, source); fail++; Console.WriteLine("FAIL " + name); }
    catch (ArgumentException) { Console.WriteLine("PASS " + name); }
}
// Duration alone misses a constant picture lag. Decode both streams and compare
// flash/tone onsets near the start, middle and end of an exact eight-second file.
var sync = Path.Combine(root, "sync.mp4");
FF("-f","lavfi","-i","color=black:s=320x180:r=30:d=8,drawbox=color=white:t=fill:enable='lt(mod(t+2,3),0.2)'",
    "-f","lavfi","-i","aevalsrc='if(lt(mod(t+2,3),0.2),0.4*sin(2*PI*900*t),0)':s=48000:d=8",
    "-c:v","libx264","-c:a","aac",sync);
foreach (int fps in new[] { 24, 25 })
{
    var output = (await e.RunTask(j with { Files=[sync], Fps=fps })).Single();
    var pixels = Path.Combine(root, $"flash-{fps}.raw");
    var tonePath = Path.Combine(root, $"tone-{fps}.pcm");
    FF("-i",output,"-map","0:v:0","-vf","scale=1:1,format=gray","-fps_mode","passthrough","-f","rawvideo",pixels,
        "-map","0:a:0","-ac","1","-ar","48000","-f","s16le",tonePath);
    var frames = File.ReadAllBytes(pixels);
    var audio = File.ReadAllBytes(tonePath);
    var info = await e.Inspect(output);
    bool aligned = info.Video.FrameRate == $"{fps}/1" && frames.Length == 8*fps && Math.Abs(info.Duration-8) < .01;
    foreach (int second in new[] { 1, 4, 7 })
    {
        int flash = Array.FindIndex(frames,(second-1)*fps,b => b > 128);
        int tone = (second-1)*48000;
        while (tone*2+1 < audio.Length && Math.Abs((int)BitConverter.ToInt16(audio,tone*2)) < 5000) tone++;
        aligned &= flash == second*fps && Math.Abs(tone/48000d - second) < .005;
    }
    if (!aligned) fail++;
    Console.WriteLine($"{(aligned ? "PASS" : "FAIL")} sync 30 -> {fps} fps, {frames.Length} frames");
}
var input = await e.Inspect(video);
RejectBeforeQueue("burn-two", j with { Burn = true, External = sub, Subs = "first" }, input);
RejectBeforeQueue("burn-none", j with { Burn = true }, input);
RejectBeforeQueue("trim-range", j with { Mode = Mode.Trim, Start = 5 }, input);
RejectBeforeQueue("image-sub-mp4", j with { Subs = "first" }, input with {
    Tracks = input.Tracks.Select(t => t.Type=="subtitle" ? t with { Codec="hdmv_pgs_subtitle" } : t).ToArray() });
var black = Path.Combine(root, "black.mp4");
FF("-f","lavfi","-i","color=black:s=640x360:r=25:d=3","-c:v","libx264",black);
var cropped = (await e.RunTask(j with { Files=[black], Mode=Mode.Trim, Start=.5, End=2,
    Crop="0,0,640,180", Burn=true, External=sub })).Single();
var stats = Path.Combine(root,"stats.txt");
FF("-i",cropped,"-vf","signalstats,metadata=print:key=lavfi.signalstats.YMAX:file='"+stats.Replace('\\','/').Replace(":","\\:")+"'","-f","null","-");
if (!File.ReadLines(stats).Any(line=>line.StartsWith("lavfi.signalstats.YMAX=") && int.Parse(line.Split('=')[1])>100))
{ fail++; Console.WriteLine("FAIL crop-burn"); }
else Console.WriteLine("PASS crop-burn");
var pal = Path.Combine(root,"pal.mp4");
FF("-f","lavfi","-i","color=white:s=720x576:r=25:d=3,setsar=16/15","-c:v","libx264",pal);
var joined = (await e.RunTask(mix with { Files=[black,pal], Fps=24 })).Single();
var joinedInfo = await e.Inspect(joined);
var area = await Processor.DetectBorders(joinedInfo,3.2,5.8,default);
if (area.Width != 480 || area.Height != 360 || joinedInfo.Video.FrameRate!="24/1")
{ fail++; Console.WriteLine($"FAIL PAL aspect {area} {joinedInfo.Video.FrameRate}"); }
else Console.WriteLine("PASS PAL aspect and explicit fps");
foreach(var layout in new[]{Layout.Join,Layout.Horizontal})
{
    var file=(await e.RunTask(mix with { Layout=layout })).Single();
    var fps=(await e.Inspect(file)).Video.FrameRate;
    if(fps!="25/1") { fail++; Console.WriteLine($"FAIL {layout} fps {fps}"); }
    else Console.WriteLine($"PASS {layout} fps");
}
await Test("tracks", j with { Subs = "all", Audio = "@chi|zho", Heights = [180, 240] }, s => s.Subs.Count() == 1 && s.Audio.Single().Language == "chi", 2);
await Test("burn", j with { Subs = "first", Burn = true });
await Test("crop", j with { Mode = Mode.Trim, Start = 1, End = 3, Crop = "20,20,320,240" }, s => s.Video.Width == 320 && Math.Abs(s.Duration - 2) < .09);
await Test("copy", j with { Format = "mkv", Fast = true, Audio = "all", Subs = "all" }, s => s.Audio.Count() == 2);
await Test("split", split, null, 4);
await Test("count", split with { Slice = Slice.Count, Parameter = "2" }, null, 2);
await Test("times", split with { Slice = Slice.Times, Parameter = "1,3", Fast = true }, null, 3);
await Test("HLS", split with { Slice = Slice.HlsTs, Heights = [180, 360], Audio = "all", Subs = "all" }, s => s.Audio.Count() == 2 && s.Tracks.Count(t => t.Type == "video") == 2);
await Test("fMP4", split with { Slice = Slice.HlsMp4 });
await Test("AES", split with { Slice = Slice.HlsTs, Encrypt = true });
// The first AAC track uses a normal header, the second uses an explicit PCE.
// Always open a later segment in a fresh decoder, without the first segment.
string pce = Path.Combine(root, "声道配置.mp4");
FF("-f","lavfi","-i","testsrc2=s=320x180:r=45:d=6","-f","lavfi","-i","sine=r=48000:d=6",
    "-f","lavfi","-i","anullsrc=r=48000:cl=5.1:d=6","-map","0:v","-map","1:a","-map","2:a",
    "-c:v","libx264","-g","45","-c:a","aac","-aac_pce:a:1","1",pce);
var inspected = await e.Inspect(pce);
string[] boundaries = ["#EXT-X-TARGETDURATION:6", "#EXTINF:6.000000,", "a.ts",
    "#EXTINF:5.900001,", "b.ts", "#EXTINF:6.499900,", "c.ts"];
if (!Processor.AlignSeekBoundaries(boundaries) || boundaries[0] != "#EXT-X-TARGETDURATION:7" ||
    boundaries[1] != "#EXTINF:5.999000," || boundaries[3] != "#EXTINF:5.900001," ||
    boundaries[5] != "#EXTINF:6.500900," || Processor.AlignSeekBoundaries(["#EXTINF:1.500000,", "a.ts"]))
    throw new Exception("HLS seek boundary rounding");
if (!Processor.HasProgramConfig("00000000: fff1 4c00 80ff", true) ||
    Processor.HasProgramConfig("00000000: fff1 4d80 80ff", true) ||
    Processor.HasProgramConfig("00000000: 1190 56e5 00", false))
    throw new Exception("AAC configuration bits");
if (Processor.NeedsTsAudioConversion(inspected, "first") || Processor.NeedsTsAudioConversion(inspected, "") ||
    !Processor.NeedsTsAudioConversion(inspected, "all") || inspected.Audio.Last().Channels != 6)
    throw new Exception("PCE track detection failed");
var direct = split with { Files = [pce], Fast = true, Audio = "2", Slice = Slice.HlsTs };
foreach (var job in new[] { direct, direct with { Audio = "all" }, direct with { Slice = Slice.HlsMp4 } })
{
    var trace = new TraceProgress();
    string folder = await e.Run(job,trace);
    bool ts = job.Slice == Slice.HlsTs;
    if (trace.Last.Contains("特殊音轨") != ts) throw new Exception("HLS audio path");
    string playlist = Path.Combine(folder, "index.m3u8");
    FF("-abort_on","empty_output_stream","-ss","2.45","-i",playlist,"-map","0:v:0","-map","0:a",
        "-t","0.4","-f","null","-");
    if (ts)
    {
        string part = Path.Combine(folder, job.Audio == "all" ? "audio1" : "", job.Prefix + "_00002.ts");
        if ((await e.Inspect(part)).Audio.Single() is not { Channels: 6, UsesAacPce: false })
            throw new Exception("PCE channels");
        FF("-abort_on","empty_output_stream","-i",part,"-map","0:a:0","-f","null","-");
    }
    Console.WriteLine($"PASS PCE seek {job.Slice} {job.Audio}");
}
await Test("PCE encrypted TS", direct with { Encrypt = true });
await Test("PCE normal track", direct with { Audio = "first" }, expected: "copy");
foreach (var layout in Enum.GetValues<Layout>()) await Test(layout.ToString(), mix with { Layout = layout, Files = layout == Layout.Grid ? [video, other, video, other] : mix.Files, Extra = layout switch { Layout.Text => "视频样例", Layout.Watermark => png, Layout.Audio => video, _ => other } }, s => layout is not (Layout.Join or Layout.Intro) || s.Duration > 7.9);
if (await Processor.Supports("h264", "qsv")) await Test("qsv", j with { Device = "qsv" });
var meta = Path.Combine(root, "chapters.txt");
File.WriteAllText(meta, ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=2000\ntitle=one\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=2000\nEND=4000\ntitle=two\n");
var chapters = Path.Combine(root, "chapters.mkv");
FF("-i", video, "-i", meta, "-map", "0", "-map_chapters", "1", "-c", "copy", chapters);
await Test("chapters", split with { Slice = Slice.Chapter, Files = [chapters] }, null, 2);
await Test("size", split with { Slice = Slice.Size, Parameter = "0.3", Fast = true }, null, 2);
await Test("external", j with { External = sub }, s => s.Subs.Count() == 1);
await Test("hevc", j with { Codec = "hevc", Bitrate = 650 }, s => s.Video.Codec == "hevc");
await Test("fallback", j with { Device = "unavailable", Fallback = true });
if (await Processor.Supports("h264", "qsv"))
{
    await Test("qsv HLS", split with { Slice = Slice.HlsTs, Device = "qsv", Heights = [180, 360] });
    await Test("qsv split", split with { Device = "qsv" }, null, 4);
}
if (Adapters.Intel([new(0, 0x8086, "UHD", 128), new(1, 0x10de, "NVIDIA", 24000),
    new(2, 0x8086, "Arc A770", 16000)]).First().Index != 2) throw new Exception("Arc selection");
foreach (var (device, frames, scale) in new[] { ("nvenc", "cuda", "scale_cuda"), ("amf", "d3d11", "scale_d3d11"), ("qsv", "qsv", "scale_qsv") })
{
    var gpu = Processor.Accelerator.For(device)!;
    if (gpu.Decode.Last() != frames || !gpu.Scale(input.Video, 180).StartsWith(scale + "=320:180:format=nv12"))
        throw new Exception("invalid GPU args");
    var hw = j with { Device = device };
    if (!await Processor.Supports("h264", device))
    {
        await Test(device + " unavailable", hw with { Fallback = true }, expected: "CPU 解码 → libx264");
        continue;
    }
    string path = gpu.Device + " 解码 → h264_" + device;
    if (device == "qsv" && !await Processor.Supports("h264", "nvenc"))
    {
        await Test("auto QSV", hw with { Device = "auto" }, expected: path);
        await Test("cached QSV", hw with { Device = "auto" }, expected: path);
    }
    await Test(device + " original", hw, s => s.Video.Width == 640 && s.Duration > 3.9, expected: path);
    await Test(device + " resized", hw with { Heights = [180] }, s => s.Video.Width == 320 && s.Video.Height == 180, expected: path + " · GPU 缩放");
    await Test(device + " crop", hw with { Mode = Mode.Trim, Crop = "0,0,480,240" }, s => s.Video.Width == 480, expected: path);
    await Test(device + " burn", hw with { Burn = true, External = sub }, expected: path);
    await Test(device + " join", mix with { Device = device, Layout = Layout.Join }, s => s.Duration > 7.9, expected: path);
    await Test(device + " AES", hw with { Mode = Mode.Split, Slice = Slice.HlsTs, Heights = [180], Encrypt = true }, expected: path + " · GPU 缩放");
    var sw = Path.Combine(root, device + "-software.mkv");
    FF("-i", video, "-c:v", "ffv1", "-an", sw);
    await Test(device + " software input", hw with { Files = [sw], Heights = [180] },
        s => s.Video.Height == 180 && s.Duration > 3.9, expected: "CPU 解码 → h264_" + device + " · GPU 缩放");
    await Test(device + " copy", hw with { Fast = true }, expected: "copy");
}
string cancelRoot = Path.Combine(root, Guid.NewGuid().ToString("N"));
using var cts = new CancellationTokenSource();
try
{
    await e.Run(j with { Output = cancelRoot }, new CancelProgress(cts), cts.Token);
    fail++; Console.WriteLine("FAIL cancel");
}
catch (OperationCanceledException)
{
    if (Directory.Exists(cancelRoot) && Directory.EnumerateFileSystemEntries(cancelRoot).Any()) { fail++; Console.WriteLine("FAIL cleanup"); }
    else Console.WriteLine("PASS cancel cleanup");
}
return fail;
class CancelProgress(CancellationTokenSource source) : IProgress<Update>
{
    public void Report(Update update) => source.Cancel();
}

class TraceProgress : IProgress<Update>
{
    public string Last = "";
    public void Report(Update update) => Last = update.Status;
}
