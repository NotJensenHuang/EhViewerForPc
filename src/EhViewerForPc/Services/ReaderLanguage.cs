using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Services;

// 只在建立阅读源时合并语言证据。语言不明或相互矛盾时保留逐页识别。
internal struct ReaderLanguage
{
    internal const string Chinese = "Chinese";
    private string? _language;
    private bool _uncertain;
    private readonly string? Result => _uncertain ? null : _language;

    internal static string? ForOnline(EhGalleryDetails details)
    {
        var evidence = new ReaderLanguage();
        evidence.Add(details.Language);
        evidence.AddMarkers(details.Title);
        if (details.JapaneseTitle != details.Title) evidence.AddMarkers(details.JapaneseTitle);
        foreach (EhTag tag in details.Tags)
            if (tag.Namespace.Equals("language", StringComparison.OrdinalIgnoreCase))
                evidence.Add(tag.Name);
        return evidence.Result;
    }

    internal static string? ForLocal(GalleryInfo gallery, WorkCatalog works)
    {
        var evidence = new ReaderLanguage();
        // GalleryTags.Parse 在缺少语言标签时会把“未汉化”等也标为 Chinese。
        // 此时只采纳下方重新读取的完整标记。直接阅读下载任务时 Languages 可能为空。
        foreach (string language in gallery.Languages)
        {
            if (gallery.Languages.Length == 1 && language.Equals(Chinese, StringComparison.OrdinalIgnoreCase) &&
                (gallery.Title.Contains("汉化", StringComparison.Ordinal) ||
                 gallery.FolderName.Contains("汉化", StringComparison.Ordinal))) continue;
            evidence.Add(language);
        }
        evidence.AddMarkers(gallery.Title);
        if (gallery.FolderName != gallery.Title) evidence.AddMarkers(gallery.FolderName);
        evidence.AddTags(gallery.Tags);

        // WorkId 跨副本共享，不能只凭文件夹中的编号把其他版本的标签当作本版语言。
        if (gallery.Gid is > 0 && !gallery.HasGidConflict && !gallery.IsDuplicateGid &&
            !string.IsNullOrWhiteSpace(gallery.Token) && works.Get(gallery.WorkId) is { Metadata: { LanguageUnverified: false } metadata } work &&
            work.Gid == gallery.Gid && work.Token == gallery.Token)
        {
            evidence.Add(metadata.Language);
            evidence.AddTags(metadata.Tags);
        }
        return evidence.Result;
    }

    private void AddTags(string[] tags)
    {
        const string prefix = "language:";
        foreach (string tag in tags)
            if (tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                Add(tag[prefix.Length..]);
    }

    private void AddMarkers(ReadOnlySpan<char> title)
    {
        int start;
        while ((start = title.IndexOfAny('[', '【', '［')) >= 0)
        {
            char close = title[start] switch { '[' => ']', '【' => '】', _ => '］' };
            title = title[(start + 1)..];
            int end = title.IndexOf(close);
            if (end < 0) break;
            ReadOnlySpan<char> marker = title[..end];
            const string separators = "+＋/／|｜,，、&＆";
            if (!marker.ContainsAny(separators))
                Add(marker.ToString(), marker: true);
            else
            {
                // 组合标签只在整组都是语言或翻译修饰词时采纳，避免把作者联名拆成语言。
                var group = new ReaderLanguage();
                foreach (Range range in marker.SplitAny(separators))
                    group.Add(marker[range].ToString());
                if (group._language is not null)
                {
                    if (group._uncertain) _uncertain = true;
                    else Add(group._language);
                }
            }
            title = title[(end + 1)..];
        }
    }

    private void Add(string value, bool marker = false)
    {
        string language = value.Trim().ToLowerInvariant();
        if (language is "" or "translated" or "translation" or "rewrite" or "retranslated") return;
        if (language.EndsWith(" tr", StringComparison.Ordinal)) language = language[..^3].TrimEnd();
        if (language is "中日双语" or "中日雙語" or "日中双语" or "日中雙語" or "中日对照" or "中日對照" or
            "双语" or "雙語" or "bilingual" or "multi-language" or "multilingual" or "raw" or "生肉" or "未汉化" or "未漢化")
        {
            _uncertain = true;
            return;
        }
        string? canonical = language switch
        {
            "chinese" or "simplified chinese" or "traditional chinese" or "chinese (simplified)" or
            "chinese (traditional)" or "中文" or "简中" or "簡中" or "繁中" or "简体中文" or "簡體中文" or
            "繁体中文" or "繁體中文" or "zh-cn" or "zh-tw" or "zh-hans" or "zh-hant" => Chinese,
            "汉化" or "漢化" or "汉化版" or "漢化版" when marker => Chinese,
            "日文" or "日语" or "日語" or "日本語" or "原版日文" or "日文原版" or "日文版" or "ja" or "ja-jp" => "Japanese",
            _ => CanonicalLanguage(language),
        };
        if (canonical is null)
        {
            // 普通标题中的作者、题材等方括号不是语言证据。
            if (!marker) _uncertain = true;
            return;
        }
        if (_language is not null && _language != canonical) _uncertain = true;
        _language = canonical;
    }

    private static string? CanonicalLanguage(string language)
    {
        foreach (string name in GalleryTags.KnownLanguages)
            if (name.Equals(language, StringComparison.OrdinalIgnoreCase)) return name;
        return null;
    }
}
