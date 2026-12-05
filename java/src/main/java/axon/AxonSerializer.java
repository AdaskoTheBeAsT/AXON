package axon;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.time.ZonedDateTime;
import java.util.ArrayList;
import java.util.Date;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;

/**
 * High-performance AXON v1 and v2.0 (CompactLlm) text serializer, wire-compatible with
 * C#, Rust, TypeScript, and C++ AXON implementations.
 */
public class AxonSerializer {

    private static final int MIN_ROWS_FOR_DEFAULTS = 3;
    private static final int MIN_ROWS_FOR_DELTA = 3;
    private static final int MIN_ROWS_FOR_DICTIONARY = 4;
    private static final int MAX_DICTIONARY_ENTRIES = 16;
    private static final long MAX_TIMESTAMP_DELTA_SECS = 10_000_000L;
    private static final long SECONDS_PER_DAY = 86_400L;

    private static final String[] DIGITS_2 = new String[100];
    private static final String[] DIGITS_3 = new String[1000];

    static {
        for (int i = 0; i < 100; i++) {
            DIGITS_2[i] = (i < 10 ? "0" : "") + i;
        }
        for (int i = 0; i < 1000; i++) {
            DIGITS_3[i] = (i < 10 ? "00" : i < 100 ? "0" : "") + i;
        }
    }

    /**
     * Serializes rows to AXON v1 compact format using the schema's delimiter.
     */
    public static String serialize(Schema schema, List<Map<String, Object>> rows) {
        return serialize(schema, rows, schema.delimiter());
    }

    /**
     * Serializes rows to AXON v1 compact format using an explicit delimiter ({@code |}, {@code ,}, {@code \t}, {@code ;}).
     */
    public static String serialize(Schema schema, List<Map<String, Object>> rows, char delimiter) {
        Objects.requireNonNull(schema, "schema");
        Objects.requireNonNull(rows, "rows");

        List<FieldDefinition> fieldList = schema.fields();
        int colCount = fieldList.size();
        int rowCount = rows.size();
        FieldDefinition[] fields = fieldList.toArray(new FieldDefinition[0]);
        String[] fieldNames = new String[colCount];
        AxonType[] fieldTypes = new AxonType[colCount];
        for (int c = 0; c < colCount; c++) {
            fieldNames[c] = fields[c].name();
            fieldTypes[c] = fields[c].type();
        }

        StringBuilder sb = new StringBuilder(Math.max(128, rowCount * Math.max(1, colCount) * 14 + 64));

        // Header: `Name[N](col1:I,col2:S) or `Name[N,](...) for non-pipe delimiter
        sb.append('`').append(schema.name()).append('[').append(rowCount);
        if (delimiter != '|') {
            sb.append(delimiter);
        }
        sb.append("](");
        for (int c = 0; c < colCount; c++) {
            if (c > 0) sb.append(',');
            FieldDefinition f = fields[c];
            sb.append(f.name()).append(':').append(f.type().getCode());
            if (f.isNullable()) sb.append('?');
        }
        sb.append(")\n");

        boolean isOnlyCol = colCount == 1;
        for (int r = 0; r < rowCount; r++) {
            Map<String, Object> row = rows.get(r);
            if (row == null) {
                for (int c = 0; c < colCount; c++) {
                    if (c > 0) sb.append(delimiter);
                    sb.append('_');
                }
                sb.append('\n');
                continue;
            }
            for (int c = 0; c < colCount; c++) {
                if (c > 0) sb.append(delimiter);
                Object val = row.get(fieldNames[c]);
                if (val == null) {
                    sb.append('_');
                    continue;
                }
                appendV1Value(sb, val, fieldTypes[c], delimiter, c == 0, isOnlyCol);
            }
            sb.append('\n');
        }
        sb.append('~');
        return sb.toString();
    }

    /**
     * Serializes rows to AXON v2.0 CompactLlm format (comma-delimited, with auto {@code @yyMMdd}
     * base date, {@code I+} integer deltas, {@code T+} timestamp deltas, inline {@code [dict]}
     * dictionaries, {@code =default} column defaults, {@code ^} repeat markers, omitted {@code :S},
     * and trailing default omission).
     */
    public static String serializeCompactLlm(Schema schema, List<Map<String, Object>> rows) {
        return serializeCompactLlm(schema, rows, ',');
    }

    /**
     * Serializes rows to AXON v2.0 CompactLlm format with an explicit delimiter.
     */
    public static String serializeCompactLlm(Schema schema, List<Map<String, Object>> rows, char delimiter) {
        Objects.requireNonNull(schema, "schema");
        Objects.requireNonNull(rows, "rows");

        List<FieldDefinition> fieldList = schema.fields();
        int colCount = fieldList.size();
        int rowCount = rows.size();
        FieldDefinition[] fields = fieldList.toArray(new FieldDefinition[0]);

        StringBuilder sb = new StringBuilder(Math.max(128, rowCount * Math.max(1, colCount) * 8 + 96));

        if (rowCount == 0 || colCount == 0) {
            sb.append('`').append(schema.name()).append('[').append(rowCount).append(delimiter).append("v2](");
            for (int c = 0; c < colCount; c++) {
                if (c > 0) sb.append(',');
                FieldDefinition f = fields[c];
                sb.append(f.name());
                if (f.type() != AxonType.STRING) {
                    sb.append(':').append(f.type().getCode());
                }
                if (f.isNullable()) sb.append('?');
            }
            sb.append(")\n~");
            return sb.toString();
        }

        // Materialize column-major arrays for fast analysis & encoding (avoids repeated Map.get lookups)
        Object[][] cols = new Object[colCount][rowCount];
        boolean[] colHasNulls = new boolean[colCount];
        for (int c = 0; c < colCount; c++) {
            String key = fields[c].name();
            Object[] col = cols[c];
            boolean hasNull = false;
            for (int r = 0; r < rowCount; r++) {
                Map<String, Object> row = rows.get(r);
                Object v = (row != null) ? row.get(key) : null;
                col[r] = v;
                if (v == null) hasNull = true;
            }
            colHasNulls[c] = hasNull;
        }

        // 1. Find minimum UTC base date across all TIMESTAMP columns
        LocalDate baseDate = findMultiColumnBaseDate(fields, cols, rowCount);
        long baseEpochSec = (baseDate != null) ? baseDate.toEpochDay() * SECONDS_PER_DAY : Long.MIN_VALUE;

        // 2. Analyze each column
        ColumnPlan[] plans = new ColumnPlan[colCount];
        for (int c = 0; c < colCount; c++) {
            plans[c] = analyzeColumn(fields[c], cols[c], rowCount, colCount, baseDate, baseEpochSec);
        }

        // 3. Emit v2 header: `Name[N,v2@yyMMdd](...)
        sb.append('`').append(schema.name()).append('[').append(rowCount).append(delimiter).append("v2");
        if (baseDate != null) {
            sb.append('@');
            appendBaseDate6(sb, baseDate);
        }
        sb.append("](");
        for (int c = 0; c < colCount; c++) {
            if (c > 0) sb.append(',');
            ColumnPlan plan = plans[c];
            FieldDefinition f = plan.field;
            sb.append(f.name());
            if (f.type() != AxonType.STRING) {
                sb.append(':').append(f.type().getCode());
                if (plan.isDelta) sb.append('+');
            }
            if (f.isNullable() || colHasNulls[c]) {
                sb.append('?');
            }
            if (plan.dictionary != null) {
                sb.append('[');
                for (int i = 0; i < plan.dictionary.size(); i++) {
                    if (i > 0) sb.append(',');
                    appendHeaderEscaped(sb, plan.dictionary.get(i));
                }
                sb.append(']');
            }
            if (plan.hasDefault) {
                sb.append('=');
                if (plan.defaultRaw == null) {
                    sb.append('_');
                } else {
                    appendHeaderEscaped(sb, plan.defaultRaw);
                }
            }
        }
        sb.append(")\n");

        // 4. Emit v2 rows
        long[] prevInt = new long[colCount];
        boolean[] hasPrevInt = new boolean[colCount];
        long[] prevTsSec = new long[colCount];
        boolean[] hasPrevTs = new boolean[colCount];
        long[] prevTsDelta = new long[colCount];
        boolean[] hasPrevTsDelta = new boolean[colCount];

        int[] cellStarts = new int[colCount];
        int[] cellLens = new int[colCount];
        StringBuilder rowScratch = new StringBuilder(128);
        boolean isOnlyCol = colCount == 1;

        for (int r = 0; r < rowCount; r++) {
            rowScratch.setLength(0);
            int lastNonEmpty = -1;

            for (int c = 0; c < colCount; c++) {
                cellStarts[c] = rowScratch.length();
                ColumnPlan plan = plans[c];
                Object cell = cols[c][r];

                if (plan.isDelta && plan.field.type() == AxonType.INTEGER) {
                    encodeDeltaInt(rowScratch, cell, isOnlyCol, c, prevInt, hasPrevInt);
                } else if (plan.isDelta && plan.field.type() == AxonType.TIMESTAMP) {
                    encodeDeltaTs(rowScratch, cell, isOnlyCol, baseEpochSec,
                            c, prevTsSec, hasPrevTs, prevTsDelta, hasPrevTsDelta);
                } else if (plan.dictLookup != null) {
                    encodeDictCell(rowScratch, r, cell, cols[c], plan);
                } else {
                    encodeGeneralCell(rowScratch, r, c, colCount, cell, cols[c], plan, baseEpochSec, delimiter);
                }

                cellLens[c] = rowScratch.length() - cellStarts[c];
                if (cellLens[c] > 0) {
                    lastNonEmpty = c;
                }
            }

            int emitCount = lastNonEmpty + 1;
            if (emitCount == 0) {
                if (colCount >= 2) {
                    sb.append(delimiter);
                } else if (plans[0].hasDefault) {
                    if (plans[0].defaultRaw == null) {
                        sb.append('_');
                    } else {
                        appendEscapedString(sb, plans[0].defaultRaw, delimiter, true, true, true);
                    }
                } else {
                    sb.append("\"\"");
                }
                sb.append('\n');
                continue;
            }

            for (int c = 0; c < emitCount; c++) {
                if (c > 0) sb.append(delimiter);
                int clen = cellLens[c];
                if (clen > 0) {
                    int s = cellStarts[c];
                    sb.append(rowScratch, s, s + clen);
                }
            }
            sb.append('\n');
        }

        sb.append('~');
        return sb.toString();
    }

    private static LocalDate findMultiColumnBaseDate(FieldDefinition[] fields, Object[][] cols, int rowCount) {
        long minEpochDay = Long.MAX_VALUE;
        int eligible = 0;
        for (int c = 0; c < fields.length; c++) {
            if (fields[c].type() != AxonType.TIMESTAMP) continue;
            Object[] col = cols[c];
            for (int r = 0; r < rowCount; r++) {
                Instant inst = tryWholeSecondUtcInstant(col[r]);
                if (inst != null) {
                    long epochDay = Math.floorDiv(inst.getEpochSecond(), SECONDS_PER_DAY);
                    LocalDate ld = LocalDate.ofEpochDay(epochDay);
                    int year = ld.getYear();
                    if (year >= 2000 && year <= 2099) {
                        if (epochDay < minEpochDay) minEpochDay = epochDay;
                        eligible++;
                    }
                }
            }
        }
        return eligible > 0 ? LocalDate.ofEpochDay(minEpochDay) : null;
    }

    private static ColumnPlan analyzeColumn(
            FieldDefinition field,
            Object[] col,
            int rowCount,
            int colCount,
            LocalDate baseDate,
            long baseEpochSec) {
        ColumnPlan plan = new ColumnPlan(field);

        if (field.type() == AxonType.TIMESTAMP && baseDate != null && rowCount >= MIN_ROWS_FOR_DELTA) {
            evaluateTimestampDelta(plan, col, rowCount, colCount, baseEpochSec);
        }

        if (field.type() == AxonType.INTEGER && rowCount >= MIN_ROWS_FOR_DELTA) {
            evaluateIntegerDelta(plan, col, rowCount);
        }

        if (field.type() == AxonType.STRING && rowCount >= MIN_ROWS_FOR_DICTIONARY) {
            evaluateStringDictionary(plan, col, rowCount);
        }

        if (!plan.isDelta && plan.dictionary == null && rowCount >= MIN_ROWS_FOR_DEFAULTS) {
            evaluateColumnDefault(plan, col, rowCount, baseEpochSec);
        }

        return plan;
    }

    private static void evaluateIntegerDelta(ColumnPlan plan, Object[] col, int rowCount) {
        int rawBytes = 0;
        int deltaBytes = 0;
        long prev = 0L;
        boolean hasPrev = false;
        int nonNull = 0;

        for (int r = 0; r < rowCount; r++) {
            Object v = col[r];
            if (v == null) {
                rawBytes += 1;
                deltaBytes += 1;
                continue;
            }
            long cur = toLong(v);
            int curDigits = countLongDigits(cur);
            rawBytes += curDigits;
            nonNull++;
            if (!hasPrev) {
                deltaBytes += curDigits;
                prev = cur;
                hasPrev = true;
            } else {
                long delta = cur - prev;
                prev = cur;
                deltaBytes += (delta == 1L) ? 0 : countLongDigits(delta);
            }
        }

        if (nonNull >= MIN_ROWS_FOR_DELTA && deltaBytes + 2 < rawBytes) {
            plan.isDelta = true;
        }
    }

    private static void evaluateTimestampDelta(
            ColumnPlan plan, Object[] col, int rowCount, int colCount, long baseEpochSec) {
        int baseBytes = 0;
        int deltaBytes = 0;
        long prevSec = 0L;
        boolean hasPrev = false;
        long prevDelta = 0L;
        boolean hasPrevDelta = false;
        int deltaHits = 0;

        for (int r = 0; r < rowCount; r++) {
            Object v = col[r];
            if (v == null) {
                baseBytes += 1;
                deltaBytes += 1;
                continue;
            }
            Instant inst = tryWholeSecondUtcInstant(v);
            if (inst == null) {
                int len = formatTemporalIso(v).length();
                baseBytes += len;
                deltaBytes += len;
                continue;
            }
            long sec = inst.getEpochSecond();
            int relLen = measureRelativeDateLen(sec, baseEpochSec);
            baseBytes += relLen;
            if (!hasPrev) {
                deltaBytes += relLen;
                prevSec = sec;
                hasPrev = true;
            } else {
                long dsecs = sec - prevSec;
                prevSec = sec;
                if (Math.abs(dsecs) < MAX_TIMESTAMP_DELTA_SECS) {
                    boolean repeated = hasPrevDelta && dsecs == prevDelta && colCount > 1;
                    prevDelta = dsecs;
                    hasPrevDelta = true;
                    deltaHits++;
                    deltaBytes += repeated ? 0 : countLongDigits(dsecs);
                } else {
                    hasPrevDelta = false;
                    deltaBytes += relLen + 2;
                }
            }
        }

        if (deltaHits >= MIN_ROWS_FOR_DELTA - 1 && deltaBytes + 3 < baseBytes) {
            plan.isDelta = true;
        }
    }

    private static void evaluateStringDictionary(ColumnPlan plan, Object[] col, int rowCount) {
        Map<String, Integer> counts = HashMap.newHashMap(MAX_DICTIONARY_ENTRIES + 1);
        int nullCount = 0;
        int rawNonNullBytes = 0;

        for (int r = 0; r < rowCount; r++) {
            Object v = col[r];
            if (v == null) {
                nullCount++;
                continue;
            }
            String s = v.toString();
            rawNonNullBytes += s.length();
            Integer existing = counts.get(s);
            if (existing != null) {
                counts.put(s, existing + 1);
            } else {
                if (counts.size() >= MAX_DICTIONARY_ENTRIES) {
                    return;
                }
                counts.put(s, 1);
            }
        }

        if (counts.size() < 2) {
            return;
        }

        List<Map.Entry<String, Integer>> ordered = new ArrayList<>(counts.entrySet());
        ordered.sort((a, b) -> Integer.compare(b.getValue(), a.getValue()));

        int headerCost = 2; // '[' and ']'
        int dictCellCost = 0;
        for (int i = 0; i < ordered.size(); i++) {
            if (i > 0) headerCost++;
            Map.Entry<String, Integer> e = ordered.get(i);
            headerCost += measureHeaderValueLen(e.getKey());
            dictCellCost += e.getValue() * (i < 10 ? 1 : 2);
        }

        boolean defaultNull = nullCount >= MIN_ROWS_FOR_DEFAULTS && nullCount * 2 >= rowCount;
        int topCount = ordered.getFirst().getValue();
        boolean defaultZero = !defaultNull && topCount >= MIN_ROWS_FOR_DEFAULTS && topCount * 2 >= rowCount;
        if (defaultZero) {
            dictCellCost -= topCount;
            headerCost += 2; // "=0"
        } else if (defaultNull) {
            headerCost += 2; // "=_"
        }

        int topLen = ordered.getFirst().getKey().length();
        int bestPlainSaved = 0;
        if (topCount * 2 >= rowCount) {
            bestPlainSaved = Math.max(0, topCount * topLen - (measureHeaderValueLen(ordered.getFirst().getKey()) + 1));
        }
        int plainNetCost = Math.max(0, rawNonNullBytes - bestPlainSaved);
        int dictNetCost = Math.max(0, (headerCost + dictCellCost) - (defaultNull ? nullCount : 0));

        if (dictNetCost + 4 < plainNetCost) {
            List<String> dict = new ArrayList<>(ordered.size());
            Map<String, Integer> lookup = HashMap.newHashMap(ordered.size());
            for (int i = 0; i < ordered.size(); i++) {
                String val = ordered.get(i).getKey();
                dict.add(val);
                lookup.put(val, i);
            }
            plan.dictionary = dict;
            plan.dictLookup = lookup;
            if (defaultNull) {
                plan.hasDefault = true;
                plan.defaultRaw = null;
            } else if (defaultZero) {
                plan.hasDefault = true;
                plan.defaultRaw = "0";
                plan.defaultDictIndex = 0;
            }
        }
    }

    private static void evaluateColumnDefault(ColumnPlan plan, Object[] col, int rowCount, long baseEpochSec) {
        // Boyer-Moore majority vote over canonical formatted values
        AxonType type = plan.field.type();
        int nullCount = 0;
        String cand = null;
        int votes = 0;
        String lastNonNull = null;

        for (int r = 0; r < rowCount; r++) {
            Object v = col[r];
            if (v == null) {
                nullCount++;
                continue;
            }
            String s = formatCompactCandidate(v, type, baseEpochSec);
            lastNonNull = s;
            if (votes == 0) {
                cand = s;
                votes = 1;
            } else if (cand.equals(s)) {
                votes++;
            } else {
                votes--;
            }
        }

        boolean bestIsNull = false;
        int bestCount = 0;
        String bestVal = null;

        if (nullCount * 2 >= rowCount && nullCount >= MIN_ROWS_FOR_DEFAULTS) {
            bestIsNull = true;
            bestCount = nullCount;
        }

        String[] candidates = (lastNonNull != null && !lastNonNull.equals(cand))
                ? new String[]{cand, lastNonNull}
                : new String[]{cand};

        for (String cStr : candidates) {
            if (cStr == null || cStr.isEmpty()) continue;
            int cnt = 0;
            for (int r = 0; r < rowCount; r++) {
                Object v = col[r];
                if (v != null && cStr.equals(formatCompactCandidate(v, type, baseEpochSec))) {
                    cnt++;
                }
            }
            if (cnt > bestCount) {
                bestCount = cnt;
                bestIsNull = false;
                bestVal = cStr;
            }
        }

        if (bestCount * 2 < rowCount || bestCount < MIN_ROWS_FOR_DEFAULTS) {
            return;
        }

        if (bestIsNull) {
            if (bestCount > 2) {
                plan.hasDefault = true;
                plan.defaultRaw = null;
            }
            return;
        }

        if (bestVal != null && !bestVal.isEmpty()) {
            int headerLen = 1 + measureHeaderValueLen(bestVal);
            if (bestCount * bestVal.length() > headerLen) {
                plan.hasDefault = true;
                plan.defaultRaw = bestVal;
            }
        }
    }

    private static void encodeDeltaInt(
            StringBuilder dst,
            Object cell,
            boolean isOnlyCol,
            int c,
            long[] prevInt,
            boolean[] hasPrevInt) {
        if (cell == null) {
            dst.append('_');
            return;
        }
        long cur = toLong(cell);
        if (!hasPrevInt[c]) {
            dst.append(cur);
            prevInt[c] = cur;
            hasPrevInt[c] = true;
            return;
        }
        long delta = cur - prevInt[c];
        prevInt[c] = cur;
        if (delta != 1L || isOnlyCol) {
            dst.append(delta);
        }
    }

    private static void encodeDeltaTs(
            StringBuilder dst,
            Object cell,
            boolean isOnlyCol,
            long baseEpochSec,
            int c,
            long[] prevTsSec,
            boolean[] hasPrevTs,
            long[] prevTsDelta,
            boolean[] hasPrevTsDelta) {
        if (cell == null) {
            dst.append('_');
            return;
        }
        Instant inst = tryWholeSecondUtcInstant(cell);
        if (inst == null) {
            dst.append(formatTemporalIso(cell));
            hasPrevTsDelta[c] = false;
            return;
        }
        long sec = inst.getEpochSecond();
        if (!hasPrevTs[c]) {
            appendRelativeDate(dst, sec, baseEpochSec, false);
            prevTsSec[c] = sec;
            hasPrevTs[c] = true;
            hasPrevTsDelta[c] = false;
            return;
        }
        long dsecs = sec - prevTsSec[c];
        prevTsSec[c] = sec;
        if (Math.abs(dsecs) < MAX_TIMESTAMP_DELTA_SECS) {
            if (hasPrevTsDelta[c] && dsecs == prevTsDelta[c] && !isOnlyCol) {
                return;
            }
            dst.append(dsecs);
            prevTsDelta[c] = dsecs;
            hasPrevTsDelta[c] = true;
            return;
        }
        hasPrevTsDelta[c] = false;
        appendRelativeDate(dst, sec, baseEpochSec, true);
    }

    private static void encodeDictCell(
            StringBuilder dst, int r, Object cell, Object[] col, ColumnPlan plan) {
        if (cell == null) {
            if (!(plan.hasDefault && plan.defaultRaw == null)) {
                dst.append('_');
            }
            return;
        }
        String s = cell.toString();
        Integer dictIdx = plan.dictLookup.get(s);
        if (dictIdx == null) {
            dst.append(s);
            return;
        }
        if (plan.hasDefault && plan.defaultDictIndex == dictIdx) {
            return;
        }
        if (r > 0 && dictIdx >= 10 && Objects.equals(col[r - 1], cell)) {
            dst.append('^');
            return;
        }
        dst.append(dictIdx.intValue());
    }

    private static void encodeGeneralCell(
            StringBuilder dst,
            int r,
            int c,
            int colCount,
            Object cell,
            Object[] col,
            ColumnPlan plan,
            long baseEpochSec,
            char delimiter) {
        if (cell == null) {
            if (!(plan.hasDefault && plan.defaultRaw == null)) {
                dst.append('_');
            }
            return;
        }

        AxonType type = plan.field.type();
        String logical = formatCompactCandidate(cell, type, baseEpochSec);

        if (plan.hasDefault && plan.defaultRaw != null && plan.defaultRaw.equals(logical)) {
            return;
        }

        int wireStart = dst.length();
        if (type == AxonType.STRING) {
            appendEscapedString(dst, logical, delimiter, c == 0, colCount == 1, plan.hasDefault);
        } else {
            dst.append(logical);
        }

        int wireLen = dst.length() - wireStart;
        if (r > 0 && wireLen > 1 && Objects.equals(col[r - 1], cell)) {
            dst.setLength(wireStart);
            dst.append('^');
        }
    }

    private static String formatCompactCandidate(Object val, AxonType type, long baseEpochSec) {
        return switch (type) {
            case STRING -> val.toString();
            case INTEGER -> Long.toString(toLong(val));
            case FLOAT -> trimLeadingZero(formatDouble(val));
            case DECIMAL -> trimLeadingZero(formatDecimal(val));
            case BOOLEAN -> toBoolean(val) ? "1" : "0";
            case TIMESTAMP -> {
                if (baseEpochSec != Long.MIN_VALUE) {
                    Instant inst = tryWholeSecondUtcInstant(val);
                    if (inst != null) {
                        StringBuilder tmp = new StringBuilder(16);
                        appendRelativeDate(tmp, inst.getEpochSecond(), baseEpochSec, false);
                        yield tmp.toString();
                    }
                }
                yield formatTemporalIso(val);
            }
        };
    }

    private static void appendV1Value(
            StringBuilder sb, Object val, AxonType type, char delimiter, boolean isFirstCol, boolean isOnlyCol) {
        switch (type) {
            case STRING -> appendEscapedString(sb, val.toString(), delimiter, isFirstCol, isOnlyCol, false);
            case INTEGER -> sb.append(toLong(val));
            case FLOAT -> sb.append(formatDouble(val));
            case DECIMAL -> sb.append(formatDecimal(val));
            case BOOLEAN -> sb.append(toBoolean(val) ? '1' : '0');
            case TIMESTAMP -> appendTemporalIso(sb, val);
        }
    }

    private static void appendEscapedString(
            StringBuilder sb, String s, char delimiter, boolean isFirstCol, boolean isOnlyCol, boolean hasDefault) {
        int len = s.length();
        if (len == 0) {
            if (isOnlyCol || hasDefault) {
                sb.append("\"\"");
            }
            return;
        }

        boolean needsQuote = false;
        char first = s.charAt(0);
        char last = s.charAt(len - 1);
        if (first <= ' ' || last <= ' ') {
            needsQuote = true;
        } else if (len == 1 && (first == '_' || first == '^')) {
            needsQuote = true;
        } else if (isFirstCol && (first == '`' || first == '~' || first == '@')) {
            needsQuote = true;
        } else {
            for (int i = 0; i < len; i++) {
                char ch = s.charAt(i);
                if (ch == delimiter || ch == '"' || ch == '\\' || ch == '\n' || ch == '\r' || ch == '\t') {
                    needsQuote = true;
                    break;
                }
            }
        }

        if (!needsQuote) {
            sb.append(s);
            return;
        }

        sb.append('"');
        for (int i = 0; i < len; i++) {
            char ch = s.charAt(i);
            switch (ch) {
                case '\\' -> sb.append("\\\\");
                case '"' -> sb.append("\\\"");
                case '\n' -> sb.append("\\n");
                case '\r' -> sb.append("\\r");
                case '\t' -> sb.append("\\t");
                default -> sb.append(ch);
            }
        }
        sb.append('"');
    }

    private static boolean needsHeaderQuoting(String s) {
        int len = s.length();
        if (len == 0) return true;
        if (len == 1 && (s.charAt(0) == '_' || s.charAt(0) == '^')) return true;
        if (s.charAt(0) <= ' ' || s.charAt(len - 1) <= ' ') return true;
        for (int i = 0; i < len; i++) {
            char c = s.charAt(i);
            if (c == ',' || c == ']' || c == ')' || c == '}' || c == '[' || c == '('
                    || c == '=' || c == '"' || c == '\\' || c == '\n' || c == '\r' || c == '\t') {
                return true;
            }
        }
        return false;
    }

    private static int measureHeaderValueLen(String s) {
        if (!needsHeaderQuoting(s)) return s.length();
        int len = 2;
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            len += (c == '\\' || c == '"' || c == '\n' || c == '\r' || c == '\t') ? 2 : 1;
        }
        return len;
    }

    private static void appendHeaderEscaped(StringBuilder sb, String s) {
        if (!needsHeaderQuoting(s)) {
            sb.append(s);
            return;
        }
        sb.append('"');
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            switch (c) {
                case '\\' -> sb.append("\\\\");
                case '"' -> sb.append("\\\"");
                case '\n' -> sb.append("\\n");
                case '\r' -> sb.append("\\r");
                case '\t' -> sb.append("\\t");
                default -> sb.append(c);
            }
        }
        sb.append('"');
    }

    private static void appendBaseDate6(StringBuilder sb, LocalDate d) {
        sb.append(DIGITS_2[d.getYear() % 100])
                .append(DIGITS_2[d.getMonthValue()])
                .append(DIGITS_2[d.getDayOfMonth()]);
    }

    private static void appendRelativeDate(StringBuilder sb, long epochSec, long baseEpochSec, boolean forcePlus) {
        long diff = epochSec - baseEpochSec;
        long days = Math.floorDiv(diff, SECONDS_PER_DAY);
        long secs = diff - days * SECONDS_PER_DAY;
        sb.append(days);
        if (secs != 0L || forcePlus) {
            sb.append('+').append(secs);
        }
    }

    private static int measureRelativeDateLen(long epochSec, long baseEpochSec) {
        long diff = epochSec - baseEpochSec;
        long days = Math.floorDiv(diff, SECONDS_PER_DAY);
        long secs = diff - days * SECONDS_PER_DAY;
        int dlen = countLongDigits(days);
        return (secs == 0L) ? dlen : dlen + 1 + countLongDigits(secs);
    }

    static Instant tryWholeSecondUtcInstant(Object val) {
        if (val == null) return null;
        Instant inst = null;
        if (val instanceof Instant i) {
            inst = i;
        } else if (val instanceof OffsetDateTime odt && odt.getOffset().equals(ZoneOffset.UTC)) {
            inst = odt.toInstant();
        } else if (val instanceof ZonedDateTime zdt && zdt.getOffset().equals(ZoneOffset.UTC)) {
            inst = zdt.toInstant();
        } else if (val instanceof Date d) {
            inst = d.toInstant();
        }
        if (inst != null && inst.getNano() == 0) {
            return inst;
        }
        return null;
    }

    static void appendTemporalIso(StringBuilder sb, Object val) {
        if (val instanceof Instant inst) {
            appendInstantIso(sb, inst);
        } else if (val instanceof OffsetDateTime odt) {
            sb.append(odt);
        } else if (val instanceof ZonedDateTime zdt) {
            sb.append(zdt.toOffsetDateTime());
        } else if (val instanceof LocalDateTime ldt) {
            appendLocalDateTimeIso(sb, ldt);
        } else if (val instanceof LocalDate ld) {
            sb.append(ld);
        } else if (val instanceof Date d) {
            appendInstantIso(sb, d.toInstant());
        } else {
            sb.append(val);
        }
    }

    static String formatTemporalIso(Object val) {
        StringBuilder sb = new StringBuilder(30);
        appendTemporalIso(sb, val);
        return sb.toString();
    }

    private static void appendInstantIso(StringBuilder sb, Instant inst) {
        LocalDateTime ldt = LocalDateTime.ofEpochSecond(inst.getEpochSecond(), inst.getNano(), ZoneOffset.UTC);
        appendLocalDateTimeIso(sb, ldt);
        sb.append('Z');
    }

    private static void appendLocalDateTimeIso(StringBuilder sb, LocalDateTime ldt) {
        int y = ldt.getYear();
        if (y >= 0 && y <= 9999) {
            sb.append(DIGITS_2[y / 100]).append(DIGITS_2[y % 100]);
        } else {
            sb.append(y);
        }
        sb.append('-')
                .append(DIGITS_2[ldt.getMonthValue()])
                .append('-')
                .append(DIGITS_2[ldt.getDayOfMonth()])
                .append('T')
                .append(DIGITS_2[ldt.getHour()])
                .append(':')
                .append(DIGITS_2[ldt.getMinute()])
                .append(':')
                .append(DIGITS_2[ldt.getSecond()]);
        int nano = ldt.getNano();
        if (nano != 0) {
            if (nano % 1_000_000 == 0) {
                sb.append('.').append(DIGITS_3[nano / 1_000_000]);
            } else {
                sb.append('.');
                String ns = String.format("%09d", nano);
                int end = ns.length();
                while (end > 0 && ns.charAt(end - 1) == '0') end--;
                sb.append(ns, 0, end);
            }
        }
    }

    private static String trimLeadingZero(String s) {
        if (s.length() > 2 && s.charAt(0) == '0' && s.charAt(1) == '.') {
            return s.substring(1);
        }
        if (s.length() > 3 && s.charAt(0) == '-' && s.charAt(1) == '0' && s.charAt(2) == '.') {
            return "-" + s.substring(2);
        }
        return s;
    }

    private static String formatDouble(Object val) {
        if (val instanceof Double d) {
            return Double.toString(d);
        }
        if (val instanceof Float f) {
            return Float.toString(f);
        }
        if (val instanceof Number n) {
            return Double.toString(n.doubleValue());
        }
        return val.toString();
    }

    private static String formatDecimal(Object val) {
        if (val instanceof BigDecimal bd) {
            return bd.toPlainString();
        }
        if (val instanceof Number n) {
            return BigDecimal.valueOf(n.doubleValue()).toPlainString();
        }
        return val.toString();
    }

    private static long toLong(Object val) {
        if (val instanceof Number n) {
            return n.longValue();
        }
        return Long.parseLong(val.toString());
    }

    private static boolean toBoolean(Object val) {
        if (val instanceof Boolean b) {
            return b;
        }
        if (val instanceof Number n) {
            return n.intValue() != 0;
        }
        String s = val.toString();
        return s.equals("1") || s.equalsIgnoreCase("true");
    }

    private static int countLongDigits(long v) {
        if (v == 0L) return 1;
        int count = 0;
        if (v < 0L) {
            count = 1;
            if (v == Long.MIN_VALUE) return 20;
            v = -v;
        }
        while (v > 0L) {
            v /= 10L;
            count++;
        }
        return count;
    }

    private static final class ColumnPlan {
        final FieldDefinition field;
        boolean isDelta;
        boolean hasDefault;
        String defaultRaw;
        int defaultDictIndex = -1;
        List<String> dictionary;
        Map<String, Integer> dictLookup;

        ColumnPlan(FieldDefinition field) {
            this.field = field;
        }
    }
}
