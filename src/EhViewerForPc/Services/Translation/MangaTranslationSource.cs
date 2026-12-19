using System.Text;

namespace EhViewerForPc.Services;

internal static class MangaTranslationSource
{
    // 本地两种译者均为日中模型。假名优先，单凭共同汉字或作品标题不能推断已经汉化。
    internal static MangaTranslationRegionReview Classify(string text)
    {
        bool han = false;
        bool chinese = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int c = rune.Value;
            if (c is >= 0x3041 and <= 0x3096 or >= 0x30a1 and <= 0x30fa or
                >= 0xff66 and <= 0xff9d and not 0xff70 or >= 0x31f0 and <= 0x31ff)
                return MangaTranslationRegionReview.None;
            if (c is >= 0x3400 and <= 0x9fff or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af)
            {
                han = true;
                // 仅用日语中罕见的字形作单字线索。請、謝、愛、組等共用字必须结合词组判断。
                if (rune.IsBmp && "你妳您们們吗嗎呢啊吧嘛啦这這么麼还让谁说话没别对她啥哪哦请谢爱汉译组欢".Contains((char)c))
                    chinese = true;
            }
        }
        if (!han) return MangaTranslationRegionReview.NonJapanese;
        if (chinese) return MangaTranslationRegionReview.AlreadyChinese;
        foreach (string phrase in ChinesePhrases)
            if (text.Contains(phrase, StringComparison.Ordinal)) return MangaTranslationRegionReview.AlreadyChinese;
        return MangaTranslationRegionReview.None;
    }

    private static readonly string[] ChinesePhrases =
    [
        "知道", "不是", "可以", "請問", "謝謝", "愛麗絲", "歡迎光臨", "漢化", "翻譯", "漫畫組",
        "為什", "怎麼", "什麼", "沒有", "沒事", "對不起", "太好了", "好厉害", "好厲害", "快点", "快點",
    ];
}
