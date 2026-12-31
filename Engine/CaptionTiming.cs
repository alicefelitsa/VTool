using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoEngine;

// whisper.cpp b5907 reports cue times on the original timeline but token times
// on the compacted speech timeline. Never estimate a split from text length.
internal sealed class CaptionTiming
{
    readonly record struct Span(long Start, long End, long CompactStart, long CompactEnd);
    readonly List<Span> spans = [];
    int current;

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

    internal IEnumerable<(long Start,long End,Cue? Original)> Replies(List<Cue> cues)
    {
        int j = 0;
        for (int i=1; i+1<spans.Count; i++)
        {
            var s = spans[i];
            if (s.End-s.Start is < 450 or > 1000) continue;
            while (j<cues.Count && cues[j].End<=s.Start) j++;
            if (j==0 || j>=cues.Count) continue;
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

    public static void SetReadingTimes(List<Cue> cues, long duration)
    {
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
            if (!trailing && left-start >= end-right) { end = left+250; break; }
            start = right;
        }
        return new(start,end,cue.Text);
    }
}
