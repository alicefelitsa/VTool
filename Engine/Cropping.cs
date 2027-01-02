namespace VideoEngine;

public readonly record struct CropArea(int X, int Y, int Width, int Height)
{
    public override string ToString() => $"{X},{Y},{Width},{Height}";

    public static CropArea Full(Track video) => new(0, 0, video.Width & ~1, video.Height & ~1);

    public static CropArea Parse(string text, Track video)
    {
        var full = Full(video);
        if (text == "") return full;
        var values = text.Replace('，', ',').Split(',').Select(s => int.TryParse(s, out int n) ? n : -1).ToArray();
        if (values is not [int x, int y, int w, int h] || values.Any(v => v < 0 || v % 2 != 0) ||
            w == 0 || h == 0 || x > full.Width - w || y > full.Height - h)
            throw new ArgumentException($"请输入偶数 X,Y,宽,高，范围不能超出 {video.Width}×{video.Height}。");
        return new(x,y,w,h);
    }
}

public partial class Processor
{
    public static async Task<CropArea> DetectBorders(Source source, double start, double end, CancellationToken token)
    {
        if (end == 0) end = source.Duration;
        Check(double.IsFinite(start) && double.IsFinite(end) && start >= 0 && end > start &&
            end <= source.Duration + .1, "请检查起止时间及视频时长。");
        var full = CropArea.Full(source.Video);
        var samples = new List<CropArea>();
        // Probe the decoded source after autorotation, never the letterboxed player surface.
        foreach (double fraction in new[] { .1, .3, .5, .7, .9 })
        {
            double time = start + (end - start) * fraction;
            var output = await Execute("ffmpeg", ["-nostdin","-v","error","-threads","2","-ss",Num(time),
                "-i",source.InputPath,"-map","0:" + source.Video.Index,"-vf",
                "cropdetect=limit=24:round=2:skip=0,metadata=mode=print:file=-",
                "-frames:v","1","-f","null","-"], token).ConfigureAwait(false);
            var data = output.Split('\n').Where(s => s.StartsWith("lavfi.cropdetect."))
                .TakeWhile(s => !s.StartsWith("lavfi.cropdetect.limit="))
                .Select(s => s.Split('=')).Where(p => p.Length == 2).ToLookup(p => p[0], p => p[1]);
            int Read(string key) => int.TryParse(data["lavfi.cropdetect."+key].FirstOrDefault(),out int n) ? n : -1;
            int x=Read("x1"), y=Read("y1"), right=Read("x2")+1, bottom=Read("y2")+1;
            if (x<0 || y<0 || right-x<full.Width/4 || bottom-y<full.Height/4) continue;
            x &= ~1; y &= ~1;
            right=Math.Min(full.Width,(right+1)&~1);
            bottom=Math.Min(full.Height,(bottom+1)&~1);
            samples.Add(new(x,y,right-x,bottom-y));
        }
        Check(samples.Count >= 3,"有效画面不足，请手动框选。");
        // Keep the union to avoid cutting into content on shots with different borders.
        int left=samples.Min(s=>s.X), top=samples.Min(s=>s.Y);
        return new(left,top,samples.Max(s=>s.X+s.Width)-left,samples.Max(s=>s.Y+s.Height)-top);
    }
}
