using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoEngine;

public partial class Processor
{
    // The detector locates possible pauses. Never splice distant utterances
    // together: short answers and quiet voices still reach the decoder.
    static async Task<List<Cue>> RecognizeJapaneseWindows(string dir, string model, string threads,
        CaptionTiming probe, long duration, Action<double,string> report, CancellationToken ct)
    {
        string whisper = Path.Combine(dir,"whisper","whisper-cli");
        var cues = new List<Cue>();
        var windows = probe.Windows(duration).ToArray();
        await Decode(windows, false);
        await RecoverReplies(dir,model,probe,cues,ct,nearbyOnly:true,
            progress:(i,n)=>report(.40+.07*(i-1)/n,$"复核短句 · {i} / {n}"));
        CaptionTiming.SetReadingTimes(cues,duration);
        probe.RefineWindowCues(cues,duration);
        var gaps = EmptyWindows(windows,cues).ToArray();
        if (gaps.Length>0)
        {
            await Decode(gaps, true);
            cues.Sort((a,b)=>a.Start.CompareTo(b.Start));
        }
        return cues;

        async Task Decode((long Start,long End)[] ranges, bool retry)
        {
            int done = 0;
            foreach (var batch in ranges.Chunk(8))
            {
                var files = new List<string>();
                foreach (var (start,end) in batch)
                {
                    string file = $"window{files.Count}.wav";
                    await Execute("ffmpeg",["-nostdin","-v","error","-y","-ss",Seconds(start),"-i","audio.wav",
                        "-t",Seconds(end-start),"-c:a","pcm_s16le",file],ct,dir);
                    files.Add(file);
                }
                // Reuse one model load across several windows; no previous prompt
                // is allowed to carry a repeated answer into the next window.
                await Execute(whisper,["-m",model,"-l","ja","-t",threads,"-ojf","-mc","0","-ml","1000",
                    "-bs","3","-nf",..files],ct,dir,diagnostic: line =>
                    {
                        if (line.StartsWith("main: processing ",StringComparison.Ordinal))
                            report((retry ? .47 : .06)+(retry ? .04 : .34)*done/ranges.Length,
                                $"{(retry ? "补识别" : "本地识别对白")} · {++done} / {ranges.Length}");
                    });
                for (int i=0; i<files.Count; i++)
                {
                    var (start,end) = batch[i];
                    string path=Path.Combine(dir,files[i]+".json");
                    using var json=JsonDocument.Parse(await File.ReadAllTextAsync(path,ct));
                    File.Delete(path);
                    long previousEnd=start;
                    foreach (var item in json.RootElement.GetProperty("transcription").EnumerateArray())
                    {
                        string text=item.GetProperty("text").GetString()!.Trim();
                        if (text.Length==0 || CaptionTiming.Vocalization(text) ||
                            Regex.IsMatch(text,@"^\[.*\]$|ご視聴ありがとうございました|チャンネル登録|^[♪♫～…。、 ]+$")) continue;
                        var times=item.GetProperty("offsets");
                        var local=new Cue(times.GetProperty("from").GetInt64(),times.GetProperty("to").GetInt64(),text);
                        var cue = retry ? RecoveredReply(local,item,start,end) : probe.OnOriginalClock(local,start,end);
                        if (cue==null || retry && cue.Start<previousEnd) continue;
                        cues.Add(cue with { Confidence = CaptionFusion.Confidence(item) });
                        previousEnd=cue.End;
                    }
                }
            }
        }

        static string Seconds(long ms) => (ms/1000d).ToString("F3",Inv);
    }

    // Retry each empty window only once, in halves, close to existing dialogue.
    internal static IEnumerable<(long Start,long End)> EmptyWindows(
        IEnumerable<(long Start,long End)> windows, List<Cue> cues)
    {
        int i=0;
        foreach (var (start,end) in windows)
        {
            while (i<cues.Count && cues[i].End<=start) i++;
            if (end-start<10000 || i<cues.Count && cues[i].Start<end) continue;
            if ((i==0 || start-cues[i-1].End>30000) && (i==cues.Count || cues[i].Start-end>30000)) continue;
            long middle=(start+end)/2;
            yield return (start,middle);
            yield return (middle,end);
        }
    }

    internal static Cue? RecoveredReply(Cue local, JsonElement item, long offset, long limit)
    {
        var text=CaptionTiming.DialogueOnly(local.Text);
        long start=offset+local.Start, end=Math.Min(limit,offset+local.End);
        if (start<offset || end-start is <350 or >4500 || text.Length is <2 or >20 ||
            !Regex.IsMatch(text,"[ぁ-ゟァ-ヺ一-鿿]") || Regex.IsMatch(text,@"(.{1,6})\1{2}")) return null;
        var score=item.GetProperty("tokens").EnumerateArray()
            .Where(t=>!t.GetProperty("text").GetString()!.StartsWith("[_",StringComparison.Ordinal))
            .Select(t=>t.GetProperty("p").GetDouble()).DefaultIfEmpty().Average();
        return score>=.80 ? new(start,end,text) : null;
    }
}
