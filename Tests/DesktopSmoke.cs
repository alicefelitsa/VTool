using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Studio;
public partial class MainWindow
{
    partial void HookSmoke(){
        Loaded+=async(_,_)=>{
            string folder=Storage.Home;
            void Capture(string name){
                UpdateLayout();
                var bmp=new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);
                bmp.Render(this);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                using var f=File.Create(Path.Combine(folder,name+".png"));png.Save(f);
            }
            try{
                for(int i=0;i<200&&(!Device.IsEnabled||assets.Count==0);i++)await Task.Delay(100);
                await Task.Delay(900);
                if(assets.Count==0)throw new Exception("导入失败");
                if(Icon is not BitmapFrame frame || frame.Decoder?.Frames.Count < 8)
                    throw new Exception("窗口未加载多尺寸 VTool 图标");
                Capture("light");
                ThemeClick(this,new());Nav.SelectedIndex=1;SliceMode.SelectedIndex=5;
                Capture("dark");
                Nav.SelectedIndex=3;LayoutMode.SelectedIndex=3;
                Nav.SelectedIndex=2;Start.Text="0.4";End.Text="2.4";Output.Text=folder;
                Device.SelectedIndex=Array.IndexOf(available,"qsv")>=0?Array.IndexOf(available,"qsv"):1;
                Enqueue(new Button{Tag="go"},new());
                while(running)await Task.Delay(200);
                Capture("queue");
                var entry=queue.Last();
                if(entry.State!="已完成")throw new Exception(entry.Info);
                var src=await processor.Inspect(Directory.GetFiles(entry.Result,"*.mp4").Single());
                if(Math.Abs(src.Duration-2)>.15)throw new Exception("时间裁剪失败");
                File.WriteAllText(Path.Combine(folder,"result.txt"),$"PASS {entry.Job.Device} {src.Duration} preview={player.State} audio={src.Audio.Count()}");
            }catch(Exception ex){File.WriteAllText(Path.Combine(folder,"result.txt"),ex.ToString());}
            Close();
        };
    }
}
