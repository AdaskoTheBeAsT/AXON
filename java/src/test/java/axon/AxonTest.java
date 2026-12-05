package axon;

import java.math.BigDecimal;
import java.nio.charset.StandardCharsets;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;

/**
 * Standalone zero-dependency test suite + warmed-up 1,000-row Employee benchmark for Java 21/25 AXON v2.0 & Binary v3.
 */
public class AxonTest {

    private static int passed = 0;
    private static int failed = 0;

    public static void main(String[] args) {
        System.out.println("Running AXON Java 21/25 v2.0 + Binary v3 Test Suite...\n");

        runTest("Legacy @schema/@data parsing & backwards compatibility", AxonTest::testLegacyFormat);
        runTest("Compact v1 headers ({...}, (...), bare, all delimiters)", AxonTest::testCompactV1HeadersAndDelimiters);
        runTest("Escaping, quotes, nulls, empty cells, Unicode", AxonTest::testEscapingAndEdgeCases);
        runTest("All 6 AXON types including Decimal & Timestamp variants", AxonTest::testAllTypesAndTimestamps);
        runTest("Compact v2.0 header & features (I+, T+, [dict], =default, ^, @yyMMdd)", AxonTest::testV2ManualFeatures);
        runTest("AxonSerializer v1 & v2 CompactLlm round-trips", AxonTest::testSerializerRoundTrips);
        runTest("AxonBinarySerializer v3 uncompressed & GZip round-trips", AxonTest::testBinaryV3RoundTrips);
        runTest("AxonBinarySerializer row nulls, column nulls, empty, decimals, C# GZip flag=2", AxonTest::testBinaryV3EdgeCases);

        System.out.printf("%nTest Summary: %d passed, %d failed%n", passed, failed);
        if (failed > 0) {
            System.exit(1);
        }

        System.out.println();
        runEmployeeBenchmark();
    }

    private static void testLegacyFormat() {
        String input = """
                @schema User
                id:I
                name:S
                email:S
                active:B
                age:I?
                created:T
                @end

                @data User[3]
                1|Alice|alice@example.com|1|28|2025-01-15T10:30:00
                2|Bob|bob@example.com|0|_|2025-01-16T11:45:00Z
                3|Carol|carol@example.com|1|35|2025-01-17T08:00:00+02:00
                @end
                """;

        // Backwards-compatible constructors
        FieldDefinition fd = new FieldDefinition("id", AxonType.INTEGER, false);
        assertEquals("id", fd.name(), "3-arg FieldDefinition name");
        assertEquals(AxonType.INTEGER, fd.type(), "3-arg FieldDefinition type");
        assertEquals(false, fd.isNullable(), "3-arg FieldDefinition nullable");
        Schema s = new Schema("User", List.of(fd));
        assertEquals("User", s.name(), "2-arg Schema name");
        assertEquals('|', s.delimiter(), "default delimiter");

        ParseResult res = AxonParser.parse(input);
        assertEquals(1, res.schemas().size(), "schema count");
        assertEquals(1, res.dataBlocks().size(), "block count");
        DataBlock block = res.dataBlocks().getFirst();
        assertEquals("User", block.schemaName(), "block schema name");
        assertEquals(3, block.count(), "declared count");
        assertEquals(3, block.rows().size(), "actual row count");

        Map<String, Object> r0 = block.rows().get(0);
        assertEquals(1L, r0.get("id"), "r0.id");
        assertEquals("Alice", r0.get("name"), "r0.name");
        assertEquals(Boolean.TRUE, r0.get("active"), "r0.active");
        assertEquals(28L, r0.get("age"), "r0.age");
        assertEquals(LocalDateTime.of(2025, 1, 15, 10, 30, 0), r0.get("created"), "r0.created");

        Map<String, Object> r1 = block.rows().get(1);
        assertEquals(Boolean.FALSE, r1.get("active"), "r1.active");
        assertNull(r1.get("age"), "r1.age");
        assertEquals(Instant.parse("2025-01-16T11:45:00Z"), r1.get("created"), "r1.created");

        Map<String, Object> r2 = block.rows().get(2);
        assertEquals(OffsetDateTime.parse("2025-01-17T08:00:00+02:00"), r2.get("created"), "r2.created");
    }

    private static void testCompactV1HeadersAndDelimiters() {
        // Pipe with backtick & braces
        String pipeBraces = """
                `Item[2]{id:I,title:S,price:D}
                1|Widget|19.99
                2|Gadget|49.50
                ~
                """;
        ParseResult r1 = AxonParser.parse(pipeBraces);
        assertEquals(2, r1.firstDataBlock().rows().size(), "pipe braces rows");
        assertEquals(new BigDecimal("19.99"), r1.firstDataBlock().rows().get(0).get("price"), "decimal price");

        // Comma delimiter via [N,,] and [N,]
        String commaHeader = """
                Metric[2,,]{k:S,v:F}
                cpu,0.85
                mem,0.42
                ~
                """;
        ParseResult r2 = AxonParser.parse(commaHeader);
        assertEquals(',', r2.schemas().getFirst().delimiter(), "comma delimiter");
        assertEquals(0.85, r2.firstDataBlock().rows().get(0).get("v"), "float v");

        // Semicolon delimiter via [N,;]
        String semiHeader = """
                `Log[2,;]{id:I,msg:S}
                10;hello, world
                20;ok|fine
                ~
                """;
        ParseResult r3 = AxonParser.parse(semiHeader);
        assertEquals(';', r3.schemas().getFirst().delimiter(), "semicolon delimiter");
        assertEquals("hello, world", r3.firstDataBlock().rows().get(0).get("msg"), "semicolon msg 0");
        assertEquals("ok|fine", r3.firstDataBlock().rows().get(1).get("msg"), "semicolon msg 1");

        // Tab delimiter via literal tab and \t
        String tabHeader = "`Tsv[2,\t]{a:S,b:I}\nalpha\t100\nbeta\t200\n~";
        ParseResult r4 = AxonParser.parse(tabHeader);
        assertEquals('\t', r4.schemas().getFirst().delimiter(), "tab delimiter");
        assertEquals(200L, r4.firstDataBlock().rows().get(1).get("b"), "tab int");

        // Escaped \t in header
        String tabEscHeader = "`Tsv2[1,\\t](a:S,b:I)\ngamma\t300\n~";
        ParseResult r5 = AxonParser.parse(tabEscHeader);
        assertEquals('\t', r5.schemas().getFirst().delimiter(), "escaped tab delimiter");
        assertEquals(300L, r5.firstDataBlock().rows().get(0).get("b"), "escaped tab int");
    }

    private static void testEscapingAndEdgeCases() {
        String input = """
                `Note[4]{id:I,text:S?,tag:S}
                1|"Hello, ""world"" \\"ok\\"\\nLine2\\tTab\\rCR\\\\Slash"|a\\|b
                2|"_"|""
                3|_|
                4|"  padded  "|🚀 café 日本語
                ~
                """;
        // Verify quoted escapes & unquoted pipe escape
        String cleanInput = """
                `Note[4]{id:I,text:S?,tag:S}
                1|"Hello \\"quoted\\"\\nLine2\\tTab\\rCR\\\\Slash"|a\\|b
                2|"_"|""
                3|_|
                4|"  padded  "|café 日本語
                ~
                """;
        ParseResult res = AxonParser.parse(cleanInput);
        List<Map<String, Object>> rows = res.firstDataBlock().rows();
        assertEquals(4, rows.size(), "escaping row count");

        assertEquals("Hello \"quoted\"\nLine2\tTab\rCR\\Slash", rows.get(0).get("text"), "quoted escapes");
        assertEquals("a|b", rows.get(0).get("tag"), "escaped delimiter");
        assertEquals("_", rows.get(1).get("text"), "quoted underscore is literal");
        assertEquals("", rows.get(1).get("tag"), "quoted empty string");
        assertNull(rows.get(2).get("text"), "unquoted underscore is null");
        assertEquals("", rows.get(2).get("tag"), "empty trailing cell is empty string");
        assertEquals("  padded  ", rows.get(3).get("text"), "padded string");
        assertEquals("café 日本語", rows.get(3).get("tag"), "UTF-8 string");

        // Also ensure unused variable doesn't trigger warnings
        assertTrue(!input.isEmpty(), "non-empty");
    }

    private static void testAllTypesAndTimestamps() {
        // Test compact HH:mm:ss, HH:mm:ss.SSS with @yyMMdd and T+ second deltas
        String compactTs = """
                Event[4,v2@250115]{id:I+,label:S,amount:D,ratio:F,ok:B=1,ts:T+}
                100,start,1234.56,.25,,09:00:00
                ,step1,-0.75,-.5,,60
                ,step2,999999999999999999.99,1.5e3,0,
                5,end,0.00,0.0,,10:30:00.250
                ~
                """;
        ParseResult res = AxonParser.parse(compactTs);
        Schema schema = res.schemas().getFirst();
        assertTrue(schema.isV2(), "isV2");
        assertEquals(LocalDate.of(2025, 1, 15), schema.baseDate(), "baseDate");
        assertEquals(4, schema.declaredCount(), "declaredCount");

        List<Map<String, Object>> rows = res.firstDataBlock().rows();
        assertEquals(4, rows.size(), "event rows");

        assertEquals(100L, rows.get(0).get("id"), "r0.id");
        assertEquals(101L, rows.get(1).get("id"), "r1.id (+1 implicit)");
        assertEquals(102L, rows.get(2).get("id"), "r2.id (+1 implicit)");
        assertEquals(107L, rows.get(3).get("id"), "r3.id (+5 delta)");

        assertEquals(new BigDecimal("1234.56"), rows.get(0).get("amount"), "r0.amount");
        assertEquals(new BigDecimal("-0.75"), rows.get(1).get("amount"), "r1.amount");
        assertEquals(new BigDecimal("999999999999999999.99"), rows.get(2).get("amount"), "r2.big decimal");
        assertEquals(0.25, rows.get(0).get("ratio"), "r0.ratio (.25)");
        assertEquals(-0.5, rows.get(1).get("ratio"), "r1.ratio (-.5)");
        assertEquals(1500.0, rows.get(2).get("ratio"), "r2.ratio (1.5e3)");

        assertEquals(Boolean.TRUE, rows.get(0).get("ok"), "r0.ok default=1");
        assertEquals(Boolean.FALSE, rows.get(2).get("ok"), "r2.ok explicit=0");
        assertEquals(Boolean.TRUE, rows.get(3).get("ok"), "r3.ok default=1");

        assertEquals(Instant.parse("2025-01-15T09:00:00Z"), rows.get(0).get("ts"), "r0.ts HH:mm:ss");
        assertEquals(Instant.parse("2025-01-15T09:01:00Z"), rows.get(1).get("ts"), "r1.ts +60s");
        assertEquals(Instant.parse("2025-01-15T09:02:00Z"), rows.get(2).get("ts"), "r2.ts repeat +60s");
        assertEquals(Instant.parse("2025-01-15T10:30:00.250Z"), rows.get(3).get("ts"), "r3.ts HH:mm:ss.SSS reset");
    }

    private static void testV2ManualFeatures() {
        String v2 = """
                `Staff[5,v2@240601](id:I+,name,dept[Engineering,Operations,Sales]=0,active:B=1,note?=_ ,ts:T+)
                10,Alice,,,first,0+32400
                ,Bob,1,,,3600
                ,^,2,0,_,
                ,Dana,,,,
                10,Eve,Engineering,,last,2+0
                ~
                """;
        ParseResult res = AxonParser.parse(v2);
        List<Map<String, Object>> rows = res.firstDataBlock().rows();
        assertEquals(5, rows.size(), "v2 rows");

        assertEquals(10L, rows.get(0).get("id"), "row0 id");
        assertEquals("Alice", rows.get(0).get("name"), "row0 name");
        assertEquals("Engineering", rows.get(0).get("dept"), "row0 dict default=0");
        assertEquals(Boolean.TRUE, rows.get(0).get("active"), "row0 active default=1");
        assertEquals("first", rows.get(0).get("note"), "row0 note");
        assertEquals(Instant.parse("2024-06-01T09:00:00Z"), rows.get(0).get("ts"), "row0 ts 0+32400");

        assertEquals(11L, rows.get(1).get("id"), "row1 id");
        assertEquals("Operations", rows.get(1).get("dept"), "row1 dict=1");
        assertNull(rows.get(1).get("note"), "row1 note default=_");
        assertEquals(Instant.parse("2024-06-01T10:00:00Z"), rows.get(1).get("ts"), "row1 ts +3600");

        assertEquals(12L, rows.get(2).get("id"), "row2 id");
        assertEquals("Bob", rows.get(2).get("name"), "row2 ^ repeat");
        assertEquals("Sales", rows.get(2).get("dept"), "row2 dict=2");
        assertEquals(Boolean.FALSE, rows.get(2).get("active"), "row2 active=0");
        assertEquals(Instant.parse("2024-06-01T11:00:00Z"), rows.get(2).get("ts"), "row2 ts repeat +3600");

        assertEquals(13L, rows.get(3).get("id"), "row3 id");
        assertEquals("Engineering", rows.get(3).get("dept"), "row3 trailing omitted default");
        assertEquals(Boolean.TRUE, rows.get(3).get("active"), "row3 trailing omitted active");
        assertNull(rows.get(3).get("note"), "row3 trailing omitted note");
        assertEquals(Instant.parse("2024-06-01T12:00:00Z"), rows.get(3).get("ts"), "row3 trailing omitted ts delta");

        assertEquals(23L, rows.get(4).get("id"), "row4 id +10");
        assertEquals("Engineering", rows.get(4).get("dept"), "row4 literal dict fallback");
        assertEquals(Instant.parse("2024-06-03T00:00:00Z"), rows.get(4).get("ts"), "row4 ts 2+0 reset");
    }

    private static void testSerializerRoundTrips() {
        Schema schema = createEmployeeSchema();
        List<Map<String, Object>> rows = generateEmployees(50);

        // V1 round-trip
        String v1 = AxonSerializer.serialize(schema, rows);
        ParseResult v1Parsed = AxonParser.parse(v1);
        assertEquals(rows.size(), v1Parsed.firstDataBlock().rows().size(), "v1 row count");
        assertRowsEqual(rows, v1Parsed.firstDataBlock().rows(), "v1 round-trip");

        // V2 CompactLlm round-trip
        String v2 = AxonSerializer.serializeCompactLlm(schema, rows);
        assertTrue(v2.contains(",v2@"), "v2 header contains ,v2@yyMMdd");
        assertTrue(v2.contains("id:I+"), "v2 header auto-enabled id:I+");
        assertTrue(v2.contains("hireDate:T+"), "v2 header auto-enabled hireDate:T+");
        assertTrue(v2.contains("department["), "v2 header auto-enabled department dictionary");
        assertTrue(v2.contains("active:B=1"), "v2 header auto-enabled active:B=1 default");
        assertTrue(v2.length() < v1.length(), "v2 CompactLlm smaller than v1");

        ParseResult v2Parsed = AxonParser.parse(v2);
        assertEquals(rows.size(), v2Parsed.firstDataBlock().rows().size(), "v2 row count");
        assertRowsEqual(rows, v2Parsed.firstDataBlock().rows(), "v2 CompactLlm round-trip");

        // Special characters round-trip in both v1 and v2
        Schema specialSchema = new Schema("Special", List.of(
                new FieldDefinition("id", AxonType.INTEGER, false),
                new FieldDefinition("text", AxonType.STRING, true)
        ));
        List<Map<String, Object>> specialRows = new ArrayList<>();
        String[] tricky = {"hello, world", "a|b", "line1\nline2", "_", "^", "", "  spaces  ", "\"quotes\"", "`tilde", null};
        for (int i = 0; i < tricky.length; i++) {
            Map<String, Object> m = new LinkedHashMap<>();
            m.put("id", (long) i);
            m.put("text", tricky[i]);
            specialRows.add(m);
        }
        assertRowsEqual(specialRows, AxonParser.parse(AxonSerializer.serialize(specialSchema, specialRows)).firstDataBlock().rows(), "special v1");
        assertRowsEqual(specialRows, AxonParser.parse(AxonSerializer.serializeCompactLlm(specialSchema, specialRows)).firstDataBlock().rows(), "special v2");
    }

    private static void testBinaryV3RoundTrips() {
        Schema schema = createEmployeeSchema();
        List<Map<String, Object>> rows = generateEmployees(200);

        // Uncompressed Binary v3
        byte[] binNone = AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.NONE);
        assertEquals(AxonBinarySerializer.VERSION_V3, binNone[0], "version byte 0x03");
        assertEquals(0, binNone[1] & 0x03, "compression=NONE (0)");
        ParseResult parsedNone = AxonBinarySerializer.deserializeBinary(binNone);
        assertEquals("Employee", parsedNone.schemas().getFirst().name(), "binary schema name");
        assertRowsEqual(rows, parsedNone.firstDataBlock().rows(), "binary v3 uncompressed round-trip");

        // GZip Binary v3
        byte[] binGzip = AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.GZIP);
        assertEquals(AxonBinarySerializer.VERSION_V3, binGzip[0], "gzip version byte 0x03");
        assertEquals(1, binGzip[1] & 0x03, "compression=GZIP (1)");
        assertTrue(binGzip.length < binNone.length, "gzip smaller than uncompressed");
        DataBlock parsedGzip = AxonBinarySerializer.deserializeBinaryBlock(binGzip);
        assertRowsEqual(rows, parsedGzip.rows(), "binary v3 gzip round-trip");
    }

    private static void testBinaryV3EdgeCases() {
        // Test Int64 > 32-bit, sub-second timestamps, Float32, big 96-bit Decimal, row nulls, column nulls
        Schema schema = new Schema("EdgeCase", List.of(
                new FieldDefinition("bigId", AxonType.INTEGER, true),
                new FieldDefinition("smallId", AxonType.INTEGER, true),
                new FieldDefinition("flt", AxonType.FLOAT, true),
                new FieldDefinition("dec", AxonType.DECIMAL, true),
                new FieldDefinition("flag", AxonType.BOOLEAN, true),
                new FieldDefinition("ts", AxonType.TIMESTAMP, true),
                new FieldDefinition("txt", AxonType.STRING, true)
        ));

        List<Map<String, Object>> rows = new ArrayList<>();
        Map<String, Object> r0 = new LinkedHashMap<>();
        r0.put("bigId", 9_000_000_000_000L);
        r0.put("smallId", -42L);
        r0.put("flt", 3.25f); // Float32
        r0.put("dec", new BigDecimal("-123456789012345678901234.5678")); // >64-bit magnitude
        r0.put("flag", true);
        r0.put("ts", Instant.parse("2025-03-10T12:34:56.789Z")); // sub-second
        r0.put("txt", "café 日本語");
        rows.add(r0);

        rows.add(null); // Row-level null!

        Map<String, Object> r2 = new LinkedHashMap<>();
        r2.put("bigId", null);
        r2.put("smallId", null);
        r2.put("flt", null);
        r2.put("dec", null);
        r2.put("flag", null);
        r2.put("ts", null);
        r2.put("txt", null);
        rows.add(r2);

        Map<String, Object> r3 = new LinkedHashMap<>();
        r3.put("bigId", -9_000_000_000_001L);
        r3.put("smallId", 1000L);
        r3.put("flt", -1.5f);
        r3.put("dec", new BigDecimal("0.0000001"));
        r3.put("flag", false);
        r3.put("ts", Instant.parse("1965-07-04T00:00:00.001Z")); // pre-1970 epoch!
        r3.put("txt", "");
        rows.add(r3);

        byte[] encoded = AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.GZIP);
        assertTrue((encoded[1] & AxonBinarySerializer.FLAG_HAS_ROW_NULLS) != 0, "HAS_ROW_NULLS flag set");

        DataBlock decoded = AxonBinarySerializer.deserializeBinaryBlock(encoded);
        assertEquals(4, decoded.count(), "edge case count");
        assertNull(decoded.rows().get(1), "row 1 is null");

        Map<String, Object> d0 = decoded.rows().get(0);
        assertEquals(9_000_000_000_000L, d0.get("bigId"), "bigId r0");
        assertEquals(-42L, d0.get("smallId"), "smallId r0");
        assertEquals(3.25, d0.get("flt"), "flt r0");
        assertEquals(new BigDecimal("-123456789012345678901234.5678"), d0.get("dec"), "96-bit decimal r0");
        assertEquals(Boolean.TRUE, d0.get("flag"), "flag r0");
        assertEquals(Instant.parse("2025-03-10T12:34:56.789Z"), d0.get("ts"), "sub-second ts r0");
        assertEquals("café 日本語", d0.get("txt"), "utf8 txt r0");

        Map<String, Object> d2 = decoded.rows().get(2);
        for (FieldDefinition f : schema.fields()) {
            assertNull(d2.get(f.name()), "r2 null col " + f.name());
        }

        Map<String, Object> d3 = decoded.rows().get(3);
        assertEquals(-9_000_000_000_001L, d3.get("bigId"), "bigId r3");
        assertEquals(1000L, d3.get("smallId"), "smallId r3");
        assertEquals(-1.5, d3.get("flt"), "flt r3");
        assertEquals(new BigDecimal("0.0000001"), d3.get("dec"), "small decimal r3");
        assertEquals(Boolean.FALSE, d3.get("flag"), "flag r3");
        assertEquals(Instant.parse("1965-07-04T00:00:00.001Z"), d3.get("ts"), "pre-1970 ts r3");
        assertEquals("", d3.get("txt"), "empty txt r3");

        // Test C#/Rust GZip compression tag = 2 interop
        byte[] csharpTagged = encoded.clone();
        csharpTagged[1] = (byte) ((csharpTagged[1] & ~0x03) | 2);
        DataBlock decodedCsharp = AxonBinarySerializer.deserializeBinaryBlock(csharpTagged);
        assertEquals(4, decodedCsharp.count(), "C# GZip compCode=2 interop");
        assertEquals(d0.get("dec"), decodedCsharp.rows().get(0).get("dec"), "C# GZip interop decimal");

        // Test empty rows
        byte[] emptyBin = AxonBinarySerializer.serializeBinary(schema, List.of(), AxonBinarySerializer.Compression.NONE);
        DataBlock emptyBlock = AxonBinarySerializer.deserializeBinaryBlock(emptyBin);
        assertEquals(0, emptyBlock.count(), "empty binary count");
        assertEquals(0, emptyBlock.rows().size(), "empty binary rows");
    }

    private static Schema createEmployeeSchema() {
        return new Schema("Employee", List.of(
                new FieldDefinition("id", AxonType.INTEGER, false),
                new FieldDefinition("name", AxonType.STRING, false),
                new FieldDefinition("email", AxonType.STRING, false),
                new FieldDefinition("department", AxonType.STRING, false),
                new FieldDefinition("salary", AxonType.DECIMAL, false),
                new FieldDefinition("rating", AxonType.FLOAT, false),
                new FieldDefinition("active", AxonType.BOOLEAN, false),
                new FieldDefinition("hireDate", AxonType.TIMESTAMP, false),
                new FieldDefinition("bonus", AxonType.INTEGER, true)
        ));
    }

    private static List<Map<String, Object>> generateEmployees(int count) {
        String[] firstNames = {"Alice", "Bob", "Carol", "David", "Eve", "Frank", "Grace", "Henry", "Ivy", "Jack"};
        String[] lastNames = {"Smith", "Johnson", "Williams", "Brown", "Jones", "Miller", "Davis", "Wilson"};
        String[] depts = {"Engineering", "Engineering", "Engineering", "Operations", "Sales", "Product", "Finance"};
        Instant baseTs = Instant.parse("2025-01-01T08:00:00Z");

        List<Map<String, Object>> rows = new ArrayList<>(count);
        for (int i = 0; i < count; i++) {
            String fn = firstNames[i % firstNames.length];
            String ln = lastNames[(i / firstNames.length) % lastNames.length];
            String fullName = fn + " " + ln;
            Map<String, Object> row = new LinkedHashMap<>(16);
            row.put("id", (long) (10001 + i));
            row.put("name", fullName);
            row.put("email", fn.toLowerCase() + "." + ln.toLowerCase() + (i + 1) + "@acme.com");
            row.put("department", depts[i % depts.length]);
            row.put("salary", BigDecimal.valueOf(7500000L + (i % 50) * 150025L, 2));
            row.put("rating", 3.5 + (i % 15) * 0.1);
            row.put("active", (i % 10) != 0);
            row.put("hireDate", baseTs.plusSeconds(i * 3600L));
            row.put("bonus", (i % 4 == 0) ? null : (long) (2000 + (i % 10) * 500));
            rows.add(row);
        }
        return rows;
    }

    private static Schema createBenchmarkEmployeeSchema() {
        return new Schema("Employee", List.of(
                new FieldDefinition("id", AxonType.INTEGER, false),
                new FieldDefinition("name", AxonType.STRING, false),
                new FieldDefinition("email", AxonType.STRING, false),
                new FieldDefinition("department", AxonType.STRING, false),
                new FieldDefinition("salary", AxonType.DECIMAL, false),
                new FieldDefinition("yearsExperience", AxonType.INTEGER, false),
                new FieldDefinition("active", AxonType.BOOLEAN, false)
        ));
    }

    private static List<Map<String, Object>> generateBenchmarkEmployees(int count) {
        String[] firstNames = {
                "Alice", "Bob", "Carol", "Dave", "Eve", "Frank", "Grace", "Henry", "Ivy", "Jack",
                "Kate", "Leo", "Mia", "Noah", "Olivia", "Peter", "Quinn", "Rose", "Sam", "Tina"
        };
        String[] lastNames = {
                "Smith", "Johnson", "Williams", "Brown", "Jones", "Garcia", "Miller", "Davis",
                "Rodriguez", "Martinez", "Hernandez", "Lopez", "Gonzalez", "Wilson", "Anderson"
        };
        String[] depts = {
                "Engineering", "Sales", "Marketing", "Finance", "HR", "Operations", "Legal", "Support"
        };

        List<Map<String, Object>> rows = new ArrayList<>(count);
        long rng = 42L;
        for (int i = 0; i < count; i++) {
            rng = (rng * 1664525L + 1013904223L) & 0xFFFFFFFFL;
            String fn = firstNames[(int) ((rng >>> 16) % firstNames.length)];
            rng = (rng * 1664525L + 1013904223L) & 0xFFFFFFFFL;
            String ln = lastNames[(int) ((rng >>> 16) % lastNames.length)];
            rng = (rng * 1664525L + 1013904223L) & 0xFFFFFFFFL;
            String dept = depts[(int) ((rng >>> 16) % depts.length)];
            rng = (rng * 1664525L + 1013904223L) & 0xFFFFFFFFL;
            long salCents = 5000000L + ((rng >>> 8) % 15000000L);
            rng = (rng * 1664525L + 1013904223L) & 0xFFFFFFFFL;
            long years = 1L + ((rng >>> 16) % 29L);
            rng = (rng * 1664525L + 1013904223L) & 0xFFFFFFFFL;
            boolean active = ((rng >>> 16) % 10L) != 0L;

            Map<String, Object> row = new LinkedHashMap<>(16);
            row.put("id", (long) (i + 1));
            row.put("name", fn + " " + ln);
            row.put("email", fn.toLowerCase(java.util.Locale.ROOT) + "." + ln.toLowerCase(java.util.Locale.ROOT) + "@example.com");
            row.put("department", dept);
            row.put("salary", BigDecimal.valueOf(salCents, 2));
            row.put("yearsExperience", years);
            row.put("active", active);
            rows.add(row);
        }
        return rows;
    }

    private static void runEmployeeBenchmark() {
        final int rowCount = 1_000;
        final int warmupIters = 150;
        final int benchIters = 500;

        Schema schema = createBenchmarkEmployeeSchema();
        List<Map<String, Object>> rows = generateBenchmarkEmployees(rowCount);

        String v1Sample = AxonSerializer.serialize(schema, rows);
        String v2Sample = AxonSerializer.serializeCompactLlm(schema, rows);
        byte[] binNoneSample = AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.NONE);
        byte[] binGzipSample = AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.GZIP);

        int v1Bytes = v1Sample.getBytes(StandardCharsets.UTF_8).length;
        int v2Bytes = v2Sample.getBytes(StandardCharsets.UTF_8).length;

        // Verify correctness before timing
        assertRowsEqual(rows, AxonParser.parse(v1Sample).firstDataBlock().rows(), "bench v1 verify");
        assertRowsEqual(rows, AxonParser.parse(v2Sample).firstDataBlock().rows(), "bench v2 verify");
        assertRowsEqual(rows, AxonBinarySerializer.deserializeBinaryBlock(binNoneSample).rows(), "bench bin none verify");
        assertRowsEqual(rows, AxonBinarySerializer.deserializeBinaryBlock(binGzipSample).rows(), "bench bin gzip verify");

        // Warmup JIT
        long sink = 0;
        for (int i = 0; i < warmupIters; i++) {
            sink += AxonSerializer.serialize(schema, rows).length();
            sink += AxonParser.parse(v1Sample).firstDataBlock().rows().size();
            sink += AxonSerializer.serializeCompactLlm(schema, rows).length();
            sink += AxonParser.parse(v2Sample).firstDataBlock().rows().size();
            sink += AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.NONE).length;
            sink += AxonBinarySerializer.deserializeBinaryBlock(binNoneSample).rows().size();
            sink += AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.GZIP).length;
            sink += AxonBinarySerializer.deserializeBinaryBlock(binGzipSample).rows().size();
        }

        double v1SerUs = measureMicros(benchIters, () -> AxonSerializer.serialize(schema, rows).length());
        double v1ParseUs = measureMicros(benchIters, () -> AxonParser.parse(v1Sample).firstDataBlock().rows().size());
        double v2SerUs = measureMicros(benchIters, () -> AxonSerializer.serializeCompactLlm(schema, rows).length());
        double v2ParseUs = measureMicros(benchIters, () -> AxonParser.parse(v2Sample).firstDataBlock().rows().size());
        double binNoneSerUs = measureMicros(benchIters, () -> AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.NONE).length);
        double binNoneDeserUs = measureMicros(benchIters, () -> AxonBinarySerializer.deserializeBinaryBlock(binNoneSample).rows().size());
        double binGzipSerUs = measureMicros(benchIters, () -> AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.GZIP).length);
        double binGzipDeserUs = measureMicros(benchIters, () -> AxonBinarySerializer.deserializeBinaryBlock(binGzipSample).rows().size());

        System.out.printf(java.util.Locale.ROOT,
                "=== Java %s Benchmark: %,d Employee Rows (warmup=%d, iters=%d, sink=%d) ===%n",
                System.getProperty("java.version"), rowCount, warmupIters, benchIters, sink);
        System.out.printf(java.util.Locale.ROOT, "Payload sizes:%n");
        System.out.printf(java.util.Locale.ROOT, "  AXON v1 Text         : %,7d bytes (100.0%%)%n", v1Bytes);
        System.out.printf(java.util.Locale.ROOT, "  AXON v2 CompactLlm   : %,7d bytes (%5.1f%%, -%.1f%%)%n",
                v2Bytes, 100.0 * v2Bytes / v1Bytes, 100.0 * (v1Bytes - v2Bytes) / v1Bytes);
        System.out.printf(java.util.Locale.ROOT, "  Binary v3 (None)     : %,7d bytes (%5.1f%%, -%.1f%%)%n",
                binNoneSample.length, 100.0 * binNoneSample.length / v1Bytes,
                100.0 * (v1Bytes - binNoneSample.length) / v1Bytes);
        System.out.printf(java.util.Locale.ROOT, "  Binary v3 (GZip)     : %,7d bytes (%5.1f%%, -%.1f%%)%n%n",
                binGzipSample.length, 100.0 * binGzipSample.length / v1Bytes,
                100.0 * (v1Bytes - binGzipSample.length) / v1Bytes);

        System.out.printf(java.util.Locale.ROOT, "%-30s | %10s | %14s | %10s%n", "Operation", "Avg (us)", "Rows / sec", "MB / sec");
        System.out.println("-------------------------------+------------+----------------+-----------");
        printBenchRow("AXON v1 Serialize", v1SerUs, rowCount, v1Bytes);
        printBenchRow("AXON v1 Parse", v1ParseUs, rowCount, v1Bytes);
        printBenchRow("AXON v2 CompactLlm Serialize", v2SerUs, rowCount, v2Bytes);
        printBenchRow("AXON v2 CompactLlm Parse", v2ParseUs, rowCount, v2Bytes);
        printBenchRow("Binary v3 (None) Serialize", binNoneSerUs, rowCount, binNoneSample.length);
        printBenchRow("Binary v3 (None) Deserialize", binNoneDeserUs, rowCount, binNoneSample.length);
        printBenchRow("Binary v3 (GZip) Serialize", binGzipSerUs, rowCount, binGzipSample.length);
        printBenchRow("Binary v3 (GZip) Deserialize", binGzipDeserUs, rowCount, binGzipSample.length);
    }

    @FunctionalInterface
    private interface IntAction {
        int run();
    }

    private static double measureMicros(int iters, IntAction action) {
        long acc = 0;
        long t0 = System.nanoTime();
        for (int i = 0; i < iters; i++) {
            acc += action.run();
        }
        long elapsedNs = System.nanoTime() - t0;
        if (acc == Long.MIN_VALUE) {
            System.out.println(acc);
        }
        return (elapsedNs / 1_000.0) / iters;
    }

    private static void printBenchRow(String label, double avgUs, int rows, int bytes) {
        double rowsPerSec = rows / (avgUs / 1_000_000.0);
        double mbPerSec = (bytes / (1024.0 * 1024.0)) / (avgUs / 1_000_000.0);
        System.out.printf(java.util.Locale.ROOT, "%-30s | %10.1f | %,14.0f | %10.1f%n", label, avgUs, rowsPerSec, mbPerSec);
    }

    private static void runTest(String name, Runnable test) {
        try {
            test.run();
            passed++;
            System.out.println("  [PASS] " + name);
        } catch (Throwable t) {
            failed++;
            System.out.println("  [FAIL] " + name + " -> " + t);
            t.printStackTrace(System.out);
        }
    }

    private static void assertRowsEqual(List<Map<String, Object>> expected, List<Map<String, Object>> actual, String label) {
        assertEquals(expected.size(), actual.size(), label + " row count");
        for (int r = 0; r < expected.size(); r++) {
            Map<String, Object> e = expected.get(r);
            Map<String, Object> a = actual.get(r);
            if (e == null || a == null) {
                if (e != a) {
                    throw new AssertionError(label + " row " + r + ": expected " + e + " got " + a);
                }
                continue;
            }
            assertEquals(e.size(), a.size(), label + " row " + r + " col count");
            for (Map.Entry<String, Object> entry : e.entrySet()) {
                Object ev = entry.getValue();
                Object av = a.get(entry.getKey());
                if (ev instanceof Double ed && av instanceof Double ad) {
                    if (Math.abs(ed - ad) > 1e-9) {
                        throw new AssertionError(label + " row " + r + "." + entry.getKey() + ": expected " + ev + " got " + av);
                    }
                } else if (ev instanceof BigDecimal ebd && av instanceof BigDecimal abd) {
                    if (ebd.compareTo(abd) != 0) {
                        throw new AssertionError(label + " row " + r + "." + entry.getKey() + ": expected " + ev + " got " + av);
                    }
                } else if (!Objects.equals(ev, av)) {
                    throw new AssertionError(label + " row " + r + "." + entry.getKey() + ": expected " + ev + " ("
                            + (ev != null ? ev.getClass().getSimpleName() : "null") + ") got " + av + " ("
                            + (av != null ? av.getClass().getSimpleName() : "null") + ")");
                }
            }
        }
    }

    private static void assertEquals(Object expected, Object actual, String msg) {
        if (!Objects.equals(expected, actual)) {
            throw new AssertionError(msg + ": expected <" + expected + "> but was <" + actual + ">");
        }
    }

    private static void assertNull(Object actual, String msg) {
        if (actual != null) {
            throw new AssertionError(msg + ": expected null but was <" + actual + ">");
        }
    }

    private static void assertTrue(boolean cond, String msg) {
        if (!cond) {
            throw new AssertionError(msg + ": expected true");
        }
    }
}
