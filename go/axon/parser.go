package axon

import (
	"fmt"
	"strconv"
	"strings"
	"time"
)

// AxonType represents a column data type in an AXON schema.
type AxonType string

const (
	TypeString    AxonType = "S"
	TypeInteger   AxonType = "I"
	TypeFloat     AxonType = "F"
	TypeDecimal   AxonType = "D"
	TypeBoolean   AxonType = "B"
	TypeTimestamp AxonType = "T"
)

const directiveSchema = "@schema"

// FieldDefinition describes a single column in an AXON schema.
type FieldDefinition struct {
	Name          string
	Type          AxonType
	IsNullable    bool
	IsDelta       bool
	DefaultValue  string
	HasDefault    bool
	DefaultIsNull bool
	Dictionary    []string
}

// Schema describes an AXON table schema, including v1/v2 metadata.
type Schema struct {
	Name          string
	Fields        []FieldDefinition
	Delimiter     byte
	IsV2          bool
	BaseDate      time.Time
	HasBaseDate   bool
	DeclaredCount int
}

// DataBlock holds parsed rows belonging to a schema.
type DataBlock struct {
	SchemaName string
	Count      int
	Rows       []map[string]any
}

// ParseResult holds all schemas and data blocks parsed from an AXON payload.
type ParseResult struct {
	Schemas    []Schema
	DataBlocks []DataBlock
}

// Parse parses an AXON v1, v2 CompactLlm, or legacy @schema/@data document
// using a single-pass, zero-regex index-based scanner.
func Parse(input string) (*ParseResult, error) {
	var schemas []Schema
	var dataBlocks []DataBlock
	legacyIndex := make(map[string]int)

	pos := 0
	n := len(input)

	for pos < n {
		rawLine, nextPos := readNextLine(input, pos)
		pos = nextPos

		trimmed := trimASCII(rawLine)
		if len(trimmed) == 0 {
			continue
		}

		first := trimmed[0]
		if first == '`' {
			schema, err := parseCompactHeader(trimmed)
			if err != nil {
				return nil, err
			}
			block, err := parseBlockRows(input, &pos, schema, false)
			if err != nil {
				return nil, err
			}
			schemas = append(schemas, schema)
			dataBlocks = append(dataBlocks, block)
			continue
		}

		if first == '@' {
			if hasDirectivePrefix(trimmed, directiveSchema) {
				schema, err := parseLegacySchema(input, &pos, trimmed)
				if err != nil {
					return nil, err
				}
				legacyIndex[schema.Name] = len(schemas)
				schemas = append(schemas, schema)
				continue
			}
			if hasDirectivePrefix(trimmed, "@data") {
				schema, err := resolveLegacyDataHeader(trimmed, schemas, legacyIndex)
				if err != nil {
					return nil, err
				}
				block, err := parseBlockRows(input, &pos, schema, true)
				if err != nil {
					return nil, err
				}
				dataBlocks = append(dataBlocks, block)
				continue
			}
		}

		if looksLikeBareCompactHeader(trimmed) {
			schema, err := parseCompactHeader(trimmed)
			if err != nil {
				return nil, err
			}
			block, err := parseBlockRows(input, &pos, schema, false)
			if err != nil {
				return nil, err
			}
			schemas = append(schemas, schema)
			dataBlocks = append(dataBlocks, block)
		}
	}

	return &ParseResult{
		Schemas:    schemas,
		DataBlocks: dataBlocks,
	}, nil
}

func readNextLine(input string, pos int) (string, int) {
	n := len(input)
	start := pos
	for pos < n {
		c := input[pos]
		if c == '\n' {
			return input[start:pos], pos + 1
		}
		if c == '\r' {
			line := input[start:pos]
			pos++
			if pos < n && input[pos] == '\n' {
				pos++
			}
			return line, pos
		}
		pos++
	}
	return input[start:n], n
}

func trimASCII(s string) string {
	start := 0
	end := len(s)
	for start < end && isASCIIWhitespace(s[start]) {
		start++
	}
	for end > start && isASCIIWhitespace(s[end-1]) {
		end--
	}
	return s[start:end]
}

func isASCIIWhitespace(c byte) bool {
	return c == ' ' || c == '\t' || c == '\r' || c == '\n'
}

func hasDirectivePrefix(s, prefix string) bool {
	if !strings.HasPrefix(s, prefix) {
		return false
	}
	return len(s) == len(prefix) || isASCIIWhitespace(s[len(prefix)])
}

func looksLikeBareCompactHeader(line string) bool {
	bStart := strings.IndexByte(line, '[')
	if bStart <= 0 {
		return false
	}
	bEndRel := strings.IndexByte(line[bStart+1:], ']')
	if bEndRel < 0 {
		return false
	}
	after := trimASCII(line[bStart+1+bEndRel+1:])
	if len(after) < 2 {
		return false
	}
	return (after[0] == '(' && after[len(after)-1] == ')') ||
		(after[0] == '{' && after[len(after)-1] == '}')
}

func parseCompactHeader(header string) (Schema, error) {
	h := header
	if len(h) > 0 && h[0] == '`' {
		h = h[1:]
	}
	if len(h) < 3 {
		return Schema{}, fmt.Errorf("invalid AXON header: %s", header)
	}

	bStart := strings.IndexByte(h, '[')
	if bStart <= 0 {
		return Schema{}, fmt.Errorf("invalid AXON header (missing '['): %s", header)
	}

	name := trimASCII(h[:bStart])
	if name == "" {
		return Schema{}, fmt.Errorf("invalid AXON header (empty schema name): %s", header)
	}

	bEndRel := strings.IndexByte(h[bStart+1:], ']')
	if bEndRel < 0 {
		return Schema{}, fmt.Errorf("invalid AXON header (missing ']'): %s", header)
	}
	bEnd := bStart + 1 + bEndRel

	bracketSpan := h[bStart+1 : bEnd]
	declaredCount, delim, baseDate, hasBaseDate, isV2, err := parseBracketMetadata(bracketSpan, header)
	if err != nil {
		return Schema{}, err
	}

	afterBracket := h[bEnd+1:]
	pStart := strings.IndexByte(afterBracket, '(')
	cStart := strings.IndexByte(afterBracket, '{')
	ultra := cStart >= 0 && (pStart < 0 || cStart < pStart)
	fStart := pStart
	var closeChar byte = ')'
	if ultra {
		fStart = cStart
		closeChar = '}'
	}
	if fStart < 0 {
		return Schema{}, fmt.Errorf("invalid AXON header (missing field list): %s", header)
	}

	fEnd := findMatchingHeaderClose(afterBracket, fStart, closeChar)
	if fEnd < 0 || fEnd <= fStart {
		return Schema{}, fmt.Errorf("invalid AXON header (unclosed field list): %s", header)
	}

	fields, err := parseHeaderFields(afterBracket[fStart+1:fEnd], header, ultra, isV2)
	if err != nil {
		return Schema{}, err
	}

	return Schema{
		Name:          name,
		Fields:        fields,
		Delimiter:     delim,
		IsV2:          isV2,
		BaseDate:      baseDate,
		HasBaseDate:   hasBaseDate,
		DeclaredCount: declaredCount,
	}, nil
}

func parseBracketMetadata(bracketSpan, fullHeader string) (int, byte, time.Time, bool, bool, error) { // NOSONAR - S3776: header metadata parser
	declaredCount := -1
	var delim byte = '|'
	var baseDate time.Time
	hasBaseDate := false
	isV2 := false
	hasTrailingDelim := false

	if len(bracketSpan) == 0 {
		return declaredCount, delim, baseDate, hasBaseDate, isV2, nil
	}

	work := bracketSpan

	// Extract optional @yyMMdd or @yyyyMMdd base date
	if atIdx := strings.IndexByte(work, '@'); atIdx >= 0 {
		dateStr := work[atIdx+1:]
		parsedDate, ok := parseBaseDate(dateStr)
		if !ok {
			return 0, 0, time.Time{}, false, false, fmt.Errorf("invalid base date '@%s' in header: %s", dateStr, fullHeader)
		}
		baseDate = parsedDate
		hasBaseDate = true
		work = work[:atIdx]
	}

	// Extract optional trailing delimiter after v2 (e.g. "10,v2,@250101" or "10,v2;@250101")
	if len(work) >= 3 && isDelimiterChar(work[len(work)-1]) {
		before := work[:len(work)-1]
		if endsWithV2Token(before) {
			delim = work[len(work)-1]
			hasTrailingDelim = true
			work = before
		}
	}

	// Extract optional v2 token
	if endsWithV2Token(work) {
		isV2 = true
		work = work[:len(work)-2]
		// Strip separator ',' before v2 when preceded by an explicit delimiter (e.g. "10,\t,v2" or "10,;,v2")
		if len(work) >= 2 && work[len(work)-1] == ',' {
			before := work[:len(work)-1]
			if (len(before) >= 2 && before[len(before)-2] == '\\' && before[len(before)-1] == 't') ||
				(len(before) > 0 && isDelimiterChar(before[len(before)-1])) {
				work = before
			}
		}
	}

	// Extract delimiter token (including 2-char "\t" escape or single char ',', '|', ';', '\t')
	if len(work) >= 2 && work[len(work)-2] == '\\' && work[len(work)-1] == 't' {
		if !hasTrailingDelim {
			delim = '\t'
		}
		work = work[:len(work)-2]
		if len(work) > 0 && work[len(work)-1] == ',' {
			work = work[:len(work)-1]
		}
	} else if len(work) > 0 && isDelimiterChar(work[len(work)-1]) {
		if !hasTrailingDelim {
			delim = work[len(work)-1]
		}
		work = work[:len(work)-1]
		if len(work) > 0 && work[len(work)-1] == ',' {
			work = work[:len(work)-1]
		}
	}

	work = trimASCII(work)
	if len(work) > 0 {
		cnt, err := strconv.Atoi(work)
		if err != nil || cnt < 0 {
			return 0, 0, time.Time{}, false, false, fmt.Errorf("invalid row count '%s' in header: %s", work, fullHeader)
		}
		declaredCount = cnt
	}

	return declaredCount, delim, baseDate, hasBaseDate, isV2, nil
}

func isDelimiterChar(c byte) bool {
	return c == ',' || c == '|' || c == '\t' || c == ';'
}

func endsWithV2Token(s string) bool {
	n := len(s)
	if n < 2 {
		return false
	}
	if (s[n-2] != 'v' && s[n-2] != 'V') || s[n-1] != '2' {
		return false
	}
	if n == 2 {
		return true
	}
	prev := s[n-3]
	return isDelimiterChar(prev) || (n >= 4 && s[n-4] == '\\' && prev == 't')
}

func findMatchingHeaderClose(s string, openIdx int, closeChar byte) int { // NOSONAR - S3776: header bracket scanner
	inQuotes := false
	bracketDepth := 0
	i := openIdx + 1
	n := len(s)
	for i < n {
		c := s[i]
		if inQuotes {
			if c == '\\' {
				i += 2
				continue
			}
			if c == '"' {
				inQuotes = false
			}
			i++
			continue
		}
		if c == '"' {
			inQuotes = true
		} else if c == '[' {
			bracketDepth++
		} else if c == ']' && bracketDepth > 0 {
			bracketDepth--
		} else if c == closeChar && bracketDepth == 0 {
			return i
		}
		i++
	}
	return -1
}

func parseHeaderFields(fieldsSpan, header string, ultra, isV2 bool) ([]FieldDefinition, error) { // NOSONAR - S3776: header field list scanner
	var fields []FieldDefinition
	seen := make(map[string]struct{})
	n := len(fieldsSpan)
	start := 0
	inQuotes := false
	bracketDepth := 0
	i := 0

	for i <= n {
		if i < n {
			c := fieldsSpan[i]
			if inQuotes {
				if c == '\\' {
					i += 2
					continue
				}
				if c == '"' {
					inQuotes = false
				}
				i++
				continue
			}
			if c == '"' {
				inQuotes = true
				i++
				continue
			}
			if c == '[' {
				bracketDepth++
				i++
				continue
			}
			if c == ']' && bracketDepth > 0 {
				bracketDepth--
				i++
				continue
			}
			if c != ',' || bracketDepth != 0 {
				i++
				continue
			}
		}

		fd := trimASCII(fieldsSpan[start:i])
		if len(fd) > 0 {
			field, err := parseFieldDef(fd, ultra, isV2)
			if err != nil {
				return nil, err
			}
			if _, dup := seen[field.Name]; dup {
				return nil, fmt.Errorf("duplicate field name '%s' in header: %s", field.Name, header)
			}
			seen[field.Name] = struct{}{}
			fields = append(fields, field)
		}
		start = i + 1
		i++
	}

	return fields, nil
}

func parseFieldDef(fd string, ultra, isV2 bool) (FieldDefinition, error) { // NOSONAR - S3776: field definition grammar parser
	n := len(fd)
	idx := 0
	for idx < n && fd[idx] != ':' && fd[idx] != '?' && fd[idx] != '[' && fd[idx] != '=' {
		idx++
	}

	name := trimASCII(fd[:idx])
	if name == "" {
		return FieldDefinition{}, fmt.Errorf("invalid field definition: %s", fd)
	}

	fieldType := TypeString
	isNullable := false
	if ultra && !isV2 && idx == n {
		isNullable = true
	}
	isDelta := false

	if idx < n && fd[idx] == ':' {
		idx++
		for idx < n && isASCIIWhitespace(fd[idx]) {
			idx++
		}
		if idx >= n {
			return FieldDefinition{}, fmt.Errorf("missing type in field definition: %s", fd)
		}
		typeChar := fd[idx]
		parsedType, err := parseTypeChar(typeChar)
		if err != nil {
			return FieldDefinition{}, fmt.Errorf("%w in field definition: %s", err, fd)
		}
		fieldType = parsedType
		idx++

		for idx < n {
			if fd[idx] == '+' {
				isDelta = true
				idx++
			} else if fd[idx] == '?' {
				isNullable = true
				idx++
			} else if isASCIIWhitespace(fd[idx]) {
				idx++
			} else {
				break
			}
		}
	} else if idx < n && fd[idx] == '?' {
		isNullable = true
		idx++
	}

	var dict []string
	if idx < n && fd[idx] == '[' {
		closeIdx := findMatchingHeaderClose(fd, idx, ']')
		if closeIdx < 0 {
			return FieldDefinition{}, fmt.Errorf("unclosed dictionary in field definition: %s", fd)
		}
		dict = parseHeaderDictionary(fd[idx+1 : closeIdx])
		idx = closeIdx + 1
		for idx < n && (fd[idx] == '?' || isASCIIWhitespace(fd[idx])) {
			if fd[idx] == '?' {
				isNullable = true
			}
			idx++
		}
	}

	hasDefault := false
	defaultIsNull := false
	defaultValue := ""
	if idx < n && fd[idx] == '=' {
		hasDefault = true
		rawDef := trimASCII(fd[idx+1:])
		val, isNull := parseHeaderToken(rawDef)
		defaultValue = val
		defaultIsNull = isNull
	}

	return FieldDefinition{
		Name:          name,
		Type:          fieldType,
		IsNullable:    isNullable,
		IsDelta:       isDelta,
		DefaultValue:  defaultValue,
		HasDefault:    hasDefault,
		DefaultIsNull: defaultIsNull,
		Dictionary:    dict,
	}, nil
}

func parseTypeChar(c byte) (AxonType, error) {
	switch c {
	case 'S', 's':
		return TypeString, nil
	case 'I', 'i':
		return TypeInteger, nil
	case 'F', 'f':
		return TypeFloat, nil
	case 'D', 'd':
		return TypeDecimal, nil
	case 'B', 'b':
		return TypeBoolean, nil
	case 'T', 't':
		return TypeTimestamp, nil
	default:
		return "", fmt.Errorf("unknown AXON type '%c'", c)
	}
}

func parseHeaderDictionary(inner string) []string { // NOSONAR - S3776: inline dictionary scanner
	var entries []string
	n := len(inner)
	start := 0
	inQuotes := false
	bracketDepth := 0
	i := 0

	for i <= n {
		if i < n {
			c := inner[i]
			if inQuotes {
				if c == '\\' {
					i += 2
					continue
				}
				if c == '"' {
					inQuotes = false
				}
				i++
				continue
			}
			if c == '"' {
				inQuotes = true
				i++
				continue
			}
			if c == '[' {
				bracketDepth++
				i++
				continue
			}
			if c == ']' && bracketDepth > 0 {
				bracketDepth--
				i++
				continue
			}
			if c != ',' || bracketDepth != 0 {
				i++
				continue
			}
		}

		tok := trimASCII(inner[start:i])
		val, _ := parseHeaderToken(tok)
		entries = append(entries, val)
		start = i + 1
		i++
	}

	return entries
}

func parseHeaderToken(tok string) (string, bool) {
	if len(tok) >= 2 && tok[0] == '"' && tok[len(tok)-1] == '"' {
		return unescapeString(tok[1 : len(tok)-1]), false
	}
	if tok == "_" {
		return "", true
	}
	return unescapeString(tok), false
}

func parseLegacySchema(input string, pos *int, directiveLine string) (Schema, error) {
	name := trimASCII(directiveLine[len(directiveSchema):])
	if name == "" {
		return Schema{}, fmt.Errorf("invalid @schema header: %s", directiveLine)
	}

	var fields []FieldDefinition
	seen := make(map[string]struct{})
	n := len(input)

	for *pos < n {
		rawLine, nextPos := readNextLine(input, *pos)
		*pos = nextPos
		trimmed := trimASCII(rawLine)
		if len(trimmed) == 0 {
			continue
		}
		if trimmed == "@end" {
			break
		}
		field, err := parseFieldDef(trimmed, false, false)
		if err != nil {
			return Schema{}, err
		}
		if _, dup := seen[field.Name]; dup {
			return Schema{}, fmt.Errorf("duplicate field '%s' in @schema %s", field.Name, name)
		}
		seen[field.Name] = struct{}{}
		fields = append(fields, field)
	}

	return Schema{
		Name:          name,
		Fields:        fields,
		Delimiter:     '|',
		DeclaredCount: -1,
	}, nil
}

func resolveLegacyDataHeader(directiveLine string, schemas []Schema, legacyIndex map[string]int) (Schema, error) {
	rest := trimASCII(directiveLine[len("@data"):])
	if rest == "" {
		return Schema{}, fmt.Errorf("invalid @data header: %s", directiveLine)
	}

	var name string
	declaredCount := -1
	var delim byte = '|'
	var baseDate time.Time
	hasBaseDate := false
	isV2 := false

	bStart := strings.IndexByte(rest, '[')
	if bStart >= 0 {
		name = trimASCII(rest[:bStart])
		bEndRel := strings.IndexByte(rest[bStart+1:], ']')
		if bEndRel < 0 {
			return Schema{}, fmt.Errorf("invalid @data header (missing ']'): %s", directiveLine)
		}
		var err error
		declaredCount, delim, baseDate, hasBaseDate, isV2, err = parseBracketMetadata(rest[bStart+1:bStart+1+bEndRel], directiveLine)
		if err != nil {
			return Schema{}, err
		}
	} else {
		name = rest
	}

	idx, ok := legacyIndex[name]
	if !ok {
		return Schema{}, fmt.Errorf("schema not found: %s", name)
	}
	base := schemas[idx]

	return Schema{
		Name:          base.Name,
		Fields:        base.Fields,
		Delimiter:     delim,
		IsV2:          isV2 || base.IsV2,
		BaseDate:      baseDate,
		HasBaseDate:   hasBaseDate,
		DeclaredCount: declaredCount,
	}, nil
}

func schemaUsesV2(s Schema) bool {
	if s.IsV2 {
		return true
	}
	for i := range s.Fields {
		f := &s.Fields[i]
		if f.IsDelta || f.HasDefault || len(f.Dictionary) > 0 {
			return true
		}
	}
	return false
}

type rawCell struct {
	text   string
	quoted bool
}

type v2DecodeState struct {
	schema         Schema
	prevValues     []string
	prevIsNull     []bool
	prevInts       []int64
	hasPrevInt     []bool
	prevTs         []time.Time
	hasPrevTs      []bool
	prevTsDelta    []int64
	hasPrevTsDelta []bool
	rowIndex       int
}

func newV2DecodeState(schema Schema) *v2DecodeState {
	n := len(schema.Fields)
	return &v2DecodeState{
		schema:         schema,
		prevValues:     make([]string, n),
		prevIsNull:     make([]bool, n),
		prevInts:       make([]int64, n),
		hasPrevInt:     make([]bool, n),
		prevTs:         make([]time.Time, n),
		hasPrevTs:      make([]bool, n),
		prevTsDelta:    make([]int64, n),
		hasPrevTsDelta: make([]bool, n),
	}
}

func parseBlockRows(input string, pos *int, schema Schema, isLegacy bool) (DataBlock, error) { // NOSONAR - S3776: hot-path block row parser
	delim := schema.Delimiter
	if delim == 0 {
		delim = '|'
	}

	var rows []map[string]any
	if schema.DeclaredCount > 0 {
		rows = make([]map[string]any, 0, schema.DeclaredCount)
	}

	useV2 := schemaUsesV2(schema)
	var state *v2DecodeState
	if useV2 {
		state = newV2DecodeState(schema)
	}

	var cellsBuf []rawCell
	n := len(input)

	for *pos < n {
		lineStart := *pos
		rawLine, nextPos := readNextLine(input, *pos)
		trimmed := trimASCII(rawLine)
		if len(trimmed) == 0 {
			*pos = nextPos
			continue
		}

		if isLegacy {
			if trimmed == "@end" {
				*pos = nextPos
				break
			}
		} else {
			if trimmed == "~" {
				*pos = nextPos
				break
			}
			// Guard against unclosed compact blocks followed immediately by another block header
			if trimmed[0] == '`' || hasDirectivePrefix(trimmed, directiveSchema) || hasDirectivePrefix(trimmed, "@data") {
				*pos = lineStart
				break
			}
			if schema.DeclaredCount >= 0 && len(rows) >= schema.DeclaredCount && looksLikeBareCompactHeader(trimmed) {
				*pos = lineStart
				break
			}
		}

		*pos = nextPos
		cellsBuf = scanRowCells(rawLine, delim, cellsBuf[:0])

		var row map[string]any
		var err error
		if useV2 {
			row, err = state.decodeRow(cellsBuf)
		} else {
			row, err = decodeV1Row(cellsBuf, schema)
		}
		if err != nil {
			return DataBlock{}, err
		}
		rows = append(rows, row)
	}

	count := schema.DeclaredCount
	if count < 0 {
		count = len(rows)
	}

	return DataBlock{
		SchemaName: schema.Name,
		Count:      count,
		Rows:       rows,
	}, nil
}

func scanRowCells(line string, delim byte, dst []rawCell) []rawCell { // NOSONAR - S3776: hot-path row cell tokenizer
	n := len(line)
	if n == 0 {
		return dst
	}

	i := 0
	for {
		if i < n && line[i] == '"' {
			// Quoted cell
			i++
			start := i
			hasEscape := false
			for i < n {
				c := line[i]
				if c == '\\' && i+1 < n {
					hasEscape = true
					i += 2
					continue
				}
				if c == '"' {
					if i+1 < n && line[i+1] == '"' {
						// RFC-style doubled quote inside quoted cell
						hasEscape = true
						i += 2
						continue
					}
					break
				}
				i++
			}
			raw := line[start:i]
			if i < n && line[i] == '"' {
				i++
			}
			val := raw
			if hasEscape {
				val = unescapeQuotedString(raw)
			}
			dst = append(dst, rawCell{text: val, quoted: true})

			// Advance past delimiter if present
			for i < n && line[i] != delim {
				i++
			}
			if i < n && line[i] == delim {
				i++
				if i == n {
					dst = append(dst, rawCell{text: "", quoted: false})
					break
				}
				continue
			}
			break
		}

		// Unquoted cell
		start := i
		hasEscape := false
		for i < n {
			c := line[i]
			if c == '\\' && i+1 < n {
				hasEscape = true
				i += 2
				continue
			}
			if c == delim {
				break
			}
			i++
		}
		raw := line[start:i]
		val := raw
		if hasEscape {
			val = unescapeString(raw)
		}
		dst = append(dst, rawCell{text: val, quoted: false})

		if i < n && line[i] == delim {
			i++
			if i == n {
				dst = append(dst, rawCell{text: "", quoted: false})
				break
			}
			continue
		}
		break
	}

	return dst
}

func decodeV1Row(cells []rawCell, schema Schema) (map[string]any, error) {
	fields := schema.Fields
	row := make(map[string]any, len(fields))
	for i := 0; i < len(fields); i++ {
		f := fields[i]
		if i >= len(cells) {
			row[f.Name] = nil
			continue
		}
		cell := cells[i]
		if !cell.quoted && cell.text == "_" {
			row[f.Name] = nil
			continue
		}
		if !cell.quoted && cell.text == "" && f.Type != TypeString {
			row[f.Name] = nil
			continue
		}
		val, err := parseScalarValue(cell.text, f.Type, schema.BaseDate, schema.HasBaseDate)
		if err != nil {
			return nil, fmt.Errorf("field '%s': %w", f.Name, err)
		}
		row[f.Name] = val
	}
	return row, nil
}

func (st *v2DecodeState) decodeRow(cells []rawCell) (map[string]any, error) {
	fields := st.schema.Fields
	row := make(map[string]any, len(fields))

	for i := 0; i < len(fields); i++ {
		f := fields[i]
		hasToken := i < len(cells)
		var cell rawCell
		if hasToken {
			cell = cells[i]
		}

		val, isNull, resolvedStr, err := st.resolveCell(i, f, hasToken, cell)
		if err != nil {
			return nil, fmt.Errorf("row %d field '%s': %w", st.rowIndex, f.Name, err)
		}
		if isNull {
			row[f.Name] = nil
			st.prevIsNull[i] = true
			st.prevValues[i] = ""
		} else {
			row[f.Name] = val
			st.prevIsNull[i] = false
			st.prevValues[i] = resolvedStr
		}
	}

	st.rowIndex++
	return row, nil
}

func (st *v2DecodeState) resolveCell(idx int, f FieldDefinition, hasToken bool, cell rawCell) (any, bool, string, error) { // NOSONAR - S3776: hot-path v2 cell resolver
	// Missing trailing cell behaves like an empty unquoted cell
	if !hasToken {
		return st.resolveEmptyCell(idx, f)
	}

	// Repeat marker '^'
	if !cell.quoted && cell.text == "^" {
		if st.rowIndex == 0 || st.prevIsNull[idx] {
			return nil, true, "", nil
		}
		prev := st.prevValues[idx]
		val, err := parseScalarValue(prev, f.Type, st.schema.BaseDate, st.schema.HasBaseDate)
		if err != nil {
			return nil, false, "", err
		}
		return val, false, prev, nil
	}

	// Explicit null '_'
	if !cell.quoted && cell.text == "_" {
		return nil, true, "", nil
	}

	// Empty unquoted cell -> delta continuation, default value, or empty/null
	if !cell.quoted && cell.text == "" {
		return st.resolveEmptyCell(idx, f)
	}

	// Explicit value
	if len(f.Dictionary) > 0 {
		resolved, err := resolveDictToken(cell.text, f.Dictionary)
		if err != nil {
			return nil, false, "", err
		}
		return resolved, false, resolved, nil
	}

	if f.IsDelta && f.Type == TypeInteger {
		delta, err := parseSignedInt64(cell.text)
		if err != nil {
			return nil, false, "", err
		}
		actual := delta
		if st.hasPrevInt[idx] {
			actual = st.prevInts[idx] + delta
		}
		st.prevInts[idx] = actual
		st.hasPrevInt[idx] = true
		return actual, false, strconv.FormatInt(actual, 10), nil
	}

	if f.IsDelta && f.Type == TypeTimestamp {
		return st.resolveExplicitDeltaTimestamp(idx, cell.text)
	}

	val, err := parseScalarValue(cell.text, f.Type, st.schema.BaseDate, st.schema.HasBaseDate)
	if err != nil {
		return nil, false, "", err
	}
	return val, false, cell.text, nil
}

func (st *v2DecodeState) resolveEmptyCell(idx int, f FieldDefinition) (any, bool, string, error) {
	if f.IsDelta && f.Type == TypeInteger {
		var next int64
		if st.hasPrevInt[idx] {
			next = st.prevInts[idx] + 1
		}
		st.prevInts[idx] = next
		st.hasPrevInt[idx] = true
		return next, false, strconv.FormatInt(next, 10), nil
	}

	if f.IsDelta && f.Type == TypeTimestamp {
		if !st.hasPrevTs[idx] || !st.hasPrevTsDelta[idx] {
			return nil, true, "", nil
		}
		next := st.prevTs[idx].Add(time.Duration(st.prevTsDelta[idx]) * time.Second)
		st.prevTs[idx] = next
		return next, false, formatTimestampUTC(next), nil
	}

	if f.HasDefault {
		if f.DefaultIsNull {
			return nil, true, "", nil
		}
		raw := f.DefaultValue
		if len(f.Dictionary) > 0 {
			resolved, err := resolveDictToken(raw, f.Dictionary)
			if err != nil {
				return nil, false, "", err
			}
			return resolved, false, resolved, nil
		}
		val, err := parseScalarValue(raw, f.Type, st.schema.BaseDate, st.schema.HasBaseDate)
		if err != nil {
			return nil, false, "", err
		}
		return val, false, raw, nil
	}

	if f.Type == TypeString {
		return "", false, "", nil
	}

	return nil, true, "", nil
}

func (st *v2DecodeState) resolveExplicitDeltaTimestamp(idx int, text string) (any, bool, string, error) {
	// Anchor or explicit non-delta timestamp if first row or contains 'T', 't', ':', or '+' after index 0
	isAbsolute := !st.hasPrevTs[idx] ||
		strings.IndexByte(text, 'T') >= 0 ||
		strings.IndexByte(text, 't') >= 0 ||
		strings.IndexByte(text, ':') >= 0 ||
		strings.IndexByte(text, '+') > 0

	if isAbsolute {
		ts, err := parseTimestamp(text, st.schema.BaseDate, st.schema.HasBaseDate)
		if err != nil {
			return nil, false, "", err
		}
		st.prevTs[idx] = ts
		st.hasPrevTs[idx] = true
		st.hasPrevTsDelta[idx] = false
		return ts, false, formatTimestampUTC(ts), nil
	}

	deltaSec, err := parseSignedInt64(text)
	if err != nil {
		return nil, false, "", err
	}
	next := st.prevTs[idx].Add(time.Duration(deltaSec) * time.Second)
	st.prevTs[idx] = next
	st.prevTsDelta[idx] = deltaSec
	st.hasPrevTsDelta[idx] = true
	return next, false, formatTimestampUTC(next), nil
}

func resolveDictToken(tok string, dict []string) (string, error) {
	idx, err := strconv.Atoi(tok)
	if err == nil && idx >= 0 && idx < len(dict) {
		return dict[idx], nil
	}
	return tok, nil
}

func parseSignedInt64(s string) (int64, error) {
	if len(s) > 0 && s[0] == '+' {
		return strconv.ParseInt(s[1:], 10, 64)
	}
	return strconv.ParseInt(s, 10, 64)
}

func parseScalarValue(value string, axonType AxonType, baseDate time.Time, hasBaseDate bool) (any, error) {
	switch axonType {
	case TypeString:
		return value, nil
	case TypeInteger:
		return parseSignedInt64(value)
	case TypeFloat, TypeDecimal:
		return strconv.ParseFloat(value, 64)
	case TypeBoolean:
		switch value {
		case "1", "+", "true", "TRUE", "True":
			return true, nil
		case "0", "-", "false", "FALSE", "False":
			return false, nil
		default:
			return false, fmt.Errorf("invalid boolean value: %q", value)
		}
	case TypeTimestamp:
		return parseTimestamp(value, baseDate, hasBaseDate)
	default:
		return value, nil
	}
}

func parseBaseDate(s string) (time.Time, bool) {
	if len(s) == 6 {
		yy, ok1 := parse2Digits(s, 0)
		mm, ok2 := parse2Digits(s, 2)
		dd, ok3 := parse2Digits(s, 4)
		if !ok1 || !ok2 || !ok3 || mm < 1 || mm > 12 || dd < 1 || dd > 31 {
			return time.Time{}, false
		}
		t := time.Date(2000+yy, time.Month(mm), dd, 0, 0, 0, 0, time.UTC)
		if t.Year() != 2000+yy || int(t.Month()) != mm || t.Day() != dd {
			return time.Time{}, false
		}
		return t, true
	}
	if len(s) == 8 {
		yyyy, ok1 := parse4Digits(s, 0)
		mm, ok2 := parse2Digits(s, 4)
		dd, ok3 := parse2Digits(s, 6)
		if !ok1 || !ok2 || !ok3 || mm < 1 || mm > 12 || dd < 1 || dd > 31 {
			return time.Time{}, false
		}
		t := time.Date(yyyy, time.Month(mm), dd, 0, 0, 0, 0, time.UTC)
		if t.Year() != yyyy || int(t.Month()) != mm || t.Day() != dd {
			return time.Time{}, false
		}
		return t, true
	}
	return time.Time{}, false
}

func parseTimestamp(s string, baseDate time.Time, hasBaseDate bool) (time.Time, error) { // NOSONAR - S3776: multi-format timestamp parser
	if hasBaseDate {
		// Compact time-of-day relative to baseDate: HH:mm:ss[.fff...][Z]
		if len(s) >= 8 && s[2] == ':' && s[5] == ':' {
			if t, ok := parseCompactTimeOfDay(s, baseDate); ok {
				return t, nil
			}
		}

		// Compact days+seconds relative to baseDate: e.g. "0+3600", "2+45000"
		if plusIdx := strings.IndexByte(s, '+'); plusIdx > 0 {
			dayPart, err1 := strconv.Atoi(s[:plusIdx])
			secPart, err2 := strconv.ParseInt(s[plusIdx+1:], 10, 64)
			if err1 == nil && err2 == nil {
				return baseDate.AddDate(0, 0, dayPart).Add(time.Duration(secPart) * time.Second), nil
			}
		}

		// Plain integer days offset (or 6-digit yyMMdd date)
		if days, err := strconv.Atoi(s); err == nil {
			if len(s) == 6 && s[0] != '-' && s[0] != '+' {
				if dt, ok := parseBaseDate(s); ok {
					return dt, nil
				}
			}
			return baseDate.AddDate(0, 0, days), nil
		}

		// 12-digit compact yyMMddHHmmss
		if len(s) == 12 {
			yy, ok1 := parse2Digits(s, 0)
			mm, ok2 := parse2Digits(s, 2)
			dd, ok3 := parse2Digits(s, 4)
			hh, ok4 := parse2Digits(s, 6)
			mi, ok5 := parse2Digits(s, 8)
			ss, ok6 := parse2Digits(s, 10)
			if ok1 && ok2 && ok3 && ok4 && ok5 && ok6 &&
				mm >= 1 && mm <= 12 && dd >= 1 && dd <= 31 &&
				hh < 24 && mi < 60 && ss < 60 {
				return time.Date(2000+yy, time.Month(mm), dd, hh, mi, ss, 0, time.UTC), nil
			}
		}
	}

	// Fast path ISO-8601 UTC: yyyy-MM-ddTHH:mm:ss[.frac][Z]
	if t, ok := parseISO8601Fast(s); ok {
		return t, nil
	}

	if t, err := time.Parse(time.RFC3339Nano, s); err == nil {
		return t.UTC(), nil
	}
	if t, err := time.Parse("2006-01-02T15:04:05", s); err == nil {
		return t.UTC(), nil
	}
	if t, err := time.Parse("2006-01-02 15:04:05Z07:00", s); err == nil {
		return t.UTC(), nil
	}
	if t, err := time.Parse("2006-01-02 15:04:05", s); err == nil {
		return t.UTC(), nil
	}
	return time.Time{}, fmt.Errorf("invalid timestamp: %q", s)
}

func parseCompactTimeOfDay(s string, baseDate time.Time) (time.Time, bool) { // NOSONAR - S3776: compact time-of-day parser
	hh, ok1 := parse2Digits(s, 0)
	mi, ok2 := parse2Digits(s, 3)
	ss, ok3 := parse2Digits(s, 6)
	if !ok1 || !ok2 || !ok3 || hh >= 24 || mi >= 60 || ss >= 60 {
		return time.Time{}, false
	}

	pos := 8
	nsec := 0
	if pos < len(s) && s[pos] == '.' {
		pos++
		scale := 100_000_000
		digits := 0
		for pos < len(s) && s[pos] >= '0' && s[pos] <= '9' {
			if scale > 0 {
				nsec += int(s[pos]-'0') * scale
				scale /= 10
			}
			pos++
			digits++
		}
		if digits == 0 {
			return time.Time{}, false
		}
	}
	if pos < len(s) && (s[pos] == 'Z' || s[pos] == 'z') {
		pos++
	}
	if pos != len(s) {
		return time.Time{}, false
	}

	return time.Date(baseDate.Year(), baseDate.Month(), baseDate.Day(), hh, mi, ss, nsec, time.UTC), true
}

func parseISO8601Fast(s string) (time.Time, bool) { // NOSONAR - S3776: fast ISO-8601 parser
	n := len(s)
	if n < 19 || n > 30 {
		return time.Time{}, false
	}
	if s[4] != '-' || s[7] != '-' || (s[10] != 'T' && s[10] != 't' && s[10] != ' ') || s[13] != ':' || s[16] != ':' {
		return time.Time{}, false
	}
	year, ok1 := parse4Digits(s, 0)
	month, ok2 := parse2Digits(s, 5)
	day, ok3 := parse2Digits(s, 8)
	hour, ok4 := parse2Digits(s, 11)
	minute, ok5 := parse2Digits(s, 14)
	sec, ok6 := parse2Digits(s, 17)
	if !ok1 || !ok2 || !ok3 || !ok4 || !ok5 || !ok6 {
		return time.Time{}, false
	}
	if month < 1 || month > 12 || day < 1 || day > 31 || hour >= 24 || minute >= 60 || sec >= 60 {
		return time.Time{}, false
	}

	pos := 19
	nsec := 0
	if pos < n && s[pos] == '.' {
		pos++
		scale := 100_000_000
		digits := 0
		for pos < n && s[pos] >= '0' && s[pos] <= '9' {
			if scale > 0 {
				nsec += int(s[pos]-'0') * scale
				scale /= 10
			}
			pos++
			digits++
		}
		if digits == 0 {
			return time.Time{}, false
		}
	}
	if pos < n {
		if (s[pos] == 'Z' || s[pos] == 'z') && pos+1 == n {
			pos++
		} else {
			return time.Time{}, false
		}
	}

	t := time.Date(year, time.Month(month), day, hour, minute, sec, nsec, time.UTC)
	if t.Year() != year || int(t.Month()) != month || t.Day() != day {
		return time.Time{}, false
	}
	return t, true
}

func parse2Digits(s string, off int) (int, bool) {
	if off+2 > len(s) {
		return 0, false
	}
	d0 := s[off] - '0'
	d1 := s[off+1] - '0'
	if d0 > 9 || d1 > 9 {
		return 0, false
	}
	return int(d0)*10 + int(d1), true
}

func parse4Digits(s string, off int) (int, bool) {
	hi, ok1 := parse2Digits(s, off)
	lo, ok2 := parse2Digits(s, off+2)
	if !ok1 || !ok2 {
		return 0, false
	}
	return hi*100 + lo, true
}

func unescapeChar(c byte) byte {
	switch c {
	case 'n':
		return '\n'
	case 't':
		return '\t'
	case 'r':
		return '\r'
	case '"':
		return '"'
	case '\\':
		return '\\'
	default:
		return c
	}
}

func unescapeString(value string) string {
	if strings.IndexByte(value, '\\') < 0 {
		return value
	}
	var b strings.Builder
	b.Grow(len(value))
	for i := 0; i < len(value); i++ {
		c := value[i]
		if c == '\\' && i+1 < len(value) {
			i++
			b.WriteByte(unescapeChar(value[i]))
		} else {
			b.WriteByte(c)
		}
	}
	return b.String()
}

func unescapeQuotedString(value string) string {
	var b strings.Builder
	b.Grow(len(value))
	for i := 0; i < len(value); i++ {
		c := value[i]
		if c == '\\' && i+1 < len(value) {
			i++
			b.WriteByte(unescapeChar(value[i]))
		} else if c == '"' && i+1 < len(value) && value[i+1] == '"' {
			b.WriteByte('"')
			i++
		} else {
			b.WriteByte(c)
		}
	}
	return b.String()
}

func formatTimestampUTC(t time.Time) string {
	utc := t.UTC()
	if utc.Nanosecond() == 0 {
		return utc.Format("2006-01-02T15:04:05Z")
	}
	return utc.Format("2006-01-02T15:04:05.999999999Z")
}
