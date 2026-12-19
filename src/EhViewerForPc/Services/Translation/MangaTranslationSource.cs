using System.Text;

namespace EhViewerForPc.Services;

internal static class MangaTranslationSource
{
    // 先看合并后的独立对白。一个译组署名、重复识别的同一句、单个汉字都不足以推断整页。
    internal static bool HasChineseContext<T>(IReadOnlyList<T> regions, Func<T, string> getText)
    {
        HashSet<string>? chinese = null;
        int japanese = 0;
        bool longDialogue = false;
        string? firstHan = null;
        bool anotherHan = false;
        for (int i = 0; i < regions.Count; i++)
        {
            string text = getText(regions[i]);
            Evidence evidence = Inspect(text);
            if (evidence.Kana > 0)
            {
                if (evidence.Hiragana >= 2 && evidence.IsJapaneseDialogue(text)) japanese++;
                continue;
            }
            if (evidence.Han < 2 || IsCredit(text) || text.AsSpan().Trim("。！？!?…~～啊哦嗯哎哈啦呀噢呜嗚").IsEmpty)
                continue;
            firstHan ??= text;
            if (firstHan != text) anotherHan = true;
            if (!evidence.IsChineseDialogue(text)) continue;
            chinese ??= new(StringComparer.Ordinal);
            chinese.Add(text);
            if (evidence.Han >= 4) longDialogue = true;
        }

        // 小对白页允许一句带中文语法的长句和另一条纯汉字短语互证。有成句日语时要求更强的中文证据。
        return chinese is { Count: >= 2 } && chinese.Count >= japanese ||
            japanese == 0 && longDialogue && anotherHan;
    }

    internal static MangaTranslationRegionReview Classify(string text, bool chinesePage = false, bool inBubble = false)
    {
        Evidence evidence = Inspect(text);
        if (evidence.Kana > 0)
        {
            bool chineseSentence = evidence.Han >= 4 && evidence.ChineseMarkers > 0 && evidence.Kana == 1;
            if ((!chinesePage && !chineseSentence) || evidence.IsJapaneseDialogue(text, inBubble))
                return MangaTranslationRegionReview.None;
            return evidence.Han > 0 ? MangaTranslationRegionReview.AlreadyChinese : MangaTranslationRegionReview.NonJapanese;
        }
        if (evidence.Han == 0) return MangaTranslationRegionReview.NonJapanese;
        // 署名、专名和招牌可以跳过本框，但不能证明相邻对白已翻译。
        return chinesePage || evidence.IsChineseDialogue(text) || IsCredit(text) ||
            text.Contains("愛麗絲", StringComparison.Ordinal) || text.Contains("歡迎光臨", StringComparison.Ordinal)
            ? MangaTranslationRegionReview.AlreadyChinese : MangaTranslationRegionReview.None;
    }

    // 已决定延迟预热时，只有即使在中文页也会送译的明确日语才提前加载。其余等整页判断。
    internal static bool ShouldPrepare(string text) => Inspect(text).IsJapaneseDialogue(text);

    private static bool IsCredit(string text) =>
        text.Contains("汉化", StringComparison.Ordinal) || text.Contains("漢化", StringComparison.Ordinal) ||
        text.Contains("翻译", StringComparison.Ordinal) || text.Contains("翻譯", StringComparison.Ordinal) ||
        text.Contains("漫画组", StringComparison.Ordinal) || text.Contains("漫畫組", StringComparison.Ordinal);

    private static Evidence Inspect(string text)
    {
        int han = 0;
        int kana = 0;
        int hiragana = 0;
        int markers = 0;
        int grammar = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int c = rune.Value;
            if (c is >= 0x3041 and <= 0x3096 or >= 0x30a1 and <= 0x30fa or
                >= 0xff66 and <= 0xff9d and not 0xff70 or >= 0x31f0 and <= 0x31ff)
            {
                kana++;
                if (c <= 0x3096) hiragana++;
            }
            else if (c is >= 0x3400 and <= 0x9fff or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af)
            {
                han++;
                if (!rune.IsBmp) continue;
                // 简繁中文代词、语气词和日语罕用字形。共用虚词必须有多处证据。
                if ("你妳您们們吗嗎呢啊吧嘛啦这這么麼还让谁说說话没沒别对她啥哪哦请谢爱汉译组欢".Contains((char)c))
                    markers++;
                else if ("我他的是了不很在都就也把還讓給會".Contains((char)c))
                    grammar++;
            }
        }
        // 「不在通知」「東京都在住」等日文也可能命中多个共用字，额外要求代词开头或中文语法结构。
        if (han >= 4 && grammar >= 2 && (text[0] is '我' or '他' || text.AsSpan().ContainsAny("很就把還讓給")))
            markers++;
        // 句末的「了」要结合趋向补语或疑问代词，避免把「受付終了」「準備完了」算作中文。
        if (han >= 2 && kana == 0)
        {
            ReadOnlySpan<char> clause = text.AsSpan().TrimEnd("。！？!?…");
            if (clause[^1] == '了' && (clause[^2] is '来' or '來' or '去' or '到' || clause.Contains('誰')))
                markers++;
        }
        return new Evidence(han, kana, hiragana, markers);
    }

    private readonly record struct Evidence(int Han, int Kana, int Hiragana, int ChineseMarkers)
    {
        internal bool IsChineseDialogue(string text)
        {
            if (ChineseMarkers > 0 || HasChineseClockTime(text)) return true;
            foreach (string phrase in ChinesePhrases)
                if (text.Contains(phrase, StringComparison.Ordinal)) return true;
            return false;
        }

        internal bool IsJapaneseDialogue(string text, bool inBubble = false)
        {
            if (Kana == 0) return false;
            if (Han > 0)
            {
                // 引用中文的日语句仍有实际助词或送假名。不要把中文句中的单个误读当成日语。
                if (Hiragana >= 2) return true;
                if (ChineseMarkers > 0) return false;
                ReadOnlySpan<char> clause = text.AsSpan().TrimEnd("。！？!?…ー」』");
                return Kana >= 2 || Hiragana == 1 && (Han <= 2 || text.AsSpan().ContainsAny("はのがをにでとかへ") ||
                    "だよねぞぜなわ".Contains(clause[^1]));
            }
            if (Kana < 2) return false;
            ReadOnlySpan<char> word = text.AsSpan().Trim("。！？!?…ー・");
            if (Hiragana == 0 && !inBubble) return false;
            if (MangaOcr.IsClearSoundEffect(text)) return false;
            if (Hiragana == 0 && word.Length >= 4 && word.Length % 2 == 0 &&
                word[..(word.Length / 2)].SequenceEqual(word[(word.Length / 2)..])) return false;
            if (Hiragana >= 2)
            {
                ReadOnlySpan<char> stem = word.TrimEnd("っぁぃぅぇぉ");
                return word is "いい" || stem.Length >= 2 && stem.IndexOfAnyExcept(stem[0]) >= 0;
            }
            if (Hiragana == 1 && word.EndsWith("は", StringComparison.Ordinal)) return true;
            // 泡外短片假名多为拟声，泡内保留简短答话和疑问。重复和明确的撞击声已在上面排除。
            return inBubble && (word is "ハイ" or "ウン" or "イヤ" or "ダメ" or "ナニ" ||
                text.AsSpan().ContainsAny('?', '？') || HasVariedKatakana(word));
        }
    }

    // 去除促音、长音和重复音节的影响，泡内有多种完整假名的词比拉长的拟声更可信。
    private static bool HasVariedKatakana(ReadOnlySpan<char> word)
    {
        Span<char> distinct = stackalloc char[4];
        int count = 0;
        foreach (char c in word)
        {
            if (c is < 'ア' or > 'ヴ' || "ィゥェォッャュョヮン".Contains(c) || distinct[..count].Contains(c)) continue;
            distinct[count++] = c;
            if (count == distinct.Length) return true;
        }
        return false;
    }

    // 日文的分数、点数也写成「八点」。必须有中文日期或时段修饰数词、疑问词。
    private static bool HasChineseClockTime(ReadOnlySpan<char> text)
    {
        for (int i = 3; i < text.Length; i++)
        {
            if (text[i] is not ('点' or '點')) continue;
            int start = i;
            while (start > 0 && (char.IsAsciiDigit(text[start - 1]) ||
                "几幾一二两兩三四五六七八九十０１２３４５６７８９".Contains(text[start - 1]))) start--;
            if (start < i && start >= 2 && text.Slice(start - 2, 2) is
                "今天" or "明天" or "昨天" or "早上" or "晚上" or "上午" or "下午" or "中午") return true;
        }
        return false;
    }

    private static readonly string[] ChinesePhrases =
    [
        "知道", "不是", "可以", "請問", "謝謝",
        "為什", "怎麼", "什麼", "沒有", "沒事", "對不起", "太好了", "好厉害", "好厲害", "快点", "快點",
    ];
}
