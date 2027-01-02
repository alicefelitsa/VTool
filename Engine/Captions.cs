using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoEngine;

public record Cue(long Start, long End, string Text)
{
    internal double Confidence { get; init; } = .65;
    public static string Stamp(long ms) => $"{ms/3600000:00}:{ms/60000%60:00}:{ms/1000%60:00},{ms%1000:000}";
    public string Range => $"{Stamp(Start)} --> {Stamp(End)}";
    public override string ToString() => $"{Stamp(Start)[..8]}   {Text.ReplaceLineEndings(" ")}";

    public static Cue[] Read(string path)
    {
        var blocks = Regex.Split(File.ReadAllText(path).ReplaceLineEndings("\n").Trim(), @"\n[ \t]*\n+");
        return blocks.Select(b =>
        {
            var lines = b.Split('\n');
            var times = lines.Length >= 3 ? lines[1].Split("-->") : [];
            if (times.Length != 2) throw new InvalidDataException("请打开 UTF-8 格式的 SRT 字幕。");
            long Ms(string s) => (long)TimeSpan.ParseExact(s.Trim(), @"hh\:mm\:ss\,fff", null).TotalMilliseconds;
            long start = Ms(times[0]), end = Ms(times[1]);
            if (start >= end) throw new InvalidDataException("字幕结束时间应晚于开始时间。");
            return new Cue(start, end, string.Join('\n', lines.Skip(2)));
        }).ToArray();
    }

    public static string Serialize(IEnumerable<Cue> cues) => string.Join("\r\n", cues.Select((c, i) =>
        $"{i+1}\r\n{c.Range}\r\n{c.Text.Trim().ReplaceLineEndings("\r\n")}\r\n"));
}

public partial class Processor
{
    public CaptionModels Models { get; init; } = new();
    public Func<bool, long, Task<bool>>? ConfirmModelDownload { get; set; }
    public static readonly IReadOnlyDictionary<string,string> Languages = new Dictionary<string,string>
    {
        ["zh"]="普通话", ["yue"]="粤语", ["en"]="英语", ["ja"]="日语", ["ko"]="韩语",
        ["fr"]="法语", ["de"]="德语", ["es"]="西班牙语", ["it"]="意大利语", ["pt"]="葡萄牙语",
        ["ru"]="俄语", ["th"]="泰语", ["vi"]="越南语", ["id"]="印度尼西亚语", ["ar"]="阿拉伯语"
    };
    public static string TargetName(string id) => id switch
    {
        "zh" => "简体中文", "yue" => "粤语口语（繁体）", _ => Languages[id]
    };

    // Whisper uses sample offsets. Keep delayed starts and discontinuities on the playback timeline.
    internal static Task ExtractCaptionAudio(string path, int track, string dir, CancellationToken ct, bool recovered = false) =>
        Execute("ffmpeg", ["-nostdin","-v","error","-i",path,"-map","0:a:"+track,
            "-af",(recovered ? RecoveredChannels + "," : "") + "aresample=16000:async=1:first_pts=0:min_hard_comp=0.04,apad=pad_dur=1",
            "-ar","16000","-ac","1","-c:a","pcm_s16le","audio.wav"],ct,dir);

    // Second pass for isolated, very short Japanese replies. Decode a little real
    // context on both sides, not the unrelated dialogue adjacent after VAD.
    internal static async Task RecoverReplies(string dir, string model, CaptionTiming timing, List<Cue> cues,
        CancellationToken ct, bool nearbyOnly = false, Action<int,int>? progress = null)
    {
        var candidates = timing.Replies(cues,nearbyOnly).ToArray();
        int done = 0;
        foreach (var (start,end,original) in candidates)
        {
            progress?.Invoke(++done,candidates.Length);
            string? previous = null;
            foreach (int pad in new[] { 1150, 800 })
            {
                ct.ThrowIfCancellationRequested();
                long from = Math.Max(0,start - (original == null ? pad/2 : pad));
                long to = end + (original == null ? 950 : 1100);
                await Execute("ffmpeg",["-nostdin","-v","error","-y","-ss",Seconds(from),"-i","audio.wav",
                    "-t",Seconds(to-from),"-c:a","pcm_s16le","reply.wav"],ct,dir);
                await Execute(Path.Combine(dir,"whisper","whisper-cli"),["-m",model,"-f","reply.wav","-l","ja",
                    "-t",Math.Clamp(Environment.ProcessorCount/2,1,8).ToString(),"-mc","0","-ojf","-np","-of","reply"],ct,dir);
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir,"reply.json"),ct));
                var items = doc.RootElement.GetProperty("transcription");
                if (items.GetArrayLength()!=1) break;
                var item = items[0];
                string text = item.GetProperty("text").GetString()!.Trim().TrimEnd('。','!','！','、');
                if (nearbyOnly)
                {
                    text=text.TrimEnd('…');
                    if (CaptionTiming.Vocalization(text)) break;
                }
                double confidence = item.GetProperty("tokens").EnumerateArray()
                    .Where(t=>!t.GetProperty("text").GetString()!.StartsWith("[_") &&
                        (!nearbyOnly || t.GetProperty("text").GetString()!.Any(char.IsLetterOrDigit)))
                    .Select(t=>t.GetProperty("p").GetDouble()).DefaultIfEmpty().Average();
                if (confidence < .70 || text.Length is < 1 or > 20 || !Regex.IsMatch(text,"[ぁ-ゟァ-ヺ一-鿿]") ||
                    text.Contains("ご視聴") || text == original?.Text) break;
                if (previous == text || (original != null && original.Text.Length >= 3 &&
                    text.Length > original.Text.Length && text.EndsWith(original.Text,StringComparison.Ordinal) && confidence >= .8))
                {
                    if (original == null)
                    {
                        if (!CaptionTiming.IsReplyEcho(cues,start,end,text)) cues.Add(new(start,end,text) { Confidence=confidence });
                    }
                    else cues[cues.IndexOf(original)] = original with {Text=text, Start=Math.Max(from,start-650), Confidence=confidence};
                    break;
                }
                previous = text;
            }
        }
        cues.Sort((a,b)=>a.Start.CompareTo(b.Start));
        static string Seconds(long ms) => (ms/1000d).ToString("F3",Inv);
    }

    async Task<string[]> GenerateCaptions(Job job, CaptionOptions opt, IProgress<Update>? progress, CancellationToken ct)
    {
        Check(job.Files.Length == 1 && (opt.Language == "auto" || Languages.ContainsKey(opt.Language))
            && Languages.ContainsKey(opt.Target), "字幕任务参数无效。");
        var src = await Inspect(job.Files[0], ct);
        Check(src.Tracks.Any(t => t.Type == "video"), "未找到视频流。");
        Check(src.Audio.Any(), "视频没有音轨，无法识别对白。");
        Check(opt.Audio >= 0 && opt.Audio < src.Audio.Count(), "找不到指定音轨。");
        if (opt.Output == CaptionOutput.Burn)
        {
            CheckOutputName(job.OutputName);
            CheckContainer(job with { Burn=true, LimitToSource=true }, src);
        }
        string dest = Directory.CreateDirectory(job.Output).FullName;
        string dir = Directory.CreateTempSubdirectory("VTool-captions-").FullName;
        void Report(double fraction, string text) => progress?.Report(new(fraction, text));
        async Task<string> Prepare(CaptionOptions settings, bool translation)
        {
            long bytes = Models.Missing(settings, translation);
            double step = translation ? .52 : 0;
            if (bytes > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (ConfirmModelDownload == null || !await ConfirmModelDownload(translation, bytes))
                    throw new InvalidOperationException("缺少所需的本地模型。可重试任务并确认下载。");
                await Models.Install(settings, translation, s => Report(step, s), ct);
            }
            Report(step, "校验本地模型");
            return await Models.Prepare(settings, translation, dir, ct);
        }

        try
        {
            var primary = await Prepare(opt,false);
            bool fusion = opt.Recognition==SpeechModel.Fusion;
            long duration=(long)(src.Duration*1000);
            Report(.02, "提取音轨");
            await ExtractCaptionAudio(src.InputPath, opt.Audio, dir, ct, src.NeedsChannelMap);
            string whisper = Path.Combine(dir,"whisper","whisper-cli");
            string threads = Math.Clamp(Environment.ProcessorCount/2,1,8).ToString();
            string[] Vad(string threshold, string gap, string pad) =>
                ["--vad", "-vm", Models.VadPath, "-vt", threshold, "-vspd", "100", "-vsd", gap, "-vp", pad, "-vo", "0"];
            var normal = Vad("0.23","350","180");
            var probe = new CaptionTiming();
            string languageHint = opt.Language;
            if (opt.DetectSpeech && opt.Language is "auto" or "ja")
            {
                // Keep music out of language detection before relaxing the speech gate.
                Report(.05,"检测人声和语言");
                var gate = src.Duration >= 60 ? Vad("0.065","310","90") : normal;
                await Execute(whisper, ["-m",primary,"-f","audio.wav","-dl","-l","auto","-t",threads,..gate],ct,dir,
                    diagnostic: line =>
                    {
                        probe.Observe(line);
                        if (line.Contains("auto-detected language: ja ",StringComparison.Ordinal)) languageHint="ja";
                    });
            }
            bool japanese = opt.DetectSpeech && languageHint=="ja";
            bool windowed = japanese && src.Duration>=60 && probe.LastSpeech>0;
            async Task<(string,List<Cue>)> Recognize(string model, string hint, CaptionTiming clock, bool second=false)
            {
                void Stage(double value,string label)
                {
                    if (!fusion) Report(value,label);
                    else Report((second ? .25 : .06)+.18*Math.Clamp((value-.06)/.45,0,1),
                        (second ? "融合 2/2 · large-v2 · " : "融合 1/2 · Turbo · ")+label);
                }
                if (windowed)
                    return ("ja",await RecognizeJapaneseWindows(dir,model,threads,clock,duration,Stage,ct));
                var vad = !japanese ? normal : Vad("0.035","650","480");
                var timing = japanese ? new CaptionTiming(clock.FirstSpeech,clock)
                    : fusion && !second && clock.LastSpeech==0 ? clock : new CaptionTiming();
                string[] detection = opt.DetectSpeech
                    ? ["-ojf", "-ml", "1000", ..vad, "-mc", "0"]
                    : [fusion ? "-ojf" : "-oj", "-np"];
                Stage(.06, opt.DetectSpeech ? "检测人声并识别对白" : "本地识别对白");
                await Execute(whisper, ["-m",model,"-f","audio.wav","-l",hint,
                    "-t",threads,"-of","speech",..detection],ct,dir,
                    line =>
                    {
                        if (line.StartsWith('[') && line.Length>13 && TimeSpan.TryParse(line[1..13],Inv,out var t) && src.Duration>0)
                            Stage(.06 + .45*Math.Min(t.TotalSeconds/src.Duration,1),"本地识别对白");
                    }, opt.DetectSpeech ? timing.Observe : null);
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir,"speech.json"),ct));
                var language = opt.Language=="auto" ? doc.RootElement.GetProperty("result").GetProperty("language").GetString()! : opt.Language;
                var cues = new List<Cue>();
                foreach (var item in doc.RootElement.GetProperty("transcription").EnumerateArray())
                {
                    var time = item.GetProperty("offsets");
                    long start = time.GetProperty("from").GetInt64(), end = time.GetProperty("to").GetInt64();
                    if (src.Duration>0) end=Math.Min(end,(long)(src.Duration*1000));
                    var text = item.GetProperty("text").GetString()!.Trim();
                    if (text.Length == 0 || end <= start || text == "[BLANK_AUDIO]") continue;
                    var cue=new Cue(start,end,text) { Confidence=CaptionFusion.Confidence(item) };
                    if (opt.DetectSpeech)
                    {
                        cues.AddRange(timing.Align(cue, item, language).Select(c=>c with { Confidence=cue.Confidence }));
                        continue;
                    }
                    // Preserve the original joining behaviour when speech detection is off.
                    if (cues.Count > 0 && start - cues[^1].End is >= 0 and < 250 && end-start <= 1500 &&
                        end-cues[^1].Start <= 8500 && !".!?。！？…".Contains(cues[^1].Text[^1]))
                        cues[^1] = cues[^1] with { End = end, Text = cues[^1].Text + " " + text };
                    else cues.Add(cue);
                }
                if (japanese)
                {
                    cues.RemoveAll(c=>CaptionTiming.Vocalization(c.Text));
                    Stage(.51,"复核短句");
                    await RecoverReplies(dir,model,timing,cues,ct);
                    // Padding in the sensitive pass can merge a brief answer with
                    // the question. Recheck only empty nearby spans from normal VAD.
                    await RecoverReplies(dir,model,clock,cues,ct,nearbyOnly:true);
                    timing.FinishUtterance(cues,(long)(src.Duration*1000));
                }
                if (opt.DetectSpeech) CaptionTiming.SetReadingTimes(cues,duration);
                return (language,cues);
            }
            var (language,cues) = await Recognize(primary,languageHint,probe);
            if (fusion)
            {
                ct.ThrowIfCancellationRequested();
                var (secondLanguage,other) = await Recognize(Models.LargeV2Path,
                    cues.Count==0 ? languageHint : language,probe.Restart(),true);
                if (cues.Count==0) language=secondLanguage;
                Report(.44,"对齐两组字幕");
                cues = await FuseCaptions(dir,Models.LargeV2Path,threads,language,cues,other,probe,Report,ct,windowed);
            }
            Check(cues.Count>0,"没有识别到有效对白，请检查音轨和语言，或关闭人声检测重试。");
            if (opt.NeedsTranslation(language))
            {
                var translation = opt with {Language=language};
                string translator = await Prepare(translation,true);
                var localization = language=="ja" && opt.Target=="zh" ? new JapaneseLocalization(cues.ToArray()) : null;
                var useGpu = !opt.Cpu;
                for(int i=0;i<cues.Count;)
                {
                    // Short batches reduce line drift and dropped replies in the local 1.5B model.
                    int count = Math.Min(4, cues.Count-i);
                    Report(.54+.35*i/cues.Count,$"本地翻译 · {i} / {cues.Count}");
                    var lines = cues.Skip(i).Take(count).Select(c=>c.Text).ToArray();
                    string[] translated;
                    try { translated = await Translate(dir,translator,lines,translation,useGpu,ct); }
                    catch(IOException) when(useGpu && !ct.IsCancellationRequested)
                    {
                        useGpu=false;
                        Report(.54+.35*i/cues.Count,"显卡翻译不可用，改用 CPU");
                        translated = await Translate(dir,translator,lines,translation,false,ct);
                    }
                    for(int k=0;k<count;k++)
                    {
                        string value=NormalizeCaption(translated[k],opt.Target);
                        if(localization != null)
                            value=NormalizeCaption(localization.Localize(i+k,JapaneseDialogue(lines[k],value)),opt.Target);
                        if(opt.Text==CaptionText.Bilingual) value+="\n"+lines[k];
                        cues[i+k]=cues[i+k] with {Text=value};
                    }
                    i+=count;
                }
            }
            else if(opt.Text!=CaptionText.Original)
                for(int i=0;i<cues.Count;i++) cues[i]=cues[i] with {Text=NormalizeCaption(cues[i].Text,opt.Target)};

            var subtitleText = Cue.Serialize(cues);
            if (opt.Output is CaptionOutput.Soft or CaptionOutput.Burn)
            {
                var embed = new Progress<Update>(u => progress?.Report(u with { Fraction = .9 + .1 * u.Fraction }));
                Report(.9, opt.Output == CaptionOutput.Soft ? "封装字幕" : "烧录字幕");
                var scratch = Path.Combine(dir, "captions.srt");
                await File.WriteAllTextAsync(scratch, subtitleText, new UTF8Encoding(true), ct);
                return await EmbedCaptions(job, scratch, opt.Output, embed, ct);
            }

            Report(.9,"写入字幕");
            var label=Path.GetFileNameWithoutExtension(src.Path);
            var temp=Path.Combine(dest,$".vtool-{Guid.NewGuid():N}.partial");
            string srt;
            try
            {
                await File.WriteAllTextAsync(temp,subtitleText,new UTF8Encoding(true),ct);
                for(int index=0;;index++)
                {
                    ct.ThrowIfCancellationRequested();
                    srt=Path.Combine(dest,label+(index==0?"":$" ({index})")+".srt");
                    try { File.Move(temp,srt); break; }
                    catch(IOException) when(File.Exists(srt)) { }
                }
            }
            finally { File.Delete(temp); }
            return [srt];
        }
        finally
        {
            // Windows can briefly retain the inference DLLs after the child exits.
            for (int attempt = 0; ; attempt++)
            {
                try { Directory.Delete(dir, true); break; }
                catch (DirectoryNotFoundException) { break; }
                catch (Exception ex) when (attempt < 6 && ex is IOException or UnauthorizedAccessException)
                { await Task.Delay(150 << attempt); }
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling=true)]
    static extern int LCMapStringEx(string locale, uint flags, string source, int length,
        [System.Runtime.InteropServices.Out] char[] target, int capacity, IntPtr version, IntPtr reserved, IntPtr sort);

    static string NormalizeCaption(string text, string target)
    {
        if (target is not ("zh" or "yue") || !OperatingSystem.IsWindows()) return text;
        var result = new char[text.Length*2+1];
        int length = LCMapStringEx("zh-CN", target=="zh" ? 0x2000000u : 0x4000000u, text, text.Length,
            result, result.Length, 0, 0, 0);
        if (length == 0) throw new InvalidDataException("无法转换字幕字形。");
        var value = new string(result, 0, length);
        if (target != "yue") return value;
        // Small translation models sometimes revert to written Mandarin. Normalize common
        // spoken phrases only, leaving ambiguous single characters and names alone.
        return value.Replace("我們", "我哋").Replace("你們", "你哋")
            .Replace("他們", "佢哋").Replace("她們", "佢哋").Replace("它們", "佢哋")
            .Replace("今天", "今日").Replace("明天", "聽日").Replace("昨天", "噚日")
            .Replace("現在", "而家").Replace("一起去", "一齊去").Replace("為什麼", "點解")
            .Replace("怎麼樣", "點樣").Replace("什麼時候", "幾時").Replace("多少錢", "幾多錢")
            .Replace("有沒有", "有冇").Replace("謝謝你", "多謝你");
    }

    public Task<string[]> EmbedCaptions(string video,string srt,string output,CaptionOutput kind,IProgress<Update>? progress,CancellationToken ct) =>
        EmbedCaptions(new Job { Files=[video], Output=output }, srt, kind, progress, ct);

    Task<string[]> EmbedCaptions(Job job, string srt, CaptionOutput kind, IProgress<Update>? progress, CancellationToken ct)
        => RunTask(WithSubtitle(job, srt, kind), progress, ct);

    public static Job WithSubtitle(Job job, string path, CaptionOutput kind)
    {
        var video = job.Files[0];
        bool burn = kind == CaptionOutput.Burn;
        // Reuse the queued encoder settings only for burned subtitles. Avoid running recognition again.
        var encoding = burn ? job : new Job { Files=[video], Output=job.Output, Format="mkv" };
        return encoding with
        {
            Captions = null, Mode = Mode.Encode, Fast = !burn, Burn = burn, External = path, Subs = "",
            Audio = "all", LimitToSource = true,
            OutputName = encoding.OutputName.Length > 0 ? encoding.OutputName : Path.GetFileNameWithoutExtension(video)+"_字幕"
        };
    }

    // Short, standalone courtesies often acquire a fabricated action or subject.
    // Do not substitute inside a longer sentence, a question or a name.
    internal static string JapaneseDialogue(string source, string translated) =>
        source.TrimEnd('。','！','!') switch
        {
            "失礼します" or "失礼いたします" or "お邪魔します" => "打扰了。",
            "ごめんください" => "打扰了，有人在吗？",
            "すみません" or "すいません" => "不好意思。",
            "ありがとうございます" or "ありがとうございました" => "谢谢您。",
            "お待たせしました" => "让您久等了。",
            _ => translated
        };

    internal static bool NeedsJapaneseRetry(string source, string translated) =>
        Regex.IsMatch(translated, @"[ぁ-ゟァ-ヺ]|\d+[|｜]") ||
        (Regex.IsMatch(source, "[ぁ-ゟァ-ヺ]") && !Regex.IsMatch(translated, "[一-鿿]")) ||
        (Regex.IsMatch(source, @"\d円") && !Regex.IsMatch(translated, "日[元圆币]|日圓|日幣|￥|¥")) ||
        (Regex.IsMatch(source, @"月に[0-9一二三四五六七八九十]") && !translated.Contains('月')) ||
        (Regex.IsMatch(source, @"\d週間") && !Regex.IsMatch(translated, "周|週|星期|礼拜")) ||
        (source.Length >= 10 && translated.Length*4 < source.Length);

    static async Task<string[]> Translate(string dir,string model,string[] lines,CaptionOptions options,bool gpu,CancellationToken ct)
    {
        string target = options.Target;
        bool single = options.UseHy && lines.Length == 1;
        static string Clean(string s) => s.ReplaceLineEndings(" ").Replace("<|","＜｜").Replace("<｜","＜｜");
        var numbered=string.Join("\n",lines.Select((l,i)=>$"{i+1}|{Clean(l)}"));
        string prompt = options.UseHy
            ? $"<｜hy_User｜>将以下文本翻译为简体中文，注意只需要输出翻译后的结果，不要额外解释：\n\n{(single ? Clean(lines[0]) : numbered)}<｜hy_Assistant｜>"
            : $"<|im_start|>system\n你是字幕翻译员。把用户提供的每行对白翻译为{TargetName(target)}。只输出对应的译文，保留每行的数字和竖线，行数不变，不加解释。<|im_end|>\n<|im_start|>user\n{numbered}<|im_end|>\n<|im_start|>assistant\n1|";
        await File.WriteAllTextAsync(Path.Combine(dir,"prompt.txt"),prompt,ct);
        var output=await Execute(Path.Combine(dir,"llama","llama-completion"),["-m",model,"-f","prompt.txt","--offline","-no-cnv",
            "--no-display-prompt","--no-escape","--no-warmup","-c","4096","-n",Math.Min(1800,lines.Length*150).ToString(),
            "--temp","0","-ngl",gpu?"99":"0","-t","6","-s","42"],ct,dir);
        output = output.Replace("[end of text]","").Trim();
        if (single)
        {
            if (output.Length == 0) throw new InvalidDataException("单句翻译结果为空，请重试。");
            return [output.ReplaceLineEndings(" ")];
        }
        if (!output.StartsWith("1|", StringComparison.Ordinal)) output = "1|" + output;
        var values=output.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(values.Length==lines.Length && values.Select((v,i)=>v.StartsWith($"{i+1}|") && v[(v.IndexOf('|')+1)..].Trim().Length>0).All(b=>b))
        {
            var result = values.Select(v=>v[(v.IndexOf('|')+1)..].Trim()).ToArray();
            if (options.UseHy)
                for(int i=0;i<result.Length;i++)
                    if (NeedsJapaneseRetry(lines[i],result[i]))
                        result[i]=(await Translate(dir,model,[lines[i]],options,gpu,ct))[0];
            return result;
        }
        if(lines.Length==1) throw new InvalidDataException("翻译结果不完整，请选择原文字幕或更换翻译语言。");
        int mid=lines.Length/2;
        return [..await Translate(dir,model,lines[..mid],options,gpu,ct),..await Translate(dir,model,lines[mid..],options,gpu,ct)];
    }
}
