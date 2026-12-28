using HunterPie.Core.Observability.Logging;
using System.IO;

namespace HunterPie.Lite.Logging;

public sealed class LiteLogWriter : ILogWriter, IDisposable
{
    private readonly object _lock = new();
    private readonly StreamWriter? _writer;
    private readonly string _logPath;

    public string LogPath => _logPath;

    public LiteLogWriter(string logPath)
    {
        _logPath = logPath;
        try
        {
            string? dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var stream = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream) { AutoFlush = true };
        }
        catch
        {
            _writer = null;
        }
    }

    public void Benchmark(string message) => Write("BENCH", message);
    public void Debug(string message)
    {
#if DEBUG
        Write("DEBUG", message);
#endif
    }
    public void Info(string message) => Write("INFO", message);
    public void Warning(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);
    public void Native(string message) => Write("NATIVE", message);

    private void Write(string level, string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}";
        lock (_lock)
        {
            try { _writer?.WriteLine(line); } catch { }
        }
        System.Diagnostics.Debug.WriteLine(line);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
        }
    }
}
