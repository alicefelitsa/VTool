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
            else cues[i] = cue with { End=Math.Min(limit,Math.Max(cue.End,cue.Start+800)) };
        }
    }

    // Sometimes one word straddles two compacted spans. Keep its text intact
    // and display it over the longer speech interval, never across a long silence.
    Cue Fit(Cue cue, int last)
    {
        long start = cue.Start, end = cue.End;
        for (int i=current+1; i<=last; i++)
        {
            long left = spans[i-1].End, right = spans[i].Start;
            if (right-left < 1800 || left<=start || right>=end) continue;
            if (left-start >= end-right) { end = left+250; break; }
            start = right;
        }
        return new(start,end,cue.Text);
    }
}
