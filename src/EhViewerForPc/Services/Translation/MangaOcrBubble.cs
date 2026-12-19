using System.Buffers;

namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    private const int BubblePaperBrightness = 195;
    private const int MaximumBubbleSearchPixels = 160_000;
    private const byte Paper = 2;
    private const byte Exterior = 3;

    private readonly record struct BubbleInteriors(MangaOcrLayoutBounds Wide, MangaOcrLayoutBounds? Balanced,
        MangaOcrPaper? Paper);

    private static float Spread(Bgr p) =>
        Math.Max(p.B, Math.Max(p.G, p.R)) - Math.Min(p.B, Math.Min(p.G, p.R));

    // 旁白和页脚的纸底可能连到页边。它只提供排版余量，不能作为闭合气泡参与识别、分组或语言判断。
    private static MangaOcrPaper? MeasurePaper(ImagePixels image, MangaOcrRegion region, bool closed = false)
    {
        int thickness = Math.Min(region.Width, region.Height);
        if (thickness < 3 || (long)region.Width * region.Height > MaximumBubbleSearchPixels) return null;
        // 至多 32×32 个采样确定亮度众数，再取该亮度的平均色，避免把字迹和抗锯齿边缘混入底色。
        Span<int> shades = stackalloc int[256 - BubblePaperBrightness];
        shades.Clear();
        Span<(int R, int G, int B)> colors = stackalloc (int, int, int)[shades.Length];
        colors.Clear();
        int stepX = (region.Width + 31) / 32;
        int stepY = (region.Height + 31) / 32;
        int samples = 0;
        int light = 0;
        int dark = 0;
        bool tinted = false;
        int peak = 0;
        int left = region.X, right = left + region.Width;
        int top = region.Y, bottom = top + region.Height;
        for (int y = top + stepY / 2; y < bottom; y += stepY)
        {
            for (int x = left + stepX / 2; x < right; x += stepX)
            {
                samples++;
                Bgr pixel = image.Get(x, y);
                float saturation = Spread(pixel);
                if (saturation > 88) return null;
                if (saturation > 10) tinted = true;
                if (pixel.Gray < 150) dark++;
                int shade = pixel.Gray - BubblePaperBrightness;
                if (shade < 0) continue;
                light++;
                colors[shade].R += (int)pixel.R;
                colors[shade].G += (int)pixel.G;
                colors[shade].B += (int)pixel.B;
                if (++shades[shade] > shades[peak]) peak = shade;
            }
        }
        if (light < samples * 0.55) return null;
        int uniform = 0;
        for (int i = Math.Max(0, peak - 12); i <= Math.Min(shades.Length - 1, peak + 12); i++)
            uniform += shades[i];
        if (uniform < light * 0.72) return null;
        byte gray = (byte)(BubblePaperBrightness + peak);
        var tone = new Bgr(gray, gray, gray);
        int? rgb = null;
        if (tinted)
        {
            int count = shades[peak];
            int r = (colors[peak].R + count / 2) / count;
            int g = (colors[peak].G + count / 2) / count;
            int b = (colors[peak].B + count / 2) / count;
            tone = new Bgr(b, g, r);
            // 彩色页要求有深色字迹和稳定的低饱和主色，不能仅凭亮度在肤色或渐变上外扩。
            if (Spread(tone) is <= 10 or > 36 || dark < samples * 0.02) return null;
            int flat = 0;
            for (int y = top + stepY / 2; y < bottom; y += stepY)
            for (int x = left + stepX / 2; x < right; x += stepX)
            {
                Bgr p = image.Get(x, y);
                if (Math.Abs(p.R - r) <= 5 && Math.Abs(p.G - g) <= 5 && Math.Abs(p.B - b) <= 5) flat++;
            }
            if (flat < light * 0.35) return null;
            rgb = (r << 16) | (g << 8) | b;
        }
        // 已有闭合泡时只匹配颜色，不用边缘采样推翻闭合泡的内接范围。
        if (closed)
        {
            if (gray == 255 && rgb is null) return null;
            return new MangaOcrPaper(new(left, top, region.Width, region.Height), gray)
            {
                Rgb = rgb ?? (gray * 0x010101),
            };
        }

        // 小字周围常有两字宽的留白。逐像素确认对侧也有同样余量，单边空白最多借半字。
        // 最多扫描 65536 个外缘像素，包括第二个方向需要补查的四个角。
        int maximum = Math.Min(thickness * 2, 96);
        int limit = Math.Min(maximum, 65_536 / (2 * (region.Width + region.Height + 2 * maximum)));
        List<MangaOcrLayoutBounds>? obstacles = null;
        bool horizontal = region.Width >= region.Height;
        if (horizontal)
        {
            Expand(image, ref top, ref bottom, left, right, true, gray, limit);
            Expand(image, ref left, ref right, top, bottom, false, gray, limit);
        }
        else
        {
            Expand(image, ref left, ref right, top, bottom, false, gray, limit);
            Expand(image, ref top, ref bottom, left, right, true, gray, limit);
        }
        return new MangaOcrPaper(new MangaOcrLayoutBounds(left, top, right - left, bottom - top), gray)
        {
            Rgb = rgb,
            Obstacles = obstacles?.ToArray(),
        };

        void Expand(ImagePixels image, ref int begin, ref int end, int from, int to,
            bool row, byte gray, int limit)
        {
            int before = 0, after = 0;
            int extent = row ? image.Height : image.Width;
            while (before < limit && begin - before > 0 &&
                Clear(image, begin - before - 1, from, to, row, gray)) before++;
            while (after < limit && end + after < extent &&
                Clear(image, end + after, from, to, row, gray)) after++;
            // 页边单侧空白不能把标题推到上一格插画或下一段说明。
            int cap = Math.Min(before, after) + Math.Min(thickness, 32) / 2;
            begin -= Math.Min(cap, before);
            end += Math.Min(cap, after);
        }

        bool Clear(ImagePixels image, int offset, int from, int to, bool row, byte gray)
        {
            int deviation = 0;
            int faint = 0;
            bool clear = true;
            int run = 0, longest = 0, first = from;
            for (int i = from; i < to; i++)
            {
                Bgr p = row ? image.Get(i, offset) : image.Get(offset, i);
                int delta = Math.Abs(p.Gray - gray);
                bool colored = Spread(new Bgr(p.B - tone.B, p.G - tone.G, p.R - tone.R)) > 10;
                // JPEG 字缘常有离散的浅灰噪点。连续四点、深色、彩色或整行波动大仍停止。
                faint = delta > 14 ? faint + 1 : 0;
                if (colored || delta > 28 || faint >= 4) clear = false;
                if (colored || delta >= 64)
                {
                    if (++run > longest)
                    {
                        longest = run;
                        first = i - run + 1;
                    }
                }
                else run = 0;
                deviation += delta * delta;
            }
            // 纸底有轻微色阶变化就停止原位扩排。只有连续彩线或深色长线才限制标签，
            // 避免将分散的标点、灰白交界或气泡边缘的短弧连接成整条禁排线。
            if (longest >= 6 && longest * 3 >= to - from)
            {
                (obstacles ??= new(4)).Add(row
                    ? new MangaOcrLayoutBounds(first, offset, longest, 1)
                    : new MangaOcrLayoutBounds(offset, first, 1, longest));
            }
            return clear && deviation <= (to - from) * 36;
        }
    }

    private static bool InSameClosedBubble(ImagePixels image, MangaOcrRegion right, MangaOcrRegion left,
        int thickness, int seedX, int seedY, CancellationToken token)
    {
        int top = Math.Min(left.Y, right.Y);
        int rightEdge = Math.Max(left.X + left.Width, right.X + right.Width);
        int bottom = Math.Max(left.Y + left.Height, right.Y + right.Height);
        Bounds window = LargestBubbleWindow(image, left.X, top, rightEdge, bottom, thickness * 4);
        if (!IsValidBubbleWindow(window)) return false;
        int area = window.Width * window.Height;
        byte[] visited = ArrayPool<byte>.Shared.Rent(area);
        try
        {
            return FillClosedPaper(image, window, seedX, seedY, thickness, visited, token) &&
                HasPaperCoverage(visited, window, left) && HasPaperCoverage(visited, window, right);
        }
        finally { ArrayPool<byte>.Shared.Return(visited); }
    }

    private static BubbleInteriors? MeasureBubbleInterior(ImagePixels image, MangaOcrRegion dialogue,
        CancellationToken token)
    {
        int x = dialogue.X + dialogue.Width / 2;
        int y = dialogue.Y + dialogue.Height / 2;
        if (!TryFindPaperSeed(image, dialogue, x, y, out int seedX, out int seedY)) return null;

        int padding = Math.Clamp(Math.Min(dialogue.Width, dialogue.Height) * 2, 20, 60);
        Bounds previous = default;
        for (int attempt = 0; attempt < 4; attempt++, padding *= 2)
        {
            Bounds window = BubbleSearchWindow(image, dialogue.X, dialogue.Y, dialogue.X + dialogue.Width,
                dialogue.Y + dialogue.Height, padding);
            if (window == previous) return null;
            if (!IsValidBubbleWindow(window))
            {
                // 大图上也把最后一次搜索扩到预算允许的最大范围，避免跳过介于两档之间的泡。
                int minimum = padding / 2;
                int maximum = padding;
                while (maximum - minimum > 1)
                {
                    int middle = minimum + (maximum - minimum) / 2;
                    Bounds probe = BubbleSearchWindow(image, dialogue.X, dialogue.Y, dialogue.X + dialogue.Width,
                        dialogue.Y + dialogue.Height, middle);
                    if (IsValidBubbleWindow(probe)) minimum = middle;
                    else maximum = middle;
                }
                window = BubbleSearchWindow(image, dialogue.X, dialogue.Y, dialogue.X + dialogue.Width,
                    dialogue.Y + dialogue.Height, minimum);
                if (!IsValidBubbleWindow(window) || window == previous) return null;
                attempt = 3;
            }
            previous = window;

            byte[] visited = ArrayPool<byte>.Shared.Rent(window.Width * window.Height);
            try
            {
                if (!FillClosedPaper(image, window, seedX, seedY, 1, visited, token)) continue;
                if (!HasPaperCoverage(visited, window, dialogue)) return null;
                MarkPaperExterior(visited, window, token);
                return FindInteriorRectangle(image, visited, window, dialogue, x, y, token);
            }
            finally { ArrayPool<byte>.Shared.Return(visited); }
        }
        return null;
    }

    private static bool TryFindPaperSeed(ImagePixels image, MangaOcrRegion region, int x, int y, out int seedX, out int seedY)
    {
        seedX = x;
        seedY = y;
        int best = int.MaxValue;
        for (int row = Math.Max(region.Y, y - 8); row < Math.Min(region.Y + region.Height, y + 9); row++)
        {
            for (int column = Math.Max(region.X, x - 8); column < Math.Min(region.X + region.Width, x + 9); column++)
            {
                int distance = (column - x) * (column - x) + (row - y) * (row - y);
                if (distance >= best || image.Get(column, row).Gray < BubblePaperBrightness) continue;
                best = distance;
                seedX = column;
                seedY = row;
            }
        }
        return best != int.MaxValue;
    }

    private static Bounds BubbleSearchWindow(ImagePixels image, int x0, int y0, int x1, int y1, int padding)
    {
        int x = Math.Max(0, x0 - padding);
        int y = Math.Max(0, y0 - padding);
        return new Bounds(x, y, Math.Min(image.Width, x1 + padding) - x, Math.Min(image.Height, y1 + padding) - y);
    }

    private static Bounds LargestBubbleWindow(ImagePixels image, int x0, int y0, int x1, int y1, int padding)
    {
        Bounds window = BubbleSearchWindow(image, x0, y0, x1, y1, padding);
        if (IsValidBubbleWindow(window)) return window;

        int minimum = 0;
        int maximum = padding;
        while (maximum - minimum > 1)
        {
            int middle = minimum + (maximum - minimum) / 2;
            if (IsValidBubbleWindow(BubbleSearchWindow(image, x0, y0, x1, y1, middle)))
                minimum = middle;
            else maximum = middle;
        }
        return BubbleSearchWindow(image, x0, y0, x1, y1, minimum);
    }

    private static bool IsValidBubbleWindow(Bounds window) =>
        window.Width >= 3 && window.Height >= 3 && (long)window.Width * window.Height <= MaximumBubbleSearchPixels;

    private static bool FillClosedPaper(ImagePixels image, Bounds window, int seedX, int seedY, int thickness,
        byte[] visited, CancellationToken token)
    {
        int seedStart = Math.Max(window.X + 1, seedX - thickness / 4);
        int seedEnd = Math.Min(window.Right - 2, seedX + thickness / 4);
        // 接缝中心可能落在笔画上，选择最近的明亮纸底作为起点。
        int xSeed = seedStart;
        while (xSeed <= seedEnd && image.Get(xSeed, seedY).Gray < BubblePaperBrightness) xSeed++;
        if (xSeed > seedEnd) return false;

        int width = window.Width;
        int area = width * window.Height;
        int[] pending = ArrayPool<int>.Shared.Rent(area);
        try
        {
            Array.Clear(visited, 0, area);
            int seed = (seedY - window.Y) * width + xSeed - window.X;
            visited[seed] = Paper;
            pending[0] = seed;
            int count = 1;
            for (int index = 0; index < count; index++)
            {
                if ((index & 0x1fff) == 0) token.ThrowIfCancellationRequested();
                int cell = pending[index];
                int column = cell % width;
                int row = cell / width;
                // 外泄到搜索边界时无法证实气泡闭合。
                if (column == 0 || row == 0 || column == width - 1 || row == window.Height - 1) return false;

                int x = column + window.X;
                int y = row + window.Y;
                EnqueueBubblePixel(image, visited, pending, ref count, cell - 1, x - 1, y);
                EnqueueBubblePixel(image, visited, pending, ref count, cell + 1, x + 1, y);
                EnqueueBubblePixel(image, visited, pending, ref count, cell - width, x, y - 1);
                EnqueueBubblePixel(image, visited, pending, ref count, cell + width, x, y + 1);
            }
            return true;
        }
        finally { ArrayPool<int>.Shared.Return(pending); }
    }

    private static void EnqueueBubblePixel(ImagePixels image, byte[] visited, int[] pending, ref int count,
        int cell, int x, int y)
    {
        if (visited[cell] != 0) return;
        if (image.Get(x, y).Gray >= BubblePaperBrightness)
        {
            visited[cell] = Paper;
            pending[count++] = cell;
        }
        else visited[cell] = 1;
    }

    private static bool HasPaperCoverage(byte[] visited, Bounds window, MangaOcrRegion region)
    {
        int covered = 0;
        for (int y = region.Y; y < region.Y + region.Height; y++)
        {
            int start = (y - window.Y) * window.Width + region.X - window.X;
            for (int x = 0; x < region.Width; x++)
                if (visited[start + x] == Paper) covered++;
        }

        // 允许检测外扩及原字留下的暗像素，但纸底必须覆盖大部分区域。
        return covered >= region.Width * region.Height * 0.55;
    }

    private static void MarkPaperExterior(byte[] visited, Bounds window, CancellationToken token)
    {
        int width = window.Width;
        int[] pending = ArrayPool<int>.Shared.Rent(width * window.Height);
        try
        {
            // 已确认纸底未触边，搜索框的所有外边缘都可由左上角到达。
            visited[0] = Exterior;
            pending[0] = 0;
            int count = 1;
            for (int index = 0; index < count; index++)
            {
                if ((index & 0x1fff) == 0) token.ThrowIfCancellationRequested();
                int column = pending[index] % width;
                int row = pending[index] / width;
                for (int y = Math.Max(0, row - 1); y <= Math.Min(window.Height - 1, row + 1); y++)
                for (int x = Math.Max(0, column - 1); x <= Math.Min(width - 1, column + 1); x++)
                {
                    int cell = y * width + x;
                    if (visited[cell] is Paper or Exterior) continue;
                    visited[cell] = Exterior;
                    pending[count++] = cell;
                }
            }
        }
        finally { ArrayPool<int>.Shared.Return(pending); }
    }

    private static BubbleInteriors? FindInteriorRectangle(ImagePixels image, byte[] visited, Bounds window, MangaOcrRegion dialogue,
        int centerX, int centerY, CancellationToken token)
    {
        int width = window.Width;
        int[] runs = ArrayPool<int>.Shared.Rent(width);
        int[] stack = ArrayPool<int>.Shared.Rent(width);
        try
        {
            Array.Clear(runs, 0, width);
            Bounds best = default;
            Bounds balanced = default;
            long balancedScore = 0;
            Bounds largest = default;
            Bounds tall = default;
            MangaOcrPaper? paper = MeasurePaper(image, dialogue, closed: true);
            int rgb = paper?.Rgb ?? 0xffffff;
            var tone = new Bgr(rgb & 255, (rgb >> 8) & 255, rgb >> 16);
            long bestScore = (long)dialogue.Width * dialogue.Width * dialogue.Height;
            int minimumArea = dialogue.Width * dialogue.Height * 85 / 100;
            int inkLeft = dialogue.X - window.X;
            int inkRight = inkLeft + dialogue.Width;
            for (int row = 0; row < window.Height; row++)
            {
                token.ThrowIfCancellationRequested();
                int y = window.Y + row;
                ReadOnlySpan<byte> pixels = visited.AsSpan(row * width, width);
                bool mayContainInk = y >= dialogue.Y && y < dialogue.Y + dialogue.Height;
                int stackCount = 0;
                for (int column = 0; column <= width; column++)
                {
                    if (column < width)
                    {
                        // 只允许原字范围内、与气泡外部不连通的笔画空洞。
                        bool ink = mayContainInk && column >= inkLeft && column < inkRight &&
                            pixels[column] != Exterior;
                        bool clear = pixels[column] == Paper;
                        if (clear && !ink)
                        {
                            // 亮彩线也会被连通域归为纸底。排版前排除，这里不改变 OCR 的分组依据。
                            Bgr pixel = image.Get(window.X + column, y);
                            // 框外第一像素可能是原字的浅色抗锯齿边沿，仍须满足连通纸底和色相要求。
                            bool fringe = column >= inkLeft - 1 && column <= inkRight &&
                                y >= dialogue.Y - 1 && y <= dialogue.Y + dialogue.Height;
                            clear = Spread(new Bgr(pixel.B - tone.B, pixel.G - tone.G, pixel.R - tone.R)) <= 18 &&
                                (fringe || Math.Abs(pixel.Gray - (paper?.Gray ?? 255)) <= 32);
                        }
                        runs[column] = clear || ink ? runs[column] + 1 : 0;
                    }

                    int height = column == width ? 0 : runs[column];
                    while (stackCount > 0 && runs[stack[stackCount - 1]] > height)
                    {
                        int runHeight = runs[stack[--stackCount]];
                        int left = stackCount == 0 ? 0 : stack[stackCount - 1] + 1;
                        // 排版时还会复核实际墨迹。保留一圈完整纸底，窄竖泡也能利用第二列。
                        int x0 = window.X + left + 1;
                        int y0 = y - runHeight + 2;
                        int w = column - left - 2;
                        int h = runHeight - 2;
                        if (w < 3 || h < 3 || w * h < minimumArea ||
                            centerX < x0 || centerX >= x0 + w || centerY < y0 || centerY >= y0 + h)
                            continue;
                        long score = (long)w * w * h;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            best = new Bounds(x0, y0, w, h);
                        }
                        if (w * h > largest.Width * largest.Height)
                            largest = new Bounds(x0, y0, w, h);
                        if (w >= dialogue.Width && (h > tall.Height || (h == tall.Height && w > tall.Width)))
                            tall = new Bounds(x0, y0, w, h);
                        // 宽版便于横排。保留短边也够长的安全候选，以便实际译文决定换行。
                        long compactness = (long)w * h * Math.Min(w, h);
                        if (compactness > balancedScore)
                        {
                            balancedScore = compactness;
                            balanced = new Bounds(x0, y0, w, h);
                        }
                    }
                    if (column < width) stack[stackCount++] = column;
                }
            }
            // 狭长气泡的横排候选可能只有半个泡高，近方形候选甚至与之重合。
            // 优先保留明显更大的内接矩形，让显示端在横排和竖列之间择优。
            if (best.Width == 0)
            {
                if (largest.Width * largest.Height <= dialogue.Width * dialogue.Height) return null;
                best = largest;
            }
            if (largest != best && (balanced == best ||
                largest.Width * largest.Height > balanced.Width * balanced.Height * 1.08))
                balanced = largest;
            if (dialogue.Height >= dialogue.Width * 2 && tall.Height > balanced.Height * 1.08 &&
                tall.Width * tall.Height >= largest.Width * largest.Height * 0.5)
                balanced = tall;
            return new BubbleInteriors(new(best.X, best.Y, best.Width, best.Height),
                balanced.Width == 0 || best == balanced ? null : new(balanced.X, balanced.Y, balanced.Width, balanced.Height),
                paper);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(stack);
            ArrayPool<int>.Shared.Return(runs);
        }
    }
}
