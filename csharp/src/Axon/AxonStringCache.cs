using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Axon;

/// <summary>
/// Per-block direct-mapped pooled string deduplication cache that avoids allocating duplicate
/// strings for low-cardinality columns without polluting the global intern pool.
/// </summary>
public sealed class AxonStringCache : IDisposable
{
    private const int SlotCount = 64;
    private const int SlotMask = SlotCount - 1;

    private string?[] _slots;

    /// <summary>
    /// Initializes a new instance of the <see cref="AxonStringCache"/> class.
    /// </summary>
    public AxonStringCache()
    {
        _slots = ArrayPool<string?>.Shared.Rent(SlotCount);
        Array.Clear(_slots, 0, SlotCount);
    }

    /// <summary>
    /// Clears all cached entries so the instance can be reused for a new block.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear()
    {
        if (_slots.Length > 0)
        {
            Array.Clear(_slots, 0, SlotCount);
        }
    }

    /// <summary>
    /// Returns a cached <see cref="string"/> matching <paramref name="span"/>, or allocates and caches a new one.
    /// </summary>
    /// <param name="span">The decoded UTF-16 character span.</param>
    /// <returns>A string equal to <paramref name="span"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public string GetOrAdd(ReadOnlySpan<char> span)
    {
        var len = span.Length;
        if (len == 0)
        {
            return string.Empty;
        }

        if (len > 128)
        {
            return span.ToString();
        }

        ref var first = ref MemoryMarshal.GetReference(span);
        var hash = (len * 31) ^ first ^ (Unsafe.Add(ref first, len - 1) << 3) ^ (Unsafe.Add(ref first, len >> 1) << 5);
        var slot = hash & SlotMask;

        ref var entry = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_slots), slot);
        var existing = entry;
        if (existing is not null && existing.Length == len && span.SequenceEqual(existing.AsSpan()))
        {
            return existing;
        }

        var created = new string(span);
        entry = created;
        return created;
    }

    /// <summary>
    /// Returns a cached <see cref="string"/> matching the UTF-8 <paramref name="utf8"/> span,
    /// or decodes and caches a new one.
    /// </summary>
    /// <param name="utf8">The UTF-8 encoded byte span.</param>
    /// <returns>The decoded string.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public string GetOrAddUtf8(ReadOnlySpan<byte> utf8)
    {
        var len = utf8.Length;
        if (len == 0)
        {
            return string.Empty;
        }

        if (len > 128)
        {
            return Encoding.UTF8.GetString(utf8);
        }

        ref var first = ref MemoryMarshal.GetReference(utf8);
        var hash = (len * 31) ^ first ^ (Unsafe.Add(ref first, len - 1) << 3) ^ (Unsafe.Add(ref first, len >> 1) << 5);
        var slot = hash & SlotMask;

        ref var entry = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_slots), slot);
        var existing = entry;
        if (existing is not null && AsciiEquals(existing, utf8))
        {
            return existing;
        }

        var created = Encoding.UTF8.GetString(utf8);
        entry = created;
        return created;
    }

    /// <summary>
    /// Clears and returns the backing slot array to <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    public void Dispose()
    {
        var slots = _slots;
        if (slots.Length > 0)
        {
            _slots = [];
            ArrayPool<string?>.Shared.Return(slots, clearArray: true);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AsciiEquals(string existing, ReadOnlySpan<byte> utf8)
    {
        if (existing.Length != utf8.Length)
        {
            return false;
        }

        ref var cRef = ref MemoryMarshal.GetReference(existing.AsSpan());
        ref var bRef = ref MemoryMarshal.GetReference(utf8);
        for (var i = 0; i < utf8.Length; i++)
        {
            var b = Unsafe.Add(ref bRef, i);
            if (b >= 0x80 || Unsafe.Add(ref cRef, i) != b)
            {
                return false;
            }
        }

        return true;
    }
}
