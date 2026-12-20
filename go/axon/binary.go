package axon

import (
	"bytes"
	"compress/gzip"
	"encoding/binary"
	"fmt"
	"io"
	"math"
	"strconv"
	"time"
)

// Compression selects the wire compression algorithm for AXON Binary v3 frames.
type Compression byte

const (
	CompressionNone   Compression = 0
	CompressionGZip   Compression = 1
	CompressionBrotli Compression = 2
	CompressionZstd   Compression = 3
)

const (
	binaryVersionV3     byte = 0x03
	flagCompressionMask byte = 0x03
	flagHasRowNulls     byte = 1 << 2
	flagAotAxonFrame    byte = 1 << 3

	colFlagHasNulls            byte = 1 << 0
	colFlagDeltaEncoded        byte = 1 << 1
	colFlagUniformDateTimeKind byte = 1 << 2
	colFlagWholeSecondTicks    byte = 1 << 5
	dtKindShift                byte = 3
	dtKindUTC                  byte = 1

	binKindString         byte = 1
	binKindInt32          byte = 2
	binKindInt64          byte = 3
	binKindDouble         byte = 4
	binKindFloat          byte = 5
	binKindBoolean        byte = 6
	binKindDateTime       byte = 7
	binKindDecimal        byte = 8
	binKindInt16          byte = 9
	binKindByte           byte = 10
	binKindSByte          byte = 11
	binKindUInt32         byte = 12
	binKindUInt64         byte = 13
	binKindUInt16         byte = 14
	binKindChar           byte = 15
	binKindGuid           byte = 16
	binKindDateTimeOffset byte = 17
	binKindDateOnly       byte = 18
	binKindTimeOnly       byte = 19
	binKindTimeSpan       byte = 20

	dotnetUnixEpochTicks   int64 = 621355968000000000
	dotnetUnixEpochSeconds int64 = 62135596800
	ticksPerSecond         int64 = 10_000_000
)

// SerializeBinary encodes rows into the wire-compatible AXON Columnar Binary v3 format.
func SerializeBinary(schema Schema, rows []map[string]any, comp Compression) ([]byte, error) { // NOSONAR - S3776: columnar binary encoder
	if schema.Name == "" {
		return nil, fmt.Errorf("schema name must not be empty")
	}
	if comp != CompressionNone && comp != CompressionGZip {
		return nil, fmt.Errorf("unsupported compression algorithm: %d", comp)
	}

	rowCount := len(rows)
	colCount := len(schema.Fields)

	// Detect null rows
	hasRowNulls := false
	liveCount := rowCount
	var rowNullMask []byte
	for r := 0; r < rowCount; r++ {
		if rows[r] == nil {
			hasRowNulls = true
			break
		}
	}
	if hasRowNulls {
		rowNullMask = make([]byte, bitMaskByteLen(rowCount))
		liveCount = 0
		for r := 0; r < rowCount; r++ {
			if rows[r] == nil {
				setBit(rowNullMask, r)
			} else {
				liveCount++
			}
		}
	}

	// Determine per-column wire kinds and flags
	kinds := make([]byte, colCount)
	colFlags := make([]byte, colCount)
	for c := 0; c < colCount; c++ {
		f := schema.Fields[c]
		kind := axonTypeToBinaryKind(f.Type)
		kinds[c] = kind

		hasNulls := false
		hasAnyTime := false
		wholeSeconds := true

		for r := 0; r < rowCount; r++ {
			if hasRowNulls && getBit(rowNullMask, r) {
				continue
			}
			v := rows[r][f.Name]
			if v == nil {
				hasNulls = true
				continue
			}
			if kind == binKindDateTime {
				t, err := coerceTime(v)
				if err != nil {
					return nil, fmt.Errorf("row %d field '%s': %w", r, f.Name, err)
				}
				hasAnyTime = true
				if t.UTC().Nanosecond() != 0 {
					wholeSeconds = false
				}
			}
		}

		var flags byte
		if hasNulls {
			flags |= colFlagHasNulls
		}
		if kind == binKindInt64 || kind == binKindInt32 {
			flags |= colFlagDeltaEncoded
		} else if kind == binKindDateTime {
			flags |= colFlagDeltaEncoded
			if hasAnyTime {
				flags |= colFlagUniformDateTimeKind | (dtKindUTC << dtKindShift)
				if wholeSeconds {
					flags |= colFlagWholeSecondTicks
				}
			}
		}
		colFlags[c] = flags
	}

	// Write columnar body
	estCap := 64 + rowCount*max(1, colCount)*8
	w := newBinWriter(estCap)

	w.writeUtf8String(schema.Name)
	w.writeVarUInt32(uint32(colCount))
	for c := 0; c < colCount; c++ {
		w.writeUtf8String(schema.Fields[c].Name)
		w.writeByte(kinds[c])
		w.writeByte(colFlags[c])
	}

	w.writeVarUInt32(uint32(rowCount))
	if hasRowNulls {
		w.writeBytes(rowNullMask)
	}

	// Write each column
	for c := 0; c < colCount; c++ {
		f := schema.Fields[c]
		kind := kinds[c]
		cf := colFlags[c]
		hasNulls := (cf & colFlagHasNulls) != 0

		presentCount := liveCount
		if hasNulls {
			mask := make([]byte, bitMaskByteLen(liveCount))
			liveIdx := 0
			presentCount = 0
			for r := 0; r < rowCount; r++ {
				if hasRowNulls && getBit(rowNullMask, r) {
					continue
				}
				if rows[r][f.Name] == nil {
					setBit(mask, liveIdx)
				} else {
					presentCount++
				}
				liveIdx++
			}
			w.writeBytes(mask)
		}

		if kind == binKindBoolean {
			bits := make([]byte, bitMaskByteLen(presentCount))
			pIdx := 0
			for r := 0; r < rowCount; r++ {
				if hasRowNulls && getBit(rowNullMask, r) {
					continue
				}
				v := rows[r][f.Name]
				if v == nil {
					continue
				}
				bv, err := coerceBool(v)
				if err != nil {
					return nil, fmt.Errorf("row %d field '%s': %w", r, f.Name, err)
				}
				if bv {
					setBit(bits, pIdx)
				}
				pIdx++
			}
			w.writeBytes(bits)
			continue
		}

		var prevDelta int64
		for r := 0; r < rowCount; r++ {
			if hasRowNulls && getBit(rowNullMask, r) {
				continue
			}
			v := rows[r][f.Name]
			if v == nil {
				continue
			}
			if err := writeColumnScalar(w, v, kind, cf, &prevDelta); err != nil {
				return nil, fmt.Errorf("row %d field '%s': %w", r, f.Name, err)
			}
		}
	}

	var frameFlags byte
	if hasRowNulls {
		frameFlags |= flagHasRowNulls
	}
	frameFlags |= byte(comp) & flagCompressionMask

	if comp == CompressionNone {
		out := make([]byte, 2+len(w.buf))
		out[0] = binaryVersionV3
		out[1] = frameFlags
		copy(out[2:], w.buf)
		return out, nil
	}

	// GZip compress body
	var gzBuf bytes.Buffer
	gzWriter := gzip.NewWriter(&gzBuf)
	if _, err := gzWriter.Write(w.buf); err != nil {
		return nil, fmt.Errorf("gzip compress failed: %w", err)
	}
	if err := gzWriter.Close(); err != nil {
		return nil, fmt.Errorf("gzip close failed: %w", err)
	}

	env := newBinWriter(8 + gzBuf.Len())
	env.writeByte(binaryVersionV3)
	env.writeByte(frameFlags)
	env.writeVarUInt32(uint32(len(w.buf)))
	env.writeBytes(gzBuf.Bytes())
	return env.buf, nil
}

// DeserializeBinary decodes an AXON Columnar Binary v3 payload (uncompressed or GZip)
// into a ParseResult.
func DeserializeBinary(data []byte) (*ParseResult, error) { // NOSONAR - S3776: columnar binary decoder
	if len(data) < 2 {
		return nil, fmt.Errorf("AXON binary payload too short (%d bytes)", len(data))
	}
	if data[0] != binaryVersionV3 {
		return nil, fmt.Errorf("unsupported AXON binary format version: %d (expected 3)", data[0])
	}

	flags := data[1]
	comp := Compression(flags & flagCompressionMask)
	hasRowNulls := (flags & flagHasRowNulls) != 0
	isAotFrame := (flags & flagAotAxonFrame) != 0

	var body []byte
	switch comp {
	case CompressionNone:
		body = data[2:]
	case CompressionGZip:
		envReader := binReader{data: data, pos: 2}
		if _, err := envReader.readVarUInt32(); err != nil {
			return nil, err
		}
		gzReader, err := gzip.NewReader(bytes.NewReader(data[envReader.pos:]))
		if err != nil {
			return nil, fmt.Errorf("gzip header error: %w", err)
		}
		decompressed, err := io.ReadAll(gzReader)
		closeErr := gzReader.Close()
		if err != nil {
			return nil, fmt.Errorf("gzip decompress failed: %w", err)
		}
		if closeErr != nil {
			return nil, fmt.Errorf("gzip close failed: %w", closeErr)
		}
		body = decompressed
	default:
		return nil, fmt.Errorf("unsupported AXON binary compression algorithm: %d", comp)
	}

	if isAotFrame {
		return Parse(string(body))
	}

	r := binReader{data: body}
	schemaName, err := r.readUtf8String()
	if err != nil {
		return nil, err
	}
	colCountU32, err := r.readVarUInt32()
	if err != nil {
		return nil, err
	}
	colCount := int(colCountU32)

	fields := make([]FieldDefinition, colCount)
	kinds := make([]byte, colCount)
	colFlags := make([]byte, colCount)

	for c := 0; c < colCount; c++ {
		colName, err := r.readUtf8String()
		if err != nil {
			return nil, err
		}
		kind, err := r.readByte()
		if err != nil {
			return nil, err
		}
		cf, err := r.readByte()
		if err != nil {
			return nil, err
		}
		kinds[c] = kind
		colFlags[c] = cf
		fields[c] = FieldDefinition{
			Name:       colName,
			Type:       binaryKindToAxonType(kind),
			IsNullable: (cf & colFlagHasNulls) != 0,
			IsDelta:    (cf & colFlagDeltaEncoded) != 0,
		}
	}

	rowCountU32, err := r.readVarUInt32()
	if err != nil {
		return nil, err
	}
	rowCount := int(rowCountU32)

	var rowNullMask []byte
	liveCount := rowCount
	if hasRowNulls {
		maskBytes := bitMaskByteLen(rowCount)
		rowNullMask, err = r.readSlice(maskBytes)
		if err != nil {
			return nil, err
		}
		liveCount = countPresentBits(rowNullMask, rowCount)
	}

	rows := make([]map[string]any, rowCount)
	for rowIdx := 0; rowIdx < rowCount; rowIdx++ {
		if hasRowNulls && getBit(rowNullMask, rowIdx) {
			rows[rowIdx] = nil
		} else {
			rows[rowIdx] = make(map[string]any, colCount)
		}
	}

	for c := 0; c < colCount; c++ {
		fieldName := fields[c].Name
		kind := kinds[c]
		cf := colFlags[c]
		hasNulls := (cf & colFlagHasNulls) != 0

		var nullMask []byte
		presentCount := liveCount
		if hasNulls {
			nullMask, err = r.readSlice(bitMaskByteLen(liveCount))
			if err != nil {
				return nil, err
			}
			presentCount = countPresentBits(nullMask, liveCount)
		}

		if kind == binKindBoolean {
			bits, err := r.readSlice(bitMaskByteLen(presentCount))
			if err != nil {
				return nil, err
			}
			liveIdx := 0
			pIdx := 0
			for rowIdx := 0; rowIdx < rowCount; rowIdx++ {
				if hasRowNulls && getBit(rowNullMask, rowIdx) {
					continue
				}
				isNull := hasNulls && getBit(nullMask, liveIdx)
				liveIdx++
				if isNull {
					rows[rowIdx][fieldName] = nil
				} else {
					rows[rowIdx][fieldName] = getBit(bits, pIdx)
					pIdx++
				}
			}
			continue
		}

		var prevDelta int64
		liveIdx := 0
		for rowIdx := 0; rowIdx < rowCount; rowIdx++ {
			if hasRowNulls && getBit(rowNullMask, rowIdx) {
				continue
			}
			isNull := hasNulls && getBit(nullMask, liveIdx)
			liveIdx++
			if isNull {
				rows[rowIdx][fieldName] = nil
				continue
			}
			val, err := readColumnScalar(&r, kind, cf, &prevDelta)
			if err != nil {
				return nil, fmt.Errorf("column '%s' row %d: %w", fieldName, rowIdx, err)
			}
			rows[rowIdx][fieldName] = val
		}
	}

	schema := Schema{
		Name:          schemaName,
		Fields:        fields,
		Delimiter:     '|',
		DeclaredCount: rowCount,
	}

	return &ParseResult{
		Schemas: []Schema{schema},
		DataBlocks: []DataBlock{
			{
				SchemaName: schemaName,
				Count:      rowCount,
				Rows:       rows,
			},
		},
	}, nil
}

func axonTypeToBinaryKind(t AxonType) byte {
	switch t {
	case TypeString:
		return binKindString
	case TypeInteger:
		return binKindInt64
	case TypeFloat:
		return binKindDouble
	case TypeDecimal:
		return binKindDecimal
	case TypeBoolean:
		return binKindBoolean
	case TypeTimestamp:
		return binKindDateTime
	default:
		return binKindString
	}
}

func binaryKindToAxonType(kind byte) AxonType {
	switch kind {
	case binKindString, binKindChar, binKindGuid:
		return TypeString
	case binKindInt32, binKindInt64, binKindInt16, binKindByte, binKindSByte, binKindUInt32, binKindUInt64, binKindUInt16, binKindTimeOnly, binKindTimeSpan:
		return TypeInteger
	case binKindDouble, binKindFloat:
		return TypeFloat
	case binKindDecimal:
		return TypeDecimal
	case binKindBoolean:
		return TypeBoolean
	case binKindDateTime, binKindDateTimeOffset, binKindDateOnly:
		return TypeTimestamp
	default:
		return TypeString
	}
}

func writeColumnScalar(w *binWriter, v any, kind, cf byte, prevDelta *int64) error { // NOSONAR - S3776: scalar binary writer
	switch kind {
	case binKindString:
		if s, ok := v.(string); ok {
			w.writeUtf8String(s)
		} else {
			w.writeUtf8String(fmt.Sprint(v))
		}
		return nil
	case binKindInt32:
		iv, err := coerceInt64(v)
		if err != nil {
			return err
		}
		if (cf & colFlagDeltaEncoded) != 0 {
			w.writeZigZagInt64(iv - *prevDelta)
			*prevDelta = iv
		} else {
			w.writeUint32(uint32(int32(iv)))
		}
		return nil
	case binKindInt64:
		iv, err := coerceInt64(v)
		if err != nil {
			return err
		}
		if (cf & colFlagDeltaEncoded) != 0 {
			w.writeZigZagInt64(iv - *prevDelta)
			*prevDelta = iv
		} else {
			w.writeUint64(uint64(iv))
		}
		return nil
	case binKindDouble:
		fv, err := coerceFloat64(v)
		if err != nil {
			return err
		}
		w.writeUint64(math.Float64bits(fv))
		return nil
	case binKindFloat:
		fv, err := coerceFloat64(v)
		if err != nil {
			return err
		}
		w.writeUint32(math.Float32bits(float32(fv)))
		return nil
	case binKindDateTime:
		t, err := coerceTime(v)
		if err != nil {
			return err
		}
		utc := t.UTC()
		var cur int64
		if (cf & colFlagUniformDateTimeKind) != 0 {
			if (cf & colFlagWholeSecondTicks) != 0 {
				cur = utc.Unix() + dotnetUnixEpochSeconds
			} else {
				cur = timeToDotnetTicks(utc)
			}
		} else {
			// .NET DateTime.ToBinary() for UTC: kind=1 in bits 62..63
			cur = timeToDotnetTicks(utc) | (int64(dtKindUTC) << 62)
		}
		if (cf & colFlagDeltaEncoded) != 0 {
			w.writeZigZagInt64(cur - *prevDelta)
			*prevDelta = cur
		} else {
			w.writeUint64(uint64(cur))
		}
		return nil
	case binKindDecimal:
		fv, err := coerceFloat64(v)
		if err != nil {
			return err
		}
		bits := float64ToDotnetDecimal(fv)
		w.writeUint32(bits[0])
		w.writeUint32(bits[1])
		w.writeUint32(bits[2])
		w.writeUint32(bits[3])
		return nil
	default:
		w.writeUtf8String(fmt.Sprint(v))
		return nil
	}
}

func readColumnScalar(r *binReader, kind, cf byte, prevDelta *int64) (any, error) {
	isDelta := (cf & colFlagDeltaEncoded) != 0
	switch kind {
	case binKindString:
		return r.readUtf8String()
	case binKindInt32:
		if isDelta {
			d, err := r.readZigZagInt64()
			if err != nil {
				return nil, err
			}
			*prevDelta += d
			return int64(int32(*prevDelta)), nil
		}
		u, err := r.readUint32()
		if err != nil {
			return nil, err
		}
		return int64(int32(u)), nil
	case binKindInt64:
		if isDelta {
			d, err := r.readZigZagInt64()
			if err != nil {
				return nil, err
			}
			*prevDelta += d
			return *prevDelta, nil
		}
		u, err := r.readUint64()
		if err != nil {
			return nil, err
		}
		return int64(u), nil
	case binKindDouble:
		u, err := r.readUint64()
		if err != nil {
			return nil, err
		}
		return math.Float64frombits(u), nil
	case binKindFloat:
		u, err := r.readUint32()
		if err != nil {
			return nil, err
		}
		return float64(math.Float32frombits(u)), nil
	case binKindBoolean:
		b, err := r.readByte()
		if err != nil {
			return nil, err
		}
		return b != 0, nil
	case binKindDateTime:
		if !isDelta {
			raw, err := r.readUint64()
			if err != nil {
				return nil, err
			}
			ticks := int64(raw & 0x3FFFFFFFFFFFFFFF)
			return dotnetTicksToTime(ticks), nil
		}
		d, err := r.readZigZagInt64()
		if err != nil {
			return nil, err
		}
		*prevDelta += d
		if (cf & colFlagUniformDateTimeKind) != 0 {
			if (cf & colFlagWholeSecondTicks) != 0 {
				return time.Unix(*prevDelta-dotnetUnixEpochSeconds, 0).UTC(), nil
			}
			return dotnetTicksToTime(*prevDelta), nil
		}
		ticks := int64(uint64(*prevDelta) & 0x3FFFFFFFFFFFFFFF)
		return dotnetTicksToTime(ticks), nil
	case binKindDecimal:
		b0, err := r.readUint32()
		if err != nil {
			return nil, err
		}
		b1, err := r.readUint32()
		if err != nil {
			return nil, err
		}
		b2, err := r.readUint32()
		if err != nil {
			return nil, err
		}
		b3, err := r.readUint32()
		if err != nil {
			return nil, err
		}
		return dotnetDecimalToFloat64([4]uint32{b0, b1, b2, b3}), nil
	case binKindInt16:
		u, err := r.readUint16()
		if err != nil {
			return nil, err
		}
		return int64(int16(u)), nil
	case binKindByte:
		b, err := r.readByte()
		if err != nil {
			return nil, err
		}
		return int64(b), nil
	case binKindSByte:
		b, err := r.readByte()
		if err != nil {
			return nil, err
		}
		return int64(int8(b)), nil
	case binKindUInt32:
		u, err := r.readUint32()
		if err != nil {
			return nil, err
		}
		return int64(u), nil
	case binKindUInt64:
		u, err := r.readUint64()
		if err != nil {
			return nil, err
		}
		return int64(u), nil
	case binKindUInt16:
		u, err := r.readUint16()
		if err != nil {
			return nil, err
		}
		return int64(u), nil
	case binKindChar:
		u, err := r.readUint16()
		if err != nil {
			return nil, err
		}
		return string(rune(u)), nil
	case binKindGuid:
		g, err := r.readSlice(16)
		if err != nil {
			return nil, err
		}
		return formatDotnetGuid(g), nil
	case binKindDateTimeOffset:
		tRaw, err := r.readUint64()
		if err != nil {
			return nil, err
		}
		_, err = r.readUint64() // offset ticks
		if err != nil {
			return nil, err
		}
		return dotnetTicksToTime(int64(tRaw)), nil
	case binKindDateOnly:
		dayNum, err := r.readUint32()
		if err != nil {
			return nil, err
		}
		ticks := int64(int32(dayNum)) * 86400 * ticksPerSecond
		return dotnetTicksToTime(ticks), nil
	case binKindTimeOnly, binKindTimeSpan:
		raw, err := r.readUint64()
		if err != nil {
			return nil, err
		}
		return int64(raw), nil
	default:
		return nil, fmt.Errorf("unsupported binary column kind: %d", kind)
	}
}

func timeToDotnetTicks(t time.Time) int64 {
	utc := t.UTC()
	return utc.Unix()*ticksPerSecond + int64(utc.Nanosecond()/100) + dotnetUnixEpochTicks
}

func dotnetTicksToTime(ticks int64) time.Time {
	rel := ticks - dotnetUnixEpochTicks
	sec := rel / ticksPerSecond
	rem := rel % ticksPerSecond
	if rem < 0 {
		rem += ticksPerSecond
		sec--
	}
	return time.Unix(sec, rem*100).UTC()
}

func float64ToDotnetDecimal(v float64) [4]uint32 { // NOSONAR - S3776: IEEE-754 to .NET decimal conversion
	if math.IsNaN(v) || math.IsInf(v, 0) || v == 0 {
		return [4]uint32{}
	}
	neg := v < 0
	if neg {
		v = -v
	}

	s := strconv.FormatFloat(v, 'f', -1, 64)
	dotIdx := -1
	for i := 0; i < len(s); i++ {
		if s[i] == '.' {
			dotIdx = i
			break
		}
	}

	var intPart, fracPart string
	if dotIdx >= 0 {
		intPart = s[:dotIdx]
		fracPart = s[dotIdx+1:]
	} else {
		intPart = s
	}

	// Trim leading zeros from integer part
	iStart := 0
	for iStart < len(intPart) && intPart[iStart] == '0' {
		iStart++
	}
	intPart = intPart[iStart:]

	// Trim trailing zeros from fractional part
	fEnd := len(fracPart)
	for fEnd > 0 && fracPart[fEnd-1] == '0' {
		fEnd--
	}
	fracPart = fracPart[:fEnd]

	// Clamp to max 28 significant decimal digits for 96-bit .NET decimal
	const maxDigits = 28
	if len(intPart)+len(fracPart) > maxDigits {
		allowedFrac := maxDigits - len(intPart)
		if allowedFrac < 0 {
			allowedFrac = 0
		}
		if allowedFrac < len(fracPart) {
			fracPart = fracPart[:allowedFrac]
		}
	}

	var lo, mid, hi uint32
	mulAdd := func(digit byte) {
		d := uint64(digit - '0')
		t0 := uint64(lo)*10 + d
		lo = uint32(t0)
		t1 := uint64(mid)*10 + (t0 >> 32)
		mid = uint32(t1)
		t2 := uint64(hi)*10 + (t1 >> 32)
		hi = uint32(t2)
	}

	for i := 0; i < len(intPart); i++ {
		mulAdd(intPart[i])
	}
	for i := 0; i < len(fracPart); i++ {
		mulAdd(fracPart[i])
	}

	flags := uint32(len(fracPart)) << 16
	if neg {
		flags |= 0x80000000
	}
	return [4]uint32{lo, mid, hi, flags}
}

func dotnetDecimalToFloat64(bits [4]uint32) float64 {
	lo := float64(bits[0])
	mid := float64(bits[1]) * 4294967296.0
	hi := float64(bits[2]) * 18446744073709551616.0
	flags := bits[3]
	scale := int((flags >> 16) & 0xFF)
	neg := (flags & 0x80000000) != 0

	mag := lo + mid + hi
	if scale > 0 {
		mag /= math.Pow10(scale)
	}
	if neg {
		return -mag
	}
	return mag
}

func formatDotnetGuid(g []byte) string {
	d1 := binary.LittleEndian.Uint32(g[0:4])
	d2 := binary.LittleEndian.Uint16(g[4:6])
	d3 := binary.LittleEndian.Uint16(g[6:8])
	return fmt.Sprintf("%08x-%04x-%04x-%02x%02x-%02x%02x%02x%02x%02x%02x",
		d1, d2, d3, g[8], g[9], g[10], g[11], g[12], g[13], g[14], g[15])
}

func bitMaskByteLen(bitCount int) int {
	return (bitCount + 7) >> 3
}

func setBit(mask []byte, idx int) {
	mask[idx>>3] |= 1 << uint(idx&7)
}

func getBit(mask []byte, idx int) bool {
	return (mask[idx>>3] & (1 << uint(idx&7))) != 0
}

func countPresentBits(nullMask []byte, totalBits int) int {
	nulls := 0
	for i := 0; i < totalBits; i++ {
		if getBit(nullMask, i) {
			nulls++
		}
	}
	return totalBits - nulls
}

func zigZagEncode64(v int64) uint64 {
	return uint64((v << 1) ^ (v >> 63))
}

func zigZagDecode64(v uint64) int64 {
	return int64(v>>1) ^ -int64(v&1)
}

type binWriter struct {
	buf []byte
}

func newBinWriter(capacity int) *binWriter {
	return &binWriter{buf: make([]byte, 0, capacity)}
}

func (w *binWriter) writeByte(v byte) {
	w.buf = append(w.buf, v)
}

func (w *binWriter) writeBytes(b []byte) {
	w.buf = append(w.buf, b...)
}

func (w *binWriter) writeUint32(v uint32) {
	var tmp [4]byte
	binary.LittleEndian.PutUint32(tmp[:], v)
	w.buf = append(w.buf, tmp[:]...)
}

func (w *binWriter) writeUint64(v uint64) {
	var tmp [8]byte
	binary.LittleEndian.PutUint64(tmp[:], v)
	w.buf = append(w.buf, tmp[:]...)
}

func (w *binWriter) writeVarUInt32(v uint32) {
	for v >= 0x80 {
		w.buf = append(w.buf, byte(v)|0x80)
		v >>= 7
	}
	w.buf = append(w.buf, byte(v))
}

func (w *binWriter) writeVarUInt64(v uint64) {
	for v >= 0x80 {
		w.buf = append(w.buf, byte(v)|0x80)
		v >>= 7
	}
	w.buf = append(w.buf, byte(v))
}

func (w *binWriter) writeZigZagInt64(v int64) {
	w.writeVarUInt64(zigZagEncode64(v))
}

func (w *binWriter) writeUtf8String(s string) {
	w.writeVarUInt32(uint32(len(s)))
	w.buf = append(w.buf, s...)
}

type binReader struct {
	data []byte
	pos  int
}

func (r *binReader) ensureAvailable(n int) error {
	if n < 0 || r.pos+n > len(r.data) {
		return fmt.Errorf("unexpected end of AXON binary payload (need %d bytes at offset %d)", n, r.pos)
	}
	return nil
}

func (r *binReader) readByte() (byte, error) {
	if err := r.ensureAvailable(1); err != nil {
		return 0, err
	}
	v := r.data[r.pos]
	r.pos++
	return v, nil
}

func (r *binReader) readUint16() (uint16, error) {
	if err := r.ensureAvailable(2); err != nil {
		return 0, err
	}
	v := binary.LittleEndian.Uint16(r.data[r.pos : r.pos+2])
	r.pos += 2
	return v, nil
}

func (r *binReader) readUint32() (uint32, error) {
	if err := r.ensureAvailable(4); err != nil {
		return 0, err
	}
	v := binary.LittleEndian.Uint32(r.data[r.pos : r.pos+4])
	r.pos += 4
	return v, nil
}

func (r *binReader) readUint64() (uint64, error) {
	if err := r.ensureAvailable(8); err != nil {
		return 0, err
	}
	v := binary.LittleEndian.Uint64(r.data[r.pos : r.pos+8])
	r.pos += 8
	return v, nil
}

func (r *binReader) readVarUInt32() (uint32, error) {
	var result uint32
	for shift := uint(0); shift < 35; shift += 7 {
		b, err := r.readByte()
		if err != nil {
			return 0, err
		}
		result |= uint32(b&0x7F) << shift
		if (b & 0x80) == 0 {
			return result, nil
		}
	}
	return 0, fmt.Errorf("malformed varuint32 in AXON binary payload")
}

func (r *binReader) readVarUInt64() (uint64, error) {
	var result uint64
	for shift := uint(0); shift < 70; shift += 7 {
		b, err := r.readByte()
		if err != nil {
			return 0, err
		}
		result |= uint64(b&0x7F) << shift
		if (b & 0x80) == 0 {
			return result, nil
		}
	}
	return 0, fmt.Errorf("malformed varuint64 in AXON binary payload")
}

func (r *binReader) readZigZagInt64() (int64, error) {
	u, err := r.readVarUInt64()
	if err != nil {
		return 0, err
	}
	return zigZagDecode64(u), nil
}

func (r *binReader) readUtf8String() (string, error) {
	byteLen, err := r.readVarUInt32()
	if err != nil {
		return "", err
	}
	n := int(byteLen)
	if n == 0 {
		return "", nil
	}
	if err := r.ensureAvailable(n); err != nil {
		return "", err
	}
	s := string(r.data[r.pos : r.pos+n])
	r.pos += n
	return s, nil
}

func (r *binReader) readSlice(n int) ([]byte, error) {
	if err := r.ensureAvailable(n); err != nil {
		return nil, err
	}
	slice := r.data[r.pos : r.pos+n]
	r.pos += n
	return slice, nil
}
