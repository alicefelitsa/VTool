using System.IO;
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
        Tone.SelectedIndex = Math.Max(0, Array.IndexOf(ToneIds, store.Load<string>("completionTone")));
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
                foreach (var (label,file) in new[]{("Codex","codex-notification.wav"),("Codex 经典","codex-classic.wav")})
                {
                    var path = Path.Combine(root,"app","resources",file);
                    if (File.Exists(path)) tones[label] = path;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Debug(ex, "未能读取可选 Codex 提示音");
        }
        return tones;
    }

    static Stream ToneStream(string id)
    {
        if (LocalTones.TryGetValue(id,out var file))
        {
            try { return File.OpenRead(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { id = "dew"; }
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
