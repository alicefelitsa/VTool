using System.Diagnostics;
using System.IO;
using VideoEngine;
namespace Studio;
public partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetWindowRgn(nint window, nint region);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    static extern bool PtInRegion(nint region, int x, int y);

    async Task PreviewSmoke(string root)
    {
        void Note(string msg)=>File.AppendAllText(Path.Combine(root,"preview.log"),msg+"\n");

        Volume.Value=0;
        if(Environment.GetEnvironmentVariable("VTOOL_SOFT")=="1"){
            HardwarePreview.IsChecked=false;
            OpenPreview(assets.First(),0,true);
            await Task.Delay(900);
        }
        using var media=player.Media!;
        bool compare=int.TryParse(Environment.GetEnvironmentVariable("VTOOL_COMPARE_SECONDS"),out int start);
        player.Time=compare?start*1000L:105000;
        Play(this,new());
        await Task.Delay(1600);
        async Task Measure(string mode)
        {
            var before=media.Statistics;
            var pos=player.Time;
            var watch=Stopwatch.StartNew();
            using var proc=Process.GetCurrentProcess();
            var cpu=proc.TotalProcessorTime;
            long last=0,delay=0;
            var origin=View.PointToScreen(new System.Windows.Point());
            double drift=0;
            var size=View.RenderSize;
            int steps=Environment.GetEnvironmentVariable("VTOOL_EXTENDED")=="1"?500:100;
            for(int i=0;i<steps;i++){
                await Task.Delay(75);
                drift=Math.Max(drift,(View.PointToScreen(new System.Windows.Point())-origin).Length);
                delay=Math.Max(delay,watch.ElapsedMilliseconds-last);last=watch.ElapsedMilliseconds;
            }
            var after=media.Statistics;
            int frames=after.DisplayedPictures-before.DisplayedPictures;
            int lost=after.LostPictures-before.LostPictures;
            double secs=watch.Elapsed.TotalSeconds;
            Note($"{mode}: size={size} drift={drift:F1}px elapsed={secs:F2}s timeAdvance={player.Time-pos}ms frames={frames} lost={lost} fps={frames/secs:F2} maxUiInterval={delay}ms cpuCores={(proc.TotalProcessorTime-cpu).TotalSeconds/secs:F2} hw={player.EnableHardwareDecoding} decoder={decoder}");
            if(frames<10||player.Time-pos<secs*850||lost>frames/20)throw new Exception("预览播放异常");
        }
        void CheckBars()
        {
            var offset=View.TranslatePoint(new System.Windows.Point(),PreviewSurface);
            double width=PreviewSurface.ActualWidth,height=PreviewSurface.ActualHeight;
            if(!View.IsVisible||Math.Abs(2*offset.X+View.ActualWidth-width)>2 ||
               Math.Abs(2*offset.Y+View.ActualHeight-height)>2 ||
               Math.Abs(View.ActualWidth-View.ActualHeight*assets.First().Source.Video.DisplayAspect)>2)
                throw new Exception("视频预览未按比例居中");
            var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(PreviewFrame);
            int w=(int)Math.Round(PreviewFrame.ActualWidth*dpi.DpiScaleX);
            int h=(int)Math.Round(PreviewFrame.ActualHeight*dpi.DpiScaleY);
            var frame=new System.Windows.Media.Imaging.RenderTargetBitmap(w,h,dpi.PixelsPerInchX,dpi.PixelsPerInchY,System.Windows.Media.PixelFormats.Pbgra32);
            frame.Render(PreviewFrame);
            int r=(int)Math.Round(PreviewFrame.CornerRadius.TopLeft*dpi.DpiScaleX);
            var row=new int[w*(r+1)];
            frame.CopyPixels(new System.Windows.Int32Rect(0,0,w,r+1),row,w*4,0);
            // The black fill contributes zero RGB. Sum anti-aliased border coverage
            // over each quarter circle and compare to an equal length of straight edge.
            double straight=Enumerable.Range(0,r).Sum(y=>row[y*w+w/2]&255);
            foreach(int side in new[]{0,1}){
                double ink=0;
                for(int y=0;y<r;y++)
                    for(int x=0;x<r;x++)ink+=row[y*w+(side==0?x:w-1-x)]&255;
                double ratio=ink/(Math.PI*r/2*straight);
                Note($"corner {side} coverage={ratio:F3} dark={dark} dpi={dpi.PixelsPerInchX}");
                if(!(ratio>0.92 && ratio<1.08))throw new Exception("预览圆角与直边粗细不一致");
            }
            if(offset.X<2 && offset.Y<2){
                var region=CreateRoundRectRgn(0,0,1,1,1,1);
                try{
                    if(!GetWindowRect(player.Hwnd,out var rect)||GetWindowRgn(player.Hwnd,region)==0 ||
                       PtInRegion(region,0,0)||PtInRegion(region,rect.Right-rect.Left-1,0)||
                       !PtInRegion(region,1,rect.Bottom-rect.Top-2))
                        throw new Exception("原生视频窗口圆角异常");
                    var origin=PreviewFrame.PointToScreen(new System.Windows.Point());
                    for(int y=0;y<r;y++)
                        for(int x=0;x<r;x++)
                            foreach(int col in new[]{x,w-1-x})
                                if((row[y*w+col]&255)>(row[w/2]&255)*0.5 &&
                                   PtInRegion(region,col+(int)Math.Round(origin.X)-rect.Left,y+(int)Math.Round(origin.Y)-rect.Top))
                                    throw new Exception($"视频覆盖描边 {col},{y}");
                    Note("native corners PASS");
                }finally{DeleteObject(region);}
            }
            if(offset.X>4){
                int startY=r+1;
                var pixels=new int[h-startY-1];
                foreach(int x in new[]{3,w-4}){
                    frame.CopyPixels(new System.Windows.Int32Rect(x,startY,1,pixels.Length),pixels,4,0);
                    if(pixels.Any(p=>p!=unchecked((int)0xff000000)))throw new Exception("预览两侧留白");
                }
            }
            Note($"bars={offset} surface={width}x{height}");
        }
        if(compare){
            if(dark) ThemeClick(this,new());
            UpdateLayout();
            CheckBars();
            ThemeClick(this,new());
            UpdateLayout();
            CheckBars();
            await Measure("normal");
            ToggleMaximize(this,new());await Task.Delay(600);
            player.Time=start*1000L;await Task.Delay(1600);
            await Measure("maximized");
            CheckBars();
            for(int i=0;i<4;i++){
                ToggleMaximize(this,new());await Task.Delay(500);CheckBars();
            }
            player.Pause();
            File.WriteAllText(Path.Combine(root,"result.txt"),"PASS\n"+File.ReadAllText(Path.Combine(root,"preview.log")));
            return;
        }
        await Measure("alone");
        for(int i=0;i<40;i++) Seek.Value=81+i;
        await Task.Delay(1300);
        Note("postSeek="+player.Time);
        if(Math.Abs(player.Time-121000)>1800)throw new Exception("拖动后未定位到指定时间");
        using var stop=new CancellationTokenSource();
        var task=processor.Run(new Job{Files=[assets.First().Path],Output=root,Device="qsv",Heights=[720],Fallback=false},null,stop.Token);
        await Measure("concurrent");
        stop.Cancel();
        try{await task;}catch(OperationCanceledException){}
        player.Pause();
        File.WriteAllText(Path.Combine(root,"result.txt"),"PASS\n"+File.ReadAllText(Path.Combine(root,"preview.log")));
    }
}
