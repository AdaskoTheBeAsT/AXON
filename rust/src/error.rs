use std::fmt;

/// Error returned by AXON parsing, serialization, binary decoding, or compression operations.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum AxonError {
    /// Malformed compact or legacy AXON block header.
    InvalidHeader(String),
    /// Unknown `@data` schema reference.
    UnknownSchema(String),
    /// Unknown type code in a schema definition.
    UnknownTypeCode(char),
    /// Value failed strict parsing for the target type.
    InvalidValue {
        field: String,
        message: String,
    },
    /// Unexpected null (`_`) in a non-nullable column.
    UnexpectedNull {
        field: String,
    },
    /// Row column count did not match schema in strict mode.
    ColumnCountMismatch {
        schema: String,
        expected: usize,
        actual: usize,
    },
    /// Block row count did not match `[N]` hint in strict mode.
    RowCountMismatch {
        schema: String,
        expected: usize,
        actual: usize,
    },
    /// Invalid UTF-8 byte sequence.
    InvalidUtf8 {
        valid_up_to: usize,
    },
    /// Unterminated quoted string or malformed escape sequence.
    MalformedEscaping(String),
    /// Malformed AXON v2 feature usage (for example `^` on row 0 or out-of-range dictionary index).
    InvalidV2Data(String),
    /// Malformed or unsupported AXON Binary v3 payload.
    InvalidBinary(String),
    /// Compression or decompression failure.
    Compression(String),
    /// I/O error message.
    Io(String),
}

impl fmt::Display for AxonError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InvalidHeader(msg) => write!(f, "Invalid AXON header: {msg}"),
            Self::UnknownSchema(name) => write!(f, "Unknown AXON schema: {name}"),
            Self::UnknownTypeCode(c) => write!(f, "Unknown AXON type code: '{c}'"),
            Self::InvalidValue { field, message } => {
                write!(f, "Invalid value for field '{field}': {message}")
            }
            Self::UnexpectedNull { field } => {
                write!(f, "Unexpected null value for non-nullable field '{field}'")
            }
            Self::ColumnCountMismatch {
                schema,
                expected,
                actual,
            } => write!(
                f,
                "Column count mismatch in '{schema}': expected {expected}, got {actual}"
            ),
            Self::RowCountMismatch {
                schema,
                expected,
                actual,
            } => write!(
                f,
                "Row count mismatch in '{schema}': declared {expected}, actual {actual}"
            ),
            Self::InvalidUtf8 { valid_up_to } => {
                write!(f, "Invalid UTF-8 in AXON payload at byte offset {valid_up_to}")
            }
            Self::MalformedEscaping(msg) => write!(f, "Malformed escaping: {msg}"),
            Self::InvalidV2Data(msg) => write!(f, "Invalid AXON v2 data: {msg}"),
            Self::InvalidBinary(msg) => write!(f, "Invalid AXON binary payload: {msg}"),
            Self::Compression(msg) => write!(f, "AXON compression error: {msg}"),
            Self::Io(msg) => write!(f, "AXON I/O error: {msg}"),
        }
    }
}

impl std::error::Error for AxonError {}

impl From<std::str::Utf8Error> for AxonError {
    #[inline]
    fn from(err: std::str::Utf8Error) -> Self {
        Self::InvalidUtf8 {
            valid_up_to: err.valid_up_to(),
        }
    }
}

impl From<std::io::Error> for AxonError {
    #[inline]
    fn from(err: std::io::Error) -> Self {
        Self::Io(err.to_string())
    }
}

/// Convenience result alias for AXON operations.
pub type Result<T> = std::result::Result<T, AxonError>;
