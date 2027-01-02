using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    CancellationTokenSource? cropRequest;
    bool settingCrop;

    void SetupCrop()
    {
        Init(CropRatio,"自由裁剪","原始比例","16:9","9:16","1:1","4:3","3:4");
        CropRatio.SelectionChanged += async (_,_) =>
        {
            if (settingCrop) return;
            if (Files.SelectedItem is not Asset a) return;
            ChooseRatio(a);
            if (!CropEditor.IsVisible) await BeginCrop(false);
        };
        CropEditor.Changed += SetCrop;
        CropEditor.KeyDown += (_,e) =>
        {
            if (e.Key is Key.Enter or Key.Escape) { EndCrop(); e.Handled=true; }
        };
        Crop.TextChanged += (_,_) =>
        {
            if (!settingCrop) SetRatioIndex(0);
            RefreshCrop();
        };
    }

    void SetRatioIndex(int index)
    {
        settingCrop=true;
        CropRatio.SelectedIndex=index;
        settingCrop=false;
        if (index==0) CropEditor.Ratio=0;
    }

    void ChooseRatio(Asset asset)
    {
        var video=asset.Source.Video;
        CropEditor.Ratio=CropAspect(video);
        if (CropEditor.Ratio>0) SetCrop(CropSurface.Centered(CropArea.Full(video),CropEditor.Ratio));
    }

    double CropAspect(Track video)
    {
        double ratio=CropRatio.SelectedIndex switch
        {
            1=>video.DisplayAspect, 2=>16d/9, 3=>9d/16, 4=>1, 5=>4d/3, 6=>3d/4, _=>0
        };
        // Convert display ratios to sample coordinates for non-square pixels.
        return video.DisplayAspect>0 ? ratio*video.Width/video.Height/video.DisplayAspect : ratio;
    }

    void SetCrop(CropArea area)
    {
        if (Files.SelectedItem is not Asset a) return;
        settingCrop=true;
        Crop.Text=area==CropArea.Full(a.Source.Video) ? "" : area.ToString();
        settingCrop=false;
        RefreshCrop();
    }

    void RefreshCrop()
    {
        bool ready=Files.SelectedItem is Asset;
        CropRatio.IsEnabled=EditCrop.IsEnabled=DetectCrop.IsEnabled=ready;
        if (Files.SelectedItem is not Asset asset) { CropHint.Text="添加视频后可框选画面"; return; }
        try
        {
            var area=CropArea.Parse(Crop.Text,asset.Source.Video);
            CropEditor.SetArea(area);
            CropHint.Text=(Crop.Text=="" ? "完整画面" : "保留区域") + $" · {area.Width} × {area.Height}";
        }
        catch (ArgumentException e)
        {
            CropEditor.SetArea(CropArea.Full(asset.Source.Video));
            CropHint.Text=e.Message;
        }
    }

    void ToggleAdvanced(object sender,RoutedEventArgs e)
    {
        bool show=CropDetails.Visibility!=Visibility.Visible;
        ShowIt(CropDetails,show);
        AdvancedCrop.Tag=show ? "\uE70E" : "\uE70D";
    }

    void ClearCrop(object sender,RoutedEventArgs e)
    {
        EndCrop();
        SetRatioIndex(0);
        Crop.Clear();
        RefreshCrop();
    }

    void EndCrop()
    {
        if (cropRequest==null && CropEditor.Visibility!=Visibility.Visible) return;
        cropRequest?.Cancel();
        cropRequest=null;
        if (CropEditor.IsMouseCaptured) CropEditor.ReleaseMouseCapture();
        ShowIt(CropEditor,false);
        CropEditor.ClearFrame();
        ShowIt(CoverImage,true);
        if (CoverImage.Source==null) CoverHint.Text="点击播放预览视频";
        EditCrop.Content="框选裁剪";
        DetectCrop.Content="自动去黑边";
        if (Files.SelectedItem is Asset) RefreshCrop();
        if (Status.Text.StartsWith("拖动四角")) Status.Text="已退出框选，保留当前选区。";
    }

    async void ToggleCrop(object sender,RoutedEventArgs e)
    {
        if (CropEditor.IsVisible || cropRequest!=null) EndCrop();
        else await BeginCrop(false);
    }

    async void AutoCrop(object sender,RoutedEventArgs e)
    {
        if (cropRequest!=null) EndCrop();
        else await BeginCrop(true);
    }

    async Task BeginCrop(bool detect)
    {
        if (Files.SelectedItem is not Asset a || mode!=Mode.Trim) return;
        EndCrop();
        using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        cropRequest=request;
        request.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            double start=TrimTime(Start.Text), end=TrimTime(End.Text);
            if (end==0) end=a.Source.Duration;
            if (end<=start || end>a.Source.Duration+.1) throw new ArgumentException("请检查起止时间。");
            var time=Seek.Value;
            if (time<start || time>=end) time=detect ? (start+end)/2 : start;
            time=Math.Min(time,Math.Max(0,a.Source.Duration-.08));
            seekDelay.Stop();
            pendingPausedSeek=null;
            player.Stop();
            ShowIt(View,false);
            ClearCover();
            ShowIt(Cover,true);
            updating=true;
            Seek.Value=time;
            updating=false;
            SetPlaying(false);
            CoverHint.Text="正在读取当前画面…";
            EditCrop.Content="取消";
            if (detect) DetectCrop.Content="取消检测";
            var frame=await Task.Run(()=>ReadCover(a.Source.InputPath,request.Token,time),request.Token);
            if (cropRequest!=request) return;
            CoverImage.Source=frame;
            CoverHint.Text="";
            CropArea? detected=null;
            if (detect)
            {
                CropHint.Text="正在分析源视频黑边…";
                detected=await Processor.DetectBorders(a.Source,start,end,request.Token);
                if (cropRequest!=request) return;
                SetRatioIndex(0);
                if (detected!=CropArea.Full(a.Source.Video)) SetCrop(detected.Value);
            }
            CropEditor.SetFrame(frame,a.Source.Video);
            ShowIt(CoverImage,false);
            ShowIt(CropEditor,true);
            CropEditor.Focus();
            EditCrop.Content="完成框选";
            RefreshCrop();
            Status.Text=detected==CropArea.Full(a.Source.Video) ? "未检测到稳定黑边，保留原选区。" :
                "拖动四角缩放，拖动选区移动，按住 Shift 重新框选。";
        }
        catch (Exception ex)
        {
            if (cropRequest!=request || lifetime.IsCancellationRequested) return;
            var message=ex is OperationCanceledException ? "裁剪预览超时，请重试。" : ex.Message;
            EndCrop();
            CropHint.Text=message;
            if (CoverImage.Source==null) CoverHint.Text="点击播放预览视频";
        }
        finally
        {
            if (cropRequest==request)
            {
                cropRequest=null;
                DetectCrop.Content="自动去黑边";
            }
        }
    }

    bool CheckCropBatch()
    {
        if (cropRequest!=null) { Status.Text="请等待画面分析完成。"; return false; }
        if (Crop.Text=="") return true;
        if (Fast.IsChecked==true) { Status.Text=CropHint.Text="画面裁剪需要重新编码，请关闭无损复制。"; return false; }
        foreach (var a in EditorInputs())
        {
            try { CropArea.Parse(Crop.Text,a.Source.Video); }
            catch (ArgumentException e)
            {
                Status.Text=CropHint.Text=$"{a.Name} · {e.Message}";
                return false;
            }
        }
        return true;
    }
}
