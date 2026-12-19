using System.Numerics;

namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    private readonly record struct Bgr(float B, float G, float R)
    {
        internal int Gray => (114 * ToByte(B) + 587 * ToByte(G) + 299 * ToByte(R) + 500) / 1000;

        internal static Bgr Lerp(Bgr first, Bgr second, float t) =>
            new(first.B + (second.B - first.B) * t, first.G + (second.G - first.G) * t, first.R + (second.R - first.R) * t);
    }

    private readonly ref struct ImagePixels
    {
        private readonly ReadOnlySpan<byte> _bytes;
        private readonly int _rowBytes;
        private readonly int _channels;
        internal int Width { get; }
        internal int Height { get; }

        internal ImagePixels(ReadOnlySpan<byte> bytes, int width, int height, int rowBytes, int channels)
        {
            _bytes = bytes;
            _rowBytes = rowBytes;
            _channels = channels;
            Width = width;
            Height = height;
        }

        internal Bgr Get(int x, int y)
        {
            int offset = y * _rowBytes + x * _channels;
            int white = _channels == 4 ? 255 - _bytes[offset + 3] : 0;
            // BGRA 页面用预乘 alpha，合成到白底后等价于 OCR PNG 路径的白色画纸。
            return new(_bytes[offset] + white, _bytes[offset + 1] + white, _bytes[offset + 2] + white);
        }

        internal Bgr Sample(float x, float y)
        {
            x = Math.Clamp(x, 0, Width - 1);
            y = Math.Clamp(y, 0, Height - 1);
            int x0 = (int)x;
            int y0 = (int)y;
            int x1 = Math.Min(x0 + 1, Width - 1);
            int y1 = Math.Min(y0 + 1, Height - 1);
            return Bgr.Lerp(Bgr.Lerp(Get(x0, y0), Get(x1, y0), x - x0),
                Bgr.Lerp(Get(x0, y1), Get(x1, y1), x - x0), y - y0);
        }

        internal Bgr Average(float left, float top, float right, float bottom)
        {
            float b = 0;
            float g = 0;
            float r = 0;
            for (int y = (int)top; y < Math.Min(Height, bottom); y++)
            {
                float wy = Math.Min(y + 1, bottom) - Math.Max(y, top);
                for (int x = (int)left; x < Math.Min(Width, right); x++)
                {
                    float weight = wy * (Math.Min(x + 1, right) - Math.Max(x, left));
                    Bgr pixel = Get(x, y);
                    b += pixel.B * weight;
                    g += pixel.G * weight;
                    r += pixel.R * weight;
                }
            }

            float area = (right - left) * (bottom - top);
            return new(b / area, g / area, r / area);
        }
    }

    private readonly record struct Crop(byte[] Rgb, int Width, int Height);

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0, 255);

    private static void PrepareDetection(ImagePixels image, Span<float> data, int width, int height, CancellationToken token)
    {
        int plane = width * height;
        bool originalSize = width == image.Width && height == image.Height;
        float xScale = (float)image.Width / width;
        float yScale = (float)image.Height / height;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                Bgr pixel = originalSize ? image.Get(x, y) : image.Average(x * xScale, y * yScale, (x + 1) * xScale, (y + 1) * yScale);
                int index = y * width + x;
                data[index] = (ToByte(pixel.B) / 255f - 0.485f) / 0.229f;
                data[plane + index] = (ToByte(pixel.G) / 255f - 0.456f) / 0.224f;
                data[2 * plane + index] = (ToByte(pixel.R) / 255f - 0.406f) / 0.225f;
            }
        }
    }

    private static Crop CropRegion(ImagePixels image, Quad box, CancellationToken token)
    {
        Quad ordered = box.FromTopLeft();
        float width = Math.Max(Vector2.Distance(ordered.A, ordered.B), Vector2.Distance(ordered.C, ordered.D));
        float height = Math.Max(Vector2.Distance(ordered.A, ordered.D), Vector2.Distance(ordered.B, ordered.C));
        float scale = Math.Min(1, (float)MaxCropDimension / Math.Max(width, height));
        int outputWidth = Math.Max(2, (int)MathF.Round(width * scale));
        int outputHeight = Math.Max(2, (int)MathF.Round(height * scale));
        var crop = new Crop(new byte[3 * outputWidth * outputHeight], outputWidth, outputHeight);

        Vector2 fromRight = ordered.B - ordered.C;
        Vector2 fromLeft = ordered.D - ordered.C;
        Vector2 distortion = ordered.A - ordered.B + ordered.C - ordered.D;
        float determinant = Cross(fromRight, fromLeft);
        float g = 0;
        float h = 0;
        if (Math.Abs(determinant) > 0.0001f)
        {
            g = Cross(distortion, fromLeft) / determinant;
            h = Cross(fromRight, distortion) / determinant;
        }
        Vector2 horizontal = ordered.B * (1 + g) - ordered.A;
        Vector2 vertical = ordered.D * (1 + h) - ordered.A;
        for (int y = 0; y < outputHeight; y++)
        {
            token.ThrowIfCancellationRequested();
            float v = (float)y / (outputHeight - 1);
            for (int x = 0; x < outputWidth; x++)
            {
                float u = (float)x / (outputWidth - 1);
                float divisor = 1 + g * u + h * v;
                Vector2 point = Math.Abs(divisor) > 0.0001f
                    ? (ordered.A + horizontal * u + vertical * v) / divisor
                    : Vector2.Lerp(Vector2.Lerp(ordered.A, ordered.B, u), Vector2.Lerp(ordered.D, ordered.C, u), v);
                Bgr pixel = image.Sample(point.X, point.Y);
                int index = (y * outputWidth + x) * 3;
                crop.Rgb[index] = ToByte(pixel.R);
                crop.Rgb[index + 1] = ToByte(pixel.G);
                crop.Rgb[index + 2] = ToByte(pixel.B);
            }
        }
        return crop;
    }
}
