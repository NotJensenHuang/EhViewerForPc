using EhViewerForPc.Core.Format;

using SharpCompress.Readers;

namespace EhViewerForPc.Core.Download;

/// <summary>只解析图像数据。存档中的名称仅用于自然排序，从不作为本地输出路径。</summary>
internal static class ComicImport
{
    private const int MaxEntries = 20000;
    private const long MaxPage = 256L * 1024 * 1024;
    private const long MaxTotal = 16L * 1024 * 1024 * 1024;

    public static (int Pages, long Size) CopyImages(string source, string stage, CancellationToken token)
    {
        var pages = new List<(string Name, string Temp, string Extension)>();
        long total = 0;
        int entries = 0;
        byte[] buffer = new byte[64 * 1024];
        if (Directory.Exists(source))
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) throw new IOException("请选择实际图片目录");
            foreach (var file in new DirectoryInfo(source).EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                if (++entries > MaxEntries) throw new InvalidDataException("目录条目过多");
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || !Supported(file.Name)) continue;
                using var input = file.OpenRead();
                Copy(file.Name, input);
            }
        }
        else
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> magic = stackalloc byte[6];
            input.ReadExactly(magic);
            input.Position = 0;
            if (!magic.StartsWith("PK"u8) && !magic.StartsWith("Rar!"u8))
                throw new InvalidDataException("请选择 ZIP、CBZ、RAR 或 CBR 文件");
            using var reader = ReaderFactory.OpenReader(input);
            while (reader.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                if (++entries > MaxEntries) throw new InvalidDataException("存档条目过多");
                var entry = reader.Entry;
                string key = (entry.Key ?? "").Replace('\\', '/');
                if (entry.IsDirectory) continue;
                if (entry.LinkTarget != null || entry.IsEncrypted || key.Contains(':') || key.StartsWith('/') ||
                    key.Split('/').Contains("..")) throw new InvalidDataException("存档包含链接、加密文件或不安全路径");
                if (entry.Size > MaxPage || entry.Size > MaxTotal - total) throw new InvalidDataException("存档超出大小限制");
                // 固实压缩中跳过的文件同样会被解压并消耗资源。
                using var stream = reader.OpenEntryStream();
                Copy(key, stream);
            }
        }
        if (pages.Count == 0) throw new InvalidDataException("没有找到支持的页面");
        int number = 0;
        foreach (var page in pages.OrderBy(p => p.Name, PageFileParser.FileOrder))
        {
            token.ThrowIfCancellationRequested();
            File.Move(page.Temp, Path.Combine(stage, $"{++number:D8}{page.Extension}"));
        }
        return (number, total);

        static bool Supported(string name) => PageFileParser.IsSupportedExtension(Path.GetExtension(name)) &&
            !Path.GetFileName(name).StartsWith('.') && !name.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase);

        void Copy(string name, Stream input)
        {
            bool keep = Supported(name);
            string path = Path.Combine(stage, $"{entries}.part");
            long size = 0;
            using (var output = keep ? new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None) : null)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    int read = input.Read(buffer);
                    if (read == 0) break;
                    size += read;
                    total += read;
                    if (size > MaxPage || total > MaxTotal) throw new InvalidDataException("解压数据超过安全限制");
                    output?.Write(buffer, 0, read);
                }
            }
            if (!keep) return;
            if (!ImageSignature.IsValidFile(path)) throw new InvalidDataException($"图片损坏：{name}");
            pages.Add((name, path, Path.GetExtension(name).ToLowerInvariant()));
        }
    }
}
