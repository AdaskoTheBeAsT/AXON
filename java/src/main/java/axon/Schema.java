package axon;

import java.time.LocalDate;
import java.util.List;
import java.util.Objects;

public record Schema(
        String name,
        List<FieldDefinition> fields,
        char delimiter,
        boolean isV2,
        LocalDate baseDate,
        int declaredCount) {

    public Schema {
        Objects.requireNonNull(name, "name");
        fields = (fields == null || fields.isEmpty()) ? List.of() : List.copyOf(fields);
    }

    public Schema(String name, List<FieldDefinition> fields) {
        this(name, fields, '|', false, null, -1);
    }

    public Schema(String name, List<FieldDefinition> fields, char delimiter) {
        this(name, fields, delimiter, false, null, -1);
    }

    public boolean hasV2Features() {
        if (isV2 || baseDate != null) {
            return true;
        }
        for (int i = 0; i < fields.size(); i++) {
            FieldDefinition f = fields.get(i);
            if (f.isDelta() || f.hasDefault() || f.hasDictionary()) {
                return true;
            }
        }
        return false;
    }

    public int fieldIndex(String fieldName) {
        for (int i = 0; i < fields.size(); i++) {
            if (fields.get(i).name().equals(fieldName)) {
                return i;
            }
        }
        return -1;
    }
}
