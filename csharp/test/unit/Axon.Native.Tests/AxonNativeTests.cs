using System.Globalization;
using System.Text;
using Axon.Native;
using Xunit;

namespace Axon.Native.Tests;

public sealed class AxonNativeTests
{
    private static readonly byte[] SamplePayload = Encoding.UTF8.GetBytes(
        "1001|Alice Johnson|alice.johnson@engineering.example.com|Engineering|142500.50|1|2024-06-15T10:30:00Z\n"
        + "1002|Bob \"The Builder\"|bob@ops.example.com|Operations|118000.00|0|2024-06-16T11:45:00Z\n"
        + "1003|Carol\\|Smith|carol@product.example.com|Product|131250.75|1|2024-06-17T08:15:00Z\n");

    [Fact]
    public void DetectCpu_ReportsVendorBrandAndHardwareCapabilities()
    {
        using var native = AxonNativeLibrary.Load();

        Assert.Equal(0x00020000u, native.NativeVersion);
        if (OperatingSystem.IsWindows())
        {
            Assert.NotEqual(nint.Zero, native.ModuleBaseAddress);
        }

        Assert.False(string.IsNullOrWhiteSpace(native.LoadedFilePath));
        Assert.True(AxonNativeLibrary.CachedLibraryCount >= 1);

        var info = native.CpuInfo;
        Assert.True(info.Vendor is AxonCpuVendor.Intel or AxonCpuVendor.Amd);
        Assert.False(string.IsNullOrWhiteSpace(info.VendorString));
        Assert.False(string.IsNullOrWhiteSpace(info.BrandString));
        Assert.True((info.Capabilities & AxonCpuCapabilities.Sse2) != AxonCpuCapabilities.None);

        // Fresh CPUID call inside NativeExecutionGuard returns identical vendor & caps
        var fresh = native.DetectCpu();
        Assert.Equal(info.Vendor, fresh.Vendor);
        Assert.Equal(info.Capabilities, fresh.Capabilities);
        Assert.Equal(info.BrandString, fresh.BrandString);
    }

    [Theory]
    [InlineData(AxonCpuCapabilities.None, AxonIsaTier.Scalar)]
    [InlineData(AxonCpuCapabilities.Sse42 | AxonCpuCapabilities.Popcnt, AxonIsaTier.Sse42)]
    [InlineData(AxonCpuCapabilities.Avx2 | AxonCpuCapabilities.Bmi1 | AxonCpuCapabilities.Popcnt, AxonIsaTier.Avx2)]
    public void ForcedIsaTiers_ProduceIdenticalResultsAcrossAllScanningKernels(
        AxonCpuCapabilities requestedFlags,
        AxonIsaTier expectedMaxTier)
    {
        using var native = AxonNativeLibrary.Load(capabilityFlags: requestedFlags);

        Assert.True(native.ActiveIsaTier <= expectedMaxTier);

        var firstNewLine = SamplePayload.AsSpan().IndexOf((byte)'\n');
        Assert.Equal(firstNewLine, native.FindLineEnd(SamplePayload));
        Assert.Equal(3, native.CountRows(SamplePayload));
        Assert.Equal(4, native.FindDelimiterOrSpecial(SamplePayload, (byte)'|'));

        var clean = "EngineeringDepartmentWithLongIdentifierForAvx2Testing1234567890"u8;
        var dirty = "EngineeringDepartmentWithLongIdentifierForAvx2Testing|PipeInside"u8;
        Assert.False(native.NeedsEscape(clean, (byte)'|'));
        Assert.True(native.NeedsEscape(dirty, (byte)'|'));

        Span<uint> offsets = stackalloc uint[16];
        var row1 = SamplePayload.AsSpan(0, firstNewLine);
        var count1 = native.IndexRowDelimiters(row1, (byte)'|', offsets, out var spec1);
        Assert.Equal(6, count1);
        Assert.False(spec1);
        Assert.Equal(4u, offsets[0]);
        Assert.Equal(18u, offsets[1]);

        // IndexFields: row1(6+1) + row2(6+1) + row3(7+1) = 22
        Span<uint> fieldOffsets = stackalloc uint[32];
        var fieldCount = native.IndexFields(SamplePayload, (byte)'|', fieldOffsets, out var fieldSpec);
        Assert.Equal(22, fieldCount);
        Assert.True(fieldSpec);
        Assert.Equal(4u, fieldOffsets[0]);
        Assert.Equal((uint)firstNewLine, fieldOffsets[6]);

        // Verify scratch-buffer path via UnmanagedScratchBuffer.AcquirePointerLease()
        Span<uint> scratchOffsets = stackalloc uint[16];
        var scratchCount = native.IndexRowDelimitersViaScratch(row1, (byte)'|', scratchOffsets, out var specScratch);
        Assert.Equal(count1, scratchCount);
        Assert.False(specScratch);
        Assert.True(offsets[..6].SequenceEqual(scratchOffsets[..6]));

        // Row 2 has quotes -> hasSpecialCharacters must be true
        var rest = SamplePayload.AsSpan(firstNewLine + 1);
        var row2Len = rest.IndexOf((byte)'\n');
        var count2 = native.IndexRowDelimiters(rest[..row2Len], (byte)'|', offsets, out var spec2);
        Assert.Equal(6, count2);
        Assert.True(spec2);
    }

    [Theory]
    [InlineData(AxonCpuCapabilities.None)]
    [InlineData(AxonCpuCapabilities.Sse42 | AxonCpuCapabilities.Popcnt)]
    [InlineData(AxonCpuCapabilities.Avx2 | AxonCpuCapabilities.Bmi1 | AxonCpuCapabilities.Popcnt)]
    public void ForcedIsaTiers_CopyIfCleanAndPackBooleans_WorkAcrossAllTiers(AxonCpuCapabilities requestedFlags)
    {
        using var native = AxonNativeLibrary.Load(capabilityFlags: requestedFlags);

        var clean = "EngineeringDepartmentWithLongIdentifierForAvx2Testing1234567890"u8;
        var dirty = "EngineeringDepartmentWithLongIdentifierForAvx2Testing|PipeInside"u8;
        Span<byte> copyBuf = stackalloc byte[128];

        Assert.Equal(clean.Length, native.CopyIfClean(clean, (byte)'|', copyBuf));
        Assert.True(copyBuf[..clean.Length].SequenceEqual(clean));
        Assert.Equal(11, native.CopyIfClean("Alice Smith"u8, (byte)'|', copyBuf));
        Assert.True(copyBuf[..11].SequenceEqual("Alice Smith"u8));
        Assert.Equal(-1, native.CopyIfClean(dirty, (byte)'|', copyBuf));

        Span<byte> boolIn = stackalloc byte[73];
        Span<byte> boolOut = stackalloc byte[73];
        Span<byte> packed = stackalloc byte[10];
        for (var i = 0; i < boolIn.Length; i++)
        {
            boolIn[i] = (byte)(((i * 7) + 1) % 3 != 0 ? 1 : 0);
        }

        var packedLen = native.PackBooleans(boolIn, packed);
        Assert.Equal(10, packedLen);
        native.UnpackBooleans(packed, boolOut);
        Assert.True(boolIn.SequenceEqual(boolOut));
    }

    [Fact]
    public void ParseAndFormatInt64_HandleBoundaryValuesAndRejectOverflow()
    {
        using var native = AxonNativeLibrary.Load();

        long[] values =
        [
            0, 1, -1, 42, -42, 99, 100, 101, 9999, 10000,
            123456789012345L, -98765432109876L,
            long.MaxValue, long.MinValue,
        ];

        Span<byte> buf = stackalloc byte[32];
        foreach (var expected in values)
        {
            var written = native.FormatInt64(expected, buf);
            var formatted = Encoding.ASCII.GetString(buf[..written]);
            Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), formatted);

            Assert.True(native.TryParseInt64(buf[..written], out var parsed));
            Assert.Equal(expected, parsed);
        }

        Assert.False(native.TryParseInt64(""u8, out _));
        Assert.False(native.TryParseInt64("-"u8, out _));
        Assert.False(native.TryParseInt64("12a3"u8, out _));
        Assert.False(native.TryParseInt64("9223372036854775808"u8, out _));
        Assert.False(native.TryParseInt64("-9223372036854775809"u8, out _));
        Assert.True(native.TryParseInt64("+12345"u8, out var plusVal));
        Assert.Equal(12345L, plusVal);
    }

    [Fact]
    public void ZigZagDeltaVarInt64AndInt32_RoundTripAndMatchBinaryV3WireEncoding()
    {
        using var native = AxonNativeLibrary.Load();

        var input = new long[512];
        for (var i = 0; i < input.Length; i++)
        {
            input[i] = 10_000L + (i * 3L) - ((i % 5) * 11L);
        }

        input[^2] = long.MaxValue / 2;
        input[^1] = long.MinValue / 2;

        var wire = new byte[input.Length * 10];
        var encodedLen = native.EncodeDeltaVarInt64(input, wire);
        Assert.True(encodedLen > 0 && encodedLen < input.Length * 4);

        var decoded = new long[input.Length];
        var consumed = native.DecodeDeltaVarInt64(wire.AsSpan(0, encodedLen), decoded);
        Assert.Equal(encodedLen, consumed);
        Assert.Equal(input, decoded);

        var input32 = new int[512];
        for (var i = 0; i < input32.Length; i++)
        {
            input32[i] = 1000 + (i * 3) - ((i % 7) * 5);
        }

        input32[^2] = int.MaxValue;
        input32[^1] = int.MinValue;

        var encoded32 = native.EncodeDeltaVarInt32(input32, wire);
        Assert.True(encoded32 > 0 && encoded32 < input32.Length * 3);

        var decoded32 = new int[input32.Length];
        var consumed32 = native.DecodeDeltaVarInt32(wire.AsSpan(0, encoded32), decoded32);
        Assert.Equal(encoded32, consumed32);
        Assert.Equal(input32, decoded32);
    }
}
