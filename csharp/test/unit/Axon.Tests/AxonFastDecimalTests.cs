using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public class AxonFastDecimalTests
{
    private static readonly decimal[] EdgeDecimals =
    [
        0m,
        -0m,
        0.0m,
        0.00m,
        -0.00m,
        0.0000m,
        1m,
        -1m,
        9m,
        10m,
        99m,
        100m,
        123456789m,
        -123456789m,
        (decimal)uint.MaxValue,
        (decimal)uint.MaxValue + 1m,
        (decimal)ulong.MaxValue,
        -(decimal)ulong.MaxValue,
        0.01m,
        -0.01m,
        0.05m,
        -0.05m,
        0.5m,
        -0.5m,
        0.50m,
        -0.50m,
        1.23m,
        -1.23m,
        99999.99m,
        -99999.99m,
        42949672.95m,
        42949672.96m,
        -42949672.96m,
        1234567890123456.78m,
        -1234567890123456.78m,
        0.0001m,
        -0.0001m,
        123.456789m,
        -123.456789m,
        0.0000000000000000000000000001m,
        -0.0000000000000000000000000001m,
        new decimal(unchecked((int)0xFFFFFFFFu), unchecked((int)0xFFFFFFFFu), 0, isNegative: false, scale: 18),
        new decimal(unchecked((int)0xFFFFFFFFu), unchecked((int)0xFFFFFFFFu), 0, isNegative: true, scale: 18),
        new decimal(unchecked((int)0xFFFFFFFFu), unchecked((int)0xFFFFFFFFu), 0, isNegative: false, scale: 2),
        new decimal(unchecked((int)0xFFFFFFFFu), unchecked((int)0xFFFFFFFFu), 0, isNegative: false, scale: 28),
        decimal.MaxValue,
        decimal.MinValue,
        79228162514264337593543950.335m,
        -79228162514264337593543950.335m,
    ];

    [Fact]
    public void Utf16AndUtf8Buffers_WriteDecimal_MatchInvariantCultureFormatting()
    {
        foreach (var value in EdgeDecimals)
        {
            var expected = value.ToString("G", CultureInfo.InvariantCulture);

            using var charBuf = new AxonCharBuffer(64);
            charBuf.WriteDecimal(value);
            charBuf.ToString().Should().Be(expected, $"UTF-16 WriteDecimal failed for {expected}");

            using var charBufUnchecked = new AxonCharBuffer(64);
            charBufUnchecked.EnsureCapacity(32);
            charBufUnchecked.WriteDecimalUnchecked(value);
            charBufUnchecked.ToString().Should().Be(expected, $"UTF-16 WriteDecimalUnchecked failed for {expected}");

            using var utf8Buf = new AxonUtf8Buffer(64);
            utf8Buf.WriteDecimal(value);
            Encoding.UTF8.GetString(utf8Buf.WrittenSpan).Should().Be(expected, $"UTF-8 WriteDecimal failed for {expected}");

            using var utf8BufAt = new AxonUtf8Buffer(64);
            utf8BufAt.EnsureCapacity(32);
            ref var rawBuf = ref utf8BufAt.GetBufferReference(out var pos, out var cap);
            rawBuf = ref AxonUtf8Buffer.WriteDecimalAt(utf8BufAt, ref rawBuf, ref pos, ref cap, value);
            utf8BufAt.SetPosition(pos);
            Encoding.UTF8.GetString(utf8BufAt.WrittenSpan).Should().Be(expected, $"UTF-8 WriteDecimalAt failed for {expected}");
        }
    }

    [Fact]
    public void Utf16AndUtf8Buffers_WriteCompactDecimal_RoundTripsLosslessly()
    {
        foreach (var value in EdgeDecimals)
        {
            using var charBuf = new AxonCharBuffer(64);
            charBuf.WriteCompactDecimal(value);
            var utf16Compact = charBuf.ToString();
            var r16 = new AxonRowReader(utf16Compact.AsSpan(), '|');
            r16.ReadDecimal("v", strict: true).Should().Be(value, $"UTF-16 compact '{utf16Compact}' should parse");

            using var utf8Buf = new AxonUtf8Buffer(64);
            utf8Buf.WriteCompactDecimal(value);
            var utf8Bytes = utf8Buf.WrittenSpan;
            var r8 = new AxonUtf8RowReader(utf8Bytes, (byte)'|');
            r8.ReadDecimal("v", strict: true).Should().Be(value, $"UTF-8 compact '{Encoding.UTF8.GetString(utf8Bytes)}' should parse");
        }

        using var c05 = new AxonCharBuffer(16);
        c05.WriteCompactDecimal(0.5m);
        c05.ToString().Should().Be(".5");

        using var cn05 = new AxonCharBuffer(16);
        cn05.WriteCompactDecimal(-0.5m);
        cn05.ToString().Should().Be("-.5");

        using var u05 = new AxonUtf8Buffer(16);
        u05.WriteCompactDecimal(0.50m);
        Encoding.UTF8.GetString(u05.WrittenSpan).Should().Be(".5");

        using var un05 = new AxonUtf8Buffer(16);
        un05.WriteCompactDecimal(-0.50m);
        Encoding.UTF8.GetString(un05.WrittenSpan).Should().Be("-.5");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("0.00")]
    [InlineData("-0.00")]
    [InlineData(".5")]
    [InlineData("-.5")]
    [InlineData("+.5")]
    [InlineData("+12.34")]
    [InlineData("123.")]
    [InlineData("1.23")]
    [InlineData("-1.23")]
    [InlineData("99999.99")]
    [InlineData("-99999.99")]
    [InlineData("1234567890123456.78")]
    [InlineData("-1234567890123456.78")]
    [InlineData("1234567890123456789")]
    public void Utf16AndUtf8Readers_ValidDecimals_ParseExactly(string input)
    {
        var expected = decimal.Parse(input, CultureInfo.InvariantCulture);

        var r16 = new AxonRowReader(input.AsSpan(), '|');
        r16.ReadDecimal("v", strict: true).Should().Be(expected);

        var bytes = Encoding.UTF8.GetBytes(input);
        var r8 = new AxonUtf8RowReader(bytes, (byte)'|');
        r8.ReadDecimal("v", strict: true).Should().Be(expected);

        AxonUtf8TapeParser.TryReadDecimal(ref bytes[0], 0, bytes.Length, out var tapeVal).Should().BeTrue();
        tapeVal.Should().Be(expected);
    }

    [Fact]
    public void Utf16AndUtf8Readers_AllEdgeDecimals_PreserveExactValueAndScale()
    {
        foreach (var value in EdgeDecimals)
        {
            var text = value.ToString("G", CultureInfo.InvariantCulture);
            var expected = decimal.Parse(text, CultureInfo.InvariantCulture);

            var r16 = new AxonRowReader(text.AsSpan(), '|');
            var parsed16 = r16.ReadDecimal("v", strict: true);
            parsed16.Should().Be(expected);
            parsed16.ToString("G", CultureInfo.InvariantCulture).Should().Be(expected.ToString("G", CultureInfo.InvariantCulture));

            var bytes = Encoding.UTF8.GetBytes(text);
            var r8 = new AxonUtf8RowReader(bytes, (byte)'|');
            var parsed8 = r8.ReadDecimal("v", strict: true);
            parsed8.Should().Be(expected);
            parsed8.ToString("G", CultureInfo.InvariantCulture).Should().Be(expected.ToString("G", CultureInfo.InvariantCulture));

            AxonUtf8TapeParser.TryReadDecimal(ref bytes[0], 0, bytes.Length, out var parsedTape).Should().BeTrue();
            parsedTape.Should().Be(expected);
            parsedTape.ToString("G", CultureInfo.InvariantCulture).Should().Be(expected.ToString("G", CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData("12345678901234567.89")]
    [InlineData("+79228162514264337593543950335")]
    [InlineData("-79228162514264337593543950.335")]
    [InlineData("-0000000000000000000.00")]
    [InlineData("79228162514264337593543950335.0")]
    [InlineData("7922816251426433759354395033.6")]
    [InlineData("12345678901234567890e-4")]
    [InlineData("0.12345678901234567890123456789")]
    public void Utf8Readers_LongDecimals_MatchFrameworkBits(string input)
    {
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        var expected = decimal.GetBits(decimal.Parse(input, styles, CultureInfo.InvariantCulture));
        var bytes = Encoding.UTF8.GetBytes("x|" + input + "|y");
        var token = bytes.AsSpan(2, bytes.Length - 4);

        var reader = new AxonUtf8RowReader(token, (byte)'|');
        decimal.GetBits(reader.ReadDecimal("v", strict: true)).Should().Equal(expected);

        AxonUtf8TapeParser.TryReadDecimal(ref bytes[0], 2, token.Length, out var value).Should().BeTrue();
        decimal.GetBits(value).Should().Equal(expected);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("+")]
    [InlineData(".")]
    [InlineData("-.")]
    [InlineData("1.2.3")]
    [InlineData("12a.45")]
    [InlineData("12.4a")]
    [InlineData("abc")]
    [InlineData("1234567890123456.789.0123")]
    [InlineData("79228162514264337593543950336")]
    [InlineData("99999999999999999999999999999999")]
    public void Utf16AndUtf8Readers_InvalidDecimals_FailInStrictMode(string input)
    {
        var act16 = () =>
        {
            var r = new AxonRowReader(input.AsSpan(), '|');
            _ = r.ReadDecimal("v", strict: true);
        };
        act16.Should().Throw<AxonParseException>();

        var bytes = Encoding.UTF8.GetBytes(input);
        var act8 = () =>
        {
            var r = new AxonUtf8RowReader(bytes, (byte)'|');
            _ = r.ReadDecimal("v", strict: true);
        };
        act8.Should().Throw<AxonParseException>();

        AxonUtf8TapeParser.TryReadDecimal(ref bytes[0], 0, bytes.Length, out _).Should().BeFalse();
    }

    [Fact]
    public void SourceGeneratedDecimalRecord_Utf16AndUtf8_RoundTripAllEdgeValues()
    {
        var items = new FastDecimalRow[EdgeDecimals.Length];
        for (var i = 0; i < EdgeDecimals.Length; i++)
        {
            items[i] = new FastDecimalRow
            {
                Id = i + 1,
                Amount = EdgeDecimals[i],
                OptionalAmount = i % 3 == 0 ? null : -EdgeDecimals[i],
                Label = $"row-{i}",
            };
        }

        var utf16 = AxonSerializer.Serialize(items, FastDecimalRow.AxonTypeInfo);
        var fromUtf16 = AxonSerializer.Deserialize(utf16, FastDecimalRow.AxonTypeInfo);
        fromUtf16.Should().HaveCount(items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            fromUtf16[i].Id.Should().Be(items[i].Id);
            fromUtf16[i].Amount.Should().Be(items[i].Amount);
            fromUtf16[i].OptionalAmount.Should().Be(items[i].OptionalAmount);
            fromUtf16[i].Label.Should().Be(items[i].Label);
        }

        var utf8 = AxonSerializer.SerializeToUtf8Bytes(items, FastDecimalRow.AxonTypeInfo);
        var fromUtf8 = AxonSerializer.Deserialize(utf8, FastDecimalRow.AxonTypeInfo);
        fromUtf8.Should().HaveCount(items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            fromUtf8[i].Id.Should().Be(items[i].Id);
            fromUtf8[i].Amount.Should().Be(items[i].Amount);
            fromUtf8[i].OptionalAmount.Should().Be(items[i].OptionalAmount);
            fromUtf8[i].Label.Should().Be(items[i].Label);
        }
    }
}
