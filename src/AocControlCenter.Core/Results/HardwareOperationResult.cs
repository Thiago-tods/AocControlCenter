using System.ComponentModel;

namespace AocControlCenter.Core.Results;

/// <summary>Describes why a hardware or native operation failed.</summary>
/// <param name="Operation">Name of the native or logical operation that failed.</param>
/// <param name="Win32Code">Win32 last-error value, when one was available.</param>
/// <param name="Message">Human readable description.</param>
public sealed record HardwareError(string Operation, int? Win32Code, string Message)
{
    /// <summary>The Win32 code formatted as hexadecimal (for example <c>0xC0262582</c>), or <see langword="null"/>.</summary>
    public string? Win32CodeHex => Win32Code is int c ? $"0x{unchecked((uint)c):X8}" : null;

    /// <summary>
    /// True for the Windows display-driver DDC/CI bus errors 0xC0262580 to 0xC0262583 (I2C not supported, device missing,
    /// error transmitting data, error receiving data). They mean the monitor did not take part in the exchange, which is
    /// a property of the monitor and cable, not of the request: retrying the same write is not safe or useful.
    /// </summary>
    public bool IsDeviceBusFailure => Win32Code is int c && unchecked((uint)c) is >= 0xC0262580u and <= 0xC0262583u;

    /// <summary>Creates an error from a Win32 last-error value.</summary>
    public static HardwareError FromWin32(string operation, int code) =>
        new(operation, code, new Win32Exception(code).Message);

    /// <summary>Creates an error without a Win32 code.</summary>
    public static HardwareError Other(string operation, string message) => new(operation, null, message);

    /// <inheritdoc />
    public override string ToString() =>
        Win32Code is null ? $"{Operation}: {Message}" : $"{Operation}: {Message} ({Win32CodeHex})";
}

/// <summary>Outcome of an operation: either a value or a <see cref="HardwareError"/>. Never both.</summary>
/// <typeparam name="T">Type of the value on success.</typeparam>
public sealed class HardwareOperationResult<T>
{
    private readonly T? _value;
    private readonly HardwareError? _error;

    internal HardwareOperationResult(T value) { _value = value; IsSuccess = true; }

    internal HardwareOperationResult(HardwareError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _error = error;
    }

    /// <summary>True when the operation succeeded.</summary>
    public bool IsSuccess { get; }

    /// <summary>The value. Throws when the operation failed.</summary>
    public T Value => IsSuccess ? _value! : throw new InvalidOperationException($"Operation failed: {_error}");

    /// <summary>The error. Throws when the operation succeeded.</summary>
    public HardwareError Error => _error ?? throw new InvalidOperationException("Operation succeeded; there is no error.");

    /// <summary>Returns the value and error without throwing.</summary>
    public bool TryGetValue(out T value, out HardwareError? error)
    {
        value = _value!;
        error = _error;
        return IsSuccess;
    }
}

/// <summary>Factory for <see cref="HardwareOperationResult{T}"/>.</summary>
public static class HardwareOperationResult
{
    /// <summary>Creates a successful result.</summary>
    public static HardwareOperationResult<T> Success<T>(T value) => new(value);

    /// <summary>Creates a failed result.</summary>
    public static HardwareOperationResult<T> Failure<T>(HardwareError error) => new(error);
}
