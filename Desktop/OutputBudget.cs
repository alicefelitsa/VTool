using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    (string Head, string Tail)? clipPaths;
    Asset[]? clips;
    readonly Dictionary<(string Head, string Tail), Asset[]> clipCache = [];
    string clipHint = "";
    CancellationTokenSource? clipProbe;

    async void ReadClips((string Head, string Tail) paths)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        clipProbe = probe;
        clipPaths = paths;
        clipHint = "正在读取片头片尾，请稍候…";
        try
        {
            await Task.Delay(250, probe.Token);
            var list = new List<Asset>();
            foreach (string path in new[] { paths.Head, paths.Tail })
            {
                if (path == "") continue;
                if (!System.IO.File.Exists(path)) throw new ArgumentException();
                list.Add(new Asset(await processor.Inspect(path, probe.Token)));
            }
            if (!probe.IsCancellationRequested) clips = clipCache[paths] = list.ToArray();
        }
        catch (Exception) when (probe.IsCancellationRequested) { }
        catch (Exception) { clipHint = "无法读取片头或片尾，请检查视频文件。"; }
        finally
        {
            if (clipProbe == probe) clipProbe = null;
        }
        if (!probe.IsCancellationRequested) UpdateRateHint();
    }

    record struct Budget(double Seconds, double Bytes, int Tracks)
    {
        public int Rate(int percent, string format)
        {
            double kbps = Bytes * 8 / 1000 / Seconds * percent / 100 * (format == "ts" ? .90 : .97)
                - Processor.AudioKbps * Tracks;
            if (!double.IsFinite(kbps) || kbps < 50 || kbps > 1000000)
                throw new ArgumentException("目标码率超出范围，请调整输出文件大小或音轨。");
            return (int)kbps;
        }
    }

    static double TrimTime(string text)
    {
        if (text == "") return 0;
        if (!double.TryParse(text, out double value) || !double.IsFinite(value) || value < 0)
            throw new ArgumentException("请填写有效的起止秒数。");
        return value;
    }

    Budget Estimate(Asset asset, string audio, PageOptions? settings = null)
    {
        Layout? layout = mode == Mode.Compose ? (Layout)LayoutMode.SelectedIndex : null;
        bool mix = layout is Layout.Horizontal or Layout.Vertical or Layout.Grid;
        IReadOnlyList<Asset> inputs = mix || layout == Layout.Join ? JobInputs() : [asset];
        if (mix || layout == Layout.Join)
        {
            int required = layout == Layout.Grid ? 4 : 2;
            if (inputs.Count < required || mix && inputs.Count != required)
                throw new ArgumentException(layout == Layout.Join ? "拼接请至少选择两个视频。" : $"此布局需要选中 {required} 个视频。");
            asset = inputs[0];
        }
        static double Duration(Asset part) => double.IsFinite(part.Source.Duration) && part.Source.Duration > 0
            ? part.Source.Duration : throw new ArgumentException($"无法获取 {part.Name} 的时长。");
        double duration = Duration(asset);
        if (layout is Layout.Join or Layout.Intro)
        {
            IEnumerable<Asset> parts = inputs;
            if (layout == Layout.Intro)
            {
                var paths = (settings?.Extra ?? Extra.Text, settings?.Tail ?? EndClip.Text);
                if (paths == ("","")) throw new ArgumentException("请选择片头或片尾。");
                if (settings != null && clipCache.TryGetValue(paths, out var cached))
                    parts = cached.Prepend(asset);
                else
                {
                    if (clipPaths != paths)
                    {
                        clipProbe?.Cancel();
                        clips = null;
                        ReadClips(paths);
                    }
                    if (clips == null) throw new ArgumentException(clipHint);
                    parts = clips.Prepend(asset);
                }
            }
            double total = 0, bytes = 0;
            int tracks = 0;
            foreach (var part in parts)
            {
                total += Duration(part);
                bytes += part.Bytes;
                if (audio == "" || !part.Source.Audio.Any()) continue;
                string rule = layout == Layout.Intro && part.Path != asset.Path ? "first" : audio;
                tracks = Math.Max(tracks, Processor.AudioCount(part.Source, rule));
                if (tracks > 1) throw new ArgumentException("拼接每段仅支持一条音轨。");
            }
            return new(total, bytes, tracks);
        }
        double seconds = mix ? inputs.Min(Duration) : duration;
        if (mode == Mode.Trim)
        {
            double start = TrimTime(settings?.Start ?? Start.Text), end = TrimTime(settings?.End ?? End.Text);
            if (end == 0) end = duration;
            if (end <= start || end > duration + .1) throw new ArgumentException($"请检查 {asset.Name} 的起止时间。");
            seconds = end - start;
        }
        int count = layout == Layout.Audio ? 1 : Processor.AudioCount(asset.Source, audio);
        return new(seconds, asset.Bytes * (seconds / duration), count);
    }
}
