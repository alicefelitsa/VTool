using System.Text.RegularExpressions;

namespace VideoEngine;

// Keep the recognised transcript intact. Use neighbouring Japanese cues only for
// disambiguation, never submit previous dialogue as part of the next translation.
internal sealed class JapaneseLocalization(IReadOnlyList<Cue> source)
{
    const string Num = @"[0-9０-９一二三四五六七八九十百]+";
    static readonly Regex Months = new(@"^(?<a>"+Num+@")[、,，](?<b>"+Num+@")[かカヶケ個]?月に(?<n>"+Num+@")(?:度|回)(?<only>きり|だけ)?(?:じゃ|で|です|だ)?[ねーよ、。…]*$");
    static readonly Regex Usage = new(@"^(?:もう|毎)?月に(?<n>"+Num+@")本(?<about>ぐらい|くらい|ほど)?(?:使っ|飲ん)(?:て|で)(?:い)?る(?:んです|の|よ)?$");
    static readonly Regex Price = new(@"^(?:これ(?:は|が))?[1１一]本(?<price>[\d,，]+)円(?:になります|です)?$");
    static readonly Regex Introduction = new(@"^(?<org>[ァ-ヺー一-鿿の]{2,20})の(?<name>[一-鿿]{1,4})と申します$");
    static readonly Regex Recall = new(@"^(?<name>[一-鿿ァ-ヺー]{1,6})さん(?:って|と)言ったっけ$");
    static readonly Regex Address = new(@"^(?<lead>ほら|あの|ねえ)?(?<name>[一-鿿ァ-ヺー]{1,5})さん$");
    static readonly Regex Age = new(@"^(?<age>\d{1,3})(?:歳|才)?(?:になります|です)$");

    static string Amount(string number) => number switch { "2" or "２" or "二" => "两", _ => Digit(number) };

    static string Digit(string s) => s.Length==1 && char.IsDigit(s[0]) ? "零一二三四五六七八九"[(int)char.GetNumericValue(s[0])].ToString() : s;

    string Previous(int index, int count, int ms)
    {
        int first = index;
        while (first>0 && index-first<count && source[index].Start-source[first-1].End<ms) first--;
        return string.Concat(source.Skip(first).Take(index-first).Select(c=>c.Text));
    }

    // Keep wording stable for a repeated call even when a translation batch
    // ends halfway through it. Unrelated occurrences retain their context.
    readonly Dictionary<string,(int Index,string Text)> recent = [];
    public string Localize(int index,string translation)
    {
        string key=source[index].Text.TrimEnd('。','！','!');
        string result=Translate(index,translation);
        if (key.Length is >=3 and <=20)
        {
            if (recent.TryGetValue(key,out var prior) && index>prior.Index &&
                index-prior.Index<=2 && source[index].Start-source[prior.Index].End<=2200)
                result=prior.Text;
            else if (index>0 && source[index].Start-source[index-1].End<=1000 &&
                Regex.IsMatch(key,@"^あ[ぁあー~～]*、") &&
                recent.TryGetValue(key[(key.IndexOf('、')+1)..],out var answer) && answer.Index==index-1)
                result=(result.StartsWith("啊，",StringComparison.Ordinal)?"啊，":"")+answer.Text;
            recent[key]=(index,result);
        }
        return result;
    }

    string Translate(int index,string translation)
    {
        string raw = source[index].Text;
        string line = raw.TrimEnd('。','！','!','?','？','、','…').Replace("、 ","、");
        string compact = line.Replace("、","").Replace(" ","");
        // Japanese 施術 and 手術 sound similar. Require independent service
        // context and exclude clinical terms before disambiguating a job title.
        if (compact.Contains("担当") || compact.Contains("マッサージコース"))
        {
            string nearby = Previous(index,8,160000)+compact;
            if (index+1<source.Count && source[index+1].Start-source[index].End<=6000)
                nearby+=source[index+1].Text;
            if (nearby.Contains("マッサージ") && Regex.IsMatch(nearby,"エステ|リラックス|施術") &&
                !Regex.IsMatch(nearby,"病院|医師|医者|手術室|患者|外科|術後|麻酔|診療"))
            {
                var staff=Regex.Match(line,@"^(?:施術|手術)(?:の方)?を?担当(?:いた)?します[。、 ]*([一-鿿]{1,4})です$");
                if(staff.Success) return $"我是负责为您按摩的{staff.Groups[1].Value}。";
                var service=Regex.Match(line,@"^(?:本日は)?(回収|回春|全身|オイル|足裏)?マッサージコースでよろしかったでしょうか$");
                if(service.Success)
                {
                    string type=service.Groups[1].Value switch
                    {
                        "回収" or "回春" => "焕活", "全身" => "全身", "オイル" => "精油", "足裏" => "足底", _ => ""
                    };
                    return $"您选的是{type}按摩套餐，对吗？";
                }
            }
        }
        if (Regex.IsMatch(compact,@"^(結構|普段|よく)?長時間座ったりしていますか$"))
            return "您平时经常久坐吗？";
        if (Regex.IsMatch(compact,@"^(そうですね|はい)?デスクワークなので$"))
            return "是的，我平时坐办公室。";
        if (Regex.IsMatch(compact,@"^力加減(?:は)?大丈夫ですか$")) return "这个力度可以吗？";
        if (Regex.IsMatch(compact,@"^(よく|じっくり|しっかり)ほぐしていきますね$"))
            return "我会好好帮您放松一下。";
        if (compact.Contains("凝りやすい")) translation=translation.Replace("容易淤伤","容易僵硬");
        if (compact.Contains("張っています") && Regex.IsMatch(compact,"腰|肩|筋肉"))
            translation=Regex.Replace(translation,@"^它贴在(腰部|肩部|肌肉)(?:的位置)?吧","您$1这一带有点紧绷");
        if (compact is "かしこまりました" or "承知しました") return "好的，明白了。";
        // A long run of vowel tokens may precede real words on the same cue.
        // Suppress the repeated Chinese filler without truncating the words.
        if (Regex.IsMatch(compact,@"^[あぁー]{6,}[ぁ-ヺ一-鿿]"))
            translation=Regex.Replace(translation,@"^[啊阿呀哈哇，、~～…—\s]{5,}(?=[一-鿿])","啊，");
        if (Regex.IsMatch(compact,@"^この(?:辺|あたり)に(?:壺|ツボ|つぼ)があるんです(?:よ)?$"))
        {
            var context=Previous(index,12,90000);
            if (Regex.IsMatch(context,"ほぐ|凝り|マッサージ|指圧") && !Regex.IsMatch(context,"陶器|花瓶|骨董|焼き物"))
                return "这一带有个穴位。";
        }
        if (compact=="敏感ちゃんなんですね") return "原来您这么敏感啊。";
        // Keep product terms and quantities together. Avoid rewriting other
        // items in comparisons or turning a relative price into a markup.
        if (compact.Contains("マスカラ") && !Regex.IsMatch(compact,"アイシャド|アイメイク|アイライナー|マスカラ以外"))
        {
            if (compact.Contains("ウォータープルーフのマスカラ"))
                translation=Regex.Replace(translation,@"(?:水润型|防水[型的]?|耐水性)?眼影","防水睫毛膏");
            else translation=translation.Replace("眼影","睫毛膏");
        }
        if (compact.StartsWith("次は") && Regex.IsMatch(compact,"これは|次はこの|次はこちら"))
            translation=Regex.Replace(translation,@"^下次(使用的是|是|介绍的是)","接下来$1");
        if (Regex.IsMatch(compact,@"をお持ちし(?:てる|ている|ました|ます)(?:んで|ので)?$"))
            translation=Regex.Replace(translation,@"^(?:您|你)(?:拥有|带来|带有|有)(?:了)?(?!没|点|些|空)","我带来了");
        var multiple=Regex.Match(compact,@"^(?:だいたい|約)?("+Num+@")倍(?:ぐらい|くらい)?の値段(?:がつきます|になります|です)(?:ので|から)?$");
        if (multiple.Success)
        {
            bool approx=Regex.IsMatch(compact,"だいたい|約|ぐらい|くらい");
            return $"价格{(approx?"大概":"")}是现在的{multiple.Groups[1].Value}倍。";
        }
        if (Regex.IsMatch(compact,@"ずるいんじゃない(?:かしら|の)?$"))
            translation=translation.Replace("不道德","不公平");
        if (Regex.IsMatch(compact,@"^(?:ちょっと)?何(?:を)?飛ばして(?:る|ん)のよ汚い(?:わ|まで)?$") &&
            Regex.IsMatch(Previous(index,3,15000),"水|飛び散|おしっこ|ジュース|泥"))
            return "喂，你把什么溅过来了？真脏。";
        var months = Months.Match(line);
        if (months.Success)
        {
            string n = months.Groups["n"].Value;
            string a=months.Groups["a"].Value, b=months.Groups["b"].Value;
            string range=a.Length==1 && b.Length==1 ? Amount(a)+Digit(b) : a+"到"+b;
            return $"{range}个月{(months.Groups["only"].Success?"才":"")}{Amount(n)}次" +
                (line.Contains("じゃ") ? "……" : "。");
        }
        var usage = Usage.Match(compact);
        var price = Price.Match(compact);
        if (usage.Success || price.Success)
        {
            string context = price.Success ? Previous(index,14,40000) : Previous(index,6,30000);
            var product = Regex.Match(context,"飲料|お茶|ワイン|ビール|牛乳|シャンプー|化粧水|クリーム|口紅|リップ|歯磨き|ペン|鉛筆",RegexOptions.RightToLeft);
            string unit = !product.Success ? "" : Regex.IsMatch(product.Value,"クリーム|口紅|リップ|歯磨き|ペン|鉛筆") ? "支" : "瓶";
            if (unit.Length>0 && price.Success) return $"一{unit}{price.Groups["price"].Value}日元。";
            if (unit.Length>0)
                return $"每个月{(usage.Groups["about"].Success?"大概":"")}{(compact.Contains("飲ん")?"喝":"用")}{Amount(usage.Groups["n"].Value)}{unit}。";
        }
        if (compact is "おいくつですか" or "何歳ですか" or "何歳なの") return "您多大了？";
        var age = Age.Match(compact);
        if (age.Success && Regex.IsMatch(Previous(index,1,4500),@"^(おいくつですか|何歳ですか|何歳なの)[?？。]*$"))
            return age.Groups["age"].Value+"岁。";
        var ageComment = Regex.Match(compact,@"^(\d{1,3})(?:歳|才)?かちょうどいい年頃だ$");
        if (ageComment.Success) return $"{ageComment.Groups[1].Value}岁，正是好年纪。";
        var intro = Introduction.Match(compact);
        if (intro.Success && Regex.IsMatch(intro.Groups["org"].Value,"(?:化粧品|商事|銀行|製薬|工業|商店|製作所|株式会社)$"))
        {
            string org=intro.Groups["org"].Value.Replace("の","").Replace("化粧品","化妆品").Replace("製薬","制药").Replace("工業","工业").Replace("製作所","制作所");
            return $"我是{org}的{intro.Groups["name"].Value}。";
        }
        var recall = Recall.Match(compact);
        if (recall.Success) return $"您叫{recall.Groups["name"].Value}，对吧？";
        // さん alone does not tell us gender. Preserve the written name when
        // the model just copies the Japanese address back unchanged.
        var address = Address.Match(compact);
        if (address.Success && translation.Contains("さん"))
            return (address.Groups["lead"].Value=="ほら" ? "你看，" : "")+address.Groups["name"].Value+"。";
        if (address.Success && translation.TrimEnd('，','。','！')==address.Groups["name"].Value+"同学" &&
            !Regex.IsMatch(Previous(index,3,15000),"学校|先生|授業|学生|生徒|クラス"))
            return address.Groups["name"].Value+"，";
        if (compact.Contains("さん") && translation.Contains("さん"))
            translation=Regex.Replace(translation,@"(?<=[一-鿿])さん(?=[一-鿿，。！？、]|$)","");
        if (compact is "今ご在宅でしょうか" or "ご在宅ですか" && Previous(index,1,3500).Contains("いらっしゃいます"))
            return "现在在家吗？";
        if (Regex.IsMatch(compact,@"^(ちょっと)?買い物に?行ってて$")) return "出去买东西了。";
        if (compact.Contains("うちの会社"))
            translation=translation.Replace("我家公司","我们公司");
        if (compact.Contains("うちのやつ") && Regex.IsMatch(Previous(index,5,30000),"奥様|奥さん|ご主人"))
            translation=translation.Replace("已经有人","我家那位").Replace("那个家伙","我家那位").Replace("我家的人","我家那位");
        if (Regex.IsMatch(compact,@"^(?:ちょっと|まだ)?戻って(?:こ|来)なくて$"))
            return "还没回来。";
        if (Regex.IsMatch(compact,@"^(?:また)?(?:後で|あとで)伺おうと思って$") &&
            Regex.IsMatch(Previous(index,10,45000),"お宅|ご主人|奥様|留守|戻って"))
            return "我想晚点再来拜访。";
        if (compact.Contains("行っとけばよかった") || compact.Contains("行っておけばよかった"))
            translation=Regex.Replace(translation,@"^还不如去(.+?)呢[。！]?$","早知道就先去$1了。");
        if (Regex.IsMatch(compact,@"^(?:うちの|私の)?娘が(?:今)?手(?:が|を)?[離放]せなくて$"))
            return "我女儿现在抽不开身。";
        if (Regex.IsMatch(compact,@"^(?:ちょっと)?(?:お姉さん|お兄さん)?後ろ(?:を)?向いて(?:もらう|ください|もらえますか)$"))
            return "麻烦转过身去。";
        if (Regex.IsMatch(compact,@"^(?:できれば)?(?:内密|大密)にして(?:いただけません(?:でしょう)?か|ください)$"))
            return compact.StartsWith("できれば",StringComparison.Ordinal) ? "可以的话，能请您保密吗？" : "请您保密。";
        if (compact.Contains("ご主人") && !compact.Contains("私の"))
            translation=translation.Replace("你们的丈夫","您先生").Replace("那位主人","那位先生");
        if (compact.Contains("ご主人もぜひ") && compact.Contains("みてください"))
            translation=translation.Replace("你们觉得","您觉得").Replace("请让您先生也","您也可以").Replace("请让您先生","您也可以");
        if (compact.Contains("お嬢さん") && !compact.Contains("小さな"))
            translation=translation.Replace("小女儿","女儿");
        if (compact.Contains("奥様") && !compact.Contains("奥様方"))
            translation=translation.Replace("各位女士","您太太").Replace("女士们","您太太");
        if (compact.StartsWith("主人だって",StringComparison.Ordinal) && translation.StartsWith("主人",StringComparison.Ordinal))
            translation="我丈夫"+translation[2..];
        if (Regex.IsMatch(compact,"^(?:最近)?この近くに(?:お)?店を移転し(?:て|まして|ました)$"))
            return (compact.StartsWith("最近",StringComparison.Ordinal) ? "最近" : "")+"我们把店搬到了这附近。";
        if (Regex.IsMatch(compact,"^(?:でも)?(?:これ|それ|あれ)って高いんじゃないの$")) return "那得挺贵吧？";
        if (Regex.IsMatch(compact,"^(?:まだ)+電車にも乗ってない$")) return "还没上电车呢。";
        if (compact.Contains("手離せなくて") || compact.Contains("手が離せなくて"))
            translation=translation.Replace("无法离开","抽不开身");
        if (Regex.IsMatch(line,"^[一-鿿]{1,4}さん、") && !compact.Contains("学生"))
            translation=translation.Replace("的同学们，你们","，你").Replace("同学，","，");
        if (compact.Contains("さん") && Regex.IsMatch(translation,@"^[一-鿿]{1,4}(?:先生|小姐|女士)，"))
        {
            var name=Regex.Match(compact,@"^([一-鿿]{1,4})さん").Groups[1].Value;
            if (name.Length>0 && translation.IndexOf('，')==name.Length+2 && translation.StartsWith(name,StringComparison.Ordinal))
                translation=name+translation[(name.Length+2)..];
        }
        if (compact.EndsWith("さん",StringComparison.Ordinal))
        {
            var suffix=Regex.Match(translation,@"([一-鿿]{1,4})(先生|小姐|女士)[。！]?$",RegexOptions.RightToLeft);
            if (suffix.Success && compact.EndsWith(suffix.Groups[1].Value+"さん",StringComparison.Ordinal))
                translation=translation.Remove(suffix.Groups[2].Index,2);
        }
        if (Regex.IsMatch(compact,@"^お?洗濯物(?:なら|に|は|のことは)言って(?:くだされば|くれれば)よかったのに$"))
            return "洗衣服的事，您跟我说一声就好了。";
        if (Regex.IsMatch(compact,@"^軽蔑したり(?:とか)?そんなことないんです(?:よ)?$") &&
            Previous(index,1,2500).Contains("嫌いになったり"))
            return "也没有看不起您的意思。";
        return compact switch
        {
            "あのその" => "那个……这个……",
            "また営業に来てください" => "欢迎下次再来推销。",
            "お姉さん" when index+1<source.Count && Recall.IsMatch(source[index+1].Text.TrimEnd('?','？')) => "请问，",
            "ごめんなさい許してください" => "对不起，请原谅我。",
            "この前のお詫びに" => "为了给上次的事赔个不是，",
            "少し" or "ちょっとだけ" => "有一点。",
            "しょっちゅうです" => "经常这样。",
            "どうも初めまして" => "您好，初次见面。",
            "本当に申し訳ありません" or "本当申し訳ありません" => "实在对不起。",
            "どうしたんですか" => "怎么了？",
            "なんでしょうか" => "什么事？",
            "内緒にしてあげるから" => "我会替你保密的。",
            "ちょっとだけいいかな" => "能耽误你一下吗？",
            "いつまで待たせるの" => "还要让我等多久？",
            "ちょっと待って" or "ちょっと待ってください" => "请等一下。",
            "手が離せない" or "手が離せなくて" or "今手が離せなくて" => "现在走不开。",
            _ => translation
        };
    }
}
