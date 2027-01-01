using System.Text.RegularExpressions;

namespace VideoEngine;

internal static partial class CaptionFusion
{
    // Window timestamps include reading time. A brief reply can fall inside
    // the tail of a longer cue even when both models agree on that cue.
    internal static List<Cue> RefineJapanese(List<Cue> lines,List<Cue> turbo,CaptionTiming clock,CancellationToken ct)
    {
        var result=new List<Cue>();
        int first=0;
        for (int i=0;i<lines.Count;i++)
        {
            ct.ThrowIfCancellationRequested();
            Cue line=lines[i];
            var previous=i>0 ? lines[i-1] : null;
            var next=i+1<lines.Count ? lines[i+1] : null;
            while (first<turbo.Count && turbo[first].End<=(previous?.Start ?? 0)) first++;
            bool Confirmed(Cue cue)
            {
                var key=Key(cue.Text);
                for (int j=first;j<turbo.Count && turbo[j].Start<cue.End;j++)
                    if (turbo[j].End>cue.Start && Key(turbo[j].Text)==key) return true;
                return false;
            }
            if (EchoOrNoise(previous,line,next,clock,Confirmed)) continue;
            if (result.Count>0)
            {
                var left=result[^1];
                for (int j=first;j<turbo.Count && turbo[j].Start<line.Start;j++)
                {
                    var candidate=turbo[j];
                    if (candidate.End<=left.End || candidate.Start<left.Start) continue;
                    var reply=MissingTurn(left,line,candidate,j==0 ? null : turbo[j-1]);
                    if (reply==null) continue;
                    if (reply.Start<left.End) result[^1]=left with {End=reply.Start};
                    result.Add(reply);
                    break;
                }
            }
            result.Add(line);
        }
        return result;
    }

    static bool EchoOrNoise(Cue? previous,Cue cue,Cue? next,CaptionTiming clock,Func<Cue,bool> confirmed)
    {
        string key=Key(cue.Text);
        if (Regex.IsMatch(key,@"^(?:あっ?(?:はっ?){2,}|あー+っ|あっはぁ+)$")) return true;
        if (key=="うん" && cue.Confidence<.4 && !confirmed(cue) && !clock.HasVoice(cue)) return true;
        if (previous!=null && previous.Confidence>cue.Confidence+.2 && cue.Confidence<.65 &&
            cue.Start-previous.End is >=2000 and <=6000 && key==Key(previous.Text) &&
            confirmed(previous) && !confirmed(cue)) return true;
        if (previous!=null && previous.End==cue.Start && key.Length>=2 &&
            cue.Text.EndsWith('…') && Key(previous.Text).StartsWith(key,StringComparison.Ordinal)) return true;
        if (next==null) return false;
        var following=Key(next.Text);
        // Only suppress the earlier reading if there is independent timing
        // evidence for the later one. Preserve distinct voiced responses.
        if (next.Start-cue.End<=3000 && !clock.HasVoice(cue) && clock.HasVoice(next))
        {
            string brief=key.Replace("っ","");
            if (brief.Length>=2 && following.Replace("っ","")==brief)
                return true;
            if (key.Length>=2 && previous!=null && cue.Start-previous.End<1800 &&
                Key(previous.Text).Contains(key,StringComparison.Ordinal) && following.StartsWith(key,StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    static Cue? MissingTurn(Cue left,Cue right,Cue fast,Cue? prior)
    {
        string key=Key(fast.Text);
        if (key.Length<2 || Repeating(key)) return null;
        string before=Key(left.Text), after=Key(right.Text);
        long start=Math.Max(left.End,fast.Start),end=Math.Min(right.Start,fast.End);
        // If the second decoder groups an interjection with the next
        // sentence, retain only the separated prefix, not another full line.
        int comma=fast.Text.IndexOf('、');
        if (comma is >=1 and <=5 && fast.Confidence>=.8 && fast.End>=right.Start &&
            after.Length>=5 && fast.Start<right.Start-900)
        {
            var tail=Key(fast.Text[(comma+1)..]);
            string prefix=Key(fast.Text[..comma]);
            if (prefix.Length>=2 && !before.EndsWith(prefix,StringComparison.Ordinal) &&
                tail.StartsWith(after[..5],StringComparison.Ordinal) && end-start>=550)
                return fast with {Start=start, End=Math.Min(end,start+1100), Text=fast.Text[..comma]};
        }
        if (prior==null || prior.End<left.Start || prior.Start>=left.End || fast.End>right.Start+100 ||
            fast.End-fast.Start>3000 || right.Start-fast.End<4000 && after.Contains(key,StringComparison.Ordinal)) return null;
        var priorKey=Key(prior.Text);
        double similarity=Similarity(priorKey,before);
        if (similarity<.5 && !(similarity>=.35 && priorKey.Length>=8 &&
            Math.Abs(prior.Start-left.Start)<=150 && Math.Abs(prior.End-left.End)<700)) return null;
        if (key==before)
        {
            // Requiring two separate, confident intervals in the same
            // transcript distinguishes a repetition from decoder drift.
            if (priorKey!=key || fast.Start-prior.End<400 || fast.Start-left.End<400 ||
                Math.Min(prior.Confidence,fast.Confidence)<.8) return null;
        }
        else
        {
            if (before.Contains(key,StringComparison.Ordinal) || key.Length>8) return null;
            if (fast.Start<left.End && fast.Confidence>=.75 && left.End-left.Start>=1800)
                start=Math.Max(left.End-400,fast.Start);
            else if (key.Length>3 || fast.Confidence<.50 || right.Start-left.End<5000 ||
                right.Start-fast.End<1500) return null;
        }
        if (end-start<Math.Max(500,key.Length*95)) return null;
        return fast with {Start=start,End=end};
    }
}
