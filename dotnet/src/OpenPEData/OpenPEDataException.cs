namespace OpenPEData;

/// <summary>Base class of the errors this library reports. The original error of the reader, if any, is the
/// InnerException.</summary>
public class OpenPEDataException : Exception
{
    /// <summary>The path that was opened.</summary>
    public string? Path { get; }

    public OpenPEDataException(string message, string? path = null, Exception? inner = null) : base(message, inner) => Path = path;
}
