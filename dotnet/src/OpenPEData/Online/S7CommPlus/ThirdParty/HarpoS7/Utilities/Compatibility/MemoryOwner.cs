// -----------------------------------------------------------------------------
// Not part of HarpoS7. Replaces the pooled buffer and span helpers that the HarpoS7
// sources took from CommunityToolkit.HighPerformance by .NET built-ins (ArrayPool).
// -----------------------------------------------------------------------------
using System.Buffers;
using System.Runtime.InteropServices;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Compatibility;

/// <summary>A zero-initialized buffer of a fixed length rented from <see cref="ArrayPool{T}.Shared"/>.</summary>
internal sealed class MemoryOwner<T> : IDisposable where T : struct
{
    private T[]? _array;

    private MemoryOwner(int length)
    {
        _array = ArrayPool<T>.Shared.Rent(length);
        Length = length;
        _array.AsSpan(0, length).Clear();
    }

    public static MemoryOwner<T> Allocate(int length) => new(length);

    public int Length { get; }

    public Memory<T> Memory => new(_array ?? throw new ObjectDisposedException(nameof(MemoryOwner<T>)), 0, Length);

    public Span<T> Span => new(_array ?? throw new ObjectDisposedException(nameof(MemoryOwner<T>)), 0, Length);

    public void Dispose()
    {
        var array = Interlocked.Exchange(ref _array, null);
        if (array is null) return;
        array.AsSpan(0, Length).Clear();
        ArrayPool<T>.Shared.Return(array);
    }
}

internal static class SpanByteExtensions
{
    public static Span<byte> AsBytes<T>(this Span<T> span) where T : struct => MemoryMarshal.AsBytes(span);

    public static ReadOnlySpan<byte> AsBytes<T>(this ReadOnlySpan<T> span) where T : struct => MemoryMarshal.AsBytes(span);
}
