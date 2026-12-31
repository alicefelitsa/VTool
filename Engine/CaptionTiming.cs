using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoEngine;

// whisper.cpp b5907 reports cue times on the original timeline but token times
// on the compacted speech timeline. Never estimate a split from text length.
internal sealed class CaptionTiming(long reliableStart = 0, CaptionTiming? normal = null)
{
    public long FirstSpeech => spans.Count == 0 ? 0 : spans[0].Start;
    public long LastSpeech => spans.Count == 0 ? 0 : spans[^1].End;
    readonly record struct Span(long Start, long End, long CompactStart, long CompactEnd);
    readonly List<Span> spans = [];
    int current;

    internal CaptionTiming Restart()
    {
        var copy = new CaptionTiming();
        copy.spans.AddRange(spans);
        return copy;
    }

    internal bool HasVoice(Cue cue)
    {
        int left=0, right=spans.Count;
        while (left<right)
        {
            int mid=left+(right-left)/2;
            if (spans[mid].End<cue.Start-200) left=mid+1;
            else right=mid;
        }
        return left<spans.Count && spans[left].Start<cue.End+200;
    }

    public void Observe(string line)
    {
        if (!line.StartsWith("whisper_vad: vad_segment_info:", StringComparison.Ordinal)) return;
        var match = Regex.Match(line, @"orig_start: ([\d.]+), orig_end: ([\d.]+), vad_start: ([\d.]+), vad_end: ([\d.]+)");
        if (!match.Success) return;
        long Ms(int i) => (long)Math.Round(double.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture)*1000);
        spans.Add(new(Ms(1), Ms(2), Ms(3), Ms(4)));
    }

    // Whisper may split one Japanese word into several tokens. A pause alone
    // isn't evidence for splitting a word (e.g. 失礼 / します).
    static bool JapaneseBreak(string raw, int at)
    {
        if (at <= 0 || at >= raw.Length) return false;
        if (char.IsWhiteSpace(raw[at]) || "、。！？!?".Contains(raw[at-1])) return true;
        if ("、。！？!?ぁぃぅぇぉゃゅょっー".Contains(raw[at])) return false;
        return Regex.IsMatch(raw[..at], @"(?:ですか|ますか|でした|ました|ください|ません|ます|です|ですね|ありがとう|はい|いいえ|あの|私[はが]|から|けど|だよ|だね|よね|かな|だろう)$");
    }

    public IEnumerable<Cue> Align(Cue cue, JsonElement item, string language)
    {
        // The first utterance can start at zero on the compacted timeline even
        // after a long musical intro. Anchor it to the confirmed speech onset.
        if (cue.Start < reliableStart - 3000 && cue.End > reliableStart &&
            spans.Any(s => s.End < reliableStart && reliableStart-s.End > 3000))
            cue = cue with {Start=reliableStart};
        while (current < spans.Count && spans[current].End <= cue.Start) current++;
        if (current == spans.Count || spans[current].Start >= cue.End)
        {
            yield return cue;
            yield break;
        }
        int last = current;
        while (last+1 < spans.Count && spans[last+1].Start < cue.End-180) last++;
        long start = cue.Start, end = cue.End;
        if (spans[current].Start - start > 1200) start = spans[current].Start;
        if (end - spans[last].End > 1200) end = spans[last].End + 250;

        var cuts = new List<(int Index, long Time)>();
        var text = new StringBuilder();
        if (item.TryGetProperty("tokens", out var tokens))
        {
            foreach (var token in tokens.EnumerateArray())
            {
                string word = token.GetProperty("text").GetString()!;
                if (word.StartsWith("[_") && word.EndsWith(']')) continue;
                if (token.TryGetProperty("offsets", out var offsets))
                    cuts.Add((text.Length, offsets.GetProperty("from").GetInt64()));
                text.Append(word);
            }
        }

        string raw = text.ToString();
        // If individual tokens did not round-trip (e.g. split UTF-8), keep the original text.
        if (cuts.Count == 0 || raw.Trim() != cue.Text)
        {
            yield return Fit(new(start,end,cue.Text),last);
            yield break;
        }

        var breaks = new SortedDictionary<int, (long Stop, long Resume)>();
        for (int i = current+1; i <= last; i++)
        {
            var left = spans[i-1];
            var right = spans[i];
            if (right.Start-left.End < 600) continue;
            long boundary = (left.CompactEnd + right.CompactStart)/2;
            // A sentence boundary is more reliable than a word timestamp near a pause.
            var punctuated = cuts.Where(c => c.Index > 0 && ".!?。！？".Contains(raw[c.Index-1]) &&
                Math.Abs(c.Time-boundary) <= 650).ToArray();
            if (language == "ja" && punctuated.Length == 0)
            {
                punctuated = cuts.Where(c => Math.Abs(c.Time-boundary) <= 600 && JapaneseBreak(raw,c.Index)).ToArray();
                if (punctuated.Length == 0) continue;
            }
            var nearest = (punctuated.Length > 0 ? punctuated : cuts.AsEnumerable())
                .MinBy(c => Math.Abs(c.Time-boundary));
            int at = nearest.Index;
            if (at <= 0 || at >= raw.Length || (punctuated.Length == 0 && Math.Abs(nearest.Time-boundary)>280) ||
                (char.IsAsciiLetterOrDigit(raw[at-1]) && char.IsAsciiLetterOrDigit(raw[at]))) continue;
            while (at < raw.Length && ".!?。！？".Contains(raw[at])) at++;
            if (at < raw.Length) breaks[at] = (left.End+150, right.Start);
        }

        // In Japanese and Chinese, a space often separates two speakers within one cue.
        int span = current;
        foreach (var (at,time) in cuts)
        {
            if (at<=0 || at>=raw.Length || breaks.ContainsKey(at)) continue;
            bool turn = language is "ja" or "zh" or "yue" && char.IsWhiteSpace(raw[at]) &&
                raw[at-1] > 127 && !char.IsWhiteSpace(raw[at-1]);
            if (!turn && !"。！？!?".Contains(raw[at-1])) continue;
            while (span < last && time >= spans[span+1].CompactStart) span++;
            var source = spans[span];
            if (time < source.CompactStart || time > source.CompactEnd) continue;
            long split = source.Start + time - source.CompactStart;
            breaks[at] = (split,split);
        }

        int from = 0;
        foreach (var (at, pause) in breaks)
        {
            if (pause.Stop-start < 550 || end-pause.Resume < 550) continue;
            string part = raw[from..at].Trim();
            if (part.Length == 0 || raw.AsSpan(at).Trim().IsEmpty) continue;
            yield return Fit(new(start, pause.Stop, part),last);
            start = pause.Resume;
            from = at;
        }
        yield return Fit(new(start, end, raw[from..].Trim()),last);
    }

    internal IEnumerable<(long Start,long End,Cue? Original)> Replies(List<Cue> cues, bool nearbyOnly = false)
    {
        int j = 0;
        for (int i=1; i+1<spans.Count; i++)
        {
            var s = spans[i];
            if (s.End-s.Start is < 450 or > 1000) continue;
            while (j<cues.Count && cues[j].End<=s.Start) j++;
            if (j==0 || j>=cues.Count) continue;
            if (nearbyOnly && (cues[j].Start<s.End || s.Start-cues[j-1].End>3500)) continue;
            if (cues[j].Start>=s.End)
            {
                if (s.Start-spans[i-1].End >= 500 && spans[i+1].Start-s.End >= 1000)
                    yield return (s.Start,s.End,null);
            }
            else if (s.Start-spans[i-1].End >= 4000 && spans[i+1].Start-s.End >= 4000 &&
                cues[j].Start >= s.Start-250 && cues[j].End <= s.End+500 && cues[j].Text.Length <= 4 &&
                cues[j-1].End <= s.Start-1150 && (j+1==cues.Count || cues[j+1].Start>=s.End+1100))
                yield return (s.Start,s.End,cues[j]);
        }
    }

    // Both padded windows can hear the answer on the edge of a neighbouring
    // cue. Reject only inferred insertions, never merge actual repeated speech.
    internal static bool IsReplyEcho(IEnumerable<Cue> cues, long start, long end, string text)
    {
        static string Key(string s) => s.TrimEnd('。','、','!','！','…',' ');
        return cues.Any(c => c.End >= start-300 && c.Start <= end+300 && Key(c.Text)==Key(text));
    }

    internal static bool Vocalization(string text) =>
        Regex.IsMatch(text,@"^[あぁうぅんー~～。、…!！ ]+$") &&
        !Regex.IsMatch(text,@"^うう?ん[ー~～。、…!！ ]*$");

    // Keep the original clock inside each Whisper window. Prefer a quiet
    // boundary, but keep listening through gaps missed by the speech gate.
    internal IEnumerable<(long Start, long End)> Windows(long duration)
    {
        long start = FirstSpeech > 0 && FirstSpeech < duration ? Math.Max(0,FirstSpeech-2500) : 0;
        int i = 0;
        while (duration-start > 28500)
        {
            long end = start+26000, best = -1;
            while (i<spans.Count && spans[i].End < start+20500) i++;
            for (int j=i; j<spans.Count && spans[j].Start<start+27500; j++)
            {
                var left = Math.Max(start+20500,spans[j].End);
                var right = Math.Min(start+27500,j+1<spans.Count ? spans[j+1].Start : duration);
                long score = Math.Min(right-left,2200) + (left-start-20500)/5;
                if (right-left<300 || score<=best) continue;
                best = score;
                end = (left+right)/2;
            }
            yield return (start,end);
            start=end;
        }
        if (start<duration) yield return (start,duration);
    }

    internal Cue? OnOriginalClock(Cue local, long offset, long limit)
    {
        long start = offset+Math.Max(0,local.Start), end = Math.Min(limit,offset+local.End);
        if (end<=start) return null;
        // A decoder can attach a pause to either neighbour. Use a nearby
        // voice onset only when the detector and the cue actually overlap.
        while (current<spans.Count && spans[current].End<=start) current++;
        if (current<spans.Count && spans[current].Start < end-100)
        {
            var first=spans[current];
            int last=current;
            while (last+1<spans.Count && spans[last+1].Start < end-150) last++;
            if (first.Start-start > 550 && first.Start-start <= 1600)
                start=first.Start-220;
            if (end-spans[last].End > 900) end=spans[last].End+200;
        }
        // Do not let one short answer cover the next several seconds.
        return new(start,Math.Min(end,start+Math.Clamp(local.Text.Length*300L,1800,8000)),local.Text);
    }

    // Whisper sometimes adds speaker labels or sound descriptions. These
    // are not spoken words, and the model doesn't know speaker identities.
    internal static string DialogueOnly(string text)
    {
        text = Regex.Replace(text, @"^(?:\([^()]{1,24}\)|（[^（）]{1,24}）|\[[^\[\]]{1,24}\])\s*(?=\S)", "");
        if (Regex.IsMatch(text, @"^[（(][^()（）]{0,20}(?:音|声|音楽|拍手|笑|咳き込み|咳)[）)]$")) return "";
        // Keep real words in the middle of a long laughter or breath loop.
        text = Regex.Replace(text, @"(?:[あぁはハフふぅァアー][、。… ]*){12,}", "").Trim();
        text = Regex.Replace(text, @"[アあ]?[ッっ]?(?:[はハ][ッっ]){4,}[ハは]?", "").Trim();
        // Exact looping can also repeat a real sentence dozens of times
        // inside one cue. Keep the phrase and its emphasis, not the loop.
        text = Regex.Replace(text, @"([\p{L}ー]{2,20}[、。!！?？])\1{5,}", "$1$1");
        if (Regex.IsMatch(text, @"^(?:[はハ][ぁあァアー]|[うあ]っ?[ふフはハ]{2,}|[ふフ]{3,})[、。…!！ ]*$"))
            return "";
        return Vocalization(text) ? "" : text;
    }

    // Sparse speech can be stamped at the beginning of a whole window
    // or at the preceding line. Re-anchor within the unoccupied interval.
    internal void RefineWindowCues(List<Cue> cues, long duration)
    {
        int pos = 0, voice = 0;
        foreach (var (start,end) in Windows(duration))
        {
            for (; pos<cues.Count && cues[pos].Start<end; pos++)
            {
                var cue = cues[pos];
                string text = DialogueOnly(cue.Text);
                bool intro = text.Length>0 && !cue.Text.StartsWith(text,StringComparison.Ordinal);
                if (text!=cue.Text) cues[pos] = cue = cue with { Text=text };
                if (text.Length==0) continue;
                long limit = pos+1<cues.Count ? Math.Min(end,cues[pos+1].Start) : end;
                if (limit-cue.Start<2500) continue;
                while (voice<spans.Count && spans[voice].End<=cue.Start) voice++;
                int v=voice;
                bool attached = cue.Start-start<300 ||
                    pos>0 && cue.Start-cues[pos-1].End<300;
                // Ignore only short trailing detections when a cue is
                // attached to its predecessor and separated from the next.
                if (attached && limit-cue.End>1200)
                    while (v<spans.Count && spans[v].Start<limit &&
                        spans[v].End-Math.Max(cue.Start,spans[v].Start)<800) v++;
                if (intro && v+1<spans.Count && spans[v].Start<cue.Start+500 &&
                    spans[v+1].Start-spans[v].End>=1800) v++;
                if (v>=spans.Count) continue;
                var anchor=spans[v];
                if (anchor.Start-cue.Start<1600 || anchor.Start>limit-550 ||
                    (!intro && !attached && anchor.Start>=cue.End)) continue;
                // A window may begin in the middle of a turn. In that case
                // a late detection could belong to a different speaker.
                if (!intro && cue.Start==start && anchor.Start-start>8000 && limit<end &&
                    voice>0 && start-spans[voice-1].End<2500 &&
                    spans[voice-1].End-spans[voice-1].Start>2000) continue;
                long onset=anchor.Start-250;
                long stop=Math.Min(limit,onset+Math.Max(1800,cue.End-cue.Start));
                cues[pos]=cue with { Start=onset, End=stop };
            }
        }
        cues.RemoveAll(c=>c.Text.Length==0);
    }

    // On the last utterance Whisper can bridge a breath and stop midway
    // through the final spoken sound. Only adjust when VAD confirms that tail.
    internal void FinishUtterance(List<Cue> cues, long duration)
    {
        if (cues.Count==0 || spans.Count<2 || duration<=0) return;
        var cue=cues[^1];
        if (cue.End-cue.Start<5000 || LastSpeech-cue.End is < 250 or > 1800 ||
            spans[^1].Start>=cue.End || duration<LastSpeech) return;
        long start=cue.Start;
        for (int i=spans.Count-1; i>0 && spans[i].Start>cue.Start; i--)
        {
            if (spans[i].Start-spans[i-1].End<1500) continue;
            if (spans[i-1].End-cue.Start<=1500 && LastSpeech-spans[i].Start>=3000)
                start=spans[i].Start;
            break;
        }
        cues[^1]=cue with { Start=start, End=LastSpeech };
    }

    public static void SetReadingTimes(List<Cue> cues, long duration)
    {
        // Rounded media durations can put a trailing decoder timestamp at EOF.
        if (duration > 0) cues.RemoveAll(c => c.Start >= duration);
        for (int i = cues.Count-1; i>=0; i--)
        {
            var cue = cues[i];
            long limit = i+1 < cues.Count ? cues[i+1].Start : duration;
            if (limit <= 0 && i == cues.Count-1) continue;
            if (limit <= cue.Start)
            {
                var next = cues[i+1];
                cues[i] = next with { Text=cue.Text+" "+next.Text };
                cues.RemoveAt(i+1);
            }
            else
            {
                long end = Math.Min(limit,Math.Max(cue.End,cue.Start+800));
                // A short reply can borrow a little room from the next cue without
                // moving that cue more than 200 ms or making it too short to read.
                if (end-cue.Start < 600 && i+1 < cues.Count)
                {
                    var next = cues[i+1];
                    long extra = Math.Min(200, Math.Min(600-(end-cue.Start), next.End-next.Start-800));
                    if (extra > 0)
                    {
                        end += extra;
                        cues[i+1] = next with {Start=end};
                    }
                }
                cues[i] = cue with { End=end };
            }
        }
    }

    // Sometimes one word straddles two compacted spans. Keep its text intact
    // and display it on one side of a long silence. A cue starting mid-speech
    // can include the tail of the previous utterance before its own onset.
    Cue Fit(Cue cue, int last)
    {
        long start = cue.Start, end = cue.End;
        for (int i=current+1; i<=last; i++)
        {
            long left = spans[i-1].End, right = spans[i].Start;
            if (right-left < 1800 || left<=start || right>=end) continue;
            bool trailing = start-spans[current].Start >= 500 && end-right >= 500 &&
                end-right >= (left-Math.Max(start,spans[i-1].Start))/2;
            // Padding can join a short answer to the end of its question.
            // If the independent, stricter pass confirms a separate answer
            // before a long gap, don't move it onto a much shorter noise hit.
            if (trailing && normal != null && i==current+1 && i==last && right-left>=3000)
            {
                var early=normal.spans.FirstOrDefault(s => s.Start>=start-200 && s.Start<left &&
                    Math.Min(left,s.End)-Math.Max(start,s.Start)>=800);
                if (early.End>0)
                {
                    long before=Math.Min(left,early.End)-Math.Max(start,early.Start);
                    long after=normal.spans.Where(s=>s.Start<end && s.End>right)
                        .Sum(s=>Math.Min(s.End,end)-Math.Max(s.Start,right));
                    if (before>=2*after)
                        return new(Math.Max(start,early.Start),left+250,cue.Text);
                }
            }
            if (!trailing && left-start >= end-right) { end = left+250; break; }
            start = right;
        }
        return new(start,end,cue.Text);
    }
}
