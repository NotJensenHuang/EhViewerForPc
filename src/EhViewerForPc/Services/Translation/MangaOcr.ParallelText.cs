namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    // 双语对照常把译文放在正文旁边。只给检测器已分开的行列标记语言，不拆开单次识别结果。
    private static void MarkParallelText(List<MangaOcrRegion> lines, bool vertical, CancellationToken token)
    {
        if (lines.Count < 4) return;
        Span<MangaTranslationSource.Evidence> evidence = lines.Count <= 120
            ? stackalloc MangaTranslationSource.Evidence[lines.Count] : new MangaTranslationSource.Evidence[lines.Count];
        bool japanese = false;
        bool chinese = false;
        for (int i = 0; i < lines.Count; i++)
        {
            var reading = MangaTranslationSource.Inspect(lines[i].Text);
            evidence[i] = reading;
            japanese |= reading.Hiragana >= 2;
            chinese |= reading.Kana == 0 && reading.Han >= 3 && reading.ChineseMarkers > 0;
        }
        if (!japanese || !chinese) return;

        // 一对明确的带括注译文，或多对独立且方向相同的对白，才能帮助判定别的气泡里的短答。
        int direction = 0;
        bool confirmed = false;
        string? firstTranslation = null;
        for (int i = 0; i < lines.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (evidence[i].Hiragana < 2 || !evidence[i].IsJapaneseDialogue(lines[i].Text)) continue;
            for (int j = 0; j < lines.Count; j++)
            {
                var translation = lines[j];
                if (evidence[j] is not { Kana: 0, Han: >= 3, ChineseMarkers: > 0 } ||
                    !ParallelNeighbors(lines[i], translation, vertical) || MangaTranslationSource.IsCredit(translation.Text) ||
                    evidence[j].ChineseMarkers + evidence[j].Grammar < 2) continue;
                int side = Math.Sign(j - i);
                if (direction != 0 && direction != side) return;
                direction = side;
                firstTranslation ??= translation.Text;
                confirmed |= firstTranslation != translation.Text || IsParenthesized(translation.Text);
            }
        }
        if (!confirmed) return;

        // 不能凭整页方向把日语标题也当成中文。只接受同一气泡内、相邻且能互证的两条。
        for (int i = direction > 0 ? 0 : lines.Count - 1; i >= 0 && i < lines.Count; i += direction)
        {
            token.ThrowIfCancellationRequested();
            var original = lines[i];
            if (original.BubbleInstanceId is not { } bubble || original.ParallelText != MangaParallelText.None ||
                evidence[i].ChineseMarkers > 0 || evidence[i].Kana + evidence[i].Han == 0 || IsParenthesized(original.Text)) continue;
            int j = NextInBubble(i, bubble);
            if (j < 0 || j >= lines.Count || evidence[j].Kana != 0 || evidence[j].Han == 0 ||
                !ParallelNeighbors(original, lines[j], vertical)) continue;
            var translation = lines[j];
            bool paired = IsParenthesized(translation.Text);
            if (translation.Text.AsSpan().Trim("()（）").SequenceEqual(original.Text)) continue;
            bool samePause = original.Text.Contains('…') && translation.Text.Contains('…') ||
                original.Text.AsSpan().ContainsAny('?', '？') && translation.Text.AsSpan().ContainsAny('?', '？') ||
                original.Text.AsSpan().ContainsAny('!', '！') && translation.Text.AsSpan().ContainsAny('!', '！');
            // 括注也可能是同一语言的说明，例如「（受付終了）」。短答需要相同的停顿和相称的字数，
            // 其他情况要求译文自身有中文证据，不能仅凭邻泡有双语对照就排除整列汉字。
            bool shortReply = paired && samePause && evidence[j].Han <= 3 &&
                evidence[j].Han <= evidence[i].Kana + evidence[i].Han + 1;
            bool chineseClause = evidence[i].Kana > 0 && (evidence[j].IsChineseDialogue(translation.Text) ||
                samePause && translation.Text.Contains('的') || paired && HasChineseEnding(translation.Text));
            if (!shortReply && !chineseClause) continue;
            lines[i] = original with { ParallelText = MangaParallelText.Japanese };
            lines[j] = translation with { ParallelText = MangaParallelText.Chinese };

            // 括注可能换行，闭括号也可能被单独检出。仅沿同泡向后接一条有中文句尾的汉字行。
            int next = NextInBubble(j, bubble);
            if (translation.Text[0] is not ('(' or '（') || translation.Text.AsSpan().ContainsAny(')', '）') ||
                next < 0 || next >= lines.Count ||
                evidence[next] is not { Kana: 0, Han: >= 3 } || !ParallelNeighbors(translation, lines[next], vertical)) continue;
            if (HasChineseEnding(lines[next].Text))
                lines[next] = lines[next] with { ParallelText = MangaParallelText.Chinese };
        }

        int NextInBubble(int index, int bubble)
        {
            do index += direction;
            while (index >= 0 && index < lines.Count && lines[index].BubbleInstanceId != bubble);
            return index;
        }

        static bool HasChineseEnding(string text)
        {
            ReadOnlySpan<char> tail = text.AsSpan().Trim("。！？!?…（）()");
            return tail.Length >= 3 && tail[^1] == '了' && !"完終终修満".Contains(tail[^2]);
        }

        static bool IsParenthesized(string text) => text[0] is '(' or '（' || text[^1] is ')' or '）';
    }

    private static bool ParallelNeighbors(MangaOcrRegion a, MangaOcrRegion b, bool vertical)
    {
        if (a.BubbleInstanceId is { } first && b.BubbleInstanceId is { } second && first != second) return false;
        int thickness = vertical ? Math.Min(a.Width, b.Width) : Math.Min(a.Height, b.Height);
        int larger = vertical ? Math.Max(a.Width, b.Width) : Math.Max(a.Height, b.Height);
        double distance = vertical ? Math.Abs(CenterX(a) - CenterX(b)) : Math.Abs(CenterY(a) - CenterY(b));
        if (larger > 1.5 * thickness || distance < 0.60 * thickness || distance > 1.65 * thickness) return false;
        int lengthA = vertical ? a.Height : a.Width;
        int lengthB = vertical ? b.Height : b.Width;
        int startA = vertical ? a.Y : a.X;
        int startB = vertical ? b.Y : b.X;
        int overlap = Math.Min(startA + lengthA, startB + lengthB) - Math.Max(startA, startB);
        return overlap >= 0.7 * Math.Min(lengthA, lengthB) &&
            Math.Abs(startA + lengthA * 0.5 - startB - lengthB * 0.5) <= 0.35 * Math.Max(lengthA, lengthB);
    }
}
