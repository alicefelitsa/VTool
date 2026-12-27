using VideoEngine;
using System.Diagnostics;
using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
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
async Task Test(string name, Job task, Func<Source, bool>? check = null, int n = 1)
{
    try
    {
        var dir = await e.Run(task);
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
