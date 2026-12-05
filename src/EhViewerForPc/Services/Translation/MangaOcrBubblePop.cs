using System.Buffers;

namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    // 作者 ONNX 的固定输入是按比例缩放并补白后的灰度 NHWC 张量。
    private static class BubblePop
    {
        private const int ModelWidth = 768;
        private const int ModelHeight = 1024;
        private const int PixelCount = ModelWidth * ModelHeight;

        internal static BubbleRegionEvidence[] FindEvidence(MangaOcrOrt.Session session, ImagePixels image,
            List<MangaOcrRegion> regions, bool checkAllBackgrounds, CancellationToken token)
        {
            int imageWidth = image.Width;
            int imageHeight = image.Height;
            double scale = Math.Min((double)ModelWidth / imageWidth, (double)ModelHeight / imageHeight);
            int width = Math.Max(1, (int)Math.Round(imageWidth * scale));
            int height = Math.Max(1, (int)Math.Round(imageHeight * scale));
            var placement = new Bounds((ModelWidth - width) / 2, (ModelHeight - height) / 2, width, height);
            float[] buffer = ArrayPool<float>.Shared.Rent(PixelCount);
            try
            {
                Span<float> input = buffer.AsSpan(0, PixelCount);
                input.Fill(Normalize(255));
                float xScale = (float)imageWidth / width;
                float yScale = (float)imageHeight / height;
                for (int y = 0; y < height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    int row = (y + placement.Y) * ModelWidth + placement.X;
                    for (int x = 0; x < width; x++)
                    {
                        int gray = image.Sample((x + 0.5f) * xScale - 0.5f, (y + 0.5f) * yScale - 0.5f).Gray;
                        input[row + x] = Normalize(gray);
                    }
                }

                return session.RunGrayscaleImage(input, ModelWidth, ModelHeight,
                    (logits, shape) => ReadEvidence(logits, shape, placement, regions, imageWidth, imageHeight, checkAllBackgrounds, token), token);
            }
            finally { ArrayPool<float>.Shared.Return(buffer); }
        }

        private static float Normalize(int gray) => (gray / 255f - 0.449f) / 0.226f;

        private static BubbleRegionEvidence[] ReadEvidence(ReadOnlySpan<float> logits, ReadOnlySpan<long> shape, Bounds placement,
            List<MangaOcrRegion> regions, int imageWidth, int imageHeight, bool checkAllBackgrounds, CancellationToken token)
        {
            if (shape is not [1, ModelHeight, ModelWidth, 3] || logits.Length != PixelCount * 3)
                throw new InvalidOperationException("气泡模型输出张量尺寸不符。");

            int[] labels = ArrayPool<int>.Shared.Rent(PixelCount);
            int[] pending = ArrayPool<int>.Shared.Rent(PixelCount);
            try
            {
                Array.Clear(labels, 0, PixelCount);
                var accepted = new HashSet<int>();
                int label = 0;
                for (int y = placement.Y; y < placement.Bottom; y++)
                {
                    token.ThrowIfCancellationRequested();
                    for (int x = placement.X; x < placement.Right; x++)
                    {
                        int cell = y * ModelWidth + x;
                        if (labels[cell] != 0 || !(logits[cell * 3] >= 0)) continue;
                        label++;
                        int count = 1;
                        double confidence = 0;
                        pending[0] = cell;
                        labels[cell] = label;
                        for (int index = 0; index < count; index++)
                        {
                            if ((index & 0x1fff) == 0) token.ThrowIfCancellationRequested();
                            int pixel = pending[index];
                            confidence += Sigmoid(logits[pixel * 3]) + Sigmoid(logits[pixel * 3 + 2]);
                            int row = pixel / ModelWidth;
                            int column = pixel % ModelWidth;
                            for (int ny = Math.Max(placement.Y, row - 1); ny <= Math.Min(placement.Bottom - 1, row + 1); ny++)
                            for (int nx = Math.Max(placement.X, column - 1); nx <= Math.Min(placement.Right - 1, column + 1); nx++)
                            {
                                int next = ny * ModelWidth + nx;
                                if (labels[next] != 0 || !(logits[next * 3] >= 0)) continue;
                                labels[next] = label;
                                pending[count++] = next;
                            }
                        }

                        // 仅用面积足够且高置信的实例阻止跨泡邻接。
                        if (count >= 60 && confidence >= 1.6 * count) accepted.Add(label);
                    }
                }

                var evidence = new BubbleRegionEvidence[regions.Count];
                for (int i = 0; i < regions.Count; i++)
                {
                    MangaOcrRegion region = regions[i];
                    bool checkSound = checkAllBackgrounds || IsClearSoundEffect(region.Text);
                    int? instance = MatchRegion(labels, accepted, logits, placement, region, imageWidth, imageHeight,
                        checkSound, out bool possibleBubble);
                    bool clearBackground = instance is null && accepted.Count > 0 && checkSound &&
                        HasClearBackground(logits, placement, region, imageWidth, imageHeight, token);
                    evidence[i] = new BubbleRegionEvidence(instance, clearBackground, possibleBubble);
                }
                return evidence;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(pending);
                ArrayPool<int>.Shared.Return(labels);
            }
        }

        private static int? MatchRegion(int[] labels, HashSet<int> accepted, ReadOnlySpan<float> logits, Bounds placement,
            MangaOcrRegion region, int imageWidth, int imageHeight, bool checkSound, out bool possibleBubble)
        {
            possibleBubble = false;
            if (accepted.Count == 0 && !checkSound) return null;

            int CellAt(double x, double y)
            {
                int column = placement.X + Math.Clamp((int)(x * placement.Width / imageWidth), 0, placement.Width - 1);
                int row = placement.Y + Math.Clamp((int)(y * placement.Height / imageHeight), 0, placement.Height - 1);
                return row * ModelWidth + column;
            }

            int label = 0;
            const int samples = 7;
            int support = 0;
            int outline = 0;
            for (int y = 0; y < samples; y++)
            for (int x = 0; x < samples; x++)
            {
                int cell = CellAt(region.X + (x + 0.5) * region.Width / samples,
                    region.Y + (y + 0.5) * region.Height / samples);
                int candidate = labels[cell];
                if (checkSound && (candidate != 0 || logits[cell * 3 + 1] >= 0)) outline++;
                if (!accepted.Contains(candidate)) continue;
                if (label != 0 && label != candidate)
                {
                    possibleBubble = checkSound;
                    return null;
                }
                label = candidate;
                support++;
            }

            // 少量内部或轮廓证据足以撤回只凭版式的判断，分组仍要求同一实例覆盖四分之三。
            possibleBubble = outline >= 4;
            return support >= 37 ? label : null;
        }

        private static double Sigmoid(float logit) => 1.0 / (1.0 + Math.Exp(-logit));

        private static bool HasClearBackground(ReadOnlySpan<float> logits, Bounds placement, MangaOcrRegion region,
            int imageWidth, int imageHeight, CancellationToken token)
        {
            double scaleX = (double)placement.Width / imageWidth;
            double scaleY = (double)placement.Height / imageHeight;
            int margin = Math.Max(6, (int)Math.Ceiling(Math.Min(region.Width * scaleX, region.Height * scaleY) * 0.5));
            int left = placement.X + (int)Math.Floor(region.X * scaleX) - margin;
            int top = placement.Y + (int)Math.Floor(region.Y * scaleY) - margin;
            int right = placement.X + (int)Math.Ceiling((region.X + region.Width) * scaleX) + margin;
            int bottom = placement.Y + (int)Math.Ceiling((region.Y + region.Height) * scaleY) + margin;
            if (left < placement.X || top < placement.Y || right > placement.Right || bottom > placement.Bottom)
                return false;

            // 文字及外缘都必须低于 10% 气泡概率，也不能碰到模型输出的边界。
            for (int y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = left; x < right; x++)
                {
                    int pixel = (y * ModelWidth + x) * 3;
                    if (!(logits[pixel] <= -2.2f && logits[pixel + 1] < 0)) return false;
                }
            }
            return true;
        }
    }
}
