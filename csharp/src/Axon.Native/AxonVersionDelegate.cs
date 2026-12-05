using System.Runtime.InteropServices;

namespace Axon.Native;

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate uint AxonVersionDelegate();
