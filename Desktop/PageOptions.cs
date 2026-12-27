using System.Windows;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    const int AutoQuality = 4;
    // Preserve saved IDs (18/22/28/32/auto) even though auto is first in the menu.
    int QualityId
    {
        get => Quality.SelectedIndex == 0 ? AutoQuality : Quality.SelectedIndex - 1;
        set => Quality.SelectedIndex = value switch { AutoQuality => 0, >= 0 and < AutoQuality => value + 1, _ => 0 };
    }


    record PageOptions
    {
        public string Name { get; init; } = "";
        public int Format { get; init; }
        public int CopyFormat { get; init; }
        public int Codec { get; init; }
        public int Quality { get; init; } = AutoQuality;
        public int Fps { get; init; }
        public int[] Heights { get; init; } = [0];
        public string Device { get; init; } = "auto";
        public bool Fast { get; init; }
        public bool Fallback { get; init; } = true;
        public int Target { get; init; }
        public string Rate { get; init; } = "";
        public int Audio { get; init; }
        public int Subs { get; init; }
        public int[] AudioIds { get; init; } = [];
        public int[] SubIds { get; init; } = [];
        public string External { get; init; } = "";
        public bool Burn { get; init; }
    }

    readonly Dictionary<Mode, PageOptions> pages = [];
    bool applyingPage;
    int detectionId;
    string preferredDevice="auto";

    static int[] CheckedIds(Panel tracks) => tracks.Children.OfType<CheckBox>()
        .Where(c=>c.IsChecked==true).Select(c=>(int)c.Tag).ToArray();

    PageOptions CapturePage() => new()
    {
        Name=ExportName.Text, Format=Format.SelectedIndex, CopyFormat=CopyFormat.SelectedIndex, Codec=Codec.SelectedIndex,
        Quality=QualityId, Fps=Fps.SelectedIndex, Heights=SelectedHeights(),
        Device=Device.IsEnabled && Device.SelectedIndex>=0 ? available[Device.SelectedIndex] : preferredDevice,
        Fast=Fast.IsChecked==true, Fallback=Fallback.IsChecked==true,
        Target=SizeTarget.SelectedIndex, Rate=Bitrate.Text, Audio=AudioRule.SelectedIndex, Subs=SubRule.SelectedIndex,
        AudioIds=CheckedIds(AudioTracks), SubIds=CheckedIds(SubTracks), External=External.Text, Burn=Burn.IsChecked==true
    };

    void LoadPages()
    {
        preferredDevice=store.Load<string>("device") ?? "auto";
        foreach (var page in Enum.GetValues<Mode>())
        {
            var saved=store.Load<PageOptions>("page."+page);
            saved ??= page==Mode.Encode ? CapturePage() with { Device=preferredDevice } : new PageOptions();
            // Older versions saved standard even on untouched pages. Keep the earlier split migration independent.
            if (saved.Quality==1 && !store.Load<bool>(page==Mode.Split ? "splitAutoDefault" : "sourceRateDefault"))
                saved=saved with { Quality=AutoQuality };
            pages[page]=saved;
        }
        ApplyPage(pages[Mode.Encode]);
    }

    void SavePages()
    {
        pages[mode]=CapturePage();
        foreach (var (page,p) in pages)
        {
            // Do not carry stream numbers or subtitle files over to unrelated media on restart.
            store.Save("page."+page,p with {
                Audio=p.Audio==5 ? 0 : p.Audio, Subs=p.Subs==5 ? 0 : p.Subs,
                Name="", AudioIds=[], SubIds=[], External="", Burn=false, Fast=false
            });
        }
        store.Save("splitAutoDefault",true);
        store.Save("sourceRateDefault",true);
    }

    void EnsureHeightSelected()
    {
        var choices = Sizes.Children.Cast<CheckBox>();
        if (!choices.Any(c => c.IsChecked == true))
            choices.Single(c => (int)c.Tag == 0).IsChecked = true;
    }

    void ApplyPage(PageOptions p)
    {
        applyingPage=true;
        try
        {
            NamePanel.Visibility=mode==Mode.Split ? Visibility.Collapsed : Visibility.Visible;
            ExportName.Text=p.Name;
            NameHint.Text=$"留空使用「原名_{Processor.OperationName(mode)}」，批量改名自动编号。";
            Format.SelectedIndex=CopyFormat.SelectedIndex=p.Fast ? p.CopyFormat : p.Format;
            Codec.SelectedIndex=p.Codec; QualityId=p.Quality; Fps.SelectedIndex=p.Fps;
            foreach(CheckBox c in Sizes.Children) c.IsChecked=p.Heights.Contains((int)c.Tag);
            EnsureHeightSelected();
            Fast.IsChecked=p.Fast; Fallback.IsChecked=p.Fallback;
            SizeTarget.SelectedIndex=p.Target; Bitrate.Text=p.Rate;
            AudioRule.SelectedIndex=p.Audio; SubRule.SelectedIndex=p.Subs;
            foreach(CheckBox c in AudioTracks.Children) c.IsChecked=p.AudioIds.Contains((int)c.Tag);
            foreach(CheckBox c in SubTracks.Children) c.IsChecked=p.SubIds.Contains((int)c.Tag);
            External.Text=p.External; Burn.IsChecked=p.Burn;
            preferredDevice=p.Device;
        }
        finally { applyingPage=false; }
        UpdateHeightChoices();
        if (IsLoaded) _=Detect(p.Device);
    }

    void ResetPage(object sender,RoutedEventArgs e)
    {
        switch(mode)
        {
            case Mode.Trim: ResetTrim(sender,e); break;
            case Mode.Compose: ResetMix(sender,e); break;
            case Mode.Split: ResetSlice(sender,e); break;
        }
        ApplyPage(pages[mode]=new PageOptions());
        RefreshOptions();
        Status.Text=titles[(int)mode]+"设置已重置";
    }
}
