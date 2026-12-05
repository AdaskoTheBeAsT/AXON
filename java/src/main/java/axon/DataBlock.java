package axon;

import java.util.List;
import java.util.Map;
import java.util.Objects;

public record DataBlock(String schemaName, int count, List<Map<String, Object>> rows) {

    public DataBlock {
        Objects.requireNonNull(schemaName, "schemaName");
        Objects.requireNonNull(rows, "rows");
    }

    public DataBlock(Schema schema, List<Map<String, Object>> rows) {
        this(Objects.requireNonNull(schema, "schema").name(), rows.size(), rows);
    }
}
