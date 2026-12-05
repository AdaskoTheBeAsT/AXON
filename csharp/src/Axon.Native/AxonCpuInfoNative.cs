using System.Runtime.InteropServices;
using System.Text;

namespace Axon.Native;

#pragma warning disable S6640
[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal unsafe struct AxonCpuInfoNative
{
    public uint VendorId;
    public uint BestIsaTier;
    public ulong Capabilities;
    public uint MaxBasicLeaf;
    public uint MaxExtendedLeaf;
    public uint SteppingModelFamily;
    public uint Reserved;
    public fixed byte VendorString[16];
    public fixed byte BrandString[48];

    public AxonCpuInfo ToManaged()
    {
        fixed (byte* vendorPtr = VendorString)
        {
            fixed (byte* brandPtr = BrandString)
            {
                return new AxonCpuInfo(
                    (AxonCpuVendor)VendorId,
                    (AxonIsaTier)BestIsaTier,
                    (AxonCpuCapabilities)Capabilities,
                    MaxBasicLeaf,
                    MaxExtendedLeaf,
                    SteppingModelFamily,
                    ReadNullTerminatedAscii(vendorPtr, 16),
                    ReadNullTerminatedAscii(brandPtr, 48).Trim());
            }
        }
    }

    private static string ReadNullTerminatedAscii(byte* ptr, int maxLen)
    {
        var len = 0;
        while (len < maxLen && ptr[len] != 0)
        {
            len++;
        }

        return len == 0 ? string.Empty : Encoding.ASCII.GetString(ptr, len);
    }
}
#pragma warning restore S6640
