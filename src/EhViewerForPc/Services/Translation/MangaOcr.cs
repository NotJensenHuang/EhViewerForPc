using SkiaSharp;

namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    private const int MaxDetectionDimension = 1536;
    private const int MaxCropDimension = 1536;
    private const int MaxPixels = 40_000_000;
    private const int MaxInputBytes = 160 * 1024 * 1024;

    internal const string DetectorFileName = "manga-det-v6.onnx";
    internal const string RecognitionModelDirectory = "paddleocr-vl-1.8";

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

        internal MangaOcrResult Read(string imagePath, MangaPageExecution execution, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using SKBitmap bitmap = DecodeImage(imagePath);
            int width = bitmap.Width;
            int height = bitmap.Height;
            var pixels = new ImagePixels(bitmap.GetPixelSpan(), width, height, bitmap.RowBytes, 4);
            double scale = Math.Min(1.0, (double)MaxDetectionDimension / Math.Max(width, height));
            int inputWidth = Math.Max(32, (int)Math.Round(width * scale / 32) * 32);
            int inputHeight = Math.Max(32, (int)Math.Round(height * scale / 32) * 32);
            float[] data = PrepareDetection(pixels, inputWidth, inputHeight, token);
            var (boxes, rawDetections) = _detector.Run(execution,
                gpu => OrtOcrSession.Open(runtimeDirectory, Path.Combine(modelDirectory, DetectorFileName), gpu),
                detector => detector.Session.Run(data, inputWidth, inputHeight,
                    (probability, shape) => DetectBoxes(probability, shape, width, height, token), token), token);
            if (boxes.Count == 0)
                return new MangaOcrResult(width, height, []) { RawDetections = rawDetections };

            var openRecognizer = (bool gpu) => new PaddleOcrVlRecognizer(
                Path.Combine(modelDirectory, RecognitionModelDirectory), runtimeDirectory, gpu, token);
            var regions = new List<MangaOcrRegion>(boxes.Count);
            var observations = new MangaOcrObservation[boxes.Count];
            for (int i = 0; i < boxes.Count; i++)
            {
                Quad box = boxes[i].FromTopLeft();
                token.ThrowIfCancellationRequested();
                Crop crop = CropRegion(pixels, box, token);
                PaddleOcrVlReading reading = _recognizer.Run(execution, openRecognizer,
                    recognizer => recognizer.Recognize(crop.Rgb, crop.Width, crop.Height, token), token);
                token.ThrowIfCancellationRequested();
                string text = reading.Text.Trim();
                MangaOcrReview review = reading.Truncated ? MangaOcrReview.Truncated
                    : text.Length == 0 ? MangaOcrReview.NoText : MangaOcrReview.None;
                observations[i] = new MangaOcrObservation(i + 1,
                    box.ComponentIds is null ? rawDetections[box.DetectionId - 1].Polygon : box.GetPolygon(),
                    box.Confidence, text, GetDirection(box, crop), review)
                {
                    OriginalDetectionIds = box.ComponentIds ?? [box.DetectionId],
                };
                if (review != MangaOcrReview.None) continue;
                Bounds bounds = box.GetBounds();
                int left = Math.Max(0, bounds.X);
                int top = Math.Max(0, bounds.Y);
                int right = Math.Min(width, bounds.Right);
                int bottom = Math.Min(height, bounds.Bottom);
                if (right > left && bottom > top)
                    regions.Add(new MangaOcrRegion(left, top, right - left, bottom - top, text)
                    {
                        SourceRegionIds = [i + 1],
                    });
            }
            token.ThrowIfCancellationRequested();
            if (regions.Count > 1)
                ApplyBubbleEvidence(bitmap, regions, observations, execution, token);
            var dialogue = ArrangeDialogue(regions, bitmap.GetPixelSpan(), width, height, bitmap.RowBytes, token);
            return new MangaOcrResult(width, height, dialogue)
            {
                RawDetections = rawDetections,
                Observations = observations,
            };
        }

        private void ApplyBubbleEvidence(SKBitmap bitmap, List<MangaOcrRegion> regions, MangaOcrObservation[] observations,
            MangaPageExecution execution, CancellationToken token)
        {
            if (!_checkedBubbleModel)
            {
                _bubbleModelPath = BubblePop.GetVerifiedModelPath(modelDirectory);
                _checkedBubbleModel = true;
            }
            if (_bubbleModelPath is not { } modelPath) return;

            int?[] memberships;
            try
            {
                memberships = _bubble.Run(execution,
                    gpu => OrtOcrSession.Open(runtimeDirectory, modelPath, gpu),
                    model => BubblePop.FindMemberships(model.Session,
                        new ImagePixels(bitmap.GetPixelSpan(), bitmap.Width, bitmap.Height, bitmap.RowBytes, 4), regions, token), token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                DllNotFoundException or MangaTranslationException)
            {
                _bubbleModelPath = null;
                _bubble.Reset();
                return;
            }

            for (int i = 0; i < regions.Count; i++)
            {
                if (memberships[i] is not { } id) continue;
                MangaOcrRegion region = regions[i];
                int observationIndex = region.SourceRegionIds[0] - 1;
                observations[observationIndex] = observations[observationIndex] with { BubbleInstanceId = id };
                regions[i] = region with { BubbleInstanceId = id };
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
