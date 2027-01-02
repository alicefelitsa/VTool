using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using Serilog;

namespace Studio;

public partial class MainWindow
{
    CancellationTokenSource? coverRequest;

    void ClearCover()
    {
        coverRequest?.Cancel();
        coverRequest = null;
        CoverImage.Source = null;
        ShowIt(Cover, false);
    }

    async void LoadCover(Asset asset)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        coverRequest = request;
        request.CancelAfter(TimeSpan.FromSeconds(10));
        ShowIt(Cover, true);
        CoverHint.Text = "正在生成预览…";
        try
        {
            var image = await Task.Run(() => ReadCover(asset.Source.InputPath, request.Token), request.Token);
            if (coverRequest == request && !request.IsCancellationRequested)
                CoverImage.Source = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Debug(e, "预览图生成失败"); }
        finally
        {
            if (coverRequest == request)
            {
                coverRequest = null;
                CoverHint.Text = CoverImage.Source == null ? "点击播放预览视频" : "";
            }
        }
    }

    static async Task<BitmapImage> ReadCover(string file, CancellationToken token, double? position = null)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        var info = new ProcessStartInfo(File.Exists(local) ? local : "ffmpeg")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // Editing needs the exact frame, including black frames. Only the cover skips them.
        foreach (var arg in new[] { "-nostdin", "-loglevel", "error", "-threads", "2",
            position.HasValue ? "-ss" : "-t", position?.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) ?? "6",
            "-i", file, "-map", "0:V:0", "-vf", position.HasValue ?
            "scale=1920:1080:force_original_aspect_ratio=decrease:reset_sar=1" :
            "select='isnan(prev_selected_t)+gte(t-prev_selected_t,0.5)',scale=1280:720:force_original_aspect_ratio=decrease:reset_sar=1,blackframe=amount=0:threshold=23,metadata=mode=select:key=lavfi.blackframe.pblack:value=95:function=less",
            "-frames:v", "1", "-c:v", "png", "-f", "image2pipe", "pipe:1" })
            info.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info)!;
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        using var data = new MemoryStream();
        await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(data),
            process.StandardError.BaseStream.CopyToAsync(Stream.Null), process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || data.Length == 0) throw new InvalidDataException("无可用预览帧");
        data.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = data;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
