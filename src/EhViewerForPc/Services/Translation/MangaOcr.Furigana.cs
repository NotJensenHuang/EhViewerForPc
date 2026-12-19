namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    // PP-OCRv6 有时会把注音、同一段密排正文及其中一部分分别检出。
    // 只合并归属唯一的框，保留所有原始观察，原位覆盖也要包含注音位置。
    private static void FoldSubregions(List<MangaOcrRegion> regions, CancellationToken token)
    {
        // 必须先用原始边界判断同一行的所有读音，再扩大覆盖范围。
        int[] owners = new int[regions.Count];
        Array.Fill(owners, -1);
        bool any = false;
        for (int index = 0; index < regions.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            MangaOcrRegion child = regions[index];
            if (child.Text.Length < 2 || child.Text.Length == 2 && char.IsSurrogatePair(child.Text, 0)) continue;
            int owner = -1;
            for (int i = 0; i < regions.Count; i++)
            {
                MangaOcrRegion main = regions[i];
                if (i == index || main.BubbleInstanceId is int a && child.BubbleInstanceId is int b && a != b)
                    continue;
                if (!NestedReading(main, child) && !Furigana(main, child)) continue;
                if (owner >= 0)
                {
                    owner = -1;
                    break;
                }
                owner = i;
            }
            owners[index] = owner;
            any |= owner >= 0;
        }
        if (!any) return;

        // 每条边都指向严格更大的区域。直接归到最外层，防止先移除中间框而丢失来源。
        for (int i = 0; i < owners.Length; i++)
        {
            int owner = owners[i];
            if (owner < 0) continue;
            while (owners[owner] >= 0) owner = owners[owner];
            owners[i] = owner;
        }
        for (int root = 0; root < regions.Count; root++)
        {
            if (owners[root] >= 0) continue;
            MangaOcrRegion main = regions[root];
            List<int>? ids = null;
            int? bubble = main.BubbleInstanceId;
            int x = main.X, y = main.Y;
            int right = main.X + main.Width, bottom = main.Y + main.Height;
            for (int i = 0; i < regions.Count; i++)
            {
                if (owners[i] != root) continue;
                MangaOcrRegion child = regions[i];
                if (bubble.HasValue && child.BubbleInstanceId.HasValue && bubble != child.BubbleInstanceId)
                {
                    owners[i] = -1;
                    continue;
                }
                bubble ??= child.BubbleInstanceId;
                ids ??= [.. main.SourceRegionIds];
                ids.AddRange(child.SourceRegionIds);
                x = Math.Min(x, child.X);
                y = Math.Min(y, child.Y);
                right = Math.Max(right, child.X + child.Width);
                bottom = Math.Max(bottom, child.Y + child.Height);
            }
            if (ids is not null)
                regions[root] = new MangaOcrRegion(x, y, right - x, bottom - y, main.Text)
                    { SourceRegionIds = ids.ToArray(), BubbleInstanceId = bubble };
        }
        for (int i = regions.Count - 1; i >= 0; i--)
            if (owners[i] >= 0) regions.RemoveAt(i);
    }

    private static bool NestedReading(MangaOcrRegion main, MangaOcrRegion child)
    {
        if (child.X <= main.X || child.Y <= main.Y || child.X + child.Width >= main.X + main.Width ||
            child.Y + child.Height >= main.Y + main.Height || main.Text.Length < 6)
            return false;
        if (main.Text.Contains(child.Text, StringComparison.Ordinal)) return true;
        // 密排多列的内框可能只读到每一列的上半段。逐段校验，不能跳过子框中的任何独有字。
        if (child.Text.Length < 8 || child.Text.Length * 2 < main.Text.Length || child.Text.Length >= main.Text.Length)
            return false;
        if (!main.Text.AsSpan().StartsWith(child.Text.AsSpan(0, 3), StringComparison.Ordinal)) return false;
        ReadOnlySpan<char> source = main.Text;
        ReadOnlySpan<char> target = child.Text;
        while (target.Length >= 3)
        {
            int start = source.IndexOf(target[..3], StringComparison.Ordinal);
            if (start < 0) return false;
            source = source[start..];
            int count = source.CommonPrefixLength(target);
            source = source[count..];
            target = target[count..];
        }
        return target.IsEmpty;
    }

    private static bool Furigana(MangaOcrRegion main, MangaOcrRegion child)
    {
        if (child.Text.Length is < 3 or > 16 || main.Text.Length < 3) return false;
        // 横排正上方或竖排右侧，必须是明显较小的平假名，且两端对齐正文中的连续汉字。
        bool vertical = main.Height > main.Width;
        int advance = vertical ? main.Height : main.Width;
        int thickness = vertical ? main.Width : main.Height;
        int span = vertical ? child.Height : child.Width;
        int small = vertical ? child.Width : child.Height;
        int gap = vertical ? child.X - main.X - main.Width : main.Y - child.Y - child.Height;
        if (advance < 2.5 * thickness || span < 2.5 * small || span > 0.80 * advance ||
            small < 0.25 * thickness || small > 0.58 * thickness || gap < -0.1 * thickness || gap > 0.3 * thickness)
            return false;
        foreach (char ch in child.Text)
            if (ch is < 'ぁ' or > 'ゖ') return false;

        double glyph = (double)advance / main.Text.Length;
        double offset = vertical ? child.Y - main.Y : child.X - main.X;
        if (glyph < 0.65 * thickness || glyph > 1.6 * thickness) return false;
        int first = (int)Math.Round(offset / glyph);
        int end = (int)Math.Round((offset + span) / glyph);
        if (first < 0 || end > main.Text.Length || end - first < 2 ||
            Math.Abs(first * glyph - offset) > 0.42 * glyph ||
            Math.Abs(end * glyph - offset - span) > 0.42 * glyph) return false;
        for (int i = first; i < end; i++)
            if (main.Text[i] is < '\u4e00' or > '\u9fff') return false;
        return true;
    }
}
