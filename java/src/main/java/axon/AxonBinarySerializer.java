package axon;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.UncheckedIOException;
import java.math.BigDecimal;
import java.math.BigInteger;
import java.nio.charset.StandardCharsets;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.time.ZonedDateTime;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Date;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.UUID;
import java.util.zip.GZIPInputStream;
import java.util.zip.GZIPOutputStream;

/**
 * Columnar Binary v3 serializer and deserializer for AXON, wire-compatible with C#, Rust,
 * TypeScript, and C++ Binary v3 implementations.
 *
 * <p>Frame layout:
 * <ul>
 *   <li>Byte 0: {@code 0x03} (format version 3)</li>
 *   <li>Byte 1: {@code flags} ({@code bits 0..1}: compression {@code 0=None, 1=GZip}; {@code bit 2 (0x04)}: {@code HAS_ROW_NULLS})</li>
 *   <li>If compressed: {@code VarUInt32(uncompressedLen)} + GZip-compressed body</li>
 *   <li>Columnar body: {@code Utf8String(schemaName)}, {@code VarUInt32(colCount)}, column headers
 *       ({@code Utf8String(colName)}, {@code byte kind}, {@code byte colFlags}), {@code VarUInt32(rowCount)},
 *       optional row-null bitmask, and per-column optional null bitmask + typed columnar payload.</li>
 * </ul>
 */
public class AxonBinarySerializer {

    public static final byte VERSION_V3 = 0x03;
    public static final byte FLAG_COMPRESSION_MASK = 0x03;
    public static final byte FLAG_HAS_ROW_NULLS = 0x04;

    public static final byte COL_FLAG_HAS_NULLS = 0x01;
    public static final byte COL_FLAG_DELTA_ENCODED = 0x02;
    public static final byte COL_FLAG_UNIFORM_DT_KIND = 0x04;
    public static final int DT_KIND_SHIFT = 3;
    public static final int DT_KIND_UTC = 1;
    public static final byte COL_FLAG_WHOLE_SECOND_TICKS = 0x20;

    public static final byte KIND_STRING = 1;
    public static final byte KIND_INT32 = 2;
    public static final byte KIND_INT64 = 3;
    public static final byte KIND_DOUBLE = 4;
    public static final byte KIND_FLOAT = 5;
    public static final byte KIND_BOOLEAN = 6;
    public static final byte KIND_DATETIME = 7;
    public static final byte KIND_DECIMAL = 8;

    // Extended .NET binary kinds supported on read for full C#/Rust interop
    private static final byte KIND_INT16 = 9;
    private static final byte KIND_BYTE = 10;
    private static final byte KIND_SBYTE = 11;
    private static final byte KIND_UINT32 = 12;
    private static final byte KIND_UINT64 = 13;
    private static final byte KIND_UINT16 = 14;
    private static final byte KIND_CHAR = 15;
    private static final byte KIND_GUID = 16;
    private static final byte KIND_DATETIME_OFFSET = 17;
    private static final byte KIND_DATE_ONLY = 18;
    private static final byte KIND_TIME_ONLY = 19;
    private static final byte KIND_TIME_SPAN = 20;
    private static final byte KIND_HALF = 21;

    private static final long DOTNET_UNIX_EPOCH_TICKS = 621_355_968_000_000_000L;
    private static final long DOTNET_UNIX_EPOCH_SECONDS = 62_135_596_800L;
    private static final long TICKS_PER_SECOND = 10_000_000L;
    private static final long NANOS_PER_TICK = 100L;
    private static final long DOTNET_DAYS_TO_UNIX_EPOCH = 719_162L;

    public enum Compression {
        NONE(0),
        GZIP(1);

        private final int code;

        Compression(int code) {
            this.code = code;
        }

        public int getCode() {
            return code;
        }
    }

    /**
     * Serializes rows to uncompressed AXON Columnar Binary v3 format.
     */
    public static byte[] serializeBinary(Schema schema, List<Map<String, Object>> rows) {
        return serializeBinary(schema, rows, Compression.NONE);
    }

    /**
     * Serializes rows to AXON Columnar Binary v3 format with optional GZip compression.
     */
    public static byte[] serializeBinary(Schema schema, List<Map<String, Object>> rows, Compression compression) {
        Objects.requireNonNull(schema, "schema");
        Objects.requireNonNull(rows, "rows");
        Compression comp = (compression != null) ? compression : Compression.NONE;

        List<FieldDefinition> fieldList = schema.fields();
        int colCount = fieldList.size();
        int rowCount = rows.size();
        FieldDefinition[] fields = fieldList.toArray(new FieldDefinition[0]);

        // 1. Check for row-level nulls
        boolean hasRowNulls = false;
        int liveCount = rowCount;
        byte[] rowNullMask = null;
        for (int r = 0; r < rowCount; r++) {
            if (rows.get(r) == null) {
                hasRowNulls = true;
                break;
            }
        }
        if (hasRowNulls) {
            rowNullMask = new byte[bitMaskByteLength(rowCount)];
            liveCount = 0;
            for (int r = 0; r < rowCount; r++) {
                if (rows.get(r) == null) {
                    setBit(rowNullMask, r);
                } else {
                    liveCount++;
                }
            }
        }

        // 2. Materialize live rows per column & inspect binary kinds + flags
        Object[][] colData = new Object[colCount][liveCount];
        byte[] colKinds = new byte[colCount];
        byte[] colFlags = new byte[colCount];

        for (int c = 0; c < colCount; c++) {
            FieldDefinition field = fields[c];
            String key = field.name();
            Object[] vals = colData[c];
            boolean hasNulls = false;
            boolean allInt32 = (field.type() == AxonType.INTEGER);
            boolean allFloat32 = (field.type() == AxonType.FLOAT);
            boolean sawFloatVal = false;
            boolean allWholeSeconds = (field.type() == AxonType.TIMESTAMP);
            long prevIntCheck = 0L;
            boolean hasPrevIntCheck = false;

            int li = 0;
            for (int r = 0; r < rowCount; r++) {
                Map<String, Object> row = rows.get(r);
                if (row == null) continue;
                Object v = row.get(key);
                vals[li++] = v;
                if (v == null) {
                    hasNulls = true;
                    continue;
                }
                switch (field.type()) {
                    case INTEGER -> {
                        if (allInt32) {
                            long lv = toLong(v);
                            if (lv < Integer.MIN_VALUE || lv > Integer.MAX_VALUE) {
                                allInt32 = false;
                            } else if (hasPrevIntCheck) {
                                long diff = lv - prevIntCheck;
                                if (diff < Integer.MIN_VALUE || diff > Integer.MAX_VALUE) {
                                    allInt32 = false;
                                }
                            }
                            prevIntCheck = lv;
                            hasPrevIntCheck = true;
                        }
                    }
                    case FLOAT -> {
                        sawFloatVal = true;
                        if (!(v instanceof Float)) {
                            allFloat32 = false;
                        }
                    }
                    case TIMESTAMP -> {
                        if (allWholeSeconds) {
                            Instant inst = toInstant(v);
                            if (inst.getNano() != 0) {
                                allWholeSeconds = false;
                            }
                        }
                    }
                    default -> {}
                }
            }

            byte kind = switch (field.type()) {
                case STRING -> KIND_STRING;
                case INTEGER -> (allInt32 && hasPrevIntCheck) ? KIND_INT32 : KIND_INT64;
                case FLOAT -> (allFloat32 && sawFloatVal) ? KIND_FLOAT : KIND_DOUBLE;
                case DECIMAL -> KIND_DECIMAL;
                case BOOLEAN -> KIND_BOOLEAN;
                case TIMESTAMP -> KIND_DATETIME;
            };
            colKinds[c] = kind;

            byte flags = hasNulls ? COL_FLAG_HAS_NULLS : 0;
            if (kind == KIND_INT32 || kind == KIND_INT64) {
                flags |= COL_FLAG_DELTA_ENCODED;
            } else if (kind == KIND_DATETIME) {
                flags |= COL_FLAG_DELTA_ENCODED | COL_FLAG_UNIFORM_DT_KIND | (byte) (DT_KIND_UTC << DT_KIND_SHIFT);
                if (allWholeSeconds) {
                    flags |= COL_FLAG_WHOLE_SECOND_TICKS;
                }
            }
            colFlags[c] = flags;
        }

        // 3. Write columnar body
        int estBytes = Math.max(256, liveCount * Math.max(1, colCount) * 8 + 64);
        ByteWriter body = new ByteWriter(estBytes);
        body.writeUtf8String(schema.name());
        body.writeVarUInt32(colCount);
        for (int c = 0; c < colCount; c++) {
            body.writeUtf8String(fields[c].name());
            body.writeByte(colKinds[c]);
            body.writeByte(colFlags[c]);
        }

        body.writeVarUInt32(rowCount);
        if (hasRowNulls) {
            body.writeBytes(rowNullMask, 0, rowNullMask.length);
        }

        for (int c = 0; c < colCount; c++) {
            writeColumn(body, colData[c], liveCount, colKinds[c], colFlags[c]);
        }

        // 4. Wrap in v3 frame envelope
        byte frameFlags = (byte) ((comp.getCode() & FLAG_COMPRESSION_MASK)
                | (hasRowNulls ? FLAG_HAS_ROW_NULLS : 0));

        if (comp == Compression.NONE) {
            byte[] out = new byte[2 + body.pos];
            out[0] = VERSION_V3;
            out[1] = frameFlags;
            System.arraycopy(body.buf, 0, out, 2, body.pos);
            return out;
        }

        byte[] compressed = gzipCompress(body.buf, body.pos);
        ByteWriter envelope = new ByteWriter(8 + compressed.length);
        envelope.writeByte(VERSION_V3);
        envelope.writeByte(frameFlags);
        envelope.writeVarUInt32(body.pos);
        envelope.writeBytes(compressed, 0, compressed.length);
        return envelope.toByteArray();
    }

    /**
     * Deserializes an AXON Columnar Binary v3 payload into a {@link ParseResult} containing
     * the reconstructed {@link Schema} and {@link DataBlock}.
     */
    public static ParseResult deserializeBinary(byte[] data) {
        Objects.requireNonNull(data, "data");
        if (data.length < 2) {
            throw new IllegalArgumentException("AXON binary payload too short: " + data.length);
        }
        if (data[0] != VERSION_V3) {
            throw new IllegalArgumentException("Unsupported AXON binary version: " + (data[0] & 0xFF));
        }

        byte flags = data[1];
        int compCode = flags & FLAG_COMPRESSION_MASK;
        boolean hasRowNulls = (flags & FLAG_HAS_ROW_NULLS) != 0;

        ByteReader reader;
        if (compCode == 0) {
            reader = new ByteReader(data, 2, data.length);
        } else {
            ByteReader env = new ByteReader(data, 2, data.length);
            int uncompressedLen = env.readVarUInt32();
            int payloadStart = env.pos;
            int payloadLen = data.length - payloadStart;
            boolean hasGzipMagic = payloadLen >= 2
                    && (data[payloadStart] & 0xFF) == 0x1F
                    && (data[payloadStart + 1] & 0xFF) == 0x8B;
            if ((compCode == 1 || compCode == 2) && hasGzipMagic) {
                byte[] decompressed = gzipDecompress(data, payloadStart, payloadLen, uncompressedLen);
                reader = new ByteReader(decompressed, 0, decompressed.length);
            } else {
                throw new IllegalArgumentException("Unsupported AXON binary compression code: " + compCode);
            }
        }

        String schemaName = reader.readUtf8String();
        int colCount = reader.readVarUInt32();

        String[] colNames = new String[colCount];
        byte[] colKinds = new byte[colCount];
        byte[] colFlags = new byte[colCount];
        List<FieldDefinition> fields = new ArrayList<>(colCount);

        for (int c = 0; c < colCount; c++) {
            colNames[c] = reader.readUtf8String();
            colKinds[c] = reader.readByte();
            colFlags[c] = reader.readByte();
            boolean nullable = (colFlags[c] & COL_FLAG_HAS_NULLS) != 0;
            boolean delta = (colFlags[c] & COL_FLAG_DELTA_ENCODED) != 0;
            fields.add(new FieldDefinition(colNames[c], binaryKindToAxonType(colKinds[c]), nullable, delta));
        }

        int rowCount = reader.readVarUInt32();
        byte[] rowNullMask = null;
        int liveCount = rowCount;
        if (hasRowNulls) {
            int maskLen = bitMaskByteLength(rowCount);
            rowNullMask = reader.readSliceCopy(maskLen);
            liveCount = countPresentBits(rowNullMask, rowCount);
        }

        // Read each column into column-major Object[] of length liveCount
        Object[][] colData = new Object[colCount][];
        for (int c = 0; c < colCount; c++) {
            colData[c] = readColumn(reader, liveCount, colKinds[c], colFlags[c]);
        }

        // Reconstruct List<Map<String, Object>> rows
        List<Map<String, Object>> rows = new ArrayList<>(rowCount);
        int li = 0;
        for (int r = 0; r < rowCount; r++) {
            if (hasRowNulls && getBit(rowNullMask, r)) {
                rows.add(null);
                continue;
            }
            Map<String, Object> row = LinkedHashMap.newLinkedHashMap(colCount);
            for (int c = 0; c < colCount; c++) {
                row.put(colNames[c], colData[c][li]);
            }
            rows.add(row);
            li++;
        }

        Schema schema = new Schema(schemaName, fields, '|', false, null, rowCount);
        DataBlock block = new DataBlock(schemaName, rowCount, rows);
        return new ParseResult(List.of(schema), List.of(block));
    }

    /**
     * Convenience wrapper around {@link #deserializeBinary(byte[])} returning the {@link DataBlock} directly.
     */
    public static DataBlock deserializeBinaryBlock(byte[] data) {
        return deserializeBinary(data).firstDataBlock();
    }

    private static void writeColumn(ByteWriter w, Object[] vals, int liveCount, byte kind, byte colFlags) {
        boolean hasNulls = (colFlags & COL_FLAG_HAS_NULLS) != 0;
        int presentCount = liveCount;

        if (hasNulls) {
            int maskLen = bitMaskByteLength(liveCount);
            int maskStart = w.reserveZeroed(maskLen);
            int nulls = 0;
            for (int i = 0; i < liveCount; i++) {
                if (vals[i] == null) {
                    w.buf[maskStart + (i >>> 3)] |= (byte) (1 << (i & 7));
                    nulls++;
                }
            }
            presentCount = liveCount - nulls;
        }

        switch (kind) {
            case KIND_STRING -> {
                for (int i = 0; i < liveCount; i++) {
                    Object v = vals[i];
                    if (v != null) {
                        w.writeUtf8String(v.toString());
                    }
                }
            }
            case KIND_INT32 -> {
                int prev = 0;
                for (int i = 0; i < liveCount; i++) {
                    Object v = vals[i];
                    if (v != null) {
                        int cur = (int) toLong(v);
                        w.writeZigZag32(cur - prev);
                        prev = cur;
                    }
                }
            }
            case KIND_INT64 -> {
                long prev = 0L;
                for (int i = 0; i < liveCount; i++) {
                    Object v = vals[i];
                    if (v != null) {
                        long cur = toLong(v);
                        w.writeZigZag64(cur - prev);
                        prev = cur;
                    }
                }
            }
            case KIND_DOUBLE -> {
                w.ensure(presentCount * 8);
                for (int i = 0; i < liveCount; i++) {
                    Object v = vals[i];
                    if (v != null) {
                        w.writeInt64LEUnchecked(Double.doubleToRawLongBits(toDouble(v)));
                    }
                }
            }
            case KIND_FLOAT -> {
                w.ensure(presentCount * 4);
                for (int i = 0; i < liveCount; i++) {
                    Object v = vals[i];
                    if (v != null) {
                        w.writeInt32LEUnchecked(Float.floatToRawIntBits(toFloat(v)));
                    }
                }
            }
            case KIND_BOOLEAN -> {
                int bitBytes = bitMaskByteLength(presentCount);
                int start = w.reserveZeroed(bitBytes);
                int p = 0;
                for (int i = 0; i < liveCount; i++) {
                    Object v = vals[i];
                    if (v != null) {
                        if (toBoolean(v)) {
                            w.buf[start + (p >>> 3)] |= (byte) (1 << (p & 7));
                        }
                        p++;
                    }
                }
            }
            case KIND_DATETIME -> {
                boolean wholeSeconds = (colFlags & COL_FLAG_WHOLE_SECOND_TICKS) != 0;
                long prev = 0L;
                for (int i = 0; i < liveCount; i++) {
                    Object v = vals[i];
                    if (v != null) {
                        Instant inst = toInstant(v);
                        long cur = wholeSeconds
                                ? (inst.getEpochSecond() + DOTNET_UNIX_EPOCH_SECONDS)
                                : ((inst.getEpochSecond() + DOTNET_UNIX_EPOCH_SECONDS) * TICKS_PER_SECOND
                                        + (inst.getNano() / NANOS_PER_TICK));
                        w.writeZigZag64(cur - prev);
                        prev = cur;
                    }
                }
            }
            case KIND_DECIMAL -> {
                w.ensure(presentCount * 16);
                for (int i = 0; i < liveCount; i++) {
                    Object v = vals[i];
                    if (v != null) {
                        writeDotNetDecimal(w, toBigDecimal(v));
                    }
                }
            }
            default -> throw new IllegalArgumentException("Unsupported binary column kind: " + kind);
        }
    }

    private static Object[] readColumn(ByteReader r, int liveCount, byte kind, byte colFlags) {
        boolean hasNulls = (colFlags & COL_FLAG_HAS_NULLS) != 0;
        byte[] nullMask = null;
        int presentCount = liveCount;
        if (hasNulls) {
            int maskLen = bitMaskByteLength(liveCount);
            nullMask = r.readSliceCopy(maskLen);
            presentCount = countPresentBits(nullMask, liveCount);
        }

        Object[] out = new Object[liveCount];

        if (kind == KIND_BOOLEAN) {
            int bitBytes = bitMaskByteLength(presentCount);
            int bitStart = r.pos;
            r.skip(bitBytes);
            int p = 0;
            for (int i = 0; i < liveCount; i++) {
                if (hasNulls && getBit(nullMask, i)) {
                    out[i] = null;
                } else {
                    boolean b = (r.buf[bitStart + (p >>> 3)] & (1 << (p & 7))) != 0;
                    out[i] = b;
                    p++;
                }
            }
            return out;
        }

        boolean isDelta = (colFlags & COL_FLAG_DELTA_ENCODED) != 0;
        switch (kind) {
            case KIND_STRING -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) {
                        out[i] = r.readUtf8String();
                    }
                }
            }
            case KIND_INT32 -> {
                if (isDelta) {
                    long prev = 0L;
                    for (int i = 0; i < liveCount; i++) {
                        if (!hasNulls || !getBit(nullMask, i)) {
                            prev += r.readZigZag64();
                            out[i] = (long) (int) prev;
                        }
                    }
                } else {
                    for (int i = 0; i < liveCount; i++) {
                        if (!hasNulls || !getBit(nullMask, i)) {
                            out[i] = (long) r.readInt32LE();
                        }
                    }
                }
            }
            case KIND_INT64 -> {
                if (isDelta) {
                    long prev = 0L;
                    for (int i = 0; i < liveCount; i++) {
                        if (!hasNulls || !getBit(nullMask, i)) {
                            prev += r.readZigZag64();
                            out[i] = prev;
                        }
                    }
                } else {
                    for (int i = 0; i < liveCount; i++) {
                        if (!hasNulls || !getBit(nullMask, i)) {
                            out[i] = r.readInt64LE();
                        }
                    }
                }
            }
            case KIND_DOUBLE -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) {
                        out[i] = Double.longBitsToDouble(r.readInt64LE());
                    }
                }
            }
            case KIND_FLOAT -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) {
                        out[i] = (double) Float.intBitsToFloat(r.readInt32LE());
                    }
                }
            }
            case KIND_DATETIME -> {
                boolean uniformKind = (colFlags & COL_FLAG_UNIFORM_DT_KIND) != 0;
                int dtKind = (colFlags >>> DT_KIND_SHIFT) & 0x03;
                boolean wholeSeconds = (colFlags & COL_FLAG_WHOLE_SECOND_TICKS) != 0;
                long prev = 0L;
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) {
                        if (!isDelta) {
                            out[i] = decodeDotNetBinaryDateTime(r.readInt64LE());
                        } else {
                            prev += r.readZigZag64();
                            if (uniformKind) {
                                out[i] = wholeSeconds
                                        ? decodeWholeSeconds(prev, dtKind)
                                        : decodeDotNetTicks(prev, dtKind);
                            } else {
                                out[i] = decodeDotNetBinaryDateTime(prev);
                            }
                        }
                    }
                }
            }
            case KIND_DECIMAL -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) {
                        out[i] = readDotNetDecimal(r);
                    }
                }
            }
            case KIND_INT16 -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = (long) r.readInt16LE();
                }
            }
            case KIND_UINT16 -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = (long) (r.readInt16LE() & 0xFFFF);
                }
            }
            case KIND_BYTE -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = (long) (r.readByte() & 0xFF);
                }
            }
            case KIND_SBYTE -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = (long) r.readByte();
                }
            }
            case KIND_UINT32 -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = r.readInt32LE() & 0xFFFFFFFFL;
                }
            }
            case KIND_UINT64 -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = r.readInt64LE();
                }
            }
            case KIND_CHAR -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = String.valueOf((char) (r.readInt16LE() & 0xFFFF));
                }
            }
            case KIND_GUID -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = readDotNetGuid(r).toString();
                }
            }
            case KIND_DATETIME_OFFSET -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) {
                        long ticks = r.readInt64LE();
                        long offsetTicks = r.readInt64LE();
                        int offsetSec = (int) (offsetTicks / TICKS_PER_SECOND);
                        long unixTicks = ticks - DOTNET_UNIX_EPOCH_TICKS;
                        long epochSec = Math.floorDiv(unixTicks, TICKS_PER_SECOND);
                        int nanos = (int) (Math.floorMod(unixTicks, TICKS_PER_SECOND) * NANOS_PER_TICK);
                        out[i] = OffsetDateTime.of(
                                LocalDateTime.ofEpochSecond(epochSec, nanos, ZoneOffset.UTC),
                                ZoneOffset.ofTotalSeconds(offsetSec));
                    }
                }
            }
            case KIND_DATE_ONLY -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) {
                        int dayNumber = r.readInt32LE();
                        out[i] = LocalDate.ofEpochDay(dayNumber - DOTNET_DAYS_TO_UNIX_EPOCH).atStartOfDay();
                    }
                }
            }
            case KIND_TIME_ONLY, KIND_TIME_SPAN -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) out[i] = r.readInt64LE();
                }
            }
            case KIND_HALF -> {
                for (int i = 0; i < liveCount; i++) {
                    if (!hasNulls || !getBit(nullMask, i)) {
                        out[i] = (double) Float.float16ToFloat(r.readInt16LE());
                    }
                }
            }
            default -> throw new IllegalArgumentException("Unknown AXON binary column kind: " + (kind & 0xFF));
        }

        return out;
    }

    private static Object decodeWholeSeconds(long totalDotNetSeconds, int dtKind) {
        long epochSec = totalDotNetSeconds - DOTNET_UNIX_EPOCH_SECONDS;
        if (dtKind == DT_KIND_UTC) {
            return Instant.ofEpochSecond(epochSec);
        }
        return LocalDateTime.ofEpochSecond(epochSec, 0, ZoneOffset.UTC);
    }

    private static Object decodeDotNetTicks(long ticks, int dtKind) {
        long unixTicks = ticks - DOTNET_UNIX_EPOCH_TICKS;
        long epochSec = Math.floorDiv(unixTicks, TICKS_PER_SECOND);
        int nanos = (int) (Math.floorMod(unixTicks, TICKS_PER_SECOND) * NANOS_PER_TICK);
        if (dtKind == DT_KIND_UTC) {
            return Instant.ofEpochSecond(epochSec, nanos);
        }
        return LocalDateTime.ofEpochSecond(epochSec, nanos, ZoneOffset.UTC);
    }

    private static Object decodeDotNetBinaryDateTime(long bin) {
        int kind = (int) ((bin >>> 62) & 0x03L);
        long ticks = bin & 0x3FFF_FFFF_FFFF_FFFFL;
        return decodeDotNetTicks(ticks, kind);
    }

    private static void writeDotNetDecimal(ByteWriter w, BigDecimal bd) {
        if (bd.scale() < 0) {
            bd = bd.setScale(0);
        }
        int scale = bd.scale();
        BigInteger unscaled = bd.unscaledValue();
        boolean neg = unscaled.signum() < 0;
        BigInteger mag = neg ? unscaled.negate() : unscaled;

        int lo;
        int mid;
        int hi;
        if (mag.bitLength() <= 63) {
            long v = mag.longValue();
            lo = (int) v;
            mid = (int) (v >>> 32);
            hi = 0;
        } else {
            lo = mag.intValue();
            mid = mag.shiftRight(32).intValue();
            hi = mag.shiftRight(64).intValue();
        }
        int flags = (neg ? 0x8000_0000 : 0) | ((scale & 0xFF) << 16);
        w.writeInt32LEUnchecked(lo);
        w.writeInt32LEUnchecked(mid);
        w.writeInt32LEUnchecked(hi);
        w.writeInt32LEUnchecked(flags);
    }

    private static BigDecimal readDotNetDecimal(ByteReader r) {
        int lo = r.readInt32LE();
        int mid = r.readInt32LE();
        int hi = r.readInt32LE();
        int flags = r.readInt32LE();

        int scale = (flags >>> 16) & 0xFF;
        boolean neg = (flags & 0x8000_0000) != 0;

        if (hi == 0 && (mid & 0x8000_0000) == 0) {
            long unscaled = (((long) mid) << 32) | (lo & 0xFFFF_FFFFL);
            return BigDecimal.valueOf(neg ? -unscaled : unscaled, scale);
        }

        byte[] mag = new byte[12];
        mag[0] = (byte) (hi >>> 24);
        mag[1] = (byte) (hi >>> 16);
        mag[2] = (byte) (hi >>> 8);
        mag[3] = (byte) hi;
        mag[4] = (byte) (mid >>> 24);
        mag[5] = (byte) (mid >>> 16);
        mag[6] = (byte) (mid >>> 8);
        mag[7] = (byte) mid;
        mag[8] = (byte) (lo >>> 24);
        mag[9] = (byte) (lo >>> 16);
        mag[10] = (byte) (lo >>> 8);
        mag[11] = (byte) lo;
        BigInteger bi = new BigInteger(neg ? -1 : 1, mag);
        return new BigDecimal(bi, scale);
    }

    private static UUID readDotNetGuid(ByteReader r) {
        int a = r.readInt32LE();
        short b = r.readInt16LE();
        short c = r.readInt16LE();
        long msb = ((a & 0xFFFF_FFFFL) << 32) | ((b & 0xFFFFL) << 16) | (c & 0xFFFFL);
        long lsb = 0L;
        for (int i = 0; i < 8; i++) {
            lsb = (lsb << 8) | (r.readByte() & 0xFFL);
        }
        return new UUID(msb, lsb);
    }

    private static AxonType binaryKindToAxonType(byte kind) {
        return switch (kind) {
            case KIND_STRING, KIND_CHAR, KIND_GUID -> AxonType.STRING;
            case KIND_INT32, KIND_INT64, KIND_INT16, KIND_BYTE, KIND_SBYTE,
                 KIND_UINT32, KIND_UINT64, KIND_UINT16, KIND_TIME_ONLY, KIND_TIME_SPAN -> AxonType.INTEGER;
            case KIND_DOUBLE, KIND_FLOAT, KIND_HALF -> AxonType.FLOAT;
            case KIND_DECIMAL -> AxonType.DECIMAL;
            case KIND_BOOLEAN -> AxonType.BOOLEAN;
            case KIND_DATETIME, KIND_DATETIME_OFFSET, KIND_DATE_ONLY -> AxonType.TIMESTAMP;
            default -> AxonType.STRING;
        };
    }

    private static byte[] gzipCompress(byte[] src, int len) {
        try {
            ByteArrayOutputStream baos = new ByteArrayOutputStream(Math.max(64, len >>> 1));
            try (GZIPOutputStream gzos = new GZIPOutputStream(baos)) {
                gzos.write(src, 0, len);
            }
            return baos.toByteArray();
        } catch (IOException e) {
            throw new UncheckedIOException("Failed to GZip compress AXON binary body", e);
        }
    }

    private static byte[] gzipDecompress(byte[] src, int offset, int len, int expectedLen) {
        try (GZIPInputStream gzis = new GZIPInputStream(new ByteArrayInputStream(src, offset, len))) {
            if (expectedLen >= 0 && expectedLen <= 256 * 1024 * 1024) {
                byte[] out = new byte[expectedLen];
                int readTotal = 0;
                while (readTotal < expectedLen) {
                    int n = gzis.read(out, readTotal, expectedLen - readTotal);
                    if (n < 0) break;
                    readTotal += n;
                }
                if (readTotal == expectedLen && gzis.read() < 0) {
                    return out;
                }
                ByteArrayOutputStream fallback = new ByteArrayOutputStream(expectedLen + 256);
                fallback.write(out, 0, readTotal);
                gzis.transferTo(fallback);
                return fallback.toByteArray();
            }
            return gzis.readAllBytes();
        } catch (IOException e) {
            throw new UncheckedIOException("Failed to GZip decompress AXON binary body", e);
        }
    }

    private static int bitMaskByteLength(int bitCount) {
        return (bitCount + 7) >>> 3;
    }

    private static void setBit(byte[] mask, int idx) {
        mask[idx >>> 3] |= (byte) (1 << (idx & 7));
    }

    private static boolean getBit(byte[] mask, int idx) {
        return (mask[idx >>> 3] & (1 << (idx & 7))) != 0;
    }

    private static int countPresentBits(byte[] nullMask, int totalBits) {
        int fullBytes = totalBits >>> 3;
        int nulls = 0;
        for (int i = 0; i < fullBytes; i++) {
            nulls += Integer.bitCount(nullMask[i] & 0xFF);
        }
        int rem = totalBits & 7;
        if (rem > 0) {
            int validMask = (1 << rem) - 1;
            nulls += Integer.bitCount(nullMask[fullBytes] & validMask);
        }
        return totalBits - nulls;
    }

    private static long toLong(Object val) {
        if (val instanceof Number n) return n.longValue();
        return Long.parseLong(val.toString());
    }

    private static double toDouble(Object val) {
        if (val instanceof Number n) return n.doubleValue();
        return Double.parseDouble(val.toString());
    }

    private static float toFloat(Object val) {
        if (val instanceof Number n) return n.floatValue();
        return Float.parseFloat(val.toString());
    }

    private static boolean toBoolean(Object val) {
        if (val instanceof Boolean b) return b;
        if (val instanceof Number n) return n.intValue() != 0;
        String s = val.toString();
        return s.equals("1") || s.equalsIgnoreCase("true");
    }

    private static BigDecimal toBigDecimal(Object val) {
        if (val instanceof BigDecimal bd) return bd;
        if (val instanceof Long l) return BigDecimal.valueOf(l);
        if (val instanceof Integer i) return BigDecimal.valueOf(i);
        if (val instanceof Number n) return BigDecimal.valueOf(n.doubleValue());
        return new BigDecimal(val.toString());
    }

    private static Instant toInstant(Object val) {
        if (val instanceof Instant i) return i;
        if (val instanceof OffsetDateTime odt) return odt.toInstant();
        if (val instanceof ZonedDateTime zdt) return zdt.toInstant();
        if (val instanceof LocalDateTime ldt) return ldt.toInstant(ZoneOffset.UTC);
        if (val instanceof LocalDate ld) return ld.atStartOfDay(ZoneOffset.UTC).toInstant();
        if (val instanceof Date d) return d.toInstant();
        if (val instanceof Long epochMillis) return Instant.ofEpochMilli(epochMillis);
        Object parsed = AxonParser.parseTimestampRange(val.toString(), 0, val.toString().length(), null, Long.MIN_VALUE);
        if (parsed instanceof Instant i) return i;
        if (parsed instanceof OffsetDateTime odt) return odt.toInstant();
        if (parsed instanceof LocalDateTime ldt) return ldt.toInstant(ZoneOffset.UTC);
        throw new IllegalArgumentException("Unsupported timestamp value: " + val);
    }

    private static final class ByteWriter {
        byte[] buf;
        int pos;

        ByteWriter(int initialCapacity) {
            this.buf = new byte[Math.max(32, initialCapacity)];
        }

        void ensure(int needed) {
            int req = pos + needed;
            if (req <= buf.length) return;
            int newCap = buf.length << 1;
            while (newCap < req) newCap <<= 1;
            buf = Arrays.copyOf(buf, newCap);
        }

        void writeByte(byte b) {
            ensure(1);
            buf[pos++] = b;
        }

        void writeBytes(byte[] src, int off, int len) {
            ensure(len);
            System.arraycopy(src, off, buf, pos, len);
            pos += len;
        }

        int reserveZeroed(int len) {
            ensure(len);
            int start = pos;
            // Fresh array regions are already zero; fill ensures correctness even if reused
            Arrays.fill(buf, start, start + len, (byte) 0);
            pos += len;
            return start;
        }

        void writeInt32LEUnchecked(int v) {
            byte[] b = buf;
            int p = pos;
            b[p] = (byte) v;
            b[p + 1] = (byte) (v >>> 8);
            b[p + 2] = (byte) (v >>> 16);
            b[p + 3] = (byte) (v >>> 24);
            pos = p + 4;
        }

        void writeInt64LEUnchecked(long v) {
            byte[] b = buf;
            int p = pos;
            b[p] = (byte) v;
            b[p + 1] = (byte) (v >>> 8);
            b[p + 2] = (byte) (v >>> 16);
            b[p + 3] = (byte) (v >>> 24);
            b[p + 4] = (byte) (v >>> 32);
            b[p + 5] = (byte) (v >>> 40);
            b[p + 6] = (byte) (v >>> 48);
            b[p + 7] = (byte) (v >>> 56);
            pos = p + 8;
        }

        void writeVarUInt32(int v) {
            ensure(5);
            int u = v;
            while ((u & ~0x7F) != 0) {
                buf[pos++] = (byte) ((u & 0x7F) | 0x80);
                u >>>= 7;
            }
            buf[pos++] = (byte) u;
        }

        void writeVarUInt64(long v) {
            ensure(10);
            long u = v;
            while ((u & ~0x7FL) != 0L) {
                buf[pos++] = (byte) (((int) u & 0x7F) | 0x80);
                u >>>= 7;
            }
            buf[pos++] = (byte) u;
        }

        void writeZigZag32(int v) {
            writeVarUInt32((v << 1) ^ (v >> 31));
        }

        void writeZigZag64(long v) {
            writeVarUInt64((v << 1) ^ (v >> 63));
        }

        void writeUtf8String(String s) {
            int len = s.length();
            if (len == 0) {
                writeByte((byte) 0);
                return;
            }
            // Fast path for ASCII strings (avoids byte[] allocation from String.getBytes)
            ensure(len + 5);
            boolean ascii = true;
            for (int i = 0; i < len; i++) {
                if (s.charAt(i) >= 0x80) {
                    ascii = false;
                    break;
                }
            }
            if (ascii) {
                writeVarUInt32(len);
                int p = pos;
                byte[] b = buf;
                for (int i = 0; i < len; i++) {
                    b[p + i] = (byte) s.charAt(i);
                }
                pos = p + len;
                return;
            }
            byte[] utf8 = s.getBytes(StandardCharsets.UTF_8);
            writeVarUInt32(utf8.length);
            writeBytes(utf8, 0, utf8.length);
        }

        byte[] toByteArray() {
            return Arrays.copyOf(buf, pos);
        }
    }

    private static final class ByteReader {
        final byte[] buf;
        int pos;
        final int end;

        ByteReader(byte[] buf, int start, int end) {
            this.buf = buf;
            this.pos = start;
            this.end = end;
        }

        private void ensure(int count) {
            if (count < 0 || pos + count > end) {
                throw new IllegalArgumentException("Unexpected end of AXON binary payload");
            }
        }

        byte readByte() {
            ensure(1);
            return buf[pos++];
        }

        short readInt16LE() {
            ensure(2);
            int p = pos;
            pos = p + 2;
            return (short) ((buf[p] & 0xFF) | ((buf[p + 1] & 0xFF) << 8));
        }

        int readInt32LE() {
            ensure(4);
            int p = pos;
            pos = p + 4;
            return (buf[p] & 0xFF)
                    | ((buf[p + 1] & 0xFF) << 8)
                    | ((buf[p + 2] & 0xFF) << 16)
                    | ((buf[p + 3] & 0xFF) << 24);
        }

        long readInt64LE() {
            ensure(8);
            int p = pos;
            pos = p + 8;
            return (buf[p] & 0xFFL)
                    | ((buf[p + 1] & 0xFFL) << 8)
                    | ((buf[p + 2] & 0xFFL) << 16)
                    | ((buf[p + 3] & 0xFFL) << 24)
                    | ((buf[p + 4] & 0xFFL) << 32)
                    | ((buf[p + 5] & 0xFFL) << 40)
                    | ((buf[p + 6] & 0xFFL) << 48)
                    | ((buf[p + 7] & 0xFFL) << 56);
        }

        int readVarUInt32() {
            if (pos < end) {
                int b0 = buf[pos] & 0xFF;
                if (b0 < 0x80) {
                    pos++;
                    return b0;
                }
            }
            int result = 0;
            int shift = 0;
            while (shift < 35) {
                int b = readByte() & 0xFF;
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) {
                    return result;
                }
                shift += 7;
            }
            throw new IllegalArgumentException("Malformed VarUInt32 in AXON binary stream");
        }

        long readVarUInt64() {
            int rem = end - pos;
            if (rem >= 2) {
                int b0 = buf[pos] & 0xFF;
                if (b0 < 0x80) {
                    pos++;
                    return b0;
                }
                int b1 = buf[pos + 1] & 0xFF;
                if (b1 < 0x80) {
                    pos += 2;
                    return (b0 & 0x7FL) | ((long) b1 << 7);
                }
            }
            long result = 0L;
            int shift = 0;
            while (shift < 70) {
                long b = readByte() & 0xFFL;
                result |= (b & 0x7FL) << shift;
                if ((b & 0x80L) == 0L) {
                    return result;
                }
                shift += 7;
            }
            throw new IllegalArgumentException("Malformed VarUInt64 in AXON binary stream");
        }

        long readZigZag64() {
            long u = readVarUInt64();
            return (u >>> 1) ^ -(u & 1L);
        }

        String readUtf8String() {
            int len = readVarUInt32();
            if (len == 0) return "";
            ensure(len);
            String s = new String(buf, pos, len, StandardCharsets.UTF_8);
            pos += len;
            return s;
        }

        byte[] readSliceCopy(int len) {
            ensure(len);
            byte[] slice = Arrays.copyOfRange(buf, pos, pos + len);
            pos += len;
            return slice;
        }

        void skip(int len) {
            ensure(len);
            pos += len;
        }
    }
}
