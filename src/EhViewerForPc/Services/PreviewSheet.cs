using Avalonia;
using Avalonia.Media.Imaging;
using EhViewerForPc.Core.Imaging;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.Services;

/// <summary>同一批可见缩略图共享一次合图解码。裁片独占自己的像素，最后一个调用退出即释放合图。</summary>
internal sealed class PreviewSheet(IImageRequest source)
{
    private readonly object _gate = new();
    private Batch? _batch;

    private sealed class Batch
    {
        public required CancellationTokenSource Lifetime { get; init; }
        public required Task<DecodedImage?> Image { get; init; }
        public int Readers;
    }

    public IImageRequest Slice(EhPageRef page) => new TileRequest(this, page,
        $"{source.Key}:{page.ThumbX},{page.ThumbY},{page.Width},{page.Height}");

    private sealed class TileRequest(PreviewSheet sheet, EhPageRef page, string key) : IImageRequest
    {
        public string Key => key;

        public Task<DecodedImage?> LoadAsync(int targetWidth, int targetHeight, CancellationToken cancellationToken,
            IProgress<ImageLoadStatus>? progress = null) => sheet.LoadAsync(page, cancellationToken, progress);
    }

    private async Task<DecodedImage?> LoadAsync(EhPageRef page, CancellationToken token, IProgress<ImageLoadStatus>? progress)
    {
        token.ThrowIfCancellationRequested();
        progress?.Report(ImageLoadStatus.Resolving());
        Batch batch;
        lock (_gate)
        {
            if (_batch == null)
            {
                var lifetime = new CancellationTokenSource();
                _batch = new Batch
                {
                    Lifetime = lifetime,
                    Image = Task.Run(() => source.LoadAsync(0, 0, lifetime.Token), lifetime.Token),
                };
            }
            batch = _batch;
            batch.Readers++;
        }

        try
        {
            DecodedImage? image = await batch.Image.WaitAsync(token).ConfigureAwait(false);
            if (image == null) return null;
            token.ThrowIfCancellationRequested();
            progress?.Report(ImageLoadStatus.Decoding());
            // 对同一原图串行读取，避免跨线程同时锁住同一 Avalonia 位图。
            lock (batch)
            {
                token.ThrowIfCancellationRequested();
                return CopyTile(image, page);
            }
        }
        finally
        {
            bool last;
            lock (_gate)
            {
                last = --batch.Readers == 0;
                if (last) _batch = null;
            }
            if (last)
            {
                try
                {
                    if (!batch.Image.IsCompleted) batch.Lifetime.Cancel();
                    // 即使所有调用者已取消，也要接收并释放迟到的位图，观察底层异常。
                    try { (await batch.Image.ConfigureAwait(false))?.Dispose(); }
                    catch (Exception) when (batch.Image.IsCanceled || batch.Image.IsFaulted) { }
                }
                finally { batch.Lifetime.Dispose(); }
            }
        }
    }

    private static DecodedImage CopyTile(DecodedImage source, EhPageRef page)
    {
        int width = page.Width, height = page.Height;
        int x = page.ThumbX, y = page.ThumbY;
        if (width <= 0 || height <= 0 || x < 0 || y < 0 ||
            x > source.DecodedWidth - width || y > source.DecodedHeight - height)
            throw new InvalidDataException("预览图超出合图范围");

        WriteableBitmap tile = ImageMemoryBudget.CreateBitmap(width, height);
        try
        {
            using var pixels = tile.Lock();
            source.Bitmap.CopyPixels(new PixelRect(x, y, width, height), pixels.Address,
                checked(pixels.RowBytes * height), pixels.RowBytes);
            return new DecodedImage(tile, width, height, source.Path);
        }
        catch
        {
            ImageMemoryBudget.Release(tile);
            throw;
        }
    }
}
