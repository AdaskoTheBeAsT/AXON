package axon;

import java.math.BigDecimal;
import java.nio.charset.StandardCharsets;
import java.time.Instant;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

public class Example {
    public static void main(String[] args) {
        // 1. Legacy @schema / @data format (backwards compatible)
        String legacyAxon = """
                @schema User
                id:I
                name:S
                email:S
                active:B
                age:I?
                @end

                @data User[3]
                1|Alice|alice@example.com|1|28
                2|Bob|bob@example.com|0|_
                3|Carol|carol@example.com|1|35
                @end
                """;

        ParseResult legacyResult = AxonParser.parse(legacyAxon);
        System.out.printf("Legacy parse: %d schema(s), %d data block(s)%n",
                legacyResult.schemas().size(), legacyResult.dataBlocks().size());
        for (DataBlock block : legacyResult.dataBlocks()) {
            System.out.printf("  Block %s (%d rows): %s%n",
                    block.schemaName(), block.rows().size(), block.rows().getFirst());
        }
        System.out.println();

        // 2. AXON v1, v2.0 CompactLlm, and Columnar Binary v3 (+ GZip)
        Schema employeeSchema = new Schema("Employee", List.of(
                new FieldDefinition("id", AxonType.INTEGER, false),
                new FieldDefinition("name", AxonType.STRING, false),
                new FieldDefinition("department", AxonType.STRING, false),
                new FieldDefinition("salary", AxonType.DECIMAL, false),
                new FieldDefinition("rating", AxonType.FLOAT, false),
                new FieldDefinition("active", AxonType.BOOLEAN, false),
                new FieldDefinition("hiredAt", AxonType.TIMESTAMP, false)
        ));

        String[] depts = {"Engineering", "Operations", "Engineering", "Engineering", "Sales", "Engineering"};
        List<Map<String, Object>> employees = new ArrayList<>();
        Instant baseTs = Instant.parse("2025-01-15T09:00:00Z");
        for (int i = 0; i < 6; i++) {
            Map<String, Object> row = new LinkedHashMap<>();
            row.put("id", (long) (1001 + i));
            row.put("name", "Employee " + (i + 1));
            row.put("department", depts[i]);
            row.put("salary", new BigDecimal((95000 + i * 2500) + ".50"));
            row.put("rating", 4.5 + (i % 3) * 0.25);
            row.put("active", i != 4);
            row.put("hiredAt", baseTs.plusSeconds(i * 3600L));
            employees.add(row);
        }

        String v1Text = AxonSerializer.serialize(employeeSchema, employees);
        String v2Text = AxonSerializer.serializeCompactLlm(employeeSchema, employees);
        byte[] binRaw = AxonBinarySerializer.serializeBinary(employeeSchema, employees, AxonBinarySerializer.Compression.NONE);
        byte[] binGzip = AxonBinarySerializer.serializeBinary(employeeSchema, employees, AxonBinarySerializer.Compression.GZIP);

        System.out.println("=== AXON v1 ===");
        System.out.println(v1Text);
        System.out.println("\n=== AXON v2.0 CompactLlm ===");
        System.out.println(v2Text);

        ParseResult v2Parsed = AxonParser.parse(v2Text);
        ParseResult binParsed = AxonBinarySerializer.deserializeBinary(binGzip);

        System.out.printf("%nRound-trip check: v2 rows=%d (match=%b), binary-gzip rows=%d (match=%b)%n",
                v2Parsed.firstDataBlock().rows().size(),
                v2Parsed.firstDataBlock().rows().equals(employees),
                binParsed.firstDataBlock().rows().size(),
                binParsed.firstDataBlock().rows().equals(employees));

        System.out.printf("Payload sizes: v1=%d B, v2 CompactLlm=%d B, Binary v3=%d B, Binary v3+GZip=%d B%n",
                v1Text.getBytes(StandardCharsets.UTF_8).length,
                v2Text.getBytes(StandardCharsets.UTF_8).length,
                binRaw.length,
                binGzip.length);
    }
}
