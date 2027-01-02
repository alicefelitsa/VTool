using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Windows;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    // Only rewrite the header of short test clips generated in the isolated test directory.
    static async Task CreateImportSamples(string fixtures)
    {
        Directory.CreateDirectory(fixtures);
        foreach (var (name, layout) in new[] { ("broken", "5.1(side)"), ("mono", "mono"), ("stereo", "stereo") })
        {
            var normal = Path.Combine(fixtures, name == "broken" ? "good.mp4" : name + "-source.mp4");
            string tones = layout == "5.1(side)"
                ? "aevalsrc=0.1*sin(2*PI*300*t)|0.1*sin(2*PI*400*t)|0.1*sin(2*PI*500*t)|0.1*sin(2*PI*80*t)|0.1*sin(2*PI*600*t)|0.1*sin(2*PI*700*t):s=48000:d=6:c=5.1(side)"
                : "sine=frequency=500:sample_rate=48000:duration=2,aformat=channel_layouts=" + layout;
            using var process = Process.Start(new ProcessStartInfo("ffmpeg") {
                CreateNoWindow = true, UseShellExecute = false,
                ArgumentList = { "-nostdin", "-n", "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=24:d=6",
                    "-f", "lavfi", "-i", tones, "-shortest", "-c:v", "libx264", "-preset", "ultrafast", "-threads", "2",
                    "-g", "48", "-c:a", "aac", "-movflags", "empty_moov+frag_keyframe+default_base_moof+skip_trailer", normal }
            })!;
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new Exception("无法生成 AAC 测试片");
            byte[] source = File.ReadAllBytes(normal);
            int start = source.AsSpan().IndexOf("esds"u8) - 4;
            int length = BinaryPrimitives.ReadInt32BigEndian(source.AsSpan(start));
            byte[] descriptor = Convert.FromHexString("000000276573647300000000031900020004114015000600000600000006000005021180060102");
            foreach (var type in new[] { "moov", "trak", "mdia", "minf", "stbl", "stsd", "mp4a" })
            {
                int pos = source.AsSpan(0, start).LastIndexOf(System.Text.Encoding.ASCII.GetBytes(type)) - 4;
                int size = BinaryPrimitives.ReadInt32BigEndian(source.AsSpan(pos));
                BinaryPrimitives.WriteInt32BigEndian(source.AsSpan(pos), size + descriptor.Length - length);
                if (type == "mp4a") source[pos + 24] = source[pos + 25] = 0;
            }
            byte[] data = [..source[..start], ..descriptor, ..source[(start + length)..]];
            File.WriteAllBytes(Path.Combine(fixtures, name + ".mp4"), data);
            if (name != "broken") continue;
            File.WriteAllBytes(Path.Combine(fixtures, "unrecognized.mp4"), data[..20]);
            data[start + 34] = 0x12;
            File.WriteAllBytes(Path.Combine(fixtures, "unsupported.mp4"), data);
        }
    }

    async Task ImportSmoke(string folder)
    {
        string fixtures = Path.Combine(folder, "fixtures");
        await CreateImportSamples(fixtures);
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }
        var messages = new List<string>();
        EventManager.RegisterClassHandler(typeof(PromptDialog), LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not PromptDialog d) return;
            messages.Add(d.Title + "\n" + d.Details.Text);
            d.Dispatcher.BeginInvoke(() =>
            {
                CaptureWindow(d, Path.Combine(folder, "import.png"));
                d.DialogResult = true;
            });
        }));
        for (int i = 0; !Device.IsEnabled && i < 200; i++) await Task.Delay(100);
        playTone = _ => {};
        string Sample(string name) => Path.Combine(fixtures, name + ".mp4");
        string bad = Sample("broken"), normal = Sample("good");
        await Import([bad, Sample("unsupported"), normal, Sample("unrecognized"), bad]);
        Check(assets.Count == 2 && assets[0].Path == bad && assets[1].Path == normal, Status.Text + string.Join("",messages));
        Check(messages.Count == 1 && messages[0].Contains("unsupported.mp4") && messages[0].Contains("AAC") &&
            messages[0].Contains("unrecognized.mp4") && !messages[0].Contains("broken.mp4"),"failure details");
        Check(assets[1].Source.InputPath == normal && assets[0].Source.InputPath != bad, "source identity");
        Check((await processor.Inspect(bad)).InputPath == assets[0].Source.InputPath, "cache reuse");
        CheckFiles(assets);
        Output.Text = folder;
        await EnqueueVideo(false);
        Check(queue.Count == 2 && queue[0].Job.Files.Single() == bad && queue[1].Job.Files.Single() == normal, "queue paths");
        Volume.Value = 0;
        OpenPreview(assets[0], 0, false);
        for (int i = 0; player.Time < 500 && i < 80; i++) await Task.Delay(100);
        Check(player.Time >= 500 && player.AudioTrackCount > 0, $"preview {player.State} {player.Time}");
        player.Stop();
        var job = new Job { Files = [bad], Output = folder, Device = "cpu" };
        await processor.RunTask(job);
        await processor.RunTask(job with { Fast = true, OutputName = "copy" });
        await processor.RunTask(job with { Mode = Mode.Split, Slice = Slice.HlsTs, Parameter = "2" });
        await processor.RunTask(job with { Mode = Mode.Compose, Layout = Layout.Join, Files = [normal,bad] });
        foreach (var (name, channels) in new[] { ("mono", 1), ("stereo", 2), ("broken", 6) })
        {
            var recovered = await processor.Inspect(Sample(name));
            Check(recovered.Audio.Single().Channels == channels, name + " input channels");
            if (channels == 6) continue;
            await processor.RunTask(job with { Files = [Sample(name)], OutputName = name });
            var result = await processor.Inspect(Path.Combine(folder, name + ".mp4"));
            Check(result.Audio.Single().Channels == channels, name + " output channels");
        }
        if (Environment.GetEnvironmentVariable("VTOOL_IMPORT_PAIR") is string pair)
        {
            var paths = pair.Split(Path.PathSeparator);
            await Import(paths);
            Check(messages.Count == 1 && assets.Count == 4 && assets.Skip(2).Select(a=>a.Path).SequenceEqual(paths)
                && assets[2].Source.InputPath != paths[0] && assets[3].Source.InputPath == paths[1], Status.Text);
            Check(assets[2].Source.Audio.Single().Codec == "aac", "real AAC");
            File.WriteAllText(Path.Combine(folder,"pair.txt"),Status.Text);
        }
    }
}
