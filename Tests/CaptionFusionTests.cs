using System.Text.Json;
using VideoEngine;

static class CaptionFusionTests
{
    public static void Run()
    {
        var clock=new CaptionTiming();
        clock.Observe("whisper_vad: vad_segment_info: orig_start: 2.00, orig_end: 2.60, vad_start: 0.00, vad_end: 0.60");
        List<Cue> Merge(List<Cue> fast,List<Cue> slow) =>
            CaptionFusion.Finish(CaptionFusion.Align(fast,slow,clock.Restart(),default));

        var question=new Cue(0,2050,"行きますか？");
        var answer=new Cue(2000,2600,"はい"){ Confidence=.54 };
        var next=new Cue(2550,3800,"ありがとう");
        var noise=new Cue(5000,5900,"はい"){ Confidence=.32 };
        var result=Merge([question,answer,next,noise],[question,next]);
        if (!result.SequenceEqual([question,answer with {Start=2050, End=2550},next]))
            throw new Exception("voice recovery, clipping or noise rejection");
        if (Merge([new(100,1100,"行きます"),new(2000,2600,"はい")],[new(0,2600,"行きますか？はい")]).Count!=1 ||
            Merge([new(3900,4900,"ありがとう！")],[next]).Count!=1 ||
            Merge([new(6500,7300,"はい")],[answer]).Count!=2 ||
            Merge([new(3000,4100,"アイデア")],[new(0,2500,"良いあいであです")]).Count!=1 ||
            Merge([new(4000,5700,"はあ、はあ、はあ、はあ")],[answer]).Count!=1)
            throw new Exception("split, delayed and repeated responses");
        var fast=new Cue(1200,2700,"the weather"){Confidence=.92};
        var slow=new Cue(1100,2700,"together"){Confidence=.60};
        var plan=CaptionFusion.Align([fast],[slow],clock,default);
        var vote=plan.Review.Single();
        using var weak=JsonDocument.Parse("""[{"text":"the weather","tokens":[{"text":"the","p":0.21}]}]""");
        CaptionFusion.Resolve(plan,vote,weak.RootElement);
        if (plan.Lines.Single()!=slow) throw new Exception("uncertain vote");
        using var sure=JsonDocument.Parse("""[{"text":"THE WEATHER!","tokens":[{"text":"[_BEG_]","p":0},{"text":"the","p":0.88}]}]""");
        CaptionFusion.Resolve(plan,vote,sure.RootElement);
        if (plan.Lines.Single()!=slow with {Text=fast.Text,Confidence=fast.Confidence}) throw new Exception("localized vote");
        if (Merge([], [slow]).Single()!=slow || Merge([fast], []).Single()!=fast)
            throw new Exception("single stream");
        try
        {
            CaptionFusion.Align([fast],[slow],clock,new CancellationToken(true));
            throw new Exception("cancel");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS speech fusion recovery, alignment, voting, duplicates, noise and cancellation");
    }
}
