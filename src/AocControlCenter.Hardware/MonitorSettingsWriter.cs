using AocControlCenter.Core.Capabilities;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;
using Microsoft.Extensions.Logging;

namespace AocControlCenter.Hardware;

/// <summary>
/// Writes brightness, contrast, RGB gains, the color preset and the input source. Every write is gated by: an unambiguous
/// monitor match, a capabilities string that lists the feature, a consistent current value, a value within the monitor's
/// maximum (continuous features) or among the values the monitor lists (discrete features), explicit confirmation for an
/// input switch, and a saved snapshot. After writing it reads the value back. Writes are serialized.
/// Only <see cref="WritableFeature"/> codes can be sent.
/// </summary>
public sealed class MonitorSettingsWriter : IMonitorSettingsWriter
{
    private readonly IMonitorNativeApi _read;
    private readonly IMonitorWriteNativeApi _write;
    private readonly IDisplayDeviceProvider? _displays;
    private readonly ISnapshotStore _snapshots;
    private readonly ILogger<MonitorSettingsWriter> _log;
    private readonly DiagnosticOptions _diag;
    private readonly WriteOptions _options;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates the writer.</summary>
    public MonitorSettingsWriter(
        IMonitorNativeApi read, IMonitorWriteNativeApi write, IDisplayDeviceProvider? displays,
        ISnapshotStore snapshots, ILogger<MonitorSettingsWriter> log,
        DiagnosticOptions? diagnosticOptions = null, WriteOptions? writeOptions = null, TimeProvider? timeProvider = null)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _displays = displays;
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _diag = diagnosticOptions ?? new DiagnosticOptions();
        _options = writeOptions ?? new WriteOptions();
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<FeatureWriteResult> SetFeatureAsync(
        MonitorSelector monitor, WritableFeature feature, uint value,
        WriteRequestOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Execute(monitor, feature, value, options ?? new WriteRequestOptions(), cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FeatureWriteResult>> RestoreAsync(MonitorSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var selector = new MonitorSelector(null, snapshot.HardwareId, snapshot.GdiDeviceName, snapshot.DeviceId);
        var results = new List<FeatureWriteResult>();
        // Preset first (it can move the gains), then gains, then brightness and contrast. The input source is never
        // restored automatically: switching inputs always needs the user's own confirmation.
        var ordered = WritableFeatures.RestoreOrder
            .SelectMany(f => snapshot.Values.Where(v => v.Feature == f))
            .ToList();
        foreach (var skipped in snapshot.Values.Where(v => !WritableFeatures.RestoreOrder.Contains(v.Feature)))
            _log.LogInformation("Snapshot {Id}: {Feature} is not restored automatically.", snapshot.Id, skipped.Feature);
        foreach (var v in ordered)
        {
            _log.LogInformation("Restoring {Feature} to {Value} from snapshot {Id}", v.Feature, v.Current, snapshot.Id);
            results.Add(await SetFeatureAsync(selector, v.Feature, v.Current, new WriteRequestOptions(TakeSnapshot: false, ConfirmPresetChange: true), cancellationToken)
                .ConfigureAwait(false));
        }
        return results;
    }

    private FeatureWriteResult Execute(
        MonitorSelector selector, WritableFeature feature, uint value, WriteRequestOptions options, CancellationToken ct)
    {
        var code = WritableFeatures.GetCode(feature);

        FeatureWriteResult Result(FeatureWriteStatus status, string message, WriteRejection rejection = WriteRejection.None,
            string? hardwareId = null, uint? previous = null, uint? max = null, uint? readBack = null,
            HardwareError? error = null, string? snapshot = null)
        {
            _log.LogInformation("Write {Feature}={Value}: {Status} {Rejection} — {Message}", feature, value, status, rejection, message);
            return new FeatureWriteResult
            {
                Feature = feature, Code = code, Requested = value, Status = status, Rejection = rejection, Message = message,
                MonitorHardwareId = hardwareId, Previous = previous, Maximum = max, ReadBack = readBack, Error = error,
                SnapshotLocation = snapshot, TimestampUtc = _time.GetUtcNow(),
            };
        }
        FeatureWriteResult Reject(WriteRejection reason, string message, string? hid = null, uint? prev = null, uint? max = null, HardwareError? error = null) =>
            Result(FeatureWriteStatus.Rejected, message, reason, hid, prev, max, null, error);

        if (!selector.IsSpecified) return Reject(WriteRejection.SelectorMissing, "No monitor selector given.");
        if (_read.UnavailableReason is { } why) return Reject(WriteRejection.HardwareUnavailable, why);

        IReadOnlyList<DisplayAdapterInfo> windowsDisplays = [];
        if (_displays is not null)
        {
            if (_displays.GetDisplays().TryGetValue(out var list, out var derr)) windowsDisplays = list;
            else _log.LogWarning("Display device enumeration failed: {Error}", derr);
        }

        // Pass 1: identify the target without touching it.
        var devices = new List<MonitorDevice>();
        var walkError = Walk(windowsDisplays, ct, (d, _) => { devices.Add(d); return false; });
        if (walkError is not null) return Reject(WriteRejection.HardwareUnavailable, $"Monitor enumeration failed: {walkError}", error: walkError);

        var matches = devices.Where(d => Matches(selector, d)).ToList();
        if (matches.Count == 0) return Reject(WriteRejection.MonitorNotFound, "No monitor matches the selector.");
        if (matches.Count > 1) return Reject(WriteRejection.AmbiguousMonitor, $"{matches.Count} monitors match the selector; refusing to guess.");
        var target = matches[0];

        // Pass 2: operate on it while its handles are alive.
        FeatureWriteResult? outcome = null;
        walkError = Walk(windowsDisplays, ct, (d, pm) =>
        {
            if (d.Index != target.Index) return false;
            outcome = !SameMonitor(d, target)
                ? Reject(WriteRejection.MonitorNotFound, "The monitor list changed between lookup and write; nothing written.")
                : WriteOn(pm.Handle, d, feature, code, value, options, ct, Result, Reject);
            return true;
        });
        return outcome
            ?? Reject(WriteRejection.MonitorNotFound, walkError is null ? "The monitor disappeared before it could be written." : $"Enumeration failed: {walkError}", error: walkError);
    }

    private FeatureWriteResult WriteOn(
        nint handle, MonitorDevice device, WritableFeature feature, byte code, uint value, WriteRequestOptions options, CancellationToken ct,
        Func<FeatureWriteStatus, string, WriteRejection, string?, uint?, uint?, uint?, HardwareError?, string?, FeatureWriteResult> result,
        Func<WriteRejection, string, string?, uint?, uint?, HardwareError?, FeatureWriteResult> reject)
    {
        var hid = device.Identity.HardwareId;

        var discrete = WritableFeatures.IsDiscrete(feature);

        // 1. Capabilities must list the feature (never assume support).
        var caps = FetchCapabilities(handle, ct, out var capsError);
        if (caps is null || !caps.HasVcpGroup)
            return reject(WriteRejection.CapabilitiesUnavailable, "Capabilities string unavailable; support cannot be confirmed.", hid, null, null, capsError);
        var listed = caps.FindFeature(code);
        if (listed is null)
            return reject(WriteRejection.FeatureNotSupported, $"VCP 0x{code:X2} is not listed in the monitor's capabilities.", hid, null, null, null);
        var listedValues = listed.Values is { Count: > 0 } lv ? lv.Select(v => v.Value).ToHashSet() : null;
        if (!discrete && listedValues is not null)
            return reject(WriteRejection.FeatureShapeUnexpected, $"VCP 0x{code:X2} lists discrete values; expected a continuous range.", hid, null, null, null);
        if (discrete)
        {
            // A discrete value is only ever written when the monitor itself listed it.
            if (listedValues is null)
                return reject(WriteRejection.FeatureShapeUnexpected, $"VCP 0x{code:X2} lists no values; a valid value cannot be confirmed.", hid, null, null, null);
            if (value > 0xFF || !listedValues.Contains((byte)value))
                return reject(WriteRejection.ValueNotAllowed, $"0x{value:X2} is not one of the values the monitor lists for VCP 0x{code:X2}.", hid, null, null, null);
        }

        // 2. Current value must be readable and consistent.
        uint current, max = 0;
        if (discrete)
        {
            if (!TryReadDiscrete(handle, code, ct, out current, out var discreteProblem))
                return reject(WriteRejection.CurrentValueUnreadable, $"Cannot read current value: {discreteProblem.Message}", hid, null, null, discreteProblem.Error);
        }
        else
        {
            if (!TryReadContinuous(handle, code, ct, out current, out max, out var readProblem))
                return reject(WriteRejection.CurrentValueUnreadable, $"Cannot read current value: {readProblem.Message}", hid, null, null, readProblem.Error);
            if (max == 0)
                return reject(WriteRejection.CurrentValueUnreadable, "Monitor reports a maximum of 0.", hid, current, max, null);

            // 3. Range check.
            if (value > max)
                return reject(WriteRejection.ValueOutOfRange, $"Requested {value} exceeds the monitor's maximum {max}.", hid, current, max, null);
        }
        uint? reportedMax = discrete ? null : max;

        if (value == current)
            return result(FeatureWriteStatus.NoChange, $"Already {current}; nothing written.", WriteRejection.None, hid, current, reportedMax, current, null, null);

        if (options.DryRun)
            return result(FeatureWriteStatus.DryRun, $"Would change {feature} from {current} to {value}{(discrete ? "" : $" (max {max})")}. Nothing written.",
                WriteRejection.None, hid, current, reportedMax, null, null, null);

        // Input switching can blank the display: never without the caller's explicit confirmation.
        if (feature == WritableFeature.InputSource && !options.ConfirmInputSwitch)
            return reject(WriteRejection.ConfirmationRequired, "Switching the input source requires explicit user confirmation; nothing written.", hid, current, null, null);
        // A preset change can move the gains and some monitors refuse it: it is only ever an explicit, user-confirmed action.
        if (feature == WritableFeature.ColorPreset && !options.ConfirmPresetChange)
            return reject(WriteRejection.ConfirmationRequired, "Changing the color preset requires explicit user confirmation; nothing written.", hid, current, null, null);

        // 4. Snapshot must be durable before any write.
        string? snapshotLocation = null;
        if (options.TakeSnapshot)
        {
            var values = new List<SnapshotValue> { new(feature, code, current, max) };
            foreach (var other in WritableFeatures.All.Where(f => f != feature))
            {
                var otherCode = WritableFeatures.GetCode(other);
                var otherListed = caps.FindFeature(otherCode);
                if (otherListed is null) continue;
                var otherDiscrete = WritableFeatures.IsDiscrete(other);
                var hasValues = otherListed.Values is { Count: > 0 };
                if (otherDiscrete != hasValues) continue;
                uint otherCurrent, otherMax = 0;
                if (otherDiscrete
                        ? TryReadDiscrete(handle, otherCode, ct, out otherCurrent, out _)
                        : TryReadContinuous(handle, otherCode, ct, out otherCurrent, out otherMax, out _))
                {
                    values.Add(new SnapshotValue(other, otherCode, otherCurrent, otherMax));
                }
            }
            var snapshot = new MonitorSnapshot
            {
                Id = Guid.NewGuid(), TakenAtUtc = _time.GetUtcNow(), HardwareId = hid, DeviceId = device.Identity.DeviceId,
                GdiDeviceName = device.Display.GdiDeviceName, Description = device.Identity.PhysicalDescription, Values = values,
            };
            try
            {
                // Runs on a thread-pool thread (see SetFeatureAsync), so blocking here cannot deadlock a UI context.
                snapshotLocation = _snapshots.SaveAsync(snapshot, ct).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log.LogError(ex, "Snapshot could not be saved; write aborted");
                return reject(WriteRejection.SnapshotFailed, $"Snapshot failed ({ex.GetType().Name}: {ex.Message}); nothing written.", hid, current, reportedMax, null);
            }
        }

        // 5. The write.
        ct.ThrowIfCancellationRequested();
        _log.LogWarning("WRITING {Feature} (VCP 0x{Code:X2}) {From} -> {To} on {Monitor}", feature, code, current, value, hid);
        var writeError = _write.SetVcpFeature(handle, code, value);
        if (writeError is not null)
        {
            // The command was refused or lost. Never retry it (a repeated write to a monitor that is NACKing can wedge its
            // DDC/CI engine); instead take ONE read-only look at what the monitor reports now, so the caller can say the
            // setting was left as it was, or that this is unknown.
            var kind = writeError.IsDeviceBusFailure ? WriteFailureKind.DeviceBus : WriteFailureKind.Other;
            uint? now = null;
            try
            {
                var ok = discrete
                    ? TryReadDiscrete(handle, code, ct, out var seen, out _)
                    : TryReadContinuous(handle, code, ct, out seen, out _, out _);
                if (ok) now = seen;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _log.LogWarning(ex, "Reading {Feature} after a failed write also failed", feature); }
            _log.LogError("Write of {Feature} failed ({Kind}); value afterwards: {Now}", feature, kind, now?.ToString() ?? "unreadable");
            return result(FeatureWriteStatus.WriteFailed, $"Write failed: {writeError}", WriteRejection.None, hid, current, reportedMax, null, writeError, snapshotLocation)
                with { FailureKind = kind, ValueAfterFailure = now };
        }

        // 6. Verify by reading the value back.
        var delay = feature == WritableFeature.InputSource ? _options.InputVerifyDelay : _options.VerifyDelay;
        if (delay > TimeSpan.Zero) ct.WaitHandle.WaitOne(delay);
        var readOk = discrete
            ? TryReadDiscrete(handle, code, ct, out var after, out var verifyProblem)
            : TryReadContinuous(handle, code, ct, out after, out _, out verifyProblem);
        if (readOk)
        {
            return after == value
                ? result(FeatureWriteStatus.Applied, $"{feature} changed from {current} to {after}.", WriteRejection.None, hid, current, reportedMax, after, null, snapshotLocation)
                : result(FeatureWriteStatus.AppliedUnverified, $"Write accepted but read-back is {after}, expected {value}.", WriteRejection.None, hid, current, reportedMax, after, null, snapshotLocation);
        }
        return result(FeatureWriteStatus.AppliedUnverified, $"Write accepted but read-back failed: {verifyProblem.Message}", WriteRejection.None,
            hid, current, reportedMax, null, verifyProblem.Error, snapshotLocation);
    }

    /// <summary>Reads a discrete feature. The value lives in the low byte; the monitor's maximum is not meaningful.</summary>
    private bool TryReadDiscrete(nint handle, byte code, CancellationToken ct, out uint current, out (string Message, HardwareError? Error) problem)
    {
        current = 0;
        problem = ("not attempted", null);
        for (var attempt = 1; attempt <= Math.Max(1, _diag.ReadAttempts); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var r = _read.GetVcpFeature(handle, code);
            if (r.TryGetValue(out var reply, out var error))
            {
                current = reply.Current & 0xFF;
                return true;
            }
            problem = (error!.ToString(), error);
            _log.LogWarning("VCP 0x{Code:X2} read attempt {Attempt} failed: {Error}", code, attempt, error);
            Pause(ct);
        }
        return false;
    }

    private MonitorCapabilities? FetchCapabilities(nint handle, CancellationToken ct, out HardwareError? error)
    {
        error = null;
        for (var attempt = 1; attempt <= Math.Max(1, _diag.CapabilitiesAttempts); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var r = _read.GetCapabilitiesString(handle);
            if (r.TryGetValue(out var raw, out error)) return CapabilitiesParser.Parse(raw);
            _log.LogWarning("Capabilities attempt {Attempt} failed: {Error}", attempt, error);
            Pause(ct);
        }
        return null;
    }

    private bool TryReadContinuous(nint handle, byte code, CancellationToken ct, out uint current, out uint max, out (string Message, HardwareError? Error) problem)
    {
        current = max = 0;
        problem = ("not attempted", null);
        for (var attempt = 1; attempt <= Math.Max(1, _diag.ReadAttempts); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var r = _read.GetVcpFeature(handle, code);
            if (r.TryGetValue(out var reply, out var error))
            {
                VcpInterpreter.Interpret(code, VcpFeatureKind.Continuous, reply.Current, reply.Maximum, reply.NativeType, out var bad);
                if (bad is not null) { problem = (bad, null); return false; }
                current = reply.Current;
                max = reply.Maximum;
                return true;
            }
            problem = (error!.ToString(), error);
            _log.LogWarning("VCP 0x{Code:X2} read attempt {Attempt} failed: {Error}", code, attempt, error);
            Pause(ct);
        }
        return false;
    }

    private void Pause(CancellationToken ct)
    {
        if (_diag.RetryDelay > TimeSpan.Zero) ct.WaitHandle.WaitOne(_diag.RetryDelay);
    }

    private static bool Matches(MonitorSelector s, MonitorDevice d) =>
        (s.Index is null || s.Index == d.Index) &&
        (s.HardwareId is null || string.Equals(s.HardwareId, d.Identity.HardwareId, StringComparison.OrdinalIgnoreCase)) &&
        (s.GdiDeviceName is null || string.Equals(s.GdiDeviceName, d.Display.GdiDeviceName, StringComparison.OrdinalIgnoreCase)) &&
        (s.DeviceId is null || string.Equals(s.DeviceId, d.Identity.DeviceId, StringComparison.OrdinalIgnoreCase));

    private static bool SameMonitor(MonitorDevice a, MonitorDevice b) =>
        a.Index == b.Index &&
        string.Equals(a.Identity.HardwareId, b.Identity.HardwareId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Identity.DeviceId, b.Identity.DeviceId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Display.GdiDeviceName, b.Display.GdiDeviceName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Visits every physical monitor in discovery order. Each set of native handles is disposed exactly once,
    /// before moving on. The visitor returns true to stop. Returns an enumeration error, if any.
    /// </summary>
    private HardwareError? Walk(IReadOnlyList<DisplayAdapterInfo> windowsDisplays, CancellationToken ct, Func<MonitorDevice, PhysicalMonitorRef, bool> visitor)
    {
        if (!_read.EnumerateDisplayMonitors().TryGetValue(out var entries, out var enumError)) return enumError;
        var index = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!_read.GetPhysicalMonitors(entry.Handle).TryGetValue(out var set, out var setError))
            {
                _log.LogWarning("Physical monitors unavailable for {Display}: {Error}", entry.GdiDeviceName, setError);
                continue;
            }
            try
            {
                var monitors = set.Monitors;
                foreach (var pm in monitors)
                {
                    var device = MonitorDiagnosticService.BuildDevice(entry, pm, monitors.Count, index++, windowsDisplays);
                    if (visitor(device, pm)) return null;
                }
            }
            finally
            {
                set.Dispose();
                if (set.DestroyError is { } destroyError)
                    _log.LogError("Releasing physical monitor handles failed: {Error}", destroyError);
            }
        }
        return null;
    }
}
