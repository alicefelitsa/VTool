using System.IO;
using System.Diagnostics;
using System.Buffers.Binary;
using System.Media;
using System.Windows;
using Microsoft.Win32;
using Serilog;

namespace Studio;

public partial class MainWindow
{
    static readonly Dictionary<string,string> LocalTones = FindCodexTones();
    static readonly string[] ToneIds = ["dew", "bubble", "glass", "wood", "mist", .. LocalTones.Keys, "off"];
    bool batchFailed;
    Action<string> playTone = PlayTone;

    void SetupTones()
    {
        Init(Tone, ["清露", "气泡", "风铃", "木敲", "薄雾", .. LocalTones.Keys, "关闭"]);
        var saved = store.Load<string>("completionTone");
        Tone.SelectedIndex = Math.Max(0, Array.IndexOf(ToneIds, saved == "Codex 经典" ? "Codex" : saved));
        Audition.IsEnabled = ToneIds[Tone.SelectedIndex] != "off";
        Tone.SelectionChanged += (_, _) =>
        {
            if (Tone.SelectedIndex < 0) return;
            string id = ToneIds[Tone.SelectedIndex];
            Audition.IsEnabled = id != "off";
            store.Save("completionTone", id);
        };
    }

    void PreviewTone(object sender, RoutedEventArgs e)
    {
        if (Audition.IsEnabled) playTone(ToneIds[Tone.SelectedIndex]);
    }

    void NotifyBatch()
    {
        if (Tone.SelectedIndex < 0 || ToneIds[Tone.SelectedIndex] == "off") return;
        playTone(batchFailed ? "warning" : ToneIds[Tone.SelectedIndex]);
    }

    static Dictionary<string,string> FindCodexTones()
    {
        var tones = new Dictionary<string,string>();
        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (packages == null) return tones;
            foreach (string name in packages.GetSubKeyNames().Where(n => n.StartsWith("OpenAI.Codex_") && n.EndsWith("_2p2nqsd0c76g0")))
            {
                using var package = packages.OpenSubKey(name);
                if (package?.GetValue("PackageRootFolder") is not string root || !Path.IsPathFullyQualified(root) ||
                    root.StartsWith(@"\\") || !string.Equals(Path.GetFileName(root), name, StringComparison.OrdinalIgnoreCase)) continue;
                var path = Path.Combine(root,"app","resources","codex-notification.wav");
                if (File.Exists(path)) tones["Codex"] = path;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Debug(ex, "未能读取可选 Codex 提示音");
        }
        return tones;
    }

    static readonly Lazy<byte[]> ExtendedCodex = new(() => ExtendTone(LocalTones["Codex"]));

    static byte[] ExtendTone(string file)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        var info = new ProcessStartInfo(File.Exists(exe) ? exe : "ffmpeg")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-v", "error", "-f", "wav", "-i", file,
                "-af", "atempo=0.61,aecho=0.85:0.8:235|510|810:0.42|0.29|0.24,apad,afade=t=out:st=1.04:d=0.16",
                "-t", "1.2", "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", "-bitexact", "-f", "wav", "pipe:1" }
        };
        using var p = Process.Start(info)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var stop = timeout.Token.Register(() =>
        {
            try { if (!p.HasExited) p.Kill(); }
            catch (Exception ex) { Log.Debug(ex, "停止提示音处理失败"); }
        });
        using var buffer = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(buffer);
        p.WaitForExit();
        var wav = buffer.ToArray();
        if (p.ExitCode != 0 || wav.Length != 44 + 57600 * 4 || !wav.AsSpan(36,4).SequenceEqual("data"u8))
            throw new InvalidDataException("无法生成 Codex 提示音");
        // A pipe is not seekable. Finalize the RIFF sizes for SoundPlayer.
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), wav.Length - 44);
        return wav;
    }

    static Stream ToneStream(string id)
    {
        if (id == "Codex" && LocalTones.ContainsKey(id))
        {
            try { return new MemoryStream(ExtendedCodex.Value, writable:false); }
            catch (Exception ex) { Log.Warning(ex, "延长提示音失败，改用清露"); id = "dew"; }
        }
        return typeof(MainWindow).Assembly.GetManifestResourceStream($"Tones.{id}.wav")
            ?? throw new InvalidDataException("提示音资源缺失");
    }

    static void PlayTone(string id)
    {
        _ = Task.Run(() =>
        {
            try
            {
                using var stream = ToneStream(id);
                using var sound = new SoundPlayer(stream);
                sound.PlaySync();
            }
            catch (Exception ex) { Log.Warning(ex, "播放提示音失败 {Tone}", id); }
        });
    }
}
