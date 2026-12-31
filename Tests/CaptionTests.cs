using VideoEngine;

static class CaptionTests
{
    sealed class Reporter : IProgress<Update>
    {
        public void Report(Update message) => Console.WriteLine(message.Status);
    }

    public static async Task<int> AudioTiming()
    {
        var folder = Directory.CreateTempSubdirectory("VTool-audio-clock-");
        try
        {
            var file = Path.Combine(folder.FullName,"delayed.mkv");
            var info = new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute=false, CreateNoWindow=true };
            // 0.5 s of lead-in, then a 0.4 s gap in the audio around 1.5 s.
            foreach (var arg in new[]{"-v","error","-nostdin","-f","lavfi","-i","color=s=160x90:r=10:d=3",
                "-f","lavfi","-i","sine=sample_rate=16000:duration=2","-af","asetpts='PTS+0.5/TB+gte(T,1)*0.4/TB'",
                "-c:v","ffv1","-c:a","pcm_s16le",file}) info.ArgumentList.Add(arg);
            using var make = System.Diagnostics.Process.Start(info)!;
            await make.WaitForExitAsync();
            if (make.ExitCode != 0) throw new Exception("audio clock fixture");
            await Processor.ExtractCaptionAudio(file,0,folder.FullName,default);
            var data = File.ReadAllBytes(Path.Combine(folder.FullName,"audio.wav"));
            int offset = data.AsSpan().IndexOf("data"u8) + 8;
            bool Sound(double seconds) => data.AsSpan(offset+(int)(seconds*32000),1600).ContainsAnyExcept((byte)0);
            if (offset<8 || Sound(.2) || !Sound(.65) || Sound(1.7) || !Sound(2.65) || Sound(3.15))
                throw new Exception("audio timeline shifted");
            Console.WriteLine("PASS delayed start and midstream timestamp gap");
            return 0;
        }
        finally { folder.Delete(true); }
    }

    public static int Timing()
    {
        var timing = new CaptionTiming();
        timing.Observe("whisper_vad: vad_segment_info: orig_start: 49.25, orig_end: 50.75, vad_start: 0.00, vad_end: 1.50");
        timing.Observe("whisper_vad: vad_segment_info: orig_start: 57.16, orig_end: 58.50, vad_start: 1.60, vad_end: 2.94");
        using var sample = System.Text.Json.JsonDocument.Parse("""
            {"tokens":[{"text":"Wait","offsets":{"from":120}},{"text":".","offsets":{"from":1500}},
            {"text":" Hello","offsets":{"from":1780}},{"text":"!","offsets":{"from":2400}}]}
            """);
        var parts = timing.Align(new(49250,58500,"Wait. Hello!"), sample.RootElement,"en").ToList();
        if (!parts.SequenceEqual(new[]{new Cue(49250,50900,"Wait."),new Cue(57160,58500,"Hello!")}))
            throw new Exception("speech alignment");
        using var japanese = System.Text.Json.JsonDocument.Parse("""
            {"tokens":[{"text":"失礼","offsets":{"from":150}},{"text":"します","offsets":{"from":1520}}]}
            """);
        var phrase = timing.Align(new(49250,58500,"失礼します"), japanese.RootElement,"ja").Single();
        if (phrase.Text!="失礼します" || phrase.End>51000) throw new Exception("split Japanese word");
        using var greeting = System.Text.Json.JsonDocument.Parse("""
            {"tokens":[{"text":"あの","offsets":{"from":100}},{"text":"す","offsets":{"from":1200}},
            {"text":"み","offsets":{"from":1550}},{"text":"ません","offsets":{"from":1900}}]}
            """);
        if (!timing.Align(new(49250,58500,"あのすみません"),greeting.RootElement,"ja")
            .Select(c=>c.Text).SequenceEqual(new[]{"あの","すみません"})) throw new Exception("Japanese reply");
        var ja = new CaptionOptions(Language:"ja");
        if (!ja.UseHy || (ja with {JapaneseModel=false}).UseHy || (ja with {Target="en"}).UseHy ||
            (ja with {Language="en"}).UseHy || !Processor.NeedsJapaneseRetry("はい","はい。") ||
            Processor.NeedsJapaneseRetry("こんにちは","你好。")) throw new Exception("translation choice");
        var delayed = timing.Align(new(50000,57800,"失礼します"), japanese.RootElement,"ja").Single();
        if (delayed.Start!=57160) throw new Exception("short phrase after silence");
        var skipped = new CaptionTiming();
        skipped.Observe("whisper_vad: vad_segment_info: orig_start: 1.00, orig_end: 2.00, vad_start: 0.00, vad_end: 1.00");
        skipped.Observe("whisper_vad: vad_segment_info: orig_start: 3.00, orig_end: 3.60, vad_start: 1.10, vad_end: 1.70");
        skipped.Observe("whisper_vad: vad_segment_info: orig_start: 6.00, orig_end: 7.00, vad_start: 1.80, vad_end: 2.80");
        var gap = new List<Cue>{new(1000,2000,"a"),new(6000,7000,"b")};
        if (skipped.Replies(gap).Single() != (3000L,3600L,(Cue?)null)) throw new Exception("missed response");
        gap.Insert(1,new(3000,3700,"c"));
        if (skipped.Replies(gap).Any()) throw new Exception("duplicate recovery");
        if (Processor.JapaneseDialogue("失礼します。","我先走了。")!="打扰了。" ||
            Processor.JapaneseDialogue("失礼しますか？","原译")!="原译" ||
            !Processor.NeedsJapaneseRetry("月に3回","三次") || !Processor.NeedsJapaneseRetry("500円","500元") ||
            Processor.NeedsJapaneseRetry("500円","500日元") || !Processor.NeedsJapaneseRetry("こんにちは","Hello")) throw new Exception("Japanese dialogue");
        var brief = new List<Cue>{new(0,400,"a"),new(400,1600,"b")};
        CaptionTiming.SetReadingTimes(brief,1600);
        if (brief[0].End!=600 || brief[1].Start!=600) throw new Exception("brief reply");
        var untouched = timing.Align(new(49250,58500,"完整文本"),sample.RootElement,"zh").Single();
        if (untouched.Text!="完整文本" || untouched.End>51000) throw new Exception("silence or token fallback");
        var shortCues = new List<Cue>{new(0,100,"a"), new(2000,3100,"b"), new(3000,3300,"c")};
        CaptionTiming.SetReadingTimes(shortCues,3600);
        if (!shortCues.Select(c=>c.End).SequenceEqual(new long[]{800,3000,3600})) throw new Exception("reading times");
        Console.WriteLine("PASS speech pauses, punctuation, fallback, short replies, overlap");
        return 0;
    }

    public static async Task<int> Run(string root)
    {
        Timing();
        var engine = new Processor { Models = new CaptionModels(root) };
        var dest = Directory.CreateDirectory(Path.Combine(root,"字幕 验证")).FullName;
        Job Create(string name, CaptionOptions opt) => new() {Files=[Path.Combine(root,name+".mp4")],Output=dest,Captions=opt};
        async Task Test(string name,CaptionOptions opt)
        {
            var existing = Directory.GetFiles(dest,"*.srt").Order().ToArray();
            var files = await engine.RunTask(Create(name,opt),new Reporter());
            if (opt.Output != CaptionOutput.Srt)
            {
                bool soft = opt.Output == CaptionOutput.Soft;
                if (files.Length != 1 || !files[0].EndsWith(soft ? ".mkv" : ".mp4") ||
                    !existing.SequenceEqual(Directory.GetFiles(dest,"*.srt").Order())) throw new Exception("video outputs");
                var video = await engine.Inspect(files[0]);
                if (!video.Audio.Any() || video.Subs.Count() != (soft ? 1 : 0)) throw new Exception("caption tracks");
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
        }
        await CheckDownloads(root, Create("english",new()));
        await Test("english",new());
        await Test("chinese",new());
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
        File.Copy(Path.Combine(root,"vad.bin"), Path.Combine(home,"vad.bin"));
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
