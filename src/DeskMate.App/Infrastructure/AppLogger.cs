using System.IO;
using System.Text;

namespace DeskMate.App.Infrastructure;

/// <summary>
/// Thread-safe local rolling file logger stored under %LocalAppData%\DeskMate\logs.
/// </summary>
public sealed class AppLogger : IDisposable
{
    private const int MaxRetainedFiles = 7;
    private readonly Lock _sync = new();
    private StreamWriter? _writer;
    private bool _disposed;

    /// <summary>Directory containing local log files.</summary>
    public string LogsDirectory { get; }

    /// <summary>Initializes the logger and rotates old log files.</summary>
    public AppLogger(string logsDirectory)
    {
        LogsDirectory = logsDirectory;
        try
        {
            Directory.CreateDirectory(logsDirectory);
            PruneOldLogs();
            string path = Path.Combine(logsDirectory, $"deskmate-{DateTime.Now:yyyyMMdd}.log");
            _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read), Encoding.UTF8)
            {
                AutoFlush = true
            };
        }
        catch
        {
            // Never crash the app if logging directory is read-only.
        }
    }

    /// <summary>Writes an informational entry.</summary>
    public void Info(string message) => Write("INFO", message);

    /// <summary>Writes a warning entry.</summary>
    public void Warn(string message) => Write("WARN", message);

    /// <summary>Writes an error entry including exception details.</summary>
    public void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}{Environment.NewLine}{ex}");

    private void Write(string level, string message)
    {
        lock (_sync)
        {
            if (_disposed || _writer is null)
            {
                return;
            }

            try
            {
                _writer.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}");
            }
            catch
            {
                // Ignore transient I/O errors.
            }
        }
    }

    private void PruneOldLogs()
    {
        try
        {
            FileInfo[] files = new DirectoryInfo(LogsDirectory)
                .GetFiles("deskmate-*.log")
                .OrderByDescending(f => f.CreationTimeUtc)
                .ToArray();

            for (int i = MaxRetainedFiles; i < files.Length; i++)
            {
                files[i].Delete();
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }
}
