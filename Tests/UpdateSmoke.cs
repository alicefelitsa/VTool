using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;

namespace Studio;
public partial class MainWindow
{
    sealed class LocalRelease(string archive):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.RequestUri?.Host!="github.com")throw new Exception("错误的下载主机");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StreamContent(File.OpenRead(archive))});
        }
    }

    async Task UpdateSmoke(string zip,string folder)
    {
        await Task.Delay(1200);
        string marker=Path.Combine(folder,"stage.txt");
        string result=Path.Combine(folder,"result.txt");
        if(File.Exists(marker))
        {
            if(WindowState!=WindowState.Maximized || !lastMaximized || !dark || PortableUpdate.RolledBack)
                throw new Exception($"启动状态错误 {WindowState} remembered={lastMaximized} dark={dark} rollback={PortableUpdate.RolledBack}");
            if(Volume.Value!=43||!muted||ForceSoftware.IsChecked != true||TargetPercent!=70)throw new Exception("预览设置未恢复");
            ToggleMaximize(this,new());await Task.Delay(400);
            if(Math.Abs(ActualWidth-940)>1 || Math.Abs(ActualHeight-625)>1)throw new Exception($"还原尺寸错误 {ActualWidth} {ActualHeight}");
            if(ReleaseUpdate.Current.ToString()!=File.ReadAllText(marker))throw new Exception("升级版本错误");
            for(int n=0;n<50&&Directory.GetDirectories(AppContext.BaseDirectory,".vtool-update-*").Length>0;n++)await Task.Delay(200);
            if(Directory.GetDirectories(AppContext.BaseDirectory,".vtool-update-*").Length>0)throw new Exception("清理失败");
            File.WriteAllText(result,"PASS install + restart + state + cleanup "+ReleaseUpdate.Current);
            return;
        }
        var version=Environment.GetEnvironmentVariable("VTOOL_TEST_VERSION")!;
        using(var real=File.OpenRead(Environment.GetEnvironmentVariable("VTOOL_TEST_REAL")!))
            PortableUpdate.Extract(real,Path.Combine(folder,"real"),Version.Parse(version),default);

        var entry=new UpdateDialog{Owner=this};
        entry.Show();
        for(int i=0;i<160 && entry.Bar.IsVisible;i++)await Task.Delay(100);
        File.WriteAllText(Path.Combine(folder,"online.txt"),entry.Heading.Text+" "+entry.Details.Text);
        entry.Close();
        var target=Path.Combine(folder,"target");
        var source=Path.Combine(folder,"source");
        Directory.CreateDirectory(target);Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source,"app.dll"),"new");
        File.WriteAllText(Path.Combine(source,"extra.dll"),"added");
        File.WriteAllText(Path.Combine(target,"app.dll"),"old");
        try{PortableUpdate.ReplaceFiles(source,target,Path.Combine(folder,"backup"),()=>throw new IOException("fail"));throw new Exception("未触发回滚");}
        catch(IOException){}
        if(File.ReadAllText(Path.Combine(target,"app.dll"))!="old"||File.Exists(Path.Combine(target,"extra.dll")))throw new Exception("回滚失败");
        using(var bad=new MemoryStream())
        {
            using(var z=new ZipArchive(bad,ZipArchiveMode.Create,true))z.CreateEntry("VTool/../escape.dll");
            bad.Position=0;
            try{PortableUpdate.Extract(bad,source,Version.Parse(version),default);throw new Exception("未拒绝越界路径");}
            catch(InvalidDataException){}
            if(File.Exists(Path.Combine(folder,"escape.dll")))throw new Exception("越界写入");
            bad.Position=0;
            try{PortableUpdate.Verify(bad,new string('0',64));throw new Exception("未拒绝错误摘要");}
            catch(InvalidDataException){}
        }

        SizeTarget.SelectedIndex=2;Volume.Value=43;ToggleMute(this,new());ForceSoftware.IsChecked=true;
        Width=940;Height=625;
        ThemeClick(this,new());
        await Task.Delay(300);
        ToggleMaximize(this,new());await Task.Delay(350);
        if(WindowState!=WindowState.Maximized || !lastMaximized)throw new Exception("升级前窗口未最大化");
        using var stream=File.OpenRead(zip);
        string digest=Convert.ToHexString(await SHA256.HashDataAsync(stream));
        var release=ReleaseUpdate.Parse($$"""
        {"tag_name":"v{{version}}","draft":false,"prerelease":false,"assets":[{"name":"VTool-{{version}}-win-x64.zip","state":"uploaded","size":{{stream.Length}},"digest":"sha256:{{digest}}"}]}
        """);
        if(Environment.GetEnvironmentVariable("VTOOL_TEST_DELTA") is string patch)
        {
            using var payload=File.OpenRead(patch);
            string sha=Convert.ToHexString(await SHA256.HashDataAsync(payload));
            var json=$$"""
            {"tag_name":"v{{version}}","draft":false,"prerelease":false,"assets":[
            {"name":"VTool-{{version}}-win-x64.zip","state":"uploaded","size":{{stream.Length}},"digest":"sha256:{{digest}}"},
            {"name":"VTool-{{version}}-win-x64-delta.zip","state":"uploaded","size":{{payload.Length}},"digest":"sha256:{{sha}}"}]}
            """;
            var plan=ReleaseUpdate.Parse(json);
            if(plan.Full!=release || plan.Digest!=sha || plan.Size!=payload.Length ||
               ReleaseUpdate.Parse(json.Replace(sha,"bad"))!=release)throw new Exception("增量包选择错误");
            payload.Position=0;
            using(var package=new ZipArchive(payload,ZipArchiveMode.Read,true))
                if(package.GetEntry("Reuse/ffmpeg.exe")?.Length!=32 || package.GetEntry("Reuse/ffprobe.exe")?.Length!=32)
                    throw new Exception("FFmpeg 未复用");
            using var bad=new HttpClient(new LocalRelease(patch));
            var badWork=PortableUpdate.CreateWorkspace();
            try{
                await (plan with { Digest=new string('0',64) }).DownloadAsync(badWork,new Progress<int>(),default,bad);
                throw new Exception("错误增量摘要未拒绝");
            }catch(InvalidDataException){}finally{PortableUpdate.Cleanup(badWork);}
            foreach(bool missing in new[]{true,false}){
                using var test=new MemoryStream();
                using(var z=new ZipArchive(test,ZipArchiveMode.Create,true)){
                    using var hash=z.CreateEntry("Reuse/ffmpeg.exe").Open();
                    hash.Write(new byte[32]);
                }
                test.Position=0;
                try{
                    PortableUpdate.Extract(test,source,Version.Parse(version),default,missing?target:AppContext.BaseDirectory);
                    throw new Exception("不匹配文件未拒绝");
                }catch(FileNotFoundException)when(missing){}
                catch(InvalidDataException ex)when(!missing && ex.Message.Contains("不匹配")){}
            }
            File.AppendAllText(Path.Combine(folder,"online.txt"),$"\nPASS delta {payload.Length} of {stream.Length}, missing/modified/corrupt checks");
            release=plan;
            digest=sha;
            zip=patch;
        }
        string work=PortableUpdate.CreateWorkspace();
        using var client=new HttpClient(new LocalRelease(zip));
        await release.DownloadAsync(work,new Progress<int>(),default,client);
        File.WriteAllText(marker,version);
        await PortableUpdate.StartAsync(work,digest,default);
    }
}
