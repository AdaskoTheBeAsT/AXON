using AdaskoTheBeAsT.Interop.Unmanaged;

namespace Axon.Native;

#pragma warning disable S6640
/// <summary>
/// Process-pinned native handle bundle holding the <see cref="SafeLibraryHandle"/> loaded via
/// <see cref="UnmanagedLibrary"/> and zero-overhead <c>delegate* unmanaged[Cdecl, SuppressGCTransition]</c> export pointers.
/// Supports both Windows (<c>axon_asm.dll</c>) and Linux (<c>libaxon_asm.so</c> on glibc and musl/Alpine).
/// </summary>
internal sealed unsafe class AxonNativeHandles : IDisposable
{
    private readonly SafeLibraryHandle _libraryHandle;
    private bool _disposed;

    public AxonNativeHandles(string libraryPath)
    {
        var flags = Path.IsPathRooted(libraryPath)
            ? LoadLibraryFlags.LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LoadLibraryFlags.LOAD_LIBRARY_SEARCH_SYSTEM32
            : LoadLibraryFlags.LOAD_LIBRARY_SEARCH_DEFAULT_DIRS;

        _libraryHandle = UnmanagedLibrary.LoadLibrary(libraryPath, flags);
        try
        {
            BaseAddress = OperatingSystem.IsWindows() ? UnmanagedLibrary.GetBaseAddress(_libraryHandle) : 0;
            LoadedFilePath = OperatingSystem.IsWindows() ? UnmanagedLibrary.GetLoadedFilePath(_libraryHandle) : libraryPath;

            DetectCpu = (delegate* unmanaged[Cdecl]<AxonCpuInfoNative*, void>)GetExport("axon_asm_detect_cpu");
            GetCapabilities = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong>)GetExport("axon_asm_get_capabilities");
            SelectTier = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, uint>)GetExport("axon_asm_select_tier");
            FindLineEnd = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong, nuint>)GetExport("axon_asm_find_line_end");
            NeedsEscape = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, ulong, int>)GetExport("axon_asm_needs_escape");
            CopyIfClean = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, byte*, ulong, nuint>)GetExport("axon_asm_copy_if_clean");
            FindDelimOrSpecial = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, ulong, nuint>)GetExport("axon_asm_find_delim_or_special");
            IndexRowDelims = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, uint*, nuint, int*, ulong, nuint>)GetExport("axon_asm_index_row_delims");
            IndexFields = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, uint*, nuint, int*, ulong, nuint>)GetExport("axon_asm_index_fields");
            CountRows = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong, nuint>)GetExport("axon_asm_count_rows");
            ParseInt64 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, long*, int>)GetExport("axon_asm_parse_i64");
            FormatInt64 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<long, byte*, nuint>)GetExport("axon_asm_format_i64");
            ZigZagDeltaEncodeInt64 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<long*, nuint, byte*, nuint, nuint>)GetExport("axon_asm_zigzag_delta_encode_i64");
            ZigZagDeltaDecodeInt64 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, long*, nuint, nuint>)GetExport("axon_asm_zigzag_delta_decode_i64");
            ZigZagDeltaEncodeInt32 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, byte*, nuint, nuint>)GetExport("axon_asm_zigzag_delta_encode_i32");
            ZigZagDeltaDecodeInt32 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, int*, nuint, nuint>)GetExport("axon_asm_zigzag_delta_decode_i32");
            PackBools = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, ulong, nuint>)GetExport("axon_asm_pack_bools");
            UnpackBools = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, void>)GetExport("axon_asm_unpack_bools");

            var versionDelegate = UnmanagedLibrary.GetUnmanagedFunction<AxonVersionDelegate>(_libraryHandle, "axon_asm_version")
                ?? throw new EntryPointNotFoundException("Unable to find export 'axon_asm_version'.");

            using (NativeExecutionGuard.EnterScope())
            {
                AxonCpuInfoNative nativeInfo;
                DetectCpu(&nativeInfo);
                CpuInfo = nativeInfo.ToManaged();
                NativeVersion = versionDelegate.Invoke();
            }
        }
        catch
        {
            _libraryHandle.Dispose();
            throw;
        }
    }

    public nint BaseAddress { get; }

    public string LoadedFilePath { get; }

    public uint NativeVersion { get; }

    public AxonCpuInfo CpuInfo { get; }

    public delegate* unmanaged[Cdecl]<AxonCpuInfoNative*, void> DetectCpu { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong> GetCapabilities { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, uint> SelectTier { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong, nuint> FindLineEnd { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, ulong, int> NeedsEscape { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, byte*, ulong, nuint> CopyIfClean { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, ulong, nuint> FindDelimOrSpecial { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, uint*, nuint, int*, ulong, nuint> IndexRowDelims { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte, uint*, nuint, int*, ulong, nuint> IndexFields { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong, nuint> CountRows { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, long*, int> ParseInt64 { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<long, byte*, nuint> FormatInt64 { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<long*, nuint, byte*, nuint, nuint> ZigZagDeltaEncodeInt64 { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, long*, nuint, nuint> ZigZagDeltaDecodeInt64 { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, byte*, nuint, nuint> ZigZagDeltaEncodeInt32 { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, int*, nuint, nuint> ZigZagDeltaDecodeInt32 { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, ulong, nuint> PackBools { get; }

    public delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, void> UnpackBools { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _libraryHandle.Dispose();
    }

    private nint GetExport(string exportName)
    {
        return UnmanagedLibrary.GetRequiredExport(_libraryHandle, exportName);
    }
}
#pragma warning restore S6640
