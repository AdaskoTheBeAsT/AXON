package axon;

import java.util.List;
import java.util.Objects;

public record FieldDefinition(
        String name,
        AxonType type,
        boolean isNullable,
        boolean isDelta,
        String defaultValue,
        List<String> dictionary) {

    public static final String NULL_DEFAULT = "_";

    public FieldDefinition {
        Objects.requireNonNull(name, "name");
        Objects.requireNonNull(type, "type");
        dictionary = (dictionary == null || dictionary.isEmpty()) ? List.of() : List.copyOf(dictionary);
    }

    public FieldDefinition(String name, AxonType type, boolean isNullable) {
        this(name, type, isNullable, false, null, List.of());
    }

    public FieldDefinition(String name, AxonType type, boolean isNullable, boolean isDelta) {
        this(name, type, isNullable, isDelta, null, List.of());
    }

    public boolean hasDefault() {
        return defaultValue != null;
    }

    public boolean isNullDefault() {
        return NULL_DEFAULT.equals(defaultValue);
    }

    public boolean hasDictionary() {
        return !dictionary.isEmpty();
    }
}
