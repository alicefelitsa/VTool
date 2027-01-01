using System.Text;
using System.Text.Json;

namespace VideoEngine;

internal static partial class CaptionFusion
{
    internal static double Confidence(JsonElement item)
    {
        if (!item.TryGetProperty("tokens",out var tokens)) return .65;
        double sum=0;
        int count=0;
        foreach (var token in tokens.EnumerateArray())
        {
            var text=token.GetProperty("text").GetString();
            if (text==null || text.StartsWith("[_",StringComparison.Ordinal) || !text.Any(char.IsLetterOrDigit) ||
                !token.TryGetProperty("p",out var p) || !p.TryGetDouble(out double probability)) continue;
            sum+=probability;
            count++;
        }
        return count==0 ? .65 : sum/count;
    }

    static string Key(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC)
        .ToLowerInvariant().Where(char.IsLetterOrDigit)
        .Select(c=>c is >= 'ァ' and <= 'ヶ' ? (char)(c-0x60) : c));

    // Whisper sometimes fills a pause with a repeated syllable. Apply this
    // gate only to a proposed extra line, never to a corroborated response.
    static bool Repeating(string key)
    {
        for (int n=1;n<=Math.Min(6,key.Length/4);n++)
            if (key.Length%n==0 && key.AsSpan(n).SequenceEqual(key.AsSpan(0,key.Length-n))) return true;
        return false;
    }

    // Character bigrams also work for languages with no word separators.
    static double Similarity(string a,string b)
    {
        if (a.Length==0 || b.Length==0) return 0;
        if (a==b) return 1;
        if (a.Length<2 || b.Length<2) return 0;
        var pairs = new HashSet<(char,char)>();
        for (int i=1;i<a.Length;i++) pairs.Add((a[i-1],a[i]));
        int shared=0;
        for (int i=1;i<b.Length;i++) if (pairs.Remove((b[i-1],b[i]))) shared++;
        return 2.0*shared/(a.Length+b.Length-2);
    }

    internal record Conflict(int Index,Cue Turbo,Cue Large);
    internal record Plan(List<Cue> Lines,List<Conflict> Review);

    internal static Plan Align(List<Cue> turbo,List<Cue> large,CaptionTiming clock,CancellationToken ct)
    {
        // Keep one main timeline. Link by content first so a split or a
        // delayed repeat is not inserted as a new line in a nearby pause.
        var fast=turbo.Select(c=>Key(c.Text)).ToArray();
        var slow=large.Select(c=>Key(c.Text)).ToArray();
        var lines=new List<Cue>(large);
        var review=new List<Conflict>();
        var used=new bool[large.Count];
        int left=0;
        for (int i=0;i<turbo.Count;i++)
        {
            ct.ThrowIfCancellationRequested();
            var a=turbo[i];
            string key=fast[i];
            if (key.Length==0) continue;
            while (left<large.Count && large[left].End<a.Start-8000) left++;
            bool nearbyCopy=false;
            int match=-1, overlap=-1;
            double best=0;
            long before=0,after=long.MaxValue,most=0;
            for (int j=left;j<large.Count && large[j].Start<a.End+5500;j++)
            {
                var b=large[j];
                long common=Math.Min(a.End,b.End)-Math.Max(a.Start,b.Start);
                if (common>most) { most=common; overlap=j; }
                if (b.Start<=a.Start) before=Math.Max(before,b.End);
                else after=Math.Min(after,b.Start);
                long distance=Math.Abs(a.Start-b.Start);
                if (common<=0 && ((key.Length>=4 && slow[j].Contains(key,StringComparison.Ordinal))
                    || (distance<4000 && key==slow[j] && !clock.HasVoice(a) && clock.HasVoice(b))))
                    nearbyCopy=true;
                if (common<=0 && distance>(key.Length<=2 ? 1200 : 5500)) continue;
                double sim=Similarity(key,slow[j]);
                if (key.Length>=2 && slow[j].Contains(key,StringComparison.Ordinal)) sim=Math.Max(sim,.85);
                double rank=sim-distance/25000d;
                if (sim>=.5 && rank>best) { best=rank; match=j; }
            }
            if (match>=0)
            {
                used[match]=true;
                var b=large[match];
                if (key!=slow[match] && key.Length>=slow[match].Length &&
                    a.Confidence>b.Confidence+.16 && Math.Abs(a.Start-b.Start)<1200 &&
                    (match==0 || a.Start>=large[match-1].End) &&
                    (match+1==large.Count || a.End<=large[match+1].Start))
                    lines[match]=b with {Text=a.Text,Confidence=a.Confidence};
                continue;
            }
            bool voice=clock.HasVoice(a);
            if (overlap<0 || most<Math.Min(300,(a.End-a.Start)/4))
            {
                if (nearbyCopy || Repeating(key) || a.Confidence<(voice ? .53 : .56) ||
                    key.Length==1 && !voice) continue;
                long start=Math.Max(before,a.Start),end=Math.Min(after,a.End);
                int rate=key.Any(c=>c is >= 'ぁ' and <= 'ヿ' or >= '一' and <= '鿿') ? 10 : 18;
                if (end-start>=350 && key.Length*1000L<=rate*(end-start))
                    lines.Add(a with {Start=start,End=end});
                continue;
            }
            var other=large[overlap];
            if (used[overlap] || most*2<Math.Max(a.End-a.Start,other.End-other.Start)) continue;
            used[overlap]=true;
            // Scores from different decoders are not calibrated against each
            // other. A completely different phrase needs a confirming read.
            if (Math.Min(key.Length,slow[overlap].Length)>=2 && Math.Abs(a.Start-other.Start)<1500)
                review.Add(new(overlap,a,other));
        }
        return new(lines,review);
    }

    internal static void Resolve(Plan plan, Conflict conflict,JsonElement transcript)
    {
        // A third reading may vote for an existing line, never invent a new one.
        var a=conflict.Turbo;
        var b=conflict.Large;
        double left=0,right=0;
        foreach (var item in transcript.EnumerateArray())
        {
            var key=Key(item.GetProperty("text").GetString()!);
            var score=Confidence(item);
            if (score<.5) continue;
            left=Math.Max(left,score*Similarity(key,Key(a.Text)));
            right=Math.Max(right,score*Similarity(key,Key(b.Text)));
        }
        if (Math.Max(left,right)<.42 || Math.Abs(left-right)<.15) return;
        var winner=left>right ? a : b;
        plan.Lines[conflict.Index]=b with { Text=winner.Text, Confidence=winner.Confidence };
    }

    internal static List<Cue> Finish(Plan plan)
    {
        var result=new List<Cue>();
        foreach (var c in plan.Lines.OrderBy(c=>c.Start))
        {
            long start=Math.Max(c.Start,result.Count==0 ? 0 : result[^1].End);
            if (start<c.End) result.Add(c with {Start=start});
        }
        return result;
    }
}

public partial class Processor
{
    internal static async Task<List<Cue>> FuseCaptions(string dir,string model,string threads,string language,
        List<Cue> turbo,List<Cue> large,CaptionTiming clock,Action<double,string> report,CancellationToken ct,
        bool japaneseWindows=false)
    {
        if (large.Count==0 || turbo.Count==0) return large.Count==0 ? turbo : large;
        var plan=CaptionFusion.Align(turbo,large,clock,ct);
        // Limit independent re-reads on very long recordings. Close votes first.
        var checks=plan.Review.OrderBy(c=>Math.Abs(c.Turbo.Confidence-c.Large.Confidence))
            .Take(Math.Clamp(large.Count/12,1,24)).ToArray();
        int done=0;
        foreach (var batch in checks.Chunk(8))
        {
            var files=new List<string>();
            foreach (var pair in batch)
            {
                long start=Math.Max(0,Math.Min(pair.Turbo.Start,pair.Large.Start)-700);
                long end=Math.Max(pair.Turbo.End,pair.Large.End)+700;
                string file=$"check{files.Count}.wav";
                await Execute("ffmpeg",["-nostdin","-v","error","-y","-ss",(start/1000d).ToString("F3",Inv),
                    "-i","audio.wav","-t",((end-start)/1000d).ToString("F3",Inv),"-c:a","pcm_s16le",file],ct,dir);
                files.Add(file);
            }
            await Execute(Path.Combine(dir,"whisper","whisper-cli"),
                ["-m",model,"-l",language,"-t",threads,"-ojf","-mc","0","-bs","3","-nf",..files],ct,dir,
                diagnostic:line=>{
                    if (line.StartsWith("main: processing ",StringComparison.Ordinal))
                        report(.44+.07*done/checks.Length,$"复核分歧 · {++done} / {checks.Length}");
                });
            for (int i=0;i<files.Count;i++)
            {
                string path=Path.Combine(dir,files[i]+".json");
                using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(path,ct));
                File.Delete(path);
                CaptionFusion.Resolve(plan,batch[i],doc.RootElement.GetProperty("transcription"));
            }
        }
        var lines=CaptionFusion.Finish(plan);
        return japaneseWindows ? CaptionFusion.RefineJapanese(lines,turbo,clock,ct) : lines;
    }
}
