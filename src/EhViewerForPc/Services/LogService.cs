using System.Text;

namespace EhViewerForPc.Services;

/// <summary>
/// Minimal append-only log. Logging must never take the application down, so all
/// failures are swallowed. Logs deliberately contain no token or page content.
/// </summary>
public sealed class LogService
{
    private readonly string _directory;
    private readonly object _gate = new();
    private readonly string _file;

    public LogService(string directory)
    {
        _directory = directory;
        _file = Path.Combine(directory, "app.log");
        try
        {
            Directory.CreateDirectory(directory);
            RotateIfNeeded();
        }
        catch
        {
            // Best effort only.
        }
    }

    public void Info(string message) => Write("INFO", message, null);

    public void Warn(string message, Exception? exception = null) => Write("WARN", message, exception);

    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    public void RecordCrash(Exception error)
    {
        // 不写异常消息，避免把网络参数和本地路径复制进崩溃记录。
        try
        {
            var stack = new System.Diagnostics.StackTrace(error, false);
            Error($"Unhandled {error.GetType().Name} {stack}");
        }
        catch (Exception) { Error("Unhandled exception"); }
    }

    public void ExportSummary(string target, CancellationToken token)
    {
        var details = new StringBuilder();
        var counts = new Dictionary<string, int>();
        lock (_gate)
        {
            if (File.Exists(_file))
            {
                foreach (var line in File.ReadLines(_file))
                {
                    token.ThrowIfCancellationRequested();
                    if (line.Length < 31 || !DateTime.TryParseExact(line.AsSpan(0, 23), "yyyy-MM-dd HH:mm:ss.fff",
                            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var stamp))
                        continue;
                    var level = line.AsSpan(24).StartsWith("[WARN] ") ? "WARN" :
                        line.AsSpan(24).StartsWith("[ERROR] ") ? "ERROR" : "INFO";
                    counts[level] = counts.GetValueOrDefault(level) + 1;
                    if (level != "INFO" && details.Length < 256 * 1024)
                        details.Append(stamp.ToString("O")).Append(' ').Append(level)
                            .AppendLine(line.AsSpan(24).StartsWith("[ERROR] Unhandled ") ? " crash" : "");
                }
            }
        }
        token.ThrowIfCancellationRequested();
        using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, Encoding.UTF8);
        writer.WriteLine($"EhViewer for PC {typeof(LogService).Assembly.GetName().Version} | {Environment.OSVersion.Version}");
        foreach (var pair in counts) writer.WriteLine($"{pair.Key} {pair.Value}");
        writer.Write(details);
    }

    private void Write(string level, string message, Exception? exception)
    {
        try
        {
            var builder = new StringBuilder(160);
            builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                .Append(" [").Append(level).Append("] ")
                .Append(message);
            if (exception is not null)
            {
                builder.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
            }

            lock (_gate)
            {
                File.AppendAllText(_file, builder.AppendLine().ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Never surface logging failures.
        }
    }

    private void RotateIfNeeded()
    {
        var info = new FileInfo(_file);
        if (!info.Exists || info.Length < 2 * 1024 * 1024) return;
        string backup = Path.Combine(_directory, "app.log.1");
        try
        {
            File.Move(_file, backup, overwrite: true);
        }
        catch
        {
            // Keep appending to the existing file.
        }
    }
}
