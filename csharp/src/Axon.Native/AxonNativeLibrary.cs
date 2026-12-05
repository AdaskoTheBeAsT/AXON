using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AdaskoTheBeAsT.Interop.Unmanaged;

namespace Axon.Native;

#pragma warning disable S6640
/// <summary>
/// High-performance cross-platform managed bridge to the AXON x86-64 assembly SIMD library
/// (<c>axon_asm.dll</c> on Windows, <c>libaxon_asm.so</c> on Linux glibc and musl/Alpine),
/// built on top of <c>AdaskoTheBeAsT.Interop.Unmanaged</c> (<see cref="UnmanagedLibrary"/>,
/// <see cref="PinnedLibraryCache{TKey, THandles}"/>, <see cref="UnmanagedScratchBuffer"/>,
/// and <see cref="NativeExecutionGuard"/>).
/// </summary>
public sealed unsafe class AxonNativeLibrary : IDisposable
{
    private const string WindowsLibraryName = "axon_asm.dll";
    private const string LinuxLibraryName = "libaxon_asm.so";
    private const int DefaultScratchBytes = 64 * 1024;

    private static readonly PinnedLibraryCache<string, AxonNativeHandles> _pinnedCache =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly AxonNativeHandles _handles;
    private readonly UnmanagedScratchBuffer _scratchBuffer;
    private bool _disposed;

    private AxonNativeLibrary(
        AxonNativeHandles handles,
        AxonCpuCapabilities activeFlags,
        int scratchBufferBytes)
    {
        _handles = handles;
        ActiveCapabilityFlags = activeFlags;
        _scratchBuffer = new UnmanagedScratchBuffer(scratchBufferBytes, zeroMemory: false);
    }

    /// <summary>
    /// Gets the number of process-pinned native module instances currently cached.
    /// </summary>
    public static int CachedLibraryCount => _pinnedCache.Count;

    /// <summary>
    /// Gets hardware CPU vendor, brand string, capability flags, and best ISA tier detected via native <c>CPUID</c>.
    /// </summary>
    public AxonCpuInfo CpuInfo => _handles.CpuInfo;

    /// <summary>
    /// Gets the mapped Windows PE base address of the loaded <c>axon_asm.dll</c> module (<c>0</c> on Linux/macOS).
    /// </summary>
    public nint ModuleBaseAddress => _handles.BaseAddress;

    /// <summary>
    /// Gets the full loaded filesystem path of the native library.
    /// </summary>
    public string LoadedFilePath => _handles.LoadedFilePath;

    /// <summary>
    /// Gets the packed semantic version returned by <c>axon_asm_version</c> (<c>0x00020000</c> for v2.0.0).
    /// </summary>
    public uint NativeVersion => _handles.NativeVersion;

    /// <summary>
    /// Gets or sets the capability bitmask passed to native kernels when callers omit an override.
    /// Defaults to <see cref="AxonCpuCapabilities.Auto"/>.
    /// </summary>
    public AxonCpuCapabilities ActiveCapabilityFlags { get; set; }

    /// <summary>
    /// Gets the effective <see cref="AxonIsaTier"/> currently active for <see cref="ActiveCapabilityFlags"/>.
    /// </summary>
    public AxonIsaTier ActiveIsaTier => SelectIsaTier(ActiveCapabilityFlags);

    /// <summary>
    /// Loads (or retrieves from <see cref="PinnedLibraryCache{TKey, THandles}"/>) the AXON x86-64 assembly library.
    /// </summary>
    /// <param name="libraryPath">Optional explicit path to <c>axon_asm.dll</c> / <c>libaxon_asm.so</c>; probes app base directory and repo build folders if omitted.</param>
    /// <param name="capabilityFlags">Optional capability restriction mask (defaults to <see cref="AxonCpuCapabilities.Auto"/>).</param>
    /// <param name="scratchBufferBytes">Size in bytes of the reusable <see cref="UnmanagedScratchBuffer"/>.</param>
    /// <returns>An <see cref="AxonNativeLibrary"/> instance ready for SIMD kernel calls.</returns>
    public static AxonNativeLibrary Load(
        string? libraryPath = null,
        AxonCpuCapabilities capabilityFlags = AxonCpuCapabilities.Auto,
        int scratchBufferBytes = DefaultScratchBytes)
    {
        var resolvedPath = ResolveLibraryPath(libraryPath);
        var handles = _pinnedCache.GetOrLoad(resolvedPath, static path => new AxonNativeHandles(path));
        return new AxonNativeLibrary(handles, capabilityFlags, scratchBufferBytes);
    }

    /// <summary>
    /// Resolves which <see cref="AxonIsaTier"/> the native assembly dispatcher will execute for <paramref name="requestedFlags"/>.
    /// </summary>
    /// <param name="requestedFlags">Requested CPU capability mask.</param>
    /// <returns>The effective hardware-intersected ISA tier.</returns>
    public AxonIsaTier SelectIsaTier(AxonCpuCapabilities requestedFlags)
    {
        ThrowIfDisposed();
        return (AxonIsaTier)_handles.SelectTier((ulong)requestedFlags);
    }

    /// <summary>
    /// Re-runs the native <c>CPUID</c> + <c>XGETBV</c> probe inside <see cref="NativeExecutionGuard"/>.
    /// </summary>
    /// <returns>Detected processor vendor, brand string, capabilities, and best ISA tier.</returns>
    public AxonCpuInfo DetectCpu()
    {
        ThrowIfDisposed();
        using (NativeExecutionGuard.EnterScope())
        {
            AxonCpuInfoNative nativeInfo;
            _handles.DetectCpu(&nativeInfo);
            return nativeInfo.ToManaged();
        }
    }

    /// <summary>
    /// Finds the byte offset of the next <c>'\n'</c> in <paramref name="utf8"/> using SSE4.2 / AVX2 / AVX-512BW.
    /// </summary>
    /// <param name="utf8">UTF-8 input bytes to scan.</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns>Zero-based byte offset of the newline, or <c>utf8.Length</c> if absent.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int FindLineEnd(ReadOnlySpan<byte> utf8, AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (utf8.IsEmpty)
        {
            return 0;
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        fixed (byte* ptr = &MemoryMarshal.GetReference(utf8))
        {
            return (int)_handles.FindLineEnd(ptr, (nuint)utf8.Length, flags);
        }
    }

    /// <summary>
    /// Checks whether <paramref name="utf8"/> contains <paramref name="delimiter"/>, quotes, backslashes, or control chars.
    /// </summary>
    /// <param name="utf8">UTF-8 input bytes to inspect.</param>
    /// <param name="delimiter">Field delimiter byte (default <c>'|'</c>).</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns><see langword="true"/> if escaping or quoting is needed; otherwise <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool NeedsEscape(ReadOnlySpan<byte> utf8, byte delimiter = (byte)'|', AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (utf8.IsEmpty)
        {
            return false;
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        fixed (byte* ptr = &MemoryMarshal.GetReference(utf8))
        {
            return _handles.NeedsEscape(ptr, (nuint)utf8.Length, delimiter, flags) != 0;
        }
    }

    /// <summary>
    /// Fused SIMD/LUT validate-and-copy: copies <paramref name="source"/> into <paramref name="destination"/>
    /// in a single pass when clean, returning the byte count written or <c>-1</c> if escaping is required.
    /// </summary>
    /// <param name="source">UTF-8 input bytes.</param>
    /// <param name="delimiter">Field delimiter byte.</param>
    /// <param name="destination">Destination buffer (must be at least <c>source.Length</c> bytes).</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns>Number of bytes written when clean, or <c>-1</c> when escaping is required.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CopyIfClean(
        ReadOnlySpan<byte> source,
        byte delimiter,
        Span<byte> destination,
        AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (source.IsEmpty)
        {
            return 0;
        }

        if (destination.Length < source.Length)
        {
            throw new ArgumentException("Destination span must be at least as large as source.", nameof(destination));
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        fixed (byte* srcPtr = &MemoryMarshal.GetReference(source))
        {
            fixed (byte* dstPtr = &MemoryMarshal.GetReference(destination))
            {
                var res = _handles.CopyIfClean(srcPtr, (nuint)source.Length, delimiter, dstPtr, flags);
                return res == nuint.MaxValue ? -1 : (int)res;
            }
        }
    }

    /// <summary>
    /// Finds the earliest offset of <paramref name="delimiter"/>, <c>'"'</c>, <c>'\\'</c>, or <c>'\n'</c>.
    /// </summary>
    /// <param name="utf8">UTF-8 input bytes to scan.</param>
    /// <param name="delimiter">Field delimiter byte (default <c>'|'</c>).</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns>Zero-based offset of the first delimiter or special character, or <c>utf8.Length</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int FindDelimiterOrSpecial(ReadOnlySpan<byte> utf8, byte delimiter = (byte)'|', AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (utf8.IsEmpty)
        {
            return 0;
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        fixed (byte* ptr = &MemoryMarshal.GetReference(utf8))
        {
            return (int)_handles.FindDelimOrSpecial(ptr, (nuint)utf8.Length, delimiter, flags);
        }
    }

    /// <summary>
    /// Extracts all delimiter byte offsets using SIMD + BMI1 <c>tzcnt</c>/<c>blsr</c> and reports whether quotes or escapes appeared.
    /// </summary>
    /// <param name="utf8">UTF-8 input bytes to index.</param>
    /// <param name="delimiter">Field delimiter byte.</param>
    /// <param name="destinationOffsets">Destination span receiving delimiter byte offsets.</param>
    /// <param name="hasSpecialCharacters">Receives <see langword="true"/> if any quote or backslash appeared.</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns>Total delimiter count found across <paramref name="utf8"/>.</returns>
    public int IndexRowDelimiters(
        ReadOnlySpan<byte> utf8,
        byte delimiter,
        Span<uint> destinationOffsets,
        out bool hasSpecialCharacters,
        AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (utf8.IsEmpty)
        {
            hasSpecialCharacters = false;
            return 0;
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        var hasSpec = 0;
        fixed (byte* ptr = &MemoryMarshal.GetReference(utf8))
        {
            fixed (uint* outPtr = &MemoryMarshal.GetReference(destinationOffsets))
            {
                var count = (int)_handles.IndexRowDelims(
                    ptr,
                    (nuint)utf8.Length,
                    delimiter,
                    outPtr,
                    (nuint)destinationOffsets.Length,
                    &hasSpec,
                    flags);
                hasSpecialCharacters = hasSpec != 0;
                return count;
            }
        }
    }

    /// <summary>
    /// Single-pass SIMD structural indexer emitting byte offsets of BOTH <paramref name="delimiter"/> and <c>'\n'</c>.
    /// </summary>
    /// <param name="utf8">UTF-8 input bytes to index.</param>
    /// <param name="delimiter">Field delimiter byte.</param>
    /// <param name="destinationOffsets">Destination span receiving delimiter and newline byte offsets.</param>
    /// <param name="hasSpecialCharacters">Receives <see langword="true"/> if any quote or backslash appeared.</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns>Total count of delimiter and newline offsets found across <paramref name="utf8"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int IndexFields(
        ReadOnlySpan<byte> utf8,
        byte delimiter,
        Span<uint> destinationOffsets,
        out bool hasSpecialCharacters,
        AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (utf8.IsEmpty)
        {
            hasSpecialCharacters = false;
            return 0;
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        var hasSpec = 0;
        fixed (byte* ptr = &MemoryMarshal.GetReference(utf8))
        {
            fixed (uint* outPtr = &MemoryMarshal.GetReference(destinationOffsets))
            {
                var count = (int)_handles.IndexFields(
                    ptr,
                    (nuint)utf8.Length,
                    delimiter,
                    outPtr,
                    (nuint)destinationOffsets.Length,
                    &hasSpec,
                    flags);
                hasSpecialCharacters = hasSpec != 0;
                return count;
            }
        }
    }

    /// <summary>
    /// Indexes delimiter offsets into this instance's reusable <see cref="UnmanagedScratchBuffer"/> (zero managed heap allocation),
    /// copying the resulting offsets into <paramref name="destinationOffsets"/>.
    /// </summary>
    /// <param name="utf8">UTF-8 input bytes to index.</param>
    /// <param name="delimiter">Field delimiter byte.</param>
    /// <param name="destinationOffsets">Destination span receiving delimiter byte offsets.</param>
    /// <param name="hasSpecialCharacters">Receives <see langword="true"/> if any quote or backslash appeared.</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns>Total delimiter count found across <paramref name="utf8"/>.</returns>
    public int IndexRowDelimitersViaScratch(
        ReadOnlySpan<byte> utf8,
        byte delimiter,
        Span<uint> destinationOffsets,
        out bool hasSpecialCharacters,
        AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (utf8.IsEmpty)
        {
            hasSpecialCharacters = false;
            return 0;
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        var hasSpec = 0;
        using var lease = _scratchBuffer.AcquirePointerLease();
        var maxScratchOffsets = lease.ByteLength / sizeof(uint);
        var scratchPtr = (uint*)lease.Pointer;

        fixed (byte* ptr = &MemoryMarshal.GetReference(utf8))
        {
            var count = (int)_handles.IndexRowDelims(
                ptr,
                (nuint)utf8.Length,
                delimiter,
                scratchPtr,
                (nuint)maxScratchOffsets,
                &hasSpec,
                flags);
            hasSpecialCharacters = hasSpec != 0;
            var toCopy = Math.Min(Math.Min(count, maxScratchOffsets), destinationOffsets.Length);
            if (toCopy > 0)
            {
                new ReadOnlySpan<uint>(scratchPtr, toCopy).CopyTo(destinationOffsets);
            }

            return count;
        }
    }

    /// <summary>
    /// Counts newline-terminated rows in <paramref name="utf8"/> using SIMD + hardware <c>POPCNT</c>.
    /// </summary>
    /// <param name="utf8">UTF-8 input bytes to scan.</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns>Number of <c>'\n'</c> bytes counted.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CountRows(ReadOnlySpan<byte> utf8, AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (utf8.IsEmpty)
        {
            return 0;
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        fixed (byte* ptr = &MemoryMarshal.GetReference(utf8))
        {
            return (int)_handles.CountRows(ptr, (nuint)utf8.Length, flags);
        }
    }

    /// <summary>
    /// Parses a signed 64-bit integer from ASCII UTF-8 bytes via the x86-64 assembly parser (overflow-checked).
    /// </summary>
    /// <param name="utf8">ASCII integer bytes.</param>
    /// <param name="value">Receives the parsed integer value on success.</param>
    /// <returns><see langword="true"/> when parsing succeeds; otherwise <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryParseInt64(ReadOnlySpan<byte> utf8, out long value)
    {
        ThrowIfDisposed();
        if (utf8.IsEmpty)
        {
            value = 0;
            return false;
        }

        long parsed = 0;
        fixed (byte* ptr = &MemoryMarshal.GetReference(utf8))
        {
            var ok = _handles.ParseInt64(ptr, (nuint)utf8.Length, &parsed);
            value = parsed;
            return ok != 0;
        }
    }

    /// <summary>
    /// Formats a signed 64-bit integer into UTF-8 ASCII bytes using the zero-division 2-digit assembly kernel.
    /// </summary>
    /// <param name="value">Signed 64-bit integer value to format.</param>
    /// <param name="destination">Output buffer of at least 24 bytes.</param>
    /// <returns>Number of ASCII bytes written into <paramref name="destination"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int FormatInt64(long value, Span<byte> destination)
    {
        ThrowIfDisposed();
        if (destination.Length < 24)
        {
            throw new ArgumentException("Destination span must be at least 24 bytes.", nameof(destination));
        }

        fixed (byte* ptr = &MemoryMarshal.GetReference(destination))
        {
            return (int)_handles.FormatInt64(value, ptr);
        }
    }

    /// <summary>
    /// Encodes a column of signed 64-bit integers using AXON Binary v3 Delta + ZigZag + LEB128 VarInt encoding.
    /// </summary>
    /// <param name="values">Source column values.</param>
    /// <param name="destination">Output byte span.</param>
    /// <returns>Number of bytes written, or <c>0</c> if <paramref name="destination"/> is too small.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int EncodeDeltaVarInt64(ReadOnlySpan<long> values, Span<byte> destination)
    {
        ThrowIfDisposed();
        if (values.IsEmpty)
        {
            return 0;
        }

        fixed (long* inPtr = &MemoryMarshal.GetReference(values))
        {
            fixed (byte* outPtr = &MemoryMarshal.GetReference(destination))
            {
                return (int)_handles.ZigZagDeltaEncodeInt64(
                    inPtr,
                    (nuint)values.Length,
                    outPtr,
                    (nuint)destination.Length);
            }
        }
    }

    /// <summary>
    /// Decodes an AXON Binary v3 columnar Delta + ZigZag + LEB128 VarInt byte stream into <paramref name="destination"/>.
    /// </summary>
    /// <param name="encoded">Encoded Binary v3 VarInt bytes.</param>
    /// <param name="destination">Destination span receiving decoded signed 64-bit integers.</param>
    /// <returns>Number of bytes consumed from <paramref name="encoded"/>, or <c>0</c> on truncated input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DecodeDeltaVarInt64(ReadOnlySpan<byte> encoded, Span<long> destination)
    {
        ThrowIfDisposed();
        if (destination.IsEmpty)
        {
            return 0;
        }

        fixed (byte* inPtr = &MemoryMarshal.GetReference(encoded))
        {
            fixed (long* outPtr = &MemoryMarshal.GetReference(destination))
            {
                return (int)_handles.ZigZagDeltaDecodeInt64(
                    inPtr,
                    (nuint)encoded.Length,
                    outPtr,
                    (nuint)destination.Length);
            }
        }
    }

    /// <summary>
    /// Encodes a column of signed 32-bit integers using AXON Binary v3 Delta + ZigZag + LEB128 VarInt encoding
    /// (exact wire match for C# <c>Int32ColumnCodec</c>).
    /// </summary>
    /// <param name="values">Source 32-bit integer column values.</param>
    /// <param name="destination">Output byte span.</param>
    /// <returns>Number of bytes written, or <c>0</c> if <paramref name="destination"/> is too small.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int EncodeDeltaVarInt32(ReadOnlySpan<int> values, Span<byte> destination)
    {
        ThrowIfDisposed();
        if (values.IsEmpty)
        {
            return 0;
        }

        fixed (int* inPtr = &MemoryMarshal.GetReference(values))
        {
            fixed (byte* outPtr = &MemoryMarshal.GetReference(destination))
            {
                return (int)_handles.ZigZagDeltaEncodeInt32(
                    inPtr,
                    (nuint)values.Length,
                    outPtr,
                    (nuint)destination.Length);
            }
        }
    }

    /// <summary>
    /// Decodes an AXON Binary v3 columnar Int32 Delta + ZigZag + LEB128 VarInt byte stream into <paramref name="destination"/>.
    /// </summary>
    /// <param name="encoded">Encoded Binary v3 VarInt bytes.</param>
    /// <param name="destination">Destination span receiving decoded signed 32-bit integers.</param>
    /// <returns>Number of bytes consumed from <paramref name="encoded"/>, or <c>0</c> on truncated input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DecodeDeltaVarInt32(ReadOnlySpan<byte> encoded, Span<int> destination)
    {
        ThrowIfDisposed();
        if (destination.IsEmpty)
        {
            return 0;
        }

        fixed (byte* inPtr = &MemoryMarshal.GetReference(encoded))
        {
            fixed (int* outPtr = &MemoryMarshal.GetReference(destination))
            {
                return (int)_handles.ZigZagDeltaDecodeInt32(
                    inPtr,
                    (nuint)encoded.Length,
                    outPtr,
                    (nuint)destination.Length);
            }
        }
    }

    /// <summary>
    /// Bit-packs a byte-per-boolean column into LSB-first AXON Binary v3 packed bits using AVX2 / SSE2 <c>pmovmskb</c>.
    /// </summary>
    /// <param name="values">Boolean values (each byte <c>0</c> or non-zero).</param>
    /// <param name="destinationBits">Destination byte span of length at least <c>(values.Length + 7) / 8</c>.</param>
    /// <param name="overrideFlags">Optional ISA capability override for this call.</param>
    /// <returns>Number of packed bytes written.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int PackBooleans(
        ReadOnlySpan<byte> values,
        Span<byte> destinationBits,
        AxonCpuCapabilities? overrideFlags = null)
    {
        ThrowIfDisposed();
        if (values.IsEmpty)
        {
            return 0;
        }

        var requiredBytes = (values.Length + 7) >> 3;
        if (destinationBits.Length < requiredBytes)
        {
            throw new ArgumentException("Destination span is too small for packed booleans.", nameof(destinationBits));
        }

        var flags = (ulong)(overrideFlags ?? ActiveCapabilityFlags);
        fixed (byte* inPtr = &MemoryMarshal.GetReference(values))
        {
            fixed (byte* outPtr = &MemoryMarshal.GetReference(destinationBits))
            {
                return (int)_handles.PackBools(inPtr, (nuint)values.Length, outPtr, flags);
            }
        }
    }

    /// <summary>
    /// Unpacks an LSB-first AXON Binary v3 bit-packed boolean column into <paramref name="destination"/> (<c>0</c> or <c>1</c> per byte).
    /// </summary>
    /// <param name="packedBits">Bit-packed source bytes.</param>
    /// <param name="destination">Destination byte span whose length is the boolean count to unpack.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void UnpackBooleans(ReadOnlySpan<byte> packedBits, Span<byte> destination)
    {
        ThrowIfDisposed();
        if (destination.IsEmpty)
        {
            return;
        }

        var requiredBytes = (destination.Length + 7) >> 3;
        if (packedBits.Length < requiredBytes)
        {
            throw new ArgumentException("Source span is too small for requested boolean count.", nameof(packedBits));
        }

        fixed (byte* inPtr = &MemoryMarshal.GetReference(packedBits))
        {
            fixed (byte* outPtr = &MemoryMarshal.GetReference(destination))
            {
                _handles.UnpackBools(inPtr, (nuint)destination.Length, outPtr);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scratchBuffer.Dispose();
    }

    private static string ResolveLibraryPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        var envOverride = Environment.GetEnvironmentVariable("AXON_NATIVE_LIB");
        if (!string.IsNullOrWhiteSpace(envOverride) && File.Exists(envOverride))
        {
            return Path.GetFullPath(envOverride);
        }

        var isWindows = OperatingSystem.IsWindows();
        var defaultFileName = isWindows ? WindowsLibraryName : LinuxLibraryName;
        var isMusl = !isWindows && File.Exists("/lib/ld-musl-x86_64.so.1");

        var localCandidate = Path.Combine(AppContext.BaseDirectory, defaultFileName);
        if (File.Exists(localCandidate))
        {
            return Path.GetFullPath(localCandidate);
        }

        var ridName = GetRuntimeIdentifier(isWindows, isMusl);
        var ridCandidate = Path.Combine(AppContext.BaseDirectory, "runtimes", ridName, "native", defaultFileName);
        if (File.Exists(ridCandidate))
        {
            return Path.GetFullPath(ridCandidate);
        }

        var repoSubdirs = GetRepoBuildSubdirectories(isWindows, isMusl);

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 14 && dir is not null; i++)
        {
            foreach (var sub in repoSubdirs)
            {
                var repoCandidate = Path.Combine(dir.FullName, "assembler", sub, defaultFileName);
                if (File.Exists(repoCandidate))
                {
                    return Path.GetFullPath(repoCandidate);
                }
            }

            dir = dir.Parent;
        }

        return defaultFileName;
    }

    private static string GetRuntimeIdentifier(bool isWindows, bool isMusl)
    {
        if (isWindows)
        {
            return "win-x64";
        }

        return isMusl ? "linux-musl-x64" : "linux-x64";
    }

    private static string[] GetRepoBuildSubdirectories(bool isWindows, bool isMusl)
    {
        if (isWindows)
        {
            return ["build"];
        }

        if (isMusl)
        {
            return ["build-alpine", "build-linux", "build"];
        }

        return ["build-ubuntu", "build-debian", "build-linux", "build"];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
#pragma warning restore S6640
