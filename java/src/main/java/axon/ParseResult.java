package axon;

import java.util.List;
import java.util.Objects;
import java.util.Optional;

public record ParseResult(List<Schema> schemas, List<DataBlock> dataBlocks) {

    public ParseResult {
        Objects.requireNonNull(schemas, "schemas");
        Objects.requireNonNull(dataBlocks, "dataBlocks");
    }

    public Optional<Schema> findSchema(String name) {
        for (Schema s : schemas) {
            if (s.name().equals(name)) {
                return Optional.of(s);
            }
        }
        return Optional.empty();
    }

    public DataBlock firstDataBlock() {
        if (dataBlocks.isEmpty()) {
            throw new IllegalStateException("ParseResult contains no data blocks");
        }
        return dataBlocks.getFirst();
    }
}
