package axon;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * High-performance, zero-regex, single-pass AXON v1.0, v2.0 (CompactLlm), and legacy
 * {@code @schema}/{@code @data} parser.
 */
public class AxonParser {

    private static final double[] POW10 = {
            1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7,
            1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15
    };

    private static final long SECONDS_PER_DAY = 86_400L;

    public static ParseResult parse(String input) {
        if (input == null || input.isEmpty()) {
            return new ParseResult(List.of(), List.of());
        }

        List<Schema> schemas = new ArrayList<>();
        List<DataBlock> dataBlocks = new ArrayList<>();
        Map<String, Schema> legacySchemas = new HashMap<>();

        int len = input.length();
        int pos = 0;

        // Global lazy lookahead for quotes and escapes across the input
        int nextQuote = input.indexOf('"');
        if (nextQuote < 0) nextQuote = len;
        int nextSlash = input.indexOf('\\');
        if (nextSlash < 0) nextSlash = len;

        while (pos < len) {
            int nl = input.indexOf('\n', pos);
            int lineEnd = (nl < 0) ? len : nl;
            int ls = trimStart(input, pos, lineEnd);
            int le = trimEnd(input, ls, lineEnd);
            pos = (nl < 0) ? len : nl + 1;

            if (ls >= le) {
                continue;
            }

            char c0 = input.charAt(ls);
            if (c0 == '`') {
                Schema schema = parseHeaderRange(input, ls, le);
                BlockParseOutcome outcome = parseDataRows(input, pos, len, schema, false, nextQuote, nextSlash);
                pos = outcome.nextPos;
                nextQuote = outcome.nextQuote;
                nextSlash = outcome.nextSlash;
                schemas.add(schema);
                dataBlocks.add(outcome.block);
            } else if (c0 == '@' && startsWithAt(input, ls, le, "@schema")) {
                SchemaParseOutcome parsed = parseLegacySchema(input, ls, le, pos, len);
                pos = parsed.nextPos;
                schemas.add(parsed.schema);
                legacySchemas.put(parsed.schema.name(), parsed.schema);
            } else if (c0 == '@' && startsWithAt(input, ls, le, "@data")) {
                Schema resolved = resolveLegacyDataHeader(input, ls, le, schemas, legacySchemas);
                BlockParseOutcome outcome = parseDataRows(input, pos, len, resolved, true, nextQuote, nextSlash);
                pos = outcome.nextPos;
                nextQuote = outcome.nextQuote;
                nextSlash = outcome.nextSlash;
                dataBlocks.add(outcome.block);
            } else if (looksLikeBareCompactHeader(input, ls, le)) {
                Schema schema = parseHeaderRange(input, ls, le);
                BlockParseOutcome outcome = parseDataRows(input, pos, len, schema, false, nextQuote, nextSlash);
                pos = outcome.nextPos;
                nextQuote = outcome.nextQuote;
                nextSlash = outcome.nextSlash;
                schemas.add(schema);
                dataBlocks.add(outcome.block);
            }
        }

        return new ParseResult(schemas, dataBlocks);
    }

    /**
     * Parses a compact v1 or v2 header line such as
     * {@code `Name[100](id:I,name:S)} or {@code Name[100,v2@250115]{id:I+,name:S,active:B=1}}.
     */
    public static Schema parseHeader(String headerLine) {
        if (headerLine == null) {
            throw new IllegalArgumentException("Header cannot be null");
        }
        int ls = trimStart(headerLine, 0, headerLine.length());
        int le = trimEnd(headerLine, ls, headerLine.length());
        return parseHeaderRange(headerLine, ls, le);
    }

    private static Schema parseHeaderRange(String src, int start, int end) {
        int s = start;
        if (s < end && src.charAt(s) == '`') {
            s++;
        }

        int bStart = indexOfChar(src, '[', s, end);
        if (bStart <= s) {
            throw new IllegalArgumentException("Invalid AXON header: " + src.substring(start, end));
        }

        String name = src.substring(trimStart(src, s, bStart), trimEnd(src, s, bStart));
        if (name.isEmpty()) {
            throw new IllegalArgumentException("Empty schema name in header: " + src.substring(start, end));
        }

        int bEnd = indexOfChar(src, ']', bStart + 1, end);
        if (bEnd < 0) {
            throw new IllegalArgumentException("Missing ']' in AXON header: " + src.substring(start, end));
        }

        BracketMeta meta = parseBracketMetadata(src, bStart + 1, bEnd);

        int pStart = indexOfChar(src, '(', bEnd + 1, end);
        int cStart = indexOfChar(src, '{', bEnd + 1, end);
        boolean isBraces;
        int fStart;
        char closeChar;
        if (cStart >= 0 && (pStart < 0 || cStart < pStart)) {
            isBraces = true;
            fStart = cStart;
            closeChar = '}';
        } else if (pStart >= 0) {
            isBraces = false;
            fStart = pStart;
            closeChar = ')';
        } else {
            throw new IllegalArgumentException("Missing field list in AXON header: " + src.substring(start, end));
        }

        int fEnd = findMatchingClose(src, fStart, end, closeChar);
        if (fEnd < 0) {
            throw new IllegalArgumentException("Unclosed field list in AXON header: " + src.substring(start, end));
        }

        List<FieldDefinition> fields = parseHeaderFields(src, fStart + 1, fEnd, isBraces, meta.isV2);
        return new Schema(name, fields, meta.delimiter, meta.isV2, meta.baseDate, meta.declaredCount);
    }

    private static BracketMeta parseBracketMetadata(String src, int start, int end) {
        char delimiter = '|';
        boolean isV2 = false;
        LocalDate baseDate = null;
        int declaredCount = -1;

        int s = trimSpacesStart(src, start, end);
        int e = trimSpacesEnd(src, s, end);
        if (s >= e) {
            return new BracketMeta(declaredCount, delimiter, isV2, baseDate);
        }

        // 1. Optional @yyMMdd (or @yyyyMMdd)
        int atIdx = indexOfChar(src, '@', s, e);
        if (atIdx >= 0) {
            int ds = trimStart(src, atIdx + 1, e);
            int de = trimEnd(src, ds, e);
            baseDate = parseBaseDate(src, ds, de);
            e = trimSpacesEnd(src, s, atIdx);
        }

        // Strip optional comma separating v2 and @baseDate (e.g., [100,v2,@250115])
        if (e > s + 2 && src.charAt(e - 1) == ',' && src.charAt(e - 2) == '2' && src.charAt(e - 3) == 'v') {
            e--;
        }

        // 2. Optional v2 marker: [100,v2], [100|v2], [100\tv2], [100;v2], [v2]
        if (e - s >= 2 && src.charAt(e - 2) == 'v' && src.charAt(e - 1) == '2') {
            isV2 = true;
            e -= 2;
            if (e > s) {
                char before = src.charAt(e - 1);
                if (isDelimiterChar(before)) {
                    delimiter = before;
                    e--;
                    // Handle explicit [100,;v2] or [100,|v2] or [100,\tv2]
                    if (e > s && src.charAt(e - 1) == ',' && before != ',') {
                        e--;
                    }
                } else if (e - s >= 2 && src.charAt(e - 2) == '\\' && before == 't') {
                    delimiter = '\t';
                    e -= 2;
                    if (e > s && src.charAt(e - 1) == ',') {
                        e--;
                    }
                }
            }
        } else if (e > s) {
            // 3. Optional delimiter in v1: [100,], [100,delim], [100\t], [100;\t], [100|], [100;]
            if (e - s >= 2 && src.charAt(e - 2) == '\\' && src.charAt(e - 1) == 't') {
                delimiter = '\t';
                e -= 2;
                if (e > s && src.charAt(e - 1) == ',') {
                    e--;
                }
            } else {
                char last = src.charAt(e - 1);
                if (isDelimiterChar(last)) {
                    delimiter = last;
                    e--;
                    // Handle [100,delim] form like [100,|], [100,;], [100,,], [100,\t]
                    if (e > s && src.charAt(e - 1) == ',') {
                        e--;
                    }
                }
            }
        }

        // 4. Optional declared row count
        s = trimStart(src, s, e);
        e = trimEnd(src, s, e);
        if (s < e) {
            char first = src.charAt(s);
            if (first >= '0' && first <= '9') {
                declaredCount = (int) parseLongRange(src, s, e);
            }
        }

        return new BracketMeta(declaredCount, delimiter, isV2, baseDate);
    }

    private static List<FieldDefinition> parseHeaderFields(
            String src, int start, int end, boolean isBraces, boolean isV2) {
        List<FieldDefinition> fields = new ArrayList<>(8);
        int itemStart = start;
        int bracketDepth = 0;
        boolean inQuotes = false;

        for (int i = start; i <= end; i++) {
            if (i < end) {
                char c = src.charAt(i);
                if (inQuotes) {
                    if (c == '\\') {
                        i++;
                    } else if (c == '"') {
                        inQuotes = false;
                    }
                    continue;
                }
                if (c == '"') {
                    inQuotes = true;
                    continue;
                }
                if (c == '[') {
                    bracketDepth++;
                    continue;
                }
                if (c == ']' && bracketDepth > 0) {
                    bracketDepth--;
                    continue;
                }
                if (c != ',' || bracketDepth != 0) {
                    continue;
                }
            }

            int fs = trimStart(src, itemStart, i);
            int fe = trimEnd(src, fs, i);
            if (fs < fe) {
                fields.add(parseFieldDefRange(src, fs, fe, isBraces, isV2));
            }
            itemStart = i + 1;
        }

        return fields;
    }

    private static FieldDefinition parseFieldDefRange(
            String src, int start, int end, boolean isBraces, boolean isV2) {
        // 1. Optional `=default` outside brackets and quotes
        String defaultValue = null;
        int mainEnd = end;
        int eqIdx = findTopLevelChar(src, start, end, '=');
        if (eqIdx >= 0) {
            int ds = trimStart(src, eqIdx + 1, end);
            int de = trimEnd(src, ds, end);
            defaultValue = parseHeaderToken(src, ds, de);
            mainEnd = trimEnd(src, start, eqIdx);
        }

        // 2. Optional trailing `?` after `[...]`
        boolean isNullable = false;
        if (mainEnd > start && src.charAt(mainEnd - 1) == '?') {
            isNullable = true;
            mainEnd = trimEnd(src, start, mainEnd - 1);
        }

        // 3. Optional inline dictionary `[v0,v1,...]`
        List<String> dictionary = List.of();
        int lb = findTopLevelChar(src, start, mainEnd, '[');
        if (lb >= 0) {
            int rb = findMatchingClose(src, lb, mainEnd, ']');
            if (rb < 0) {
                throw new IllegalArgumentException("Unclosed dictionary in field: " + src.substring(start, end));
            }
            dictionary = parseDictionaryEntries(src, lb + 1, rb);
            mainEnd = trimEnd(src, start, lb);
        }

        // 4. Optional `?` before `[...]`
        if (mainEnd > start && src.charAt(mainEnd - 1) == '?') {
            isNullable = true;
            mainEnd = trimEnd(src, start, mainEnd - 1);
        }

        // 5. Optional `:T[+][?]`
        int colon = indexOfChar(src, ':', start, mainEnd);
        if (colon >= 0) {
            int ns = trimStart(src, start, colon);
            int ne = trimEnd(src, ns, colon);
            String fieldName = src.substring(ns, ne);

            int ts = trimStart(src, colon + 1, mainEnd);
            int te = trimEnd(src, ts, mainEnd);
            boolean isDelta = false;
            while (te > ts) {
                char last = src.charAt(te - 1);
                if (last == '?') {
                    isNullable = true;
                    te--;
                } else if (last == '+') {
                    isDelta = true;
                    te--;
                } else {
                    break;
                }
            }
            if (ts >= te) {
                throw new IllegalArgumentException("Missing type code in field: " + src.substring(start, end));
            }
            AxonType type = AxonType.fromCode(src.charAt(ts));
            return new FieldDefinition(fieldName, type, isNullable, isDelta, defaultValue, dictionary);
        }

        // Omitted `:S` (v2 compact string or ultra `{a,b}` untyped string)
        String fieldName = src.substring(trimStart(src, start, mainEnd), mainEnd);
        if (isBraces && !isV2 && !isNullable) {
            isNullable = true;
        }
        return new FieldDefinition(fieldName, AxonType.STRING, isNullable, false, defaultValue, dictionary);
    }

    private static List<String> parseDictionaryEntries(String src, int start, int end) {
        List<String> entries = new ArrayList<>(8);
        int itemStart = start;
        boolean inQuotes = false;

        for (int i = start; i <= end; i++) {
            if (i < end) {
                char c = src.charAt(i);
                if (inQuotes) {
                    if (c == '\\') {
                        i++;
                    } else if (c == '"') {
                        inQuotes = false;
                    }
                    continue;
                }
                if (c == '"') {
                    inQuotes = true;
                    continue;
                }
                if (c != ',') {
                    continue;
                }
            }
            int es = trimStart(src, itemStart, i);
            int ee = trimEnd(src, es, i);
            entries.add(parseHeaderToken(src, es, ee));
            itemStart = i + 1;
        }
        return entries;
    }

    private static String parseHeaderToken(String src, int start, int end) {
        if (end - start >= 2 && src.charAt(start) == '"' && src.charAt(end - 1) == '"') {
            return unescapeRange(src, start + 1, end - 1);
        }
        if (indexOfChar(src, '\\', start, end) >= 0) {
            return unescapeRange(src, start, end);
        }
        return src.substring(start, end);
    }

    private static SchemaParseOutcome parseLegacySchema(
            String input, int headerStart, int headerEnd, int pos, int len) {
        int ns = trimStart(input, headerStart + "@schema".length(), headerEnd);
        String schemaName = input.substring(ns, headerEnd);
        if (schemaName.isEmpty()) {
            throw new IllegalArgumentException("Missing schema name in @schema header");
        }

        List<FieldDefinition> fields = new ArrayList<>(8);
        while (pos < len) {
            int nl = input.indexOf('\n', pos);
            int lineEnd = (nl < 0) ? len : nl;
            int ls = trimStart(input, pos, lineEnd);
            int le = trimEnd(input, ls, lineEnd);
            pos = (nl < 0) ? len : nl + 1;

            if (ls >= le) {
                continue;
            }
            if (equalsRange(input, ls, le, "@end")) {
                break;
            }

            if (indexOfChar(input, ':', ls, le) >= 0) {
                fields.add(parseFieldDefRange(input, ls, le, false, false));
            }
        }

        return new SchemaParseOutcome(new Schema(schemaName, fields), pos);
    }

    private static Schema resolveLegacyDataHeader(
            String input, int ls, int le, List<Schema> schemas, Map<String, Schema> legacySchemas) {
        int restStart = trimStart(input, ls + "@data".length(), le);
        int bStart = indexOfChar(input, '[', restStart, le);
        String schemaName;
        BracketMeta meta;
        if (bStart >= 0) {
            schemaName = input.substring(restStart, trimEnd(input, restStart, bStart));
            int bEnd = indexOfChar(input, ']', bStart + 1, le);
            if (bEnd < 0) {
                throw new IllegalArgumentException("Invalid @data header: " + input.substring(ls, le));
            }
            meta = parseBracketMetadata(input, bStart + 1, bEnd);
        } else {
            schemaName = input.substring(restStart, le);
            meta = new BracketMeta(-1, '|', false, null);
        }

        Schema base = legacySchemas.get(schemaName);
        if (base == null) {
            for (Schema s : schemas) {
                if (s.name().equals(schemaName)) {
                    base = s;
                    break;
                }
            }
        }
        if (base == null) {
            throw new IllegalArgumentException("Schema not found: " + schemaName);
        }

        return new Schema(
                base.name(),
                base.fields(),
                meta.delimiter,
                meta.isV2 || base.isV2(),
                meta.baseDate != null ? meta.baseDate : base.baseDate(),
                meta.declaredCount);
    }

    private static BlockParseOutcome parseDataRows(
            String input,
            int startPos,
            int len,
            Schema schema,
            boolean isLegacy,
            int nextQuote,
            int nextSlash) {
        List<FieldDefinition> fieldList = schema.fields();
        int colCount = fieldList.size();
        FieldDefinition[] fields = fieldList.toArray(new FieldDefinition[0]);
        String[] fieldNames = new String[colCount];
        AxonType[] fieldTypes = new AxonType[colCount];
        for (int c = 0; c < colCount; c++) {
            fieldNames[c] = fields[c].name();
            fieldTypes[c] = fields[c].type();
        }

        char delim = schema.delimiter();
        boolean isV2 = schema.isV2();
        boolean hasV2Features = schema.hasV2Features();
        LocalDate baseDate = schema.baseDate();
        long baseEpochSec = (baseDate != null)
                ? baseDate.toEpochDay() * SECONDS_PER_DAY
                : Long.MIN_VALUE;

        // Pre-parse static default values once per block
        Object[] defaultValues = null;
        if (hasV2Features) {
            defaultValues = new Object[colCount];
            for (int c = 0; c < colCount; c++) {
                FieldDefinition f = fields[c];
                if (f.hasDefault()) {
                    defaultValues[c] = resolveDefaultValue(f, baseDate, baseEpochSec);
                }
            }
        }

        // Delta & repeat tracking arrays for v2
        Object[] prevRowValues = hasV2Features ? new Object[colCount] : null;
        long[] prevInt = hasV2Features ? new long[colCount] : null;
        boolean[] hasPrevInt = hasV2Features ? new boolean[colCount] : null;
        long[] prevTsSec = hasV2Features ? new long[colCount] : null;
        int[] prevTsNano = hasV2Features ? new int[colCount] : null;
        boolean[] hasPrevTs = hasV2Features ? new boolean[colCount] : null;
        long[] prevTsDelta = hasV2Features ? new long[colCount] : null;
        boolean[] hasPrevTsDelta = hasV2Features ? new boolean[colCount] : null;
        StringBuilder scratch = hasV2Features ? new StringBuilder(64) : null;

        int initialCap = schema.declaredCount() > 0 ? Math.min(schema.declaredCount(), 65536) : 16;
        List<Map<String, Object>> rows = new ArrayList<>(initialCap);

        int pos = startPos;
        int rowIndex = 0;

        while (pos < len) {
            int rowLineStart = pos;
            int nl = input.indexOf('\n', pos);
            int lineEnd = (nl < 0) ? len : nl;
            int ls = pos;
            int le = lineEnd;
            if (le > ls && input.charAt(le - 1) == '\r') {
                le--;
            }

            // Fast skip blank lines without touching leading spaces if significant
            int tStart = trimStart(input, ls, le);
            int tEnd = trimEnd(input, tStart, le);
            if (tStart >= tEnd) {
                pos = (nl < 0) ? len : nl + 1;
                continue;
            }

            char first = input.charAt(tStart);
            if (isLegacy) {
                if (first == '@' && equalsRange(input, tStart, tEnd, "@end")) {
                    pos = (nl < 0) ? len : nl + 1;
                    break;
                }
            } else {
                if (first == '~' && tEnd - tStart == 1) {
                    pos = (nl < 0) ? len : nl + 1;
                    break;
                }
                if (first == '`' || (first == '@' && (startsWithAt(input, tStart, tEnd, "@schema")
                        || startsWithAt(input, tStart, tEnd, "@data")))) {
                    // Start of next block — leave pos at rowLineStart for outer loop
                    pos = rowLineStart;
                    break;
                }
            }

            pos = (nl < 0) ? len : nl + 1;

            // Advance lazy quote/slash pointers
            if (nextQuote < ls) {
                nextQuote = input.indexOf('"', ls);
                if (nextQuote < 0) nextQuote = len;
            }
            if (nextSlash < ls) {
                nextSlash = input.indexOf('\\', ls);
                if (nextSlash < 0) nextSlash = len;
            }

            // For non-tab delimiters, trim surrounding whitespace on the line only if it wasn't
            // part of an explicit leading/trailing empty cell
            int rs = (delim == '\t') ? ls : tStart;
            int re = (delim == '\t') ? le : tEnd;

            Map<String, Object> row;
            if (!hasV2Features && nextQuote >= re && nextSlash >= re) {
                row = parseCleanV1Row(input, rs, re, delim, colCount, fieldNames, fieldTypes, baseDate, baseEpochSec);
            } else {
                if (scratch == null) {
                    scratch = new StringBuilder(64);
                }
                row = parseGeneralRow(
                        input, rs, re, delim, colCount, fields, fieldNames, fieldTypes,
                        isV2, baseDate, baseEpochSec, defaultValues, rowIndex,
                        prevRowValues, prevInt, hasPrevInt,
                        prevTsSec, prevTsNano, hasPrevTs, prevTsDelta, hasPrevTsDelta,
                        scratch);
            }

            rows.add(row);
            rowIndex++;
        }

        int blockCount = schema.declaredCount() >= 0 ? schema.declaredCount() : rows.size();
        return new BlockParseOutcome(new DataBlock(schema.name(), blockCount, rows), pos, nextQuote, nextSlash);
    }

    /**
     * Ultra-fast zero-regex, zero-intermediate-allocation v1 row parser when the line contains
     * no quotes and no backslash escapes.
     */
    private static Map<String, Object> parseCleanV1Row(
            String input,
            int start,
            int end,
            char delim,
            int colCount,
            String[] fieldNames,
            AxonType[] fieldTypes,
            LocalDate baseDate,
            long baseEpochSec) {
        Map<String, Object> row = LinkedHashMap.newLinkedHashMap(colCount);
        int cellStart = start;

        for (int c = 0; c < colCount; c++) {
            if (cellStart > end) {
                row.put(fieldNames[c], fieldTypes[c] == AxonType.STRING ? "" : null);
                continue;
            }

            int nextDelim = input.indexOf(delim, cellStart);
            int cellEnd = (nextDelim >= 0 && nextDelim < end) ? nextDelim : end;

            Object value;
            if (cellEnd == cellStart) {
                value = (fieldTypes[c] == AxonType.STRING) ? "" : null;
            } else if (cellEnd - cellStart == 1 && input.charAt(cellStart) == '_') {
                value = null;
            } else {
                value = parseScalarRange(input, cellStart, cellEnd, fieldTypes[c], baseDate, baseEpochSec);
            }

            row.put(fieldNames[c], value);
            cellStart = (nextDelim >= 0 && nextDelim < end) ? nextDelim + 1 : end + 1;
        }

        return row;
    }

    /**
     * Full-featured AXON v1/v2 row parser supporting quotes, escapes, {@code _} null, {@code ^} repeat,
     * {@code I+}/{@code T+} deltas, inline {@code [dict]}, {@code =default}, and omitted trailing defaults.
     */
    private static Map<String, Object> parseGeneralRow(
            String input,
            int start,
            int end,
            char delim,
            int colCount,
            FieldDefinition[] fields,
            String[] fieldNames,
            AxonType[] fieldTypes,
            boolean isV2,
            LocalDate baseDate,
            long baseEpochSec,
            Object[] defaultValues,
            int rowIndex,
            Object[] prevRowValues,
            long[] prevInt,
            boolean[] hasPrevInt,
            long[] prevTsSec,
            int[] prevTsNano,
            boolean[] hasPrevTs,
            long[] prevTsDelta,
            boolean[] hasPrevTsDelta,
            StringBuilder scratch) {
        Map<String, Object> row = LinkedHashMap.newLinkedHashMap(colCount);
        int pos = start;
        int c = 0;

        while (c < colCount) {
            boolean hasMoreInLine = pos <= end;
            boolean quoted = false;
            boolean usedScratch = false;
            int rawStart = pos;
            int rawEnd = pos;

            if (hasMoreInLine) {
                if (pos < end && input.charAt(pos) == '"') {
                    // Quoted cell
                    quoted = true;
                    pos++;
                    int contentStart = pos;
                    boolean escaped = false;
                    boolean closed = false;
                    while (pos < end) {
                        char ch = input.charAt(pos);
                        if (escaped) {
                            scratch.append(unescapeChar(ch));
                            escaped = false;
                            pos++;
                            continue;
                        }
                        if (ch == '\\') {
                            if (!usedScratch) {
                                scratch.setLength(0);
                                scratch.append(input, contentStart, pos);
                                usedScratch = true;
                            }
                            escaped = true;
                            pos++;
                            continue;
                        }
                        if (ch == '"') {
                            rawStart = contentStart;
                            rawEnd = pos;
                            pos++;
                            closed = true;
                            break;
                        }
                        if (usedScratch) {
                            scratch.append(ch);
                        }
                        pos++;
                    }
                    if (!closed) {
                        rawStart = contentStart;
                        rawEnd = pos;
                    }
                    // Advance to delimiter after closing quote
                    if (pos < end && input.charAt(pos) == delim) {
                        pos++;
                    } else {
                        pos = end + 1;
                    }
                } else {
                    // Unquoted cell
                    int contentStart = pos;
                    boolean escaped = false;
                    while (pos < end) {
                        char ch = input.charAt(pos);
                        if (escaped) {
                            scratch.append(unescapeChar(ch));
                            escaped = false;
                            pos++;
                            continue;
                        }
                        if (ch == '\\') {
                            if (!usedScratch) {
                                scratch.setLength(0);
                                scratch.append(input, contentStart, pos);
                                usedScratch = true;
                            }
                            escaped = true;
                            pos++;
                            continue;
                        }
                        if (ch == delim) {
                            break;
                        }
                        if (usedScratch) {
                            scratch.append(ch);
                        }
                        pos++;
                    }
                    rawStart = contentStart;
                    rawEnd = pos;
                    if (pos < end && input.charAt(pos) == delim) {
                        pos++;
                    } else {
                        pos = end + 1;
                    }
                }
            }

            FieldDefinition field = fields[c];
            AxonType type = fieldTypes[c];
            int cellLen = usedScratch ? scratch.length() : (rawEnd - rawStart);
            Object val;

            if (!quoted && cellLen == 0) {
                // Empty cell or omitted trailing cell
                if (field.isDelta() && type == AxonType.INTEGER && hasPrevInt != null && hasPrevInt[c]) {
                    long nextVal = prevInt[c] + 1L;
                    prevInt[c] = nextVal;
                    val = nextVal;
                } else if (field.isDelta() && type == AxonType.TIMESTAMP
                        && hasPrevTs != null && hasPrevTs[c] && hasPrevTsDelta[c]) {
                    long nextSec = prevTsSec[c] + prevTsDelta[c];
                    prevTsSec[c] = nextSec;
                    val = Instant.ofEpochSecond(nextSec, prevTsNano[c]);
                } else if (field.hasDefault() && defaultValues != null) {
                    val = defaultValues[c];
                } else {
                    val = (type == AxonType.STRING) ? "" : null;
                }
            } else if (!quoted && cellLen == 1 && charAtCell(input, rawStart, scratch, usedScratch, 0) == '_') {
                val = null;
            } else if (!quoted && isV2 && rowIndex > 0 && cellLen == 1
                    && charAtCell(input, rawStart, scratch, usedScratch, 0) == '^'
                    && prevRowValues != null) {
                val = prevRowValues[c];
                if (field.isDelta() && val != null) {
                    if (type == AxonType.INTEGER && val instanceof Long lv) {
                        prevInt[c] = lv;
                        hasPrevInt[c] = true;
                    } else if (type == AxonType.TIMESTAMP && val instanceof Instant iv) {
                        prevTsSec[c] = iv.getEpochSecond();
                        prevTsNano[c] = iv.getNano();
                        hasPrevTs[c] = true;
                    }
                }
            } else {
                String srcStr = usedScratch ? scratch.toString() : input;
                int cs = usedScratch ? 0 : rawStart;
                int ce = usedScratch ? scratch.length() : rawEnd;

                if (field.hasDictionary()) {
                    val = resolveDictionaryCell(srcStr, cs, ce, quoted, field.dictionary());
                } else if (field.isDelta() && type == AxonType.INTEGER) {
                    long num = parseLongRange(srcStr, cs, ce);
                    if (hasPrevInt != null && hasPrevInt[c]) {
                        long cur = prevInt[c] + num;
                        prevInt[c] = cur;
                        val = cur;
                    } else {
                        if (prevInt != null) {
                            prevInt[c] = num;
                            hasPrevInt[c] = true;
                        }
                        val = num;
                    }
                } else if (field.isDelta() && type == AxonType.TIMESTAMP) {
                    val = parseDeltaTimestampCell(
                            srcStr, cs, ce, baseDate, baseEpochSec,
                            c, prevTsSec, prevTsNano, hasPrevTs, prevTsDelta, hasPrevTsDelta);
                } else if (type == AxonType.STRING) {
                    val = usedScratch ? srcStr : input.substring(cs, ce);
                } else {
                    val = parseScalarRange(srcStr, cs, ce, type, baseDate, baseEpochSec);
                }
            }

            row.put(fieldNames[c], val);
            if (prevRowValues != null) {
                prevRowValues[c] = val;
            }
            c++;
        }

        return row;
    }

    private static Object resolveDefaultValue(FieldDefinition field, LocalDate baseDate, long baseEpochSec) {
        if (field.isNullDefault()) {
            return null;
        }
        String def = field.defaultValue();
        if (field.hasDictionary()) {
            return resolveDictionaryCell(def, 0, def.length(), false, field.dictionary());
        }
        if (field.type() == AxonType.STRING) {
            return def;
        }
        if (def.isEmpty()) {
            return null;
        }
        return parseScalarRange(def, 0, def.length(), field.type(), baseDate, baseEpochSec);
    }

    private static String resolveDictionaryCell(
            String src, int start, int end, boolean quoted, List<String> dict) {
        if (!quoted && start < end && isUnsignedDigits(src, start, end)) {
            long idx = parseLongRange(src, start, end);
            if (idx >= 0 && idx < dict.size()) {
                return dict.get((int) idx);
            }
        }
        return src.substring(start, end);
    }

    private static Object parseDeltaTimestampCell(
            String src,
            int start,
            int end,
            LocalDate baseDate,
            long baseEpochSec,
            int col,
            long[] prevTsSec,
            int[] prevTsNano,
            boolean[] hasPrevTs,
            long[] prevTsDelta,
            boolean[] hasPrevTsDelta) {
        if (hasPrevTs != null && hasPrevTs[col] && isSignedInteger(src, start, end)) {
            long deltaSec = parseLongRange(src, start, end);
            long curSec = prevTsSec[col] + deltaSec;
            prevTsSec[col] = curSec;
            prevTsDelta[col] = deltaSec;
            hasPrevTsDelta[col] = true;
            return Instant.ofEpochSecond(curSec, prevTsNano[col]);
        }

        Object parsed = parseTimestampRange(src, start, end, baseDate, baseEpochSec);
        if (prevTsSec != null && parsed != null) {
            Instant inst = toInstant(parsed);
            prevTsSec[col] = inst.getEpochSecond();
            prevTsNano[col] = inst.getNano();
            hasPrevTs[col] = true;
            hasPrevTsDelta[col] = false;
        }
        return parsed;
    }

    private static Instant toInstant(Object temporal) {
        if (temporal instanceof Instant i) {
            return i;
        }
        if (temporal instanceof OffsetDateTime odt) {
            return odt.toInstant();
        }
        if (temporal instanceof LocalDateTime ldt) {
            return ldt.toInstant(ZoneOffset.UTC);
        }
        throw new IllegalArgumentException("Unsupported temporal value: " + temporal);
    }

    static Object parseScalarRange(
            String src, int start, int end, AxonType type, LocalDate baseDate, long baseEpochSec) {
        return switch (type) {
            case STRING -> src.substring(start, end);
            case INTEGER -> parseLongRange(src, start, end);
            case FLOAT -> parseDoubleRange(src, start, end);
            case DECIMAL -> parseDecimalRange(src, start, end);
            case BOOLEAN -> parseBooleanRange(src, start, end);
            case TIMESTAMP -> parseTimestampRange(src, start, end, baseDate, baseEpochSec);
        };
    }

    static boolean parseBooleanRange(String src, int start, int end) {
        int len = end - start;
        if (len == 1) {
            char c = src.charAt(start);
            if (c == '1' || c == 'T' || c == 't') return true;
            if (c == '0' || c == 'F' || c == 'f') return false;
        }
        return len == 4 && equalsIgnoreCaseRange(src, start, end, "true");
    }

    static long parseLongRange(String src, int start, int end) {
        if (start >= end) {
            return 0L;
        }
        int i = start;
        boolean neg = false;
        char first = src.charAt(i);
        if (first == '-') {
            neg = true;
            i++;
        } else if (first == '+') {
            i++;
        }
        int digits = end - i;
        if (digits <= 0 || digits > 18) {
            return Long.parseLong(src, start, end, 10);
        }
        long acc = 0L;
        while (i < end) {
            int d = src.charAt(i) - '0';
            if (d < 0 || d > 9) {
                return Long.parseLong(src, start, end, 10);
            }
            acc = acc * 10L + d;
            i++;
        }
        return neg ? -acc : acc;
    }

    static double parseDoubleRange(String src, int start, int end) {
        int len = end - start;
        if (len <= 0) {
            return 0.0;
        }
        if (len > 16) {
            return Double.parseDouble(src.substring(start, end));
        }

        int i = start;
        boolean neg = false;
        char c0 = src.charAt(i);
        if (c0 == '-') {
            neg = true;
            i++;
        } else if (c0 == '+') {
            i++;
        }

        long mantissa = 0L;
        int dotPos = -1;
        int digits = 0;

        while (i < end) {
            char c = src.charAt(i);
            if (c >= '0' && c <= '9') {
                mantissa = mantissa * 10L + (c - '0');
                digits++;
            } else if (c == '.' && dotPos < 0) {
                dotPos = i;
            } else {
                return Double.parseDouble(src.substring(start, end));
            }
            i++;
        }

        if (digits == 0 || digits > 15) {
            return Double.parseDouble(src.substring(start, end));
        }

        int fracLen = (dotPos >= 0) ? (end - dotPos - 1) : 0;
        if (fracLen >= POW10.length) {
            return Double.parseDouble(src.substring(start, end));
        }
        double val = (fracLen == 0) ? (double) mantissa : mantissa / POW10[fracLen];
        return neg ? -val : val;
    }

    static BigDecimal parseDecimalRange(String src, int start, int end) {
        int len = end - start;
        if (len <= 0) {
            return BigDecimal.ZERO;
        }
        if (len <= 18) {
            int i = start;
            boolean neg = false;
            char c0 = src.charAt(i);
            if (c0 == '-') {
                neg = true;
                i++;
            } else if (c0 == '+') {
                i++;
            }

            long unscaled = 0L;
            int dotPos = -1;
            int digits = 0;
            boolean ok = true;

            while (i < end) {
                char c = src.charAt(i);
                if (c >= '0' && c <= '9') {
                    unscaled = unscaled * 10L + (c - '0');
                    digits++;
                } else if (c == '.' && dotPos < 0) {
                    dotPos = i;
                } else {
                    ok = false;
                    break;
                }
                i++;
            }

            if (ok && digits > 0 && digits <= 18) {
                int scale = (dotPos >= 0) ? (end - dotPos - 1) : 0;
                return BigDecimal.valueOf(neg ? -unscaled : unscaled, scale);
            }
        }
        return new BigDecimal(src.substring(start, end));
    }

    /**
     * Fast zero-regex timestamp parser supporting:
     * <ul>
     *   <li>Compact time-of-day {@code HH:mm:ss} / {@code HH:mm:ss.SSS} with {@code @yyMMdd} base date -&gt; {@link Instant}</li>
     *   <li>Compact relative {@code days} / {@code days+secs} with {@code @yyMMdd} base date -&gt; {@link Instant}</li>
     *   <li>Compact {@code yyMMdd} / {@code yyMMddHHmmss} -&gt; {@link Instant}</li>
     *   <li>ISO-8601 UTC {@code YYYY-MM-DD[T| ]HH:mm:ss[.fffffffff]Z} -&gt; {@link Instant}</li>
     *   <li>ISO-8601 offset {@code YYYY-MM-DD[T| ]HH:mm:ss[.fffffffff]+HH:MM} -&gt; {@link OffsetDateTime}</li>
     *   <li>ISO-8601 local {@code YYYY-MM-DD[T| ]HH:mm:ss[.fffffffff]} or {@code YYYY-MM-DD} -&gt; {@link LocalDateTime}</li>
     * </ul>
     */
    static Object parseTimestampRange(
            String src, int start, int end, LocalDate baseDate, long baseEpochSec) {
        int len = end - start;
        if (len <= 0) {
            return null;
        }

        // 1. Compact HH:mm:ss or HH:mm:ss.SSS (with @yyMMdd base date)
        if (len >= 8 && src.charAt(start + 2) == ':' && src.charAt(start + 5) == ':') {
            int hh = twoDigits(src, start);
            int mm = twoDigits(src, start + 3);
            int ss = twoDigits(src, start + 6);
            int nanos = 0;
            int idx = start + 8;
            if (idx < end && src.charAt(idx) == '.') {
                idx++;
                nanos = parseFractionalNanos(src, idx, end);
                while (idx < end && isDigit(src.charAt(idx))) {
                    idx++;
                }
            }
            if (idx == end || (idx == end - 1 && src.charAt(idx) == 'Z')) {
                long dayEpochSec = (baseDate != null) ? baseEpochSec : 0L;
                long epochSec = dayEpochSec + hh * 3600L + mm * 60L + ss;
                return Instant.ofEpochSecond(epochSec, nanos);
            }
        }

        // 2. Relative `days` or `days+secs` when @yyMMdd base date is present
        if (baseDate != null) {
            int plusIdx = -1;
            boolean allRel = true;
            for (int i = start; i < end; i++) {
                char c = src.charAt(i);
                if (c == '+' && i > start && plusIdx < 0) {
                    plusIdx = i;
                } else if (c == '-' && i == start) {
                    // leading minus for negative day offset
                } else if (c < '0' || c > '9') {
                    allRel = false;
                    break;
                }
            }
            if (allRel) {
                if (plusIdx > start && plusIdx + 1 < end) {
                    long days = parseLongRange(src, start, plusIdx);
                    long secs = parseLongRange(src, plusIdx + 1, end);
                    return Instant.ofEpochSecond(baseEpochSec + days * SECONDS_PER_DAY + secs);
                }
                if (len <= 5 || src.charAt(start) == '-') {
                    long days = parseLongRange(src, start, end);
                    return Instant.ofEpochSecond(baseEpochSec + days * SECONDS_PER_DAY);
                }
            }
        }

        // 3. Compact yyMMdd or yyMMddHHmmss
        if ((len == 6 || len == 12) && isUnsignedDigits(src, start, end)) {
            int yy = twoDigits(src, start);
            int mo = twoDigits(src, start + 2);
            int da = twoDigits(src, start + 4);
            int year = (yy >= 70) ? 1900 + yy : 2000 + yy;
            long dayEpochSec = LocalDate.of(year, mo, da).toEpochDay() * SECONDS_PER_DAY;
            if (len == 6) {
                return Instant.ofEpochSecond(dayEpochSec);
            }
            int hh = twoDigits(src, start + 6);
            int mm = twoDigits(src, start + 8);
            int ss = twoDigits(src, start + 10);
            return Instant.ofEpochSecond(dayEpochSec + hh * 3600L + mm * 60L + ss);
        }

        // 4. Fast ISO-8601 YYYY-MM-DD([T| ]HH:mm:ss[.fffffffff][Z|+/-HH:MM])
        if (len >= 10 && src.charAt(start + 4) == '-' && src.charAt(start + 7) == '-') {
            int y = fourDigits(src, start);
            int mo = twoDigits(src, start + 5);
            int da = twoDigits(src, start + 8);
            if (len == 10) {
                return LocalDateTime.of(y, mo, da, 0, 0);
            }
            char sep = src.charAt(start + 10);
            if (len >= 19 && (sep == 'T' || sep == 't' || sep == ' ')
                    && src.charAt(start + 13) == ':' && src.charAt(start + 16) == ':') {
                int hh = twoDigits(src, start + 11);
                int mm = twoDigits(src, start + 14);
                int ss = twoDigits(src, start + 17);
                int idx = start + 19;
                int nanos = 0;
                if (idx < end && src.charAt(idx) == '.') {
                    idx++;
                    nanos = parseFractionalNanos(src, idx, end);
                    while (idx < end && isDigit(src.charAt(idx))) {
                        idx++;
                    }
                }
                if (idx == end) {
                    return LocalDateTime.of(y, mo, da, hh, mm, ss, nanos);
                }
                char tz = src.charAt(idx);
                if (idx == end - 1 && (tz == 'Z' || tz == 'z')) {
                    long epochSec = LocalDate.of(y, mo, da).toEpochDay() * SECONDS_PER_DAY
                            + hh * 3600L + mm * 60L + ss;
                    return Instant.ofEpochSecond(epochSec, nanos);
                }
                if (tz == '+' || tz == '-') {
                    return OffsetDateTime.parse(src.substring(start, end), DateTimeFormatter.ISO_OFFSET_DATE_TIME);
                }
            }
        }

        // Fallback to standard java.time parsers
        String s = src.substring(start, end);
        if (s.endsWith("Z") || s.endsWith("z")) {
            return Instant.parse(s);
        }
        int tIdx = s.indexOf('T');
        if (tIdx > 0 && (s.indexOf('+', tIdx) > 0 || s.indexOf('-', tIdx) > 0)) {
            return OffsetDateTime.parse(s, DateTimeFormatter.ISO_OFFSET_DATE_TIME);
        }
        return LocalDateTime.parse(s, DateTimeFormatter.ISO_DATE_TIME);
    }

    private static LocalDate parseBaseDate(String src, int start, int end) {
        int len = end - start;
        if (len == 6 && isUnsignedDigits(src, start, end)) {
            int yy = twoDigits(src, start);
            int mo = twoDigits(src, start + 2);
            int da = twoDigits(src, start + 4);
            int year = (yy >= 70) ? 1900 + yy : 2000 + yy;
            return LocalDate.of(year, mo, da);
        }
        if (len == 8 && isUnsignedDigits(src, start, end)) {
            int year = fourDigits(src, start);
            int mo = twoDigits(src, start + 4);
            int da = twoDigits(src, start + 6);
            return LocalDate.of(year, mo, da);
        }
        throw new IllegalArgumentException("Invalid @baseDate: " + src.substring(start, end));
    }

    private static int parseFractionalNanos(String src, int start, int end) {
        int nanos = 0;
        int weight = 100_000_000;
        for (int i = start; i < end; i++) {
            char c = src.charAt(i);
            if (c < '0' || c > '9') {
                break;
            }
            if (weight >= 1) {
                nanos += (c - '0') * weight;
                weight /= 10;
            }
        }
        return nanos;
    }

    private static boolean looksLikeBareCompactHeader(String src, int start, int end) {
        int bStart = indexOfChar(src, '[', start, end);
        if (bStart <= start) return false;
        // Schema name must be identifier-like (no whitespace or delimiter before '[')
        for (int i = start; i < bStart; i++) {
            char c = src.charAt(i);
            if (c <= ' ' || c == '|' || c == ',' || c == ';') {
                return false;
            }
        }
        int bEnd = indexOfChar(src, ']', bStart + 1, end);
        if (bEnd < 0 || bEnd + 2 >= end) return false;
        int next = trimStart(src, bEnd + 1, end);
        if (next >= end) return false;
        char open = src.charAt(next);
        if (open == '{') {
            return findMatchingClose(src, next, end, '}') == end - 1;
        }
        if (open == '(') {
            return findMatchingClose(src, next, end, ')') == end - 1;
        }
        return false;
    }

    private static int findMatchingClose(String src, int openIdx, int end, char closeChar) {
        boolean inQuotes = false;
        int bracketDepth = 0;
        for (int i = openIdx + 1; i < end; i++) {
            char c = src.charAt(i);
            if (inQuotes) {
                if (c == '\\') {
                    i++;
                } else if (c == '"') {
                    inQuotes = false;
                }
                continue;
            }
            if (c == '"') {
                inQuotes = true;
            } else if (c == '[') {
                bracketDepth++;
            } else if (c == ']' && bracketDepth > 0) {
                bracketDepth--;
            } else if (c == closeChar && bracketDepth == 0) {
                return i;
            }
        }
        return -1;
    }

    private static int findTopLevelChar(String src, int start, int end, char target) {
        boolean inQuotes = false;
        int bracketDepth = 0;
        for (int i = start; i < end; i++) {
            char c = src.charAt(i);
            if (inQuotes) {
                if (c == '\\') {
                    i++;
                } else if (c == '"') {
                    inQuotes = false;
                }
                continue;
            }
            if (c == '"') {
                inQuotes = true;
            } else if (c == '[') {
                if (target == '[' && bracketDepth == 0) {
                    return i;
                }
                bracketDepth++;
            } else if (c == ']' && bracketDepth > 0) {
                bracketDepth--;
            } else if (c == target && bracketDepth == 0) {
                return i;
            }
        }
        return -1;
    }

    private static String unescapeRange(String src, int start, int end) {
        if (indexOfChar(src, '\\', start, end) < 0) {
            return src.substring(start, end);
        }
        StringBuilder sb = new StringBuilder(end - start);
        for (int i = start; i < end; i++) {
            char c = src.charAt(i);
            if (c == '\\' && i + 1 < end) {
                sb.append(unescapeChar(src.charAt(++i)));
            } else {
                sb.append(c);
            }
        }
        return sb.toString();
    }

    private static char unescapeChar(char c) {
        return switch (c) {
            case 'n' -> '\n';
            case 'r' -> '\r';
            case 't' -> '\t';
            default -> c;
        };
    }

    private static char charAtCell(String input, int rawStart, StringBuilder scratch, boolean usedScratch, int offset) {
        return usedScratch ? scratch.charAt(offset) : input.charAt(rawStart + offset);
    }

    private static boolean isDelimiterChar(char c) {
        return c == '|' || c == ',' || c == '\t' || c == ';';
    }

    private static boolean isDigit(char c) {
        return c >= '0' && c <= '9';
    }

    private static int twoDigits(String s, int idx) {
        return (s.charAt(idx) - '0') * 10 + (s.charAt(idx + 1) - '0');
    }

    private static int fourDigits(String s, int idx) {
        return (s.charAt(idx) - '0') * 1000
                + (s.charAt(idx + 1) - '0') * 100
                + (s.charAt(idx + 2) - '0') * 10
                + (s.charAt(idx + 3) - '0');
    }

    private static boolean isUnsignedDigits(String s, int start, int end) {
        if (start >= end) return false;
        for (int i = start; i < end; i++) {
            char c = s.charAt(i);
            if (c < '0' || c > '9') return false;
        }
        return true;
    }

    private static boolean isSignedInteger(String s, int start, int end) {
        if (start >= end) return false;
        int i = start;
        char first = s.charAt(i);
        if (first == '-' || first == '+') {
            i++;
            if (i >= end) return false;
        }
        for (; i < end; i++) {
            char c = s.charAt(i);
            if (c < '0' || c > '9') return false;
        }
        return true;
    }

    private static int indexOfChar(String s, char ch, int start, int end) {
        int idx = s.indexOf(ch, start);
        return (idx >= 0 && idx < end) ? idx : -1;
    }

    private static int trimStart(String s, int start, int end) {
        int i = start;
        while (i < end && s.charAt(i) <= ' ') {
            i++;
        }
        return i;
    }

    private static int trimEnd(String s, int start, int end) {
        int i = end;
        while (i > start && s.charAt(i - 1) <= ' ') {
            i--;
        }
        return i;
    }

    private static int trimSpacesStart(String s, int start, int end) {
        int i = start;
        while (i < end && (s.charAt(i) == ' ' || s.charAt(i) == '\r' || s.charAt(i) == '\n')) {
            i++;
        }
        return i;
    }

    private static int trimSpacesEnd(String s, int start, int end) {
        int i = end;
        while (i > start && (s.charAt(i - 1) == ' ' || s.charAt(i - 1) == '\r' || s.charAt(i - 1) == '\n')) {
            i--;
        }
        return i;
    }

    private static boolean startsWithAt(String s, int start, int end, String prefix) {
        int plen = prefix.length();
        if (end - start < plen) return false;
        if (!s.regionMatches(start, prefix, 0, plen)) return false;
        return (end - start == plen) || s.charAt(start + plen) <= ' ';
    }

    private static boolean equalsRange(String s, int start, int end, String target) {
        int tlen = target.length();
        return (end - start == tlen) && s.regionMatches(start, target, 0, tlen);
    }

    private static boolean equalsIgnoreCaseRange(String s, int start, int end, String target) {
        int tlen = target.length();
        return (end - start == tlen) && s.regionMatches(true, start, target, 0, tlen);
    }

    private record BracketMeta(int declaredCount, char delimiter, boolean isV2, LocalDate baseDate) {}
    private record SchemaParseOutcome(Schema schema, int nextPos) {}
    private record BlockParseOutcome(DataBlock block, int nextPos, int nextQuote, int nextSlash) {}
}
