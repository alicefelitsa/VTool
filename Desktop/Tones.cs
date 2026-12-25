using System.IO;
using System.Media;
using System.Windows;
using Serilog;

namespace Studio;

public partial class MainWindow
{
    static readonly string[] ToneIds = ["dew", "bubble", "glass", "wood", "mist", "off"];
    bool batchFailed;
    Action<string> playTone = PlayTone;

    void SetupTones()
    {
        Init(Tone, "清露", "气泡", "风铃", "木敲", "薄雾", "关闭");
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

    static Stream ToneStream(string id) =>
        typeof(MainWindow).Assembly.GetManifestResourceStream($"Tones.{id}.wav")
        ?? throw new InvalidDataException("提示音资源缺失");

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
