package axon

import (
	"fmt"
	"math"
	"sort"
	"strconv"
	"strings"
	"time"
)

const (
	v2MinRowsForDefaults    = 3
	v2MinRowsForDelta       = 3
	v2MinRowsForDictionary  = 4
	v2MaxDictionaryEntries  = 16
	v2MaxTimestampDeltaSecs = int64(10_000_000)
)

// Serialize serializes rows using AXON v1 compact format.
func Serialize(schema Schema, rows []map[string]any) (string, error) { // NOSONAR - S3776: v1 text serializer
	if schema.Name == "" {
		return "", fmt.Errorf("schema name must not be empty")
	}
	delim := schema.Delimiter
	if delim == 0 {
		delim = '|'
	}

	var b strings.Builder
	b.Grow(64 + len(rows)*max(1, len(schema.Fields))*12)

	// Header: `Name[count](col:T,...)  (include delimiter if non-pipe)
	b.WriteByte('`')
	b.WriteString(schema.Name)
	b.WriteByte('[')
	b.WriteString(strconv.Itoa(len(rows)))
	if delim != '|' {
		b.WriteByte(delim)
	}
	b.WriteString("](")
	for i, f := range schema.Fields {
		if i > 0 {
			b.WriteByte(',')
		}
		b.WriteString(f.Name)
		b.WriteByte(':')
		b.WriteString(string(f.Type))
		if f.IsNullable {
			b.WriteByte('?')
		}
	}
	b.WriteString(")\n")

	colCount := len(schema.Fields)
	for rIdx, row := range rows {
		for cIdx, f := range schema.Fields {
			if cIdx > 0 {
				b.WriteByte(delim)
			}
			var raw any
			if row != nil {
				raw = row[f.Name]
			}
			if raw == nil {
				b.WriteByte('_')
				continue
			}
			s, err := formatScalarV1(raw, f.Type)
			if err != nil {
				return "", fmt.Errorf("row %d field '%s': %w", rIdx, f.Name, err)
			}
			if f.Type == TypeString {
				writeCellString(&b, s, delim, cIdx == 0, colCount == 1, false)
			} else {
				b.WriteString(s)
			}
		}
		b.WriteByte('\n')
	}

	b.WriteString("~\n")
	return b.String(), nil
}

type v2ColumnPlan struct {
	field            FieldDefinition
	isDelta          bool
	hasDefault       bool
	defaultIsNull    bool
	defaultRaw       string
	defaultDictIndex int
	dictValues       []string
	dictLookup       map[string]int
}

// SerializeCompactLlm serializes rows using AXON v2.0 CompactLlm format with
// automatic @yyMMdd base date, I+/T+ delta encoding, inline [dict], =default elision,
// ^ repeat markers, and trailing default omission.
func SerializeCompactLlm(schema Schema, rows []map[string]any) (string, error) { // NOSONAR - S3776: v2 CompactLlm serializer
	if schema.Name == "" {
		return "", fmt.Errorf("schema name must not be empty")
	}

	delim := schema.Delimiter
	if delim == 0 {
		delim = ','
	}

	rowCount := len(rows)
	colCount := len(schema.Fields)

	if rowCount == 0 || colCount == 0 {
		var b strings.Builder
		plans := make([]v2ColumnPlan, colCount)
		for c := 0; c < colCount; c++ {
			plans[c] = v2ColumnPlan{field: schema.Fields[c], defaultDictIndex: -1}
		}
		writeV2Header(&b, schema.Name, rowCount, delim, time.Time{}, false, plans)
		b.WriteString("~\n")
		return b.String(), nil
	}

	// Materialize normalized cell matrix (flat row-major)
	totalCells := rowCount * colCount
	cellText := make([]string, totalCells)
	cellNull := make([]bool, totalCells)
	cellInt := make([]int64, totalCells)
	cellTime := make([]time.Time, totalCells)
	cellTimeValid := make([]bool, totalCells)

	for r := 0; r < rowCount; r++ {
		row := rows[r]
		for c := 0; c < colCount; c++ {
			idx := r*colCount + c
			f := schema.Fields[c]
			var raw any
			if row != nil {
				raw = row[f.Name]
			}
			if raw == nil {
				cellNull[idx] = true
				continue
			}

			switch f.Type {
			case TypeInteger:
				v, err := coerceInt64(raw)
				if err != nil {
					return "", fmt.Errorf("row %d field '%s': %w", r, f.Name, err)
				}
				cellInt[idx] = v
				cellText[idx] = strconv.FormatInt(v, 10)
			case TypeTimestamp:
				t, err := coerceTime(raw)
				if err != nil {
					return "", fmt.Errorf("row %d field '%s': %w", r, f.Name, err)
				}
				utc := t.UTC()
				cellTime[idx] = utc
				cellTimeValid[idx] = true
				cellText[idx] = formatTimestampUTC(utc)
			default:
				s, err := formatScalarV1(raw, f.Type)
				if err != nil {
					return "", fmt.Errorf("row %d field '%s': %w", r, f.Name, err)
				}
				cellText[idx] = s
			}
		}
	}

	// Detect multi-column baseDate (@yyMMdd)
	baseDate, hasBaseDate := findMultiColumnBaseDate(schema.Fields, cellNull, cellTime, cellTimeValid, rowCount, colCount)

	// Analyze columns for I+, T+, [dict], =default
	plans := make([]v2ColumnPlan, colCount)
	for c := 0; c < colCount; c++ {
		plan := v2ColumnPlan{
			field:            schema.Fields[c],
			defaultDictIndex: -1,
		}
		f := schema.Fields[c]

		if f.Type == TypeTimestamp && hasBaseDate && rowCount >= v2MinRowsForDelta {
			evaluateTimestampDelta(&plan, c, colCount, rowCount, cellNull, cellTime, cellTimeValid, baseDate)
		}
		if f.Type == TypeInteger && rowCount >= v2MinRowsForDelta {
			evaluateIntegerDelta(&plan, c, colCount, rowCount, cellNull, cellInt, cellText)
		}
		if f.Type == TypeString && rowCount >= v2MinRowsForDictionary {
			evaluateStringDictionary(&plan, c, colCount, rowCount, cellNull, cellText)
		}
		if !plan.isDelta && len(plan.dictValues) == 0 && rowCount >= v2MinRowsForDefaults {
			evaluateColumnDefault(&plan, c, colCount, rowCount, cellNull, cellText, cellTime, cellTimeValid, baseDate, hasBaseDate)
		}

		plans[c] = plan
	}

	var out strings.Builder
	out.Grow(64 + rowCount*colCount*8)
	writeV2Header(&out, schema.Name, rowCount, delim, baseDate, hasBaseDate, plans)

	// Encode rows
	prevInt := make([]int64, colCount)
	hasPrevInt := make([]bool, colCount)
	prevTs := make([]time.Time, colCount)
	hasPrevTs := make([]bool, colCount)
	prevTsDelta := make([]int64, colCount)
	hasPrevTsDelta := make([]bool, colCount)

	rowCells := make([]string, colCount)

	for r := 0; r < rowCount; r++ {
		lastNonEmpty := -1

		for c := 0; c < colCount; c++ {
			idx := r*colCount + c
			plan := &plans[c]
			isNull := cellNull[idx]
			var encoded string

			if plan.isDelta && plan.field.Type == TypeInteger {
				encoded = encodeDeltaIntCell(isNull, cellInt[idx], c, colCount == 1, prevInt, hasPrevInt)
			} else if plan.isDelta && plan.field.Type == TypeTimestamp {
				encoded = encodeDeltaTimestampCell(isNull, cellText[idx], cellTime[idx], cellTimeValid[idx], c, colCount == 1, baseDate, prevTs, hasPrevTs, prevTsDelta, hasPrevTsDelta)
			} else if plan.dictLookup != nil {
				encoded = encodeDictCell(r, c, colCount, isNull, cellText[idx], cellNull, cellText, plan)
			} else {
				encoded = encodeGeneralCell(r, c, colCount, isNull, cellText[idx], cellTime[idx], cellTimeValid[idx], cellNull, cellText, plan, baseDate, hasBaseDate, delim)
			}

			rowCells[c] = encoded
			if len(encoded) > 0 {
				lastNonEmpty = c
			}
		}

		emitCount := lastNonEmpty + 1
		if emitCount == 0 {
			if colCount >= 2 {
				out.WriteByte(delim)
			} else if plans[0].hasDefault {
				if plans[0].defaultIsNull {
					out.WriteByte('_')
				} else {
					writeCellString(&out, plans[0].defaultRaw, delim, true, true, true)
				}
			} else {
				out.WriteString(`""`)
			}
			out.WriteByte('\n')
			continue
		}

		for c := 0; c < emitCount; c++ {
			if c > 0 {
				out.WriteByte(delim)
			}
			out.WriteString(rowCells[c])
		}
		out.WriteByte('\n')
	}

	out.WriteString("~\n")
	return out.String(), nil
}

func findMultiColumnBaseDate(fields []FieldDefinition, cellNull []bool, cellTime []time.Time, cellTimeValid []bool, rowCount, colCount int) (time.Time, bool) { // NOSONAR - S3776: base date planner
	var minDate time.Time
	found := false

	for c := 0; c < colCount; c++ {
		if fields[c].Type != TypeTimestamp {
			continue
		}
		for r := 0; r < rowCount; r++ {
			idx := r*colCount + c
			if cellNull[idx] || !cellTimeValid[idx] {
				continue
			}
			t := cellTime[idx]
			if t.Nanosecond() == 0 && t.Year() >= 2000 && t.Year() <= 2099 {
				day := time.Date(t.Year(), t.Month(), t.Day(), 0, 0, 0, 0, time.UTC)
				if !found || day.Before(minDate) {
					minDate = day
					found = true
				}
			}
		}
	}

	return minDate, found
}

func evaluateIntegerDelta(plan *v2ColumnPlan, col, colCount, rowCount int, cellNull []bool, cellInt []int64, cellText []string) {
	var rawChars, deltaChars int64
	hasPrev := false
	var prev int64
	nonNullCount := 0

	for r := 0; r < rowCount; r++ {
		idx := r*colCount + col
		if cellNull[idx] {
			rawChars++
			deltaChars++
			continue
		}
		cur := cellInt[idx]
		rawChars += int64(len(cellText[idx]))
		nonNullCount++
		if !hasPrev {
			deltaChars += int64(len(cellText[idx]))
			prev = cur
			hasPrev = true
			continue
		}
		// Check signed overflow
		delta := cur - prev
		if (cur > 0 && prev < 0 && delta < 0) || (cur < 0 && prev > 0 && delta > 0) {
			return
		}
		prev = cur
		if delta != 1 {
			deltaChars += int64(len(strconv.FormatInt(delta, 10)))
		}
	}

	if nonNullCount >= v2MinRowsForDelta && deltaChars+2 < rawChars {
		plan.isDelta = true
	}
}

func evaluateTimestampDelta(plan *v2ColumnPlan, col, colCount, rowCount int, cellNull []bool, cellTime []time.Time, cellTimeValid []bool, baseDate time.Time) { // NOSONAR - S3776, S107: hot-path columnar delta planner
	var baseChars, deltaChars int64
	hasPrev := false
	var prev time.Time
	hasPrevDelta := false
	var prevDeltaSec int64
	deltaHits := 0

	for r := 0; r < rowCount; r++ {
		idx := r*colCount + col
		if cellNull[idx] {
			baseChars++
			deltaChars++
			continue
		}
		if !cellTimeValid[idx] || cellTime[idx].Nanosecond() != 0 {
			return
		}
		dt := cellTime[idx]
		rel := formatRelativeDate(dt, baseDate, false)
		baseChars += int64(len(rel))
		if !hasPrev {
			deltaChars += int64(len(rel))
			prev = dt
			hasPrev = true
			continue
		}
		deltaSec := dt.Unix() - prev.Unix()
		prev = dt
		if deltaSec > -v2MaxTimestampDeltaSecs && deltaSec < v2MaxTimestampDeltaSecs {
			repeated := hasPrevDelta && deltaSec == prevDeltaSec && colCount > 1
			prevDeltaSec = deltaSec
			hasPrevDelta = true
			deltaHits++
			if !repeated {
				deltaChars += int64(len(strconv.FormatInt(deltaSec, 10)))
			}
		} else {
			hasPrevDelta = false
			deltaChars += int64(len(rel) + 2)
		}
	}

	if deltaHits >= v2MinRowsForDelta-1 && deltaChars+3 < baseChars {
		plan.isDelta = true
	}
}

type dictEntryCount struct {
	val   string
	count int
}

func evaluateStringDictionary(plan *v2ColumnPlan, col, colCount, rowCount int, cellNull []bool, cellText []string) { // NOSONAR - S3776: hot-path dictionary planner
	counts := make(map[string]int, v2MaxDictionaryEntries+1)
	nullCount := 0
	var rawNonNullChars int64

	for r := 0; r < rowCount; r++ {
		idx := r*colCount + col
		if cellNull[idx] {
			nullCount++
			continue
		}
		v := cellText[idx]
		rawNonNullChars += int64(len(v))
		if _, ok := counts[v]; !ok {
			if len(counts) >= v2MaxDictionaryEntries {
				return
			}
		}
		counts[v]++
	}

	if len(counts) < 2 {
		return
	}

	ordered := make([]dictEntryCount, 0, len(counts))
	for k, v := range counts {
		ordered = append(ordered, dictEntryCount{val: k, count: v})
	}
	sort.Slice(ordered, func(i, j int) bool {
		if ordered[i].count != ordered[j].count {
			return ordered[i].count > ordered[j].count
		}
		return ordered[i].val < ordered[j].val
	})

	headerCost := int64(2) // '[' and ']'
	var dictCellCost int64
	for i, entry := range ordered {
		if i > 0 {
			headerCost++
		}
		headerCost += int64(len(escapeHeaderValue(entry.val)))
		idxLen := int64(1)
		if i >= 10 {
			idxLen = 2
		}
		dictCellCost += int64(entry.count) * idxLen
	}

	defaultNull := nullCount >= v2MinRowsForDefaults && nullCount*2 >= rowCount
	defaultZero := !defaultNull && ordered[0].count >= v2MinRowsForDefaults && ordered[0].count*2 >= rowCount
	if defaultZero {
		dictCellCost -= int64(ordered[0].count)
		headerCost += 2 // "=0"
	} else if defaultNull {
		headerCost += 2 // "=_"
	}

	var bestPlainSaved int64
	if ordered[0].count*2 >= rowCount {
		bestPlainSaved = int64(ordered[0].count)*int64(len(ordered[0].val)) - int64(len(escapeHeaderValue(ordered[0].val))) - 1
		if bestPlainSaved < 0 {
			bestPlainSaved = 0
		}
	}
	plainNetCost := rawNonNullChars - bestPlainSaved
	dictNetCost := headerCost + dictCellCost
	if defaultNull {
		dictNetCost -= int64(nullCount)
	}

	if dictNetCost+4 < plainNetCost {
		dict := make([]string, len(ordered))
		lookup := make(map[string]int, len(ordered))
		for i, entry := range ordered {
			dict[i] = entry.val
			lookup[entry.val] = i
		}
		plan.dictValues = dict
		plan.dictLookup = lookup
		if defaultNull {
			plan.hasDefault = true
			plan.defaultIsNull = true
		} else if defaultZero {
			plan.hasDefault = true
			plan.defaultRaw = "0"
			plan.defaultDictIndex = 0
		}
	}
}

func evaluateColumnDefault(plan *v2ColumnPlan, col, colCount, rowCount int, cellNull []bool, cellText []string, cellTime []time.Time, cellTimeValid []bool, baseDate time.Time, hasBaseDate bool) { // NOSONAR - S3776, S107: hot-path default value planner
	counts := make(map[string]int, 16)
	nullCount := 0
	isTsWithBase := plan.field.Type == TypeTimestamp && hasBaseDate

	for r := 0; r < rowCount; r++ {
		idx := r*colCount + col
		if cellNull[idx] {
			nullCount++
			continue
		}
		key := cellText[idx]
		if isTsWithBase && cellTimeValid[idx] && cellTime[idx].Nanosecond() == 0 {
			key = formatRelativeDate(cellTime[idx], baseDate, false)
		} else if plan.field.Type == TypeFloat || plan.field.Type == TypeDecimal {
			key = trimLeadingZeroNumeric(key)
		}
		counts[key]++
	}

	bestIsNull := nullCount > 0
	bestCount := nullCount
	bestVal := ""
	for k, cnt := range counts {
		if cnt > bestCount || (cnt == bestCount && !bestIsNull && k < bestVal) {
			bestCount = cnt
			bestVal = k
			bestIsNull = false
		}
	}

	if bestCount*2 < rowCount || bestCount < v2MinRowsForDefaults || (!bestIsNull && bestVal == "") {
		return
	}

	cellLen := int64(1)
	headerLen := int64(2) // "=_"
	if !bestIsNull {
		cellLen = int64(len(bestVal))
		headerLen = int64(1 + len(escapeHeaderValue(bestVal)))
	}
	if int64(bestCount)*cellLen > headerLen {
		plan.hasDefault = true
		plan.defaultIsNull = bestIsNull
		plan.defaultRaw = bestVal
	}
}

func writeV2Header(b *strings.Builder, name string, rowCount int, delim byte, baseDate time.Time, hasBaseDate bool, plans []v2ColumnPlan) { // NOSONAR - S3776: v2 header formatter
	b.WriteByte('`')
	b.WriteString(name)
	b.WriteByte('[')
	b.WriteString(strconv.Itoa(rowCount))
	b.WriteByte(delim)
	b.WriteString("v2")
	if hasBaseDate {
		b.WriteByte('@')
		b.WriteString(baseDate.Format("060102"))
	}
	b.WriteString("](")
	for i := range plans {
		if i > 0 {
			b.WriteByte(',')
		}
		p := &plans[i]
		f := p.field
		b.WriteString(f.Name)
		if f.Type != TypeString {
			b.WriteByte(':')
			b.WriteString(string(f.Type))
			if p.isDelta {
				b.WriteByte('+')
			}
		}
		if f.IsNullable {
			b.WriteByte('?')
		}
		if len(p.dictValues) > 0 {
			b.WriteByte('[')
			for j, v := range p.dictValues {
				if j > 0 {
					b.WriteByte(',')
				}
				b.WriteString(escapeHeaderValue(v))
			}
			b.WriteByte(']')
		}
		if p.hasDefault {
			b.WriteByte('=')
			if p.defaultIsNull {
				b.WriteByte('_')
			} else {
				b.WriteString(escapeHeaderValue(p.defaultRaw))
			}
		}
	}
	b.WriteString(")\n")
}

func encodeDeltaIntCell(isNull bool, val int64, c int, isOnlyCol bool, prevInt []int64, hasPrevInt []bool) string {
	if isNull {
		return "_"
	}
	if !hasPrevInt[c] {
		prevInt[c] = val
		hasPrevInt[c] = true
		return strconv.FormatInt(val, 10)
	}
	delta := val - prevInt[c]
	prevInt[c] = val
	if delta == 1 && !isOnlyCol {
		return ""
	}
	return strconv.FormatInt(delta, 10)
}

func encodeDeltaTimestampCell(isNull bool, rawText string, dt time.Time, dtValid bool, c int, isOnlyCol bool, baseDate time.Time, prevTs []time.Time, hasPrevTs []bool, prevTsDelta []int64, hasPrevTsDelta []bool) string { // NOSONAR - S107: hot-path cell encoder
	if isNull {
		return "_"
	}
	if !dtValid || dt.Nanosecond() != 0 {
		hasPrevTsDelta[c] = false
		return rawText
	}
	if !hasPrevTs[c] {
		prevTs[c] = dt
		hasPrevTs[c] = true
		hasPrevTsDelta[c] = false
		return formatRelativeDate(dt, baseDate, false)
	}
	deltaSec := dt.Unix() - prevTs[c].Unix()
	prevTs[c] = dt
	if deltaSec > -v2MaxTimestampDeltaSecs && deltaSec < v2MaxTimestampDeltaSecs {
		if hasPrevTsDelta[c] && deltaSec == prevTsDelta[c] && !isOnlyCol {
			return ""
		}
		prevTsDelta[c] = deltaSec
		hasPrevTsDelta[c] = true
		return strconv.FormatInt(deltaSec, 10)
	}
	hasPrevTsDelta[c] = false
	return formatRelativeDate(dt, baseDate, true)
}

func encodeDictCell(r, c, colCount int, isNull bool, val string, cellNull []bool, cellText []string, plan *v2ColumnPlan) string { // NOSONAR - S107: hot-path dict cell encoder
	if isNull {
		if plan.hasDefault && plan.defaultIsNull {
			return ""
		}
		return "_"
	}
	dictIdx := plan.dictLookup[val]
	if plan.hasDefault && plan.defaultDictIndex == dictIdx {
		return ""
	}
	if r > 0 && dictIdx >= 10 && sameAsPreviousCell(r, c, colCount, false, val, cellNull, cellText) {
		return "^"
	}
	return strconv.Itoa(dictIdx)
}

func encodeGeneralCell(r, c, colCount int, isNull bool, rawText string, dt time.Time, dtValid bool, cellNull []bool, cellText []string, plan *v2ColumnPlan, baseDate time.Time, hasBaseDate bool, delim byte) string { // NOSONAR - S107: hot-path cell encoder
	if isNull {
		if plan.hasDefault && plan.defaultIsNull {
			return ""
		}
		return "_"
	}

	logical := rawText
	if plan.field.Type == TypeTimestamp && hasBaseDate && dtValid && dt.Nanosecond() == 0 {
		logical = formatRelativeDate(dt, baseDate, false)
	} else if plan.field.Type == TypeFloat || plan.field.Type == TypeDecimal {
		logical = trimLeadingZeroNumeric(rawText)
	}

	if plan.hasDefault && !plan.defaultIsNull && logical == plan.defaultRaw {
		return ""
	}

	var wire string
	if plan.field.Type == TypeString {
		var sb strings.Builder
		writeCellString(&sb, logical, delim, c == 0, colCount == 1, plan.hasDefault)
		wire = sb.String()
	} else {
		wire = logical
	}

	if r > 0 && len(wire) > 1 && sameAsPreviousCell(r, c, colCount, false, rawText, cellNull, cellText) {
		return "^"
	}
	return wire
}

func sameAsPreviousCell(r, c, colCount int, isNull bool, rawText string, cellNull []bool, cellText []string) bool {
	prevIdx := (r-1)*colCount + c
	if cellNull[prevIdx] != isNull {
		return false
	}
	if isNull {
		return true
	}
	return cellText[prevIdx] == rawText
}

func formatRelativeDate(dt, baseDate time.Time, forcePlus bool) string {
	diffSec := dt.Unix() - baseDate.Unix()
	days := diffSec / 86400
	rem := diffSec % 86400
	if rem < 0 {
		rem += 86400
		days--
	}
	if rem == 0 && !forcePlus {
		return strconv.FormatInt(days, 10)
	}
	return strconv.FormatInt(days, 10) + "+" + strconv.FormatInt(rem, 10)
}

func trimLeadingZeroNumeric(s string) string {
	if len(s) >= 2 && s[0] == '0' && s[1] == '.' {
		return s[1:]
	}
	if len(s) >= 3 && s[0] == '-' && s[1] == '0' && s[2] == '.' {
		return "-" + s[2:]
	}
	return s
}

func escapeHeaderValue(s string) string {
	needsQuote := s == "" || s == "_" || s[0] == ' ' || s[len(s)-1] == ' '
	if !needsQuote {
		for i := 0; i < len(s); i++ {
			c := s[i]
			if c == ',' || c == ']' || c == '[' || c == ')' || c == '(' || c == '}' || c == '{' || c == '=' || c == '"' || c == '\\' || c == '\n' || c == '\r' || c == '\t' {
				needsQuote = true
				break
			}
		}
	}
	if !needsQuote {
		return s
	}
	var b strings.Builder
	b.Grow(len(s) + 4)
	b.WriteByte('"')
	writeEscapedBytes(&b, s)
	b.WriteByte('"')
	return b.String()
}

func writeCellString(b *strings.Builder, s string, delim byte, isFirstField, isOnlyField, hasDefault bool) { // NOSONAR - S3776: hot-path cell escaper
	needsQuote := false
	if s == "" {
		if hasDefault || isOnlyField {
			needsQuote = true
		}
	} else if s == "_" || s == "^" {
		needsQuote = true
	} else if isFirstField && s[0] == '~' {
		needsQuote = true
	} else if isASCIIWhitespace(s[0]) || isASCIIWhitespace(s[len(s)-1]) {
		needsQuote = true
	} else {
		for i := 0; i < len(s); i++ {
			c := s[i]
			if c == delim || c == '"' || c == '\\' || c == '\n' || c == '\r' || c == '\t' {
				needsQuote = true
				break
			}
		}
	}

	if !needsQuote {
		b.WriteString(s)
		return
	}

	b.WriteByte('"')
	writeEscapedBytes(b, s)
	b.WriteByte('"')
}

func writeEscapedBytes(b *strings.Builder, s string) {
	for i := 0; i < len(s); i++ {
		switch c := s[i]; c {
		case '\\':
			b.WriteString(`\\`)
		case '"':
			b.WriteString(`\"`)
		case '\n':
			b.WriteString(`\n`)
		case '\r':
			b.WriteString(`\r`)
		case '\t':
			b.WriteString(`\t`)
		default:
			b.WriteByte(c)
		}
	}
}

func formatScalarV1(raw any, axonType AxonType) (string, error) {
	switch axonType {
	case TypeString:
		switch v := raw.(type) {
		case string:
			return v, nil
		default:
			return fmt.Sprint(v), nil
		}
	case TypeInteger:
		v, err := coerceInt64(raw)
		if err != nil {
			return "", err
		}
		return strconv.FormatInt(v, 10), nil
	case TypeFloat:
		v, err := coerceFloat64(raw)
		if err != nil {
			return "", err
		}
		return strconv.FormatFloat(v, 'g', -1, 64), nil
	case TypeDecimal:
		v, err := coerceFloat64(raw)
		if err != nil {
			return "", err
		}
		if math.IsNaN(v) || math.IsInf(v, 0) {
			return strconv.FormatFloat(v, 'g', -1, 64), nil
		}
		return strconv.FormatFloat(v, 'f', -1, 64), nil
	case TypeBoolean:
		v, err := coerceBool(raw)
		if err != nil {
			return "", err
		}
		if v {
			return "1", nil
		}
		return "0", nil
	case TypeTimestamp:
		t, err := coerceTime(raw)
		if err != nil {
			return "", err
		}
		return formatTimestampUTC(t), nil
	default:
		return fmt.Sprint(raw), nil
	}
}

func coerceInt64(raw any) (int64, error) {
	switch v := raw.(type) {
	case int:
		return int64(v), nil
	case int8:
		return int64(v), nil
	case int16:
		return int64(v), nil
	case int32:
		return int64(v), nil
	case int64:
		return v, nil
	case uint:
		return int64(v), nil
	case uint8:
		return int64(v), nil
	case uint16:
		return int64(v), nil
	case uint32:
		return int64(v), nil
	case uint64:
		return int64(v), nil
	case float64:
		return int64(v), nil
	case float32:
		return int64(v), nil
	case string:
		return strconv.ParseInt(v, 10, 64)
	default:
		return 0, fmt.Errorf("cannot convert %T to int64", raw)
	}
}

func coerceFloat64(raw any) (float64, error) {
	switch v := raw.(type) {
	case float64:
		return v, nil
	case float32:
		return float64(v), nil
	case int:
		return float64(v), nil
	case int8:
		return float64(v), nil
	case int16:
		return float64(v), nil
	case int32:
		return float64(v), nil
	case int64:
		return float64(v), nil
	case uint:
		return float64(v), nil
	case uint8:
		return float64(v), nil
	case uint16:
		return float64(v), nil
	case uint32:
		return float64(v), nil
	case uint64:
		return float64(v), nil
	case string:
		return strconv.ParseFloat(v, 64)
	default:
		return 0, fmt.Errorf("cannot convert %T to float64", raw)
	}
}

func coerceBool(raw any) (bool, error) {
	switch v := raw.(type) {
	case bool:
		return v, nil
	case int:
		return v != 0, nil
	case int64:
		return v != 0, nil
	case string:
		return v == "1" || v == "true" || v == "TRUE" || v == "True", nil
	default:
		return false, fmt.Errorf("cannot convert %T to bool", raw)
	}
}

func coerceTime(raw any) (time.Time, error) {
	switch v := raw.(type) {
	case time.Time:
		return v.UTC(), nil
	case string:
		return parseTimestamp(v, time.Time{}, false)
	default:
		return time.Time{}, fmt.Errorf("cannot convert %T to time.Time", raw)
	}
}
