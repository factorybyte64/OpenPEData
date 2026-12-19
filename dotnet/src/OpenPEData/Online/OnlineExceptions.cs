namespace OpenPEData.Online;

/// <summary>Base class of the errors <see cref="S7CommPlusConnection"/> reports. <see cref="OpenPEDataException.Path"/> is the host;
/// the original error, if any, is the InnerException.</summary>
public class PlcConnectionException(string message, string? host = null, Exception? inner = null)
    : OpenPEDataException(message, host, inner);

/// <summary>The CPU refused the login: wrong password or user, or the access level does not allow the request.</summary>
public sealed class PlcAccessDeniedException(string message, string? host = null, Exception? inner = null)
    : PlcConnectionException(message, host, inner);

/// <summary>The request changes the CPU and was not allowed in <see cref="S7CommPlusOptions"/>, or the library refuses it for
/// this CPU (e.g. writing to a fail-safe CPU).</summary>
public sealed class PlcOperationNotAllowedException(string message, string? host = null, Exception? inner = null)
    : PlcConnectionException(message, host, inner);
