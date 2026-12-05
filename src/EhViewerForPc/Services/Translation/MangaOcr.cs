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

        internal MangaOcrResult Read(string imagePath, MangaPageExecution execution, CancellationToken token,
            Action? prepareTranslation = null)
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

            BubbleRegionEvidence[]? earlyEvidence = null;
            var regions = new List<MangaOcrRegion>(boxes.Count);
            if (prepareTranslation is not null)
            {
                if (GetBubbleModelPath() is null) PrepareForRegularFrames();
                else
                {
                    // 按页保留气泡证据。定位规则决定仍需翻译的高置信文字框，可以提前启动冷译者。
                    for (int i = 0; i < boxes.Count; i++)
                        if (MakeRegion(boxes[i], i + 1, "") is { } candidate) regions.Add(candidate);

                    if (regions.Count > 0 && ReadBubbleEvidence(bitmap, regions, execution, checkAllBackgrounds: true, token) is { } layout)
                    {
                        earlyEvidence = new BubbleRegionEvidence[boxes.Count];
                        bool hasRetainedCandidate = false;
                        for (int i = 0; i < regions.Count; i++)
                        {
                            int index = regions[i].SourceRegionIds[0] - 1;
                            earlyEvidence[index] = layout[i];
                            hasRetainedCandidate |= !layout[i].ClearBackground && boxes[index].Confidence >= 0.70 &&
                                (layout[i].Instance.HasValue || layout[i].PossibleBubble || !CouldBeLargeSound(boxes[index]));
                        }
                        if (hasRetainedCandidate) PrepareTranslation();
                    }
                    else if (_bubbleModelPath is null) PrepareForRegularFrames();
                    regions.Clear();
                }
            }

            var openRecognizer = (bool gpu) => new PaddleOcrVlRecognizer(
                Path.Combine(modelDirectory, RecognitionModelDirectory), runtimeDirectory, gpu, token);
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
                if (review != MangaOcrReview.None || MakeRegion(box, i + 1, text) is not { } region) continue;
                regions.Add(region);
                if (prepareTranslation is not null && !IsClearSoundEffect(text)) PrepareTranslation();
            }
            token.ThrowIfCancellationRequested();
            if (regions.Count > 1 || regions.Count == 1 && IsClearSoundEffect(regions[0].Text))
            {
                var evidence = earlyEvidence is { } layout
                    ? regions.Select(region => layout[region.SourceRegionIds[0] - 1]).ToArray()
                    : ReadBubbleEvidence(bitmap, regions, execution, checkAllBackgrounds: false, token);
                ApplyBubbleObservations(bitmap.GetPixelSpan(), width, height, bitmap.RowBytes,
                    regions, observations, rawDetections, evidence, token);
            }
            var dialogue = ArrangeDialogue(regions, bitmap.GetPixelSpan(), width, height, bitmap.RowBytes, token);
            return new MangaOcrResult(width, height, dialogue)
            {
                RawDetections = rawDetections,
                Observations = observations,
            };

            bool CouldBeLargeSound(Quad box) => box is { ComponentIds: null, Confidence: >= 0.8f } &&
                IsLargeDisplayText(rawDetections[box.DetectionId - 1].Polygon, width, height);

            void PrepareForRegularFrames()
            {
                // 若只检测到可能完全跳过的大字，等候认字，避免为纯音效页加载译者。
                if (boxes.Any(box => !CouldBeLargeSound(box))) PrepareTranslation();
            }

            void PrepareTranslation()
            {
                prepareTranslation?.Invoke();
                prepareTranslation = null;
            }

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
            MangaPageExecution execution, bool checkAllBackgrounds, CancellationToken token)
        {
            if (GetBubbleModelPath() is not { } modelPath) return null;

            try
            {
                return _bubble.Run(execution,
                    gpu => OrtOcrSession.Open(runtimeDirectory, modelPath, gpu),
                    model => BubblePop.FindEvidence(model.Session,
                        new ImagePixels(bitmap.GetPixelSpan(), bitmap.Width, bitmap.Height, bitmap.RowBytes, 4),
                        regions, checkAllBackgrounds, token), token);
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
