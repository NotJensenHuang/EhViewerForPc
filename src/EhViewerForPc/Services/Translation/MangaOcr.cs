using System.Buffers;
using SkiaSharp;

namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    private const int MaxDetectionDimension = 1536;
    private const int MaxCropDimension = 1536;
    private const int MaxPixels = 40_000_000;
    private const int MaxInputBytes = 160 * 1024 * 1024;

    internal const string DetectorFileName = "manga-det-v6.onnx";

    internal sealed class Engine(string modelDirectory, string runtimeDirectory, bool useGpu = true,
        IReadOnlyDictionary<MangaInferenceStage, MangaGpuFailure>? recoverOnCpu = null) : IDisposable
    {
        private readonly MangaInferenceSlot<OrtOcrSession> _detector = new(MangaInferenceStage.Detection,
            MangaDevicePolicy.PreferredProvider(MangaInferenceStage.Detection), static session => session.GpuName, useGpu,
            MangaWorkerRecoveryBudget.FailureFor(recoverOnCpu, MangaInferenceStage.Detection));
        private readonly MangaInferenceSlot<PaddleOcrVlRecognizer> _recognizer = new(MangaInferenceStage.Recognition,
            MangaDevicePolicy.PreferredProvider(MangaInferenceStage.Recognition), static session => session.GpuName, useGpu,
            MangaWorkerRecoveryBudget.FailureFor(recoverOnCpu, MangaInferenceStage.Recognition));
        private readonly MangaInferenceSlot<OrtOcrSession> _bubble = new(MangaInferenceStage.Bubble,
            MangaDevicePolicy.PreferredProvider(MangaInferenceStage.Bubble), static session => session.GpuName, useGpu,
            MangaWorkerRecoveryBudget.FailureFor(recoverOnCpu, MangaInferenceStage.Bubble));
        private string? _bubbleModelPath;
        private bool _checkedBubbleModel;

        internal MangaOcrResult Read(string imagePath, MangaPageExecution execution, CancellationToken token,
            Action? prepareTranslation = null, bool deferPreparation = false)
        {
            token.ThrowIfCancellationRequested();
            using SKBitmap bitmap = DecodeImage(imagePath);
            int width = bitmap.Width;
            int height = bitmap.Height;
            var pixels = new ImagePixels(bitmap.GetPixelSpan(), width, height, bitmap.RowBytes, 4);
            double scale = Math.Min(1.0, (double)MaxDetectionDimension / Math.Max(width, height));
            int inputWidth = Math.Max(32, (int)Math.Round(width * scale / 32) * 32);
            int inputHeight = Math.Max(32, (int)Math.Round(height * scale / 32) * 32);
            int length = 3 * inputWidth * inputHeight;
            float[] data = ArrayPool<float>.Shared.Rent(length);
            List<Quad> boxes;
            MangaOcrDetection[] rawDetections;
            try
            {
                PrepareDetection(pixels, data.AsSpan(0, length), inputWidth, inputHeight, token);
                (boxes, rawDetections) = _detector.Run(execution,
                    gpu => OrtOcrSession.Open(runtimeDirectory, Path.Combine(modelDirectory, DetectorFileName), gpu),
                    detector => detector.Session.Run(data.AsSpan(0, length), inputWidth, inputHeight,
                        (probability, shape) => DetectBoxes(probability, shape, width, height, token), token), token);
            }
            finally { ArrayPool<float>.Shared.Return(data); }

            if (boxes.Count == 0)
                return new MangaOcrResult(width, height, []) { RawDetections = rawDetections };

            // 普通对白的冷启动与首框识别重叠。语言提示明确、低置信或疑似大字音效时先看实际读数。
            if (prepareTranslation is not null && !deferPreparation)
            {
                foreach (Quad box in boxes)
                {
                    if (box.Confidence < 0.70f || (box.ComponentIds is null &&
                        IsLargeDisplayText(rawDetections[box.DetectionId - 1].Polygon, width, height))) continue;
                    prepareTranslation();
                    prepareTranslation = null;
                    break;
                }
            }

            var regions = new List<MangaOcrRegion>(boxes.Count);
            var openRecognizer = (bool gpu) => new PaddleOcrVlRecognizer(
                Path.Combine(modelDirectory, MangaOcrModel.Current.DirectoryName), runtimeDirectory, gpu, token);
            var observations = new MangaOcrObservation[boxes.Count];
            for (int i = 0; i < boxes.Count; i++)
            {
                Quad box = boxes[i].FromTopLeft();
                token.ThrowIfCancellationRequested();
                Crop crop = CropRegion(pixels, box, token);
                PaddleOcrVlReading reading = _recognizer.Run(execution, openRecognizer,
                    recognizer => recognizer.Recognize(crop.Rgb, crop.Width, crop.Height, token), token);
                token.ThrowIfCancellationRequested();
                string text = StripRubyAnnotations(reading.Text);
                MangaOcrReview review = reading.Truncated ? MangaOcrReview.Truncated
                    : text.Length == 0 ? MangaOcrReview.NoText : MangaOcrReview.None;
                observations[i] = new MangaOcrObservation(i + 1,
                    box.ComponentIds is null ? rawDetections[box.DetectionId - 1].Polygon : box.GetPolygon(),
                    box.Confidence, text, GetDirection(box, crop), review)
                {
                    OriginalDetectionIds = box.ComponentIds ?? [box.DetectionId],
                };
                if (review != MangaOcrReview.None || MakeRegion(box, i + 1, text) is not { } region) continue;
                regions.Add(region);
                // 即便语言标签过时，也能与剩余裁块并行准备译者。
                if (prepareTranslation is not null && MangaTranslationSource.Classify(text) == MangaTranslationRegionReview.None &&
                    !IsClearSoundEffect(text))
                {
                    prepareTranslation();
                    prepareTranslation = null;
                }
            }
            token.ThrowIfCancellationRequested();
            if (regions.Count > 1 || regions.Count == 1 && IsClearSoundEffect(regions[0].Text))
            {
                var evidence = ReadBubbleEvidence(bitmap, regions, execution, token);
                ApplyBubbleObservations(bitmap.GetPixelSpan(), width, height, bitmap.RowBytes,
                    regions, observations, rawDetections, evidence, token);
            }
            var dialogue = ArrangeDialogue(regions, bitmap.GetPixelSpan(), width, height, bitmap.RowBytes, token);
            return new MangaOcrResult(width, height, dialogue)
            {
                RawDetections = rawDetections,
                Observations = observations,
            };

            MangaOcrRegion? MakeRegion(Quad box, int id, string text)
            {
                Bounds bounds = box.GetBounds();
                int left = Math.Max(0, bounds.X);
                int top = Math.Max(0, bounds.Y);
                int right = Math.Min(width, bounds.Right);
                int bottom = Math.Min(height, bounds.Bottom);
                return right > left && bottom > top
                    ? new MangaOcrRegion(left, top, right - left, bottom - top, text) { SourceRegionIds = [id] }
                    : null;
            }
        }

        private string? GetBubbleModelPath()
        {
            if (!_checkedBubbleModel)
            {
                _bubbleModelPath = MangaTranslationAssetInstaller.GetVerifiedBubbleModelPath(modelDirectory);
                _checkedBubbleModel = true;
            }
            return _bubbleModelPath;
        }

        private BubbleRegionEvidence[]? ReadBubbleEvidence(SKBitmap bitmap, List<MangaOcrRegion> regions,
            MangaPageExecution execution, CancellationToken token)
        {
            if (GetBubbleModelPath() is not { } modelPath) return null;

            try
            {
                return _bubble.Run(execution,
                    gpu => OrtOcrSession.Open(runtimeDirectory, modelPath, gpu),
                    model => BubblePop.FindEvidence(model.Session,
                        new ImagePixels(bitmap.GetPixelSpan(), bitmap.Width, bitmap.Height, bitmap.RowBytes, 4),
                        regions, token), token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                DllNotFoundException or MangaTranslationException)
            {
                _bubbleModelPath = null;
                _bubble.Reset();
                return null;
            }
        }

        internal void DiscardUnverifiedSessions()
        {
            // 取消时释放尚未完成首次设备调用的会话。
            try { if (_detector.Session is { IsGpuUnverified: true }) _detector.Reset(); }
            finally { if (_bubble.Session is { IsGpuUnverified: true }) _bubble.Reset(); }
        }

        public void Dispose()
        {
            try { _recognizer.Dispose(); }
            finally
            {
                try { _detector.Dispose(); }
                finally { _bubble.Dispose(); }
            }
        }
    }

    private sealed class OrtOcrSession(MangaOcrOrt runtime, MangaOcrOrt.Session session, bool useGpu) : IDisposable
    {
        internal MangaOcrOrt.Session Session => session;
        internal string? GpuName => session.IsGpuVerified ? runtime.GpuName : null;
        internal bool IsGpuUnverified => useGpu && !session.IsGpuVerified;

        internal static OrtOcrSession Open(string runtimeDirectory, string modelPath, bool useGpu)
        {
            var runtime = new MangaOcrOrt(runtimeDirectory, useDirectMl: useGpu);
            try { return new OrtOcrSession(runtime, runtime.Open(modelPath), useGpu); }
            catch
            {
                runtime.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try { session.Dispose(); }
            finally { runtime.Dispose(); }
        }
    }

    private static SKBitmap DecodeImage(string path)
    {
        try
        {
            using FileStream file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > MaxInputBytes) throw new InvalidDataException("输入图像文件过大。");
            using SKCodec? codec = SKCodec.Create(file);
            if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png)
                throw new InvalidDataException("无法读取本地翻译的输入快照。");
            int width = codec.Info.Width;
            int height = codec.Info.Height;
            if (width < 1 || height < 1 || (long)width * height > MaxPixels)
                throw new InvalidDataException("输入图像像素超出本地翻译处理范围。");

            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bitmap = new SKBitmap(info);
            try
            {
                if (bitmap.GetPixels() == 0 || codec.GetPixels(info, bitmap.GetPixels(), SKCodecOptions.Default) != SKCodecResult.Success)
                    throw new InvalidDataException("无法解码本地翻译的输入快照。");
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("无法读取本地翻译的输入快照。", ex);
        }
    }

    // 只去除 OCR 返回的注音标记。保留正文、原有换行及普通尖括号，遇到残缺标记不吞后文。
    internal static string StripRubyAnnotations(string text)
    {
        if (!text.Contains("<rt>", StringComparison.Ordinal)) return text.Trim();

        var plain = new System.Text.StringBuilder(text.Length);
        ReadOnlySpan<char> rest = text;
        while (!rest.IsEmpty)
        {
            int open = rest.IndexOf('<');
            if (open < 0)
            {
                plain.Append(rest);
                break;
            }
            plain.Append(rest[..open]);
            rest = rest[open..];
            int close = rest.IndexOf('>');
            if (close < 0)
            {
                plain.Append(rest);
                break;
            }
            ReadOnlySpan<char> tag = rest[..(close + 1)];
            rest = rest[(close + 1)..];
            if (tag is "<ruby>" or "</ruby>" or "<rb>" or "</rb>") continue;
            if (tag is "<rt>" or "<rp>")
            {
                ReadOnlySpan<char> endTag = tag is "<rt>" ? "</rt>" : "</rp>";
                int next = rest.IndexOf('<');
                if (next >= 0 && rest[next..].StartsWith(endTag, StringComparison.Ordinal))
                {
                    rest = rest[(next + endTag.Length)..];
                    continue;
                }
            }
            plain.Append(tag);
        }
        return plain.ToString().Trim();
    }

    private static MangaOcrDirection GetDirection(Quad box, Crop crop)
    {
        Quad ordered = box.FromTopLeft();
        bool vertical = crop.Height > crop.Width * 1.5;
        var edge = vertical ? ordered.D - ordered.A : ordered.B - ordered.A;
        float major = vertical ? MathF.Abs(edge.Y) : MathF.Abs(edge.X);
        float minor = vertical ? MathF.Abs(edge.X) : MathF.Abs(edge.Y);
        if (minor > major * 0.27f) return MangaOcrDirection.Inclined;
        return vertical ? MangaOcrDirection.Vertical : MangaOcrDirection.Horizontal;
    }
}
