using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;

namespace AocControlCenter.App.Services;

/// <summary>Severity of a log entry.</summary>
public enum OperationLevel
{
    /// <summary>Normal event.</summary>
    Info,
    /// <summary>Something unexpected that did not fail the operation.</summary>
    Warning,
    /// <summary>A failure.</summary>
    Error,
}

/// <summary>One line in the recent-operations list.</summary>
/// <param name="TimestampUtc">When it happened.</param>
/// <param name="Level">Severity.</param>
/// <param name="Source">Component or operation name.</param>
/// <param name="Message">Description.</param>
/// <param name="Details">Technical details such as native error codes.</param>
public sealed record OperationEntry(DateTimeOffset TimestampUtc, OperationLevel Level, string Source, string Message, string? Details = null)
{
    /// <summary>Local time of day, for display.</summary>
    public string Time => TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
}

/// <summary>
/// Bounded in-memory log of recent hardware operations and errors, shown on the Diagnostics page.
/// Entries added from background threads are posted to the UI context captured at construction.
/// </summary>
public sealed class OperationLog
{
    private const int Capacity = 200;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly TimeProvider _time;

    /// <summary>Creates the log. Construct it on the UI thread so entries can be marshalled there.</summary>
    public OperationLog(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Newest entries first.</summary>
    public ObservableCollection<OperationEntry> Entries { get; } = [];

    /// <summary>Adds an entry.</summary>
    public void Add(OperationLevel level, string source, string message, string? details = null)
    {
        var entry = new OperationEntry(_time.GetUtcNow(), level, source, message, details);
        if (_context is null || SynchronizationContext.Current == _context) Insert(entry);
        else _context.Post(_ => Insert(entry), null);
    }

    private void Insert(OperationEntry entry)
    {
        Entries.Insert(0, entry);
        while (Entries.Count > Capacity) Entries.RemoveAt(Entries.Count - 1);
    }
}

/// <summary>Forwards warnings and errors from every logger into the <see cref="OperationLog"/>.</summary>
public sealed class OperationLogLoggerProvider(OperationLog log) : ILoggerProvider
{
    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Forwarder(log, categoryName[(categoryName.LastIndexOf('.') + 1)..]);

    /// <inheritdoc />
    public void Dispose() { }

    private sealed class Forwarder(OperationLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            log.Add(logLevel >= LogLevel.Error ? OperationLevel.Error : OperationLevel.Warning,
                category, formatter(state, exception), exception?.Message);
        }
    }
}
