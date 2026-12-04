using System.Text;
using Microsoft.Extensions.Logging;

namespace AocControlCenter.Infrastructure.Logging;

/// <summary>
/// Minimal plain-text logger that records every message (with its structured arguments rendered) to a file,
/// used to produce <c>discovery-log.txt</c>. Thread-safe.
/// </summary>
public sealed class DiscoveryFileLogger : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly object _gate = new();
    private readonly TimeProvider _time;

    /// <summary>Opens (overwrites) the log file.</summary>
    public DiscoveryFileLogger(string path, TimeProvider? time = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _writer = new StreamWriter(path, append: false, new UTF8Encoding(false));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Creates a typed logger writing to this file.</summary>
    public ILogger<T> CreateLogger<T>() => new Adapter<T>(this);

    internal void Write(LogLevel level, string category, string message, Exception? ex)
    {
        lock (_gate)
        {
            _writer.WriteLine($"{_time.GetUtcNow():O} [{level,-11}] {category}: {message}");
            if (ex is not null) _writer.WriteLine(ex.ToString());
            _writer.Flush();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate) _writer.Dispose();
    }

    private sealed class Adapter<T>(DiscoveryFileLogger owner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Write(logLevel, typeof(T).Name, formatter(state, exception), exception);
    }
}
