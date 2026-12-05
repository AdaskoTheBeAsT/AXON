package axon;

public enum AxonType {
    STRING('S'),
    INTEGER('I'),
    FLOAT('F'),
    DECIMAL('D'),
    BOOLEAN('B'),
    TIMESTAMP('T');

    private final char code;

    AxonType(char code) {
        this.code = code;
    }

    public char getCode() {
        return code;
    }

    public static AxonType fromCode(char code) {
        return switch (code) {
            case 'S', 's' -> STRING;
            case 'I', 'i' -> INTEGER;
            case 'F', 'f' -> FLOAT;
            case 'D', 'd' -> DECIMAL;
            case 'B', 'b' -> BOOLEAN;
            case 'T', 't' -> TIMESTAMP;
            default -> throw new IllegalArgumentException("Unknown type code: " + code);
        };
    }
}
