using VideoEngine;

static class CaptionTests
{
    sealed class Reporter : IProgress<Update>
    {
        public void Report(Update message) => Console.WriteLine(message.Status);
    }

    public static async Task<int> Run(string root)
    {
        var engine = new Processor { Models = new CaptionModels(root) };
        var dest = Directory.CreateDirectory(Path.Combine(root,"字幕 验证")).FullName;
        Job Create(string name, CaptionOptions opt) => new() {Files=[Path.Combine(root,name+".mp4")],Output=dest,Captions=opt};
        async Task Test(string name,CaptionOptions opt)
        {
            var existing = Directory.GetFiles(dest,"*.srt").Order().ToArray();
            var files = await engine.RunTask(Create(name,opt),new Reporter());
            if (opt.Output == CaptionOutput.Burn)
            {
                if (files.Length != 1 || !files[0].EndsWith(".mp4") ||
                    !existing.SequenceEqual(Directory.GetFiles(dest,"*.srt").Order())) throw new Exception("burn outputs");
                var video = await engine.Inspect(files[0]);
                if (!video.Audio.Any() || video.Subs.Any()) throw new Exception("burn tracks");
                return;
            }
            var cues = Cue.Read(files[0]);
            if(cues.Length==0 || cues.Any(c=>c.Start>=c.End || c.Text.Length==0)) throw new Exception("invalid SRT");
            var text=string.Join(" ",cues.Select(c=>c.Text));
            if (text.Any(c=>char.IsControl(c) && c!='\n' && c!='\r') || text.Contains("[end of text]")) throw new Exception("text");
            if (opt.Target=="zh" && opt.Text!=CaptionText.Original && !text.Any(c=>c>='一' && c<='龥')) throw new Exception("Chinese");
            if (opt.Target=="yue" && !text.Contains("我哋")) throw new Exception("Cantonese");
            if (opt.Target=="ja" && !text.Any(c=>c>='ぁ' && c<='ヿ')) throw new Exception("Japanese");
            if (opt.Target=="en" && !text.Any(char.IsAsciiLetter)) throw new Exception("English");
            if (opt.Text==CaptionText.Bilingual && !text.Contains('\n')) throw new Exception("bilingual");
            Console.WriteLine(name+" "+string.Join(" ",cues.Select(c=>c.Text)));
            if(opt.Output!=CaptionOutput.Srt)
            {
                var output=await engine.Inspect(files[1]);
                if(!output.Audio.Any() || output.Subs.Any()!=(opt.Output==CaptionOutput.Soft))throw new Exception("tracks");
            }
        }
        await CheckDownloads(root, Create("english",new()));
        await Test("english",new());
        await Test("chinese",new(Output:CaptionOutput.Soft));
        await Test("yue_hant_hk",new(Language:"yue",Text:CaptionText.Bilingual,Cpu:true));
        await Test("ja_jp",new(Text:CaptionText.Bilingual));
        await Test("ja_jp",new(Text:CaptionText.Bilingual,Output:CaptionOutput.Burn));
        await Test("english",new(Accurate:false,Text:CaptionText.Original));
        await Test("chinese",new(Target:"en",Cpu:true));
        await Test("english",new(Accurate:false,Target:"ja"));
        await Test("chinese",new(Accurate:false,Language:"zh",Target:"yue"));
        Console.WriteLine("PASS captions");
        return 0;
    }

    static async Task CheckDownloads(string root, Job sample)
    {
        var home = Path.Combine(root, "empty-" + Guid.NewGuid().ToString("N"));
        var models = new CaptionModels(home);
        int requests = 0;
        var engine = new Processor
        {
            Models = models,
            ConfirmModelDownload = (translation, bytes) =>
            {
                if (translation || bytes != models.Missing(new(),false)) throw new Exception("unexpected parts");
                requests++;
                return Task.FromResult(false);
            }
        };
        var minimal = new CaptionOptions(Accurate:false, Text:CaptionText.Original);
        if (minimal.NeedsTranslation("ja") || new CaptionOptions().NeedsTranslation("zh") ||
            models.Missing(minimal,false) >= models.Missing(new(),false) || !(minimal with {Language="yue"}).Turbo)
            throw new Exception("model selection");
        try { await engine.RunTask(sample); throw new Exception("missing confirmation"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("模型")) { }
        if (requests != 1 || Directory.Exists(home)) throw new Exception("declined download");
        try { await engine.RunTask(sample with { Captions=new(Audio:10) }); throw new Exception("track"); }
        catch (ArgumentException ex) when (ex.Message.Contains("音轨")) { }
        if (requests != 1) throw new Exception("invalid input must not prompt");
        Directory.CreateDirectory(home);
        File.Copy(Path.Combine(root,"base.bin"), Path.Combine(home,"base.bin"));
        string zip = Path.Combine(home,"whisper.zip");
        File.Copy(Path.Combine(root,"whisper.zip"),zip);
        using (var file = File.OpenWrite(zip)) file.WriteByte(0);
        try { await engine.RunTask(sample with { Captions=minimal }); throw new Exception("hash"); }
        catch (InvalidDataException ex) when (ex.Message.Contains("校验失败")) { }
        if (File.Exists(zip)) throw new Exception("corrupt cache");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try { await models.Install(minimal,false,_=>{},cancellation.Token); throw new Exception("cancel"); }
        catch (OperationCanceledException) { }
        if (Directory.GetFiles(home,"*.part").Length != 0) throw new Exception("partial");
        Console.WriteLine("PASS missing, refusal, invalid track, integrity and cancellation");
    }
}
