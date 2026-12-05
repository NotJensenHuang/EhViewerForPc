using System.Diagnostics;
using System.Text;
using System.Text.Json;
using EhViewerForPc.Services;

if (args is not [var runtime, var models, var provider, var images] || provider is not ("cpu" or "gpu"))
{
    Console.Error.WriteLine("Usage: OcrBenchmark <runtime dir> <model dir> <cpu|gpu> <directory with PNG snapshots>");
    return 2;
}

Console.OutputEncoding = new UTF8Encoding(false);
using var engine = new MangaOcr.Engine(Path.GetFullPath(models), Path.GetFullPath(runtime), useGpu: provider == "gpu");
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};
foreach (string image in Directory.EnumerateFiles(Path.GetFullPath(images), "*.png").Order(StringComparer.Ordinal))
{
    long start = Stopwatch.GetTimestamp();
    var execution = new MangaPageExecution();
    MangaOcrResult result = engine.Read(image, execution, cancel.Token);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        File = Path.GetFileName(image),
        Milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
        Execution = execution.Snapshot(),
        Result = result,
    }));
}
return 0;
