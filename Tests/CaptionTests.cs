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

    static void LegacyCaptions()
    {
        // A queued task from the two-model UI must keep every other setting.
        var queued=System.Text.Json.JsonSerializer.Deserialize<Job>("""
            {"Files":["clip.mp4"],"Output":"out","Captions":{"Language":"ja","Accurate":false,
            "Turbo":false,"Audio":1,"Target":"en","Text":1,"Output":1,"DetectSpeech":false,"JapaneseModel":false}}
            """);
        var opt=new CaptionOptions("ja",CaptionText.Bilingual,CaptionOutput.Soft,Audio:1,
            Target:"en",DetectSpeech:false,JapaneseModel:false);
        if (queued?.Captions!=opt || System.Text.Json.JsonSerializer.Serialize(queued).Contains("Accurate"))
            throw new Exception("legacy caption job");
        var models=new CaptionModels(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")));
        if (models.Missing(opt,false)!=9168428L+574041195 ||
            models.Missing(new(Language:"yue"),false)!=models.Missing(opt,false)+885098)
            throw new Exception("Turbo download size");
        var high = opt with {Recognition=SpeechModel.LargeV2};
        if (models.Missing(high,false)!=9168428L+1080732091 ||
            models.Missing(high with {DetectSpeech=true},false)!=models.Missing(high,false)+885098 ||
            models.Missing(high,true)!=models.Missing(opt,true)) throw new Exception("independent speech downloads");
        var json=System.Text.Json.JsonSerializer.Serialize(queued with {Captions=high});
        if (System.Text.Json.JsonSerializer.Deserialize<Job>(json)?.Captions!=high)
            throw new Exception("large-v2 snapshot");
        var both=opt with { Recognition=SpeechModel.Fusion };
        if (models.Missing(both,false)!=9168428L+574041195+1080732091 ||
            models.Missing(both with { DetectSpeech=true },false)!=models.Missing(both,false)+885098 ||
            models.Missing(both,true)!=models.Missing(opt,true) ||
            System.Text.Json.JsonSerializer.Deserialize<Job>(
                System.Text.Json.JsonSerializer.Serialize(queued with {Captions=both}))?.Captions!=both)
            throw new Exception("fusion downloads or snapshot");
        Console.WriteLine("PASS legacy queue, Turbo, large-v2 and fusion models");
        CaptionFusionTests.Run();
    }

    static void WindowTiming()
    {
        var timing = new CaptionTiming();
        timing.Observe("whisper_vad: vad_segment_info: orig_start: 12.00, orig_end: 14.00, vad_start: 0.00, vad_end: 2.00");
        timing.Observe("whisper_vad: vad_segment_info: orig_start: 18.00, orig_end: 19.00, vad_start: 2.10, vad_end: 3.10");
        var breaths = string.Concat(Enumerable.Repeat("はぁ、",15));
        string loop=string.Concat(Enumerable.Repeat("待って、",40));
        if (CaptionTiming.DialogueOnly(loop+"待って")!="待って、待って、待って" ||
            CaptionTiming.DialogueOnly("アッハッハッハッハッハッハ")!="")
            throw new Exception("decoder loop");
        if (CaptionTiming.DialogueOnly("(笑い声)")!="" || CaptionTiming.DialogueOnly("（話者） ああ…")!="" ||
            CaptionTiming.DialogueOnly("(話者) いいえ")!="いいえ" || CaptionTiming.DialogueOnly("うん")!="うん")
            throw new Exception("speech labels and background noise");
        var cues = new List<Cue>{
            new(9500,11400,"短い言葉"),new(14500,15500,breaths),
            new(18000,19800,breaths+"待って、待って"+breaths),new(20200,22000,"待って")};
        timing.RefineWindowCues(cues,70000);
        if (cues.Count!=3 || cues[0]!=new Cue(11750,13650,"短い言葉") ||
            cues[1]!=new Cue(18000,19800,"待って、待って") || cues[2].Text!="待って")
            throw new Exception("leading silence or repeated breaths");
        var close = new List<Cue>{new(9500,11300,"はい"),new(11400,12900,"どうぞ")};
        timing.RefineWindowCues(close,70000);
        if (close[0].Start!=9500 || close[1].Start!=11400) throw new Exception("stole neighbouring speech");
        var blanks=Processor.EmptyWindows([(0,16000),(16000,36000),(36000,44000),(80000,100000)],close);
        if (!blanks.SequenceEqual(new (long,long)[]{(16000,26000),(26000,36000)}) ||
            Processor.EmptyWindows([(0,20000)],[]).Any()) throw new Exception("retry range");
        using var word=System.Text.Json.JsonDocument.Parse("""
            {"tokens":[{"text":"[_BEG_]","p":0},{"text":"はい","p":0.91}]}
            """);
        using var noise=System.Text.Json.JsonDocument.Parse("""{"tokens":[{"text":"はい","p":0.23}]}""");
        var reply=new Cue(300,1300,"はい");
        if (Processor.RecoveredReply(reply,word.RootElement,56000,57200)!=new Cue(56300,57200,"はい") ||
            Processor.RecoveredReply(reply,noise.RootElement,56000,57200)!=null ||
            Processor.RecoveredReply(reply with {Text="はいはいはい"},word.RootElement,56000,57200)!=null ||
            Processor.RecoveredReply(reply,word.RootElement,56000,56400)!=null)
            throw new Exception("recovery confidence, repeat or bounds");
        Console.WriteLine("PASS window timing, reply boundaries and non-verbal loops");
    }

    static void JapaneseSpeech()
    {
        WindowTiming();
        var intro=new CaptionTiming(18000);
        intro.Observe("whisper_vad: vad_segment_info: orig_start: 1.00, orig_end: 6.00, vad_start: 0.00, vad_end: 5.00");
        intro.Observe("whisper_vad: vad_segment_info: orig_start: 17.80, orig_end: 19.20, vad_start: 5.10, vad_end: 6.50");
        using var empty=System.Text.Json.JsonDocument.Parse("{}");
        if (intro.Align(new(0,19100,"こんにちは"),empty.RootElement,"ja").Single().Start!=18000 ||
            intro.FirstSpeech!=1000 || intro.LastSpeech!=19200 ||
            !CaptionTiming.Vocalization("あー、あー") || CaptionTiming.Vocalization("ううん！") ||
            CaptionTiming.Vocalization("うん")) throw new Exception("music / replies");
        string Zh(string src,string prev="",string tr="原译",long at=2000) =>
            new JapaneseLocalization([new(0,1000,prev),new(at,at+1000,src)]).Localize(1,tr);
        if (Zh("月に2本ぐらい使っています")!="原译" ||
            Zh("月に2本ぐらい使っているんです","化粧水、それからクリーム")!="每个月大概用两支。" ||
            Zh("1本1200円です","シャンプー")!="一瓶1200日元。" ||
            Zh("月に2本使ってる","ペン",at:50000)!="原译" ||
            Zh("月に2本使ってる")!="原译" ||
            Zh("2、3ヶ月に一度だけ")!="两三个月才一次。" ||
            Zh("23になります","何歳ですか？")!="23岁。" ||
            Zh("23になります","いくらですか？")!="原译" ||
            Zh("田中さんって言ったっけ？")!="您叫田中，对吧？" ||
            Zh("田中さん、ありがとう",tr:"田中先生，谢谢。")!="田中，谢谢。" ||
            Zh("ご主人もぜひ試してみてください",tr:"请让你们的丈夫也试试。")!="您也可以试试。" ||
            Zh("お姉さん")!="原译" || Zh("どうしたんですか？")!="怎么了？")
            throw new Exception("Japanese contextual translation");
        if (Zh("ウォータープルーフのマスカラが取れる",tr:"去除水润型眼影。")!="去除防水睫毛膏。" ||
            Zh("アイシャドウとマスカラ",tr:"眼影和睫毛膏")!="眼影和睫毛膏" ||
            Zh("だいたい5倍ぐらいの値段になります")!="价格大概是现在的5倍。" ||
            Zh("4倍の値段です")!="价格是现在的4倍。" || Zh("3倍の値段じゃない")!="原译" ||
            Zh("資料をお持ちしました",tr:"您带来了资料。")!="我带来了资料。" ||
            Zh("お持ちしましょうか",tr:"我来拿吧？")!="我来拿吧？" ||
            Zh("ちょっと戻ってこなくて")!="还没回来。" || Zh("戻ってきてください")!="原译" ||
            Zh("また後で伺おうと思って","お宅に来ました")!="我想晚点再来拜访。" ||
            Zh("また後で伺おうと思って")!="原译" || Zh("うちの娘が、今、手離せなくて")!="我女儿现在抽不开身。" ||
            Zh("後ろ向いてください")!="麻烦转过身去。" || Zh("できれば内密にしていただけませんか")!="可以的话，能请您保密吗？")
            throw new Exception("Japanese product terms, relative amounts, speaker and polite requests");
        if (Zh("山本さんは来た",tr:"山本さん来了。")!="山本来了。" ||
            Zh("帰る前に行っておけばよかった",tr:"还不如去公园呢")!="早知道就先去公园了。" ||
            Zh("これはマスカラです",tr:"这是睫毛膏。")!="这是睫毛膏。" ||
            Zh("うちの会社です",tr:"这是我家公司。")!="这是我们公司。" ||
            Zh("次はこれは美容液です",tr:"下次是精华液。")!="接下来是精华液。" ||
            Zh("うちのやつが戻った","奥様",tr:"那个家伙回来了")!="我家那位回来了")
            throw new Exception("Japanese address, tense and household");
        if (Zh("それはずるいんじゃない？",tr:"这不道德吧？")!="这不公平吧？" ||
            Zh("それは不道徳",tr:"这不道德吧？")!="这不道德吧？" ||
            Zh("何飛ばしてんのよ汚いわ","水")!="喂，你把什么溅过来了？真脏。" ||
            Zh("何飛ばしてんのよ汚いわ","紙飛行機")!="原译" ||
            new JapaneseLocalization([new(100,900,"待って"),new(900,1400,"ああ、待って")])
                .Localize(1,"啊，请等。")!="啊，请等。")
            throw new Exception("informal phrasing outside context");
        var repeat=new JapaneseLocalization([new(100,900,"待って"),new(900,1400,"ああ、待って"),new(9000,11000,"ああ、待って")]);
        repeat.Localize(0,"等等。");
        if (repeat.Localize(1,"啊，正在等待。")!="啊，等等。" || repeat.Localize(2,"啊，请等。")!="啊，请等。")
            throw new Exception("interjection on repeated call");
        if (Zh("山田さん、",tr:"山田同学，")!="山田，" || Zh("山田さん、","学校",tr:"山田同学，")!="山田同学，" ||
            Zh("洗濯物なら言ってくれればよかったのに")!="洗衣服的事，您跟我说一声就好了。" ||
            Zh("軽蔑したりとかそんなことないんですよ","嫌いになったり")!="也没有看不起您的意思。" ||
            Zh("軽蔑したりとかそんなことないんですよ")!="原译" || Zh("あの、その…")!="那个……这个……")
            throw new Exception("address and conversational fragments");
        if (Zh("この辺に壺があるんですよ","肩をほぐして")!="这一带有个穴位。" ||
            Zh("この辺に壺があるんですよ","マッサージ、陶器")!="原译" ||
            Zh("あああああああすごい",tr:"啊啊啊啊啊啊，真厉害")!="啊，真厉害" ||
            Zh("すごい",tr:"啊啊啊啊啊啊，真厉害")!="啊啊啊啊啊啊，真厉害")
            throw new Exception("context for homophones and long vocalizations");
        var tail=new CaptionTiming();
        tail.Observe("whisper_vad: vad_segment_info: orig_start: 1.00, orig_end: 2.00, vad_start: 0.00, vad_end: 1.00");
        tail.Observe("whisper_vad: vad_segment_info: orig_start: 4.00, orig_end: 8.00, vad_start: 1.10, vad_end: 5.10");
        var final=new List<Cue>{new(1000,7000,"ありがとうございました")};
        tail.FinishUtterance(final,7500);
        if (final[0].Start!=1000 || final[0].End!=7000) throw new Exception("clipped tail");
        tail.FinishUtterance(final,9000);
        if (final[0].Start!=4000 || final[0].End!=8000) throw new Exception("speech tail");
        string Staff(string intro) => new JapaneseLocalization([new(0,900,intro),new(1500,3000,"手術を担当します田中です"),
            new(3100,4000,"全身マッサージコース")]).Localize(1,"手术");
        if (Staff("当エステ")!="我是负责为您按摩的田中。" || Staff("術後のリラックス")!="手术" ||
            Staff("病院")!="手术" || Staff("初めまして")!="手术" || Zh("かしこまりました")!="好的，明白了。")
            throw new Exception("service vs medical context");
        var repeated = new JapaneseLocalization([new(0,900,"待って。"),new(1100,2200,"待って"),new(9000,10100,"待って")]);
        if (repeated.Localize(0,"等等。")!="等等。" || repeated.Localize(1,"正在等待。")!="等等。" ||
            repeated.Localize(2,"等一下！")!="等一下！") throw new Exception("local repetition");
        Console.WriteLine("PASS Japanese speech, context, names and units");
    }

    public static int Timing()
    {
        JapaneseSpeech();
        LegacyCaptions();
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
        Cue AcrossPause(bool strongLate)
        {
            void Observe(CaptionTiming pass,string a,string b) =>
                pass.Observe($"whisper_vad: vad_segment_info: orig_start: {a}, orig_end: {b}, vad_start: 0.00, vad_end: 1.00");
            var strict=new CaptionTiming();
            Observe(strict,"2.10","3.30");
            Observe(strict,"10.00",strongLate?"11.00":"10.55");
            var sensitive=new CaptionTiming(0,strict);
            Observe(sensitive,"1.10","3.70");
            Observe(sensitive,"9.90","11.00");
            return sensitive.Align(new(2000,11000,"分かりました"),japanese.RootElement,"ja").Single();
        }
        if (AcrossPause(false)!=new Cue(2100,3950,"分かりました") || AcrossPause(true).Start!=9900)
            throw new Exception("short reply before a long pause");
        var skipped = new CaptionTiming();
        skipped.Observe("whisper_vad: vad_segment_info: orig_start: 1.00, orig_end: 2.00, vad_start: 0.00, vad_end: 1.00");
        skipped.Observe("whisper_vad: vad_segment_info: orig_start: 3.00, orig_end: 3.60, vad_start: 1.10, vad_end: 1.70");
        skipped.Observe("whisper_vad: vad_segment_info: orig_start: 6.00, orig_end: 7.00, vad_start: 1.80, vad_end: 2.80");
        var windows = skipped.Windows(184000).ToArray();
        if (windows[0].Start!=0 || windows[^1].End!=184000 ||
            windows.Any(w=>w.End<=w.Start || w.End-w.Start>28500) ||
            windows.Zip(windows.Skip(1)).Any(pair=>pair.First.End!=pair.Second.Start))
            throw new Exception("gaps or overlap between windows");
        if (skipped.OnOriginalClock(new(0,2600,"はい"),2000,5000)!=new Cue(2780,3800,"はい") ||
            skipped.OnOriginalClock(new(500,4000,"はい"),60000,61500)!=new Cue(60500,61500,"はい") ||
            skipped.OnOriginalClock(new(1500,3000,"境界"),60000,61500)!=null)
            throw new Exception("wall-clock onset, tail or boundary");
        var replies=new List<Cue>{new(1000,1170,"はい。"),new(3800,4550,"いいえ！")};
        if (!CaptionTiming.IsReplyEcho(replies,1260,1980,"はい") ||
            !CaptionTiming.IsReplyEcho(replies,2800,3600,"いいえ") ||
            CaptionTiming.IsReplyEcho(replies,1260,1980,"いいえ") ||
            CaptionTiming.IsReplyEcho(replies,2000,2700,"はい") ||
            CaptionTiming.IsReplyEcho(replies,1260,1980,"はい？"))
            throw new Exception("reply padding repeated an existing answer");
        var gap = new List<Cue>{new(1000,2000,"a"),new(6000,7000,"b")};
        if (skipped.Replies(gap).Single() != (3000L,3600L,(Cue?)null)) throw new Exception("missed response");
        if (skipped.Replies(gap,true).Single().Start!=3000 ||
            new JapaneseLocalization([new(3000,3600,"少し")]).Localize(0,"稍微")!="有一点。")
            throw new Exception("normal sensitivity reply");
        gap.Insert(1,new(3000,3700,"c"));
        if (skipped.Replies(gap,true).Any()) throw new Exception("already covered by sensitive pass");
        if (skipped.Replies(gap).Any()) throw new Exception("duplicate recovery");
        if (Processor.JapaneseDialogue("失礼します。","我先走了。")!="打扰了。" ||
            Processor.JapaneseDialogue("失礼しますか？","原译")!="原译" ||
            !Processor.NeedsJapaneseRetry("月に3回","三次") || !Processor.NeedsJapaneseRetry("500円","500元") ||
            Processor.NeedsJapaneseRetry("500円","500日元") || !Processor.NeedsJapaneseRetry("こんにちは","Hello")) throw new Exception("Japanese dialogue");
        var brief = new List<Cue>{new(0,400,"a"),new(400,1600,"b")};
        brief.Add(new Cue(1600,1900,"末尾"));
        CaptionTiming.SetReadingTimes(brief,1600);
        if (brief.Any(c=>c.Start>=1600)) throw new Exception("cue at EOF");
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
        await Test("english",new(Text:CaptionText.Original));
        await Test("chinese",new(Target:"en",Cpu:true));
        await Test("english",new(Target:"ja"));
        await Test("chinese",new(Language:"zh",Target:"yue"));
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
        var minimal = new CaptionOptions(Text:CaptionText.Original);
        if (minimal.NeedsTranslation("ja") || new CaptionOptions().NeedsTranslation("zh") ||
            models.Missing(minimal,false) != models.Missing(new(),false))
            throw new Exception("model selection");
        try { await engine.RunTask(sample); throw new Exception("missing confirmation"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("模型")) { }
        if (requests != 1 || Directory.Exists(home)) throw new Exception("declined download");
        try { await engine.RunTask(sample with { Captions=new(Audio:10) }); throw new Exception("track"); }
        catch (ArgumentException ex) when (ex.Message.Contains("音轨")) { }
        if (requests != 1) throw new Exception("invalid input must not prompt");
        Directory.CreateDirectory(home);
        File.Copy(Path.Combine(root,"vad.bin"), Path.Combine(home,"vad.bin"));
        File.Copy(Path.Combine(root,"turbo.bin"), Path.Combine(home,"turbo.bin"));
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
