namespace OpenPEData.Online;

/// <summary>Base class of the errors a connection to a CPU reports. <see cref="OpenPEDataException.Path"/> is the host;
/// the original error, if any, is the InnerException.</summary>
public class PlcConnectionException(string message, string? host = null, Exception? inner = null)
    : OpenPEDataException(message, host, inner);

/// <summary>The CPU refused the login: wrong password or user, or the access level does not allow the request.</summary>
public sealed class PlcAccessDeniedException(string message, string? host = null, Exception? inner = null)
    : PlcConnectionException(message, host, inner);

/// <summary>The request changes the CPU and was not allowed in the options of the connection, or the library refuses it
/// for this CPU (e.g. writing to a fail-safe CPU).</summary>
public sealed class PlcOperationNotAllowedException(string message, string? host = null, Exception? inner = null)
    : PlcConnectionException(message, host, inner);

/// <summary>The CPU or the protocol does not offer the request (e.g. a function an S7-300 does not have).</summary>
public sealed class PlcOperationNotSupportedException(string message, string? host = null, Exception? inner = null)
    : PlcConnectionException(message, host, inner);
