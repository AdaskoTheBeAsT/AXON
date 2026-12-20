import gzip
import struct
from collections.abc import Iterable, Iterator, Sequence
from datetime import UTC, datetime, timedelta
from decimal import Decimal
from enum import IntEnum
from io import BytesIO
from zlib import error as ZlibError

from ._model import AxonError, DataBlock, Document, Field, Row, Scalar, Schema, Timestamp
from ._scalars import (
    MAX_INT64,
    MIN_INT64,
    require_bool,
    require_decimal,
    require_float,
    require_int64,
    timestamp_parts,
    whole_seconds,
)
from ._text import parse


class Compression(IntEnum):
    NONE = 0
    GZIP = 2
    GZIP_TAG_1 = 1  # Go, Java, and TypeScript use tag 1 for GZip.


_VERSION = 3
_COMPRESSION_MASK = 0x03
_ROW_NULLS = 0x04
_TEXT_FRAME = 0x08
_COLUMN_NULLS = 0x01
_DELTA = 0x02
_UNIFORM_KIND = 0x04
_UTC_KIND = 0x08
_WHOLE_SECONDS = 0x20
_TICKS_PER_SECOND = 10_000_000
_TICK_MASK = (1 << 62) - 1
_EPOCH = datetime(1, 1, 1, tzinfo=UTC)
_UINT32_MAX = (1 << 32) - 1
_DECIMAL = struct.Struct("<IIII")
_MAX_DECIMAL_COEFFICIENT = (1 << 96) - 1
_MAX_DECIMAL_DIGITS = Decimal(_MAX_DECIMAL_COEFFICIENT).as_tuple().digits

_STRING, _INT32, _INT64, _DOUBLE, _FLOAT, _BOOL, _DATETIME, _DECIMAL_KIND = range(1, 9)
_AXON_TO_WIRE = {"S": _STRING, "I": _INT64, "F": _DOUBLE, "B": _BOOL, "T": _DATETIME, "D": _DECIMAL_KIND}
_WIRE_TO_AXON = {wire: kind for kind, wire in _AXON_TO_WIRE.items()} | {
    _INT32: "I", _FLOAT: "F", 9: "I", 10: "I", 11: "I",
    12: "I", 13: "I", 14: "I", 15: "S", 21: "F",
}
_FIXED_WIDTH = {
    _INT32: "i", _INT64: "q", _DOUBLE: "d", _FLOAT: "f", _DATETIME: "Q",
    9: "h", 10: "B", 11: "b", 12: "I", 13: "Q", 14: "H", 15: "H", 21: "e",
}


def _write_varuint(output: bytearray, value: int) -> None:
    while value >= 0x80:
        output.append((value & 0x7F) | 0x80)
        value >>= 7
    output.append(value)


def _write_string(output: bytearray, value: str) -> None:
    if not isinstance(value, str):
        raise AxonError(f"Expected a string, got {value!r}")
    encoded = value.encode("utf-8")
    if len(encoded) > _UINT32_MAX:
        raise AxonError("Binary string is too long")
    _write_varuint(output, len(encoded))
    output.extend(encoded)


def _wrap_int64(value: int) -> int:
    if MIN_INT64 <= value <= MAX_INT64:
        return value
    return (value - MIN_INT64) % (1 << 64) + MIN_INT64


def _write_deltas(output: bytearray, values: Iterable[int]) -> None:
    previous = 0
    for value in values:
        delta = _wrap_int64(value - previous)
        _write_varuint(output, (delta << 1) ^ (delta >> 63))
        previous = value


def _pack_bits(values: Iterable[bool], count: int) -> bytearray:
    packed = bytearray((count + 7) // 8)
    for index, value in enumerate(values):
        if value:
            packed[index >> 3] |= 1 << (index & 7)
    return packed


def _bit(bits: bytes, index: int) -> bool:
    return bool(bits[index >> 3] & (1 << (index & 7)))


def _decimal_bits(value: Decimal) -> tuple[int, int, int, int]:
    sign, digits, exponent = require_decimal(value).as_tuple()
    scale = max(-exponent, 0)
    if digits == (0,):
        return 0, 0, 0, (sign << 31) | (min(scale, 28) << 16)

    if exponent > 0 and len(digits) + exponent > 29:
        raise AxonError(f"Decimal {value!r} is outside the .NET Decimal range")
    # Remove trailing zeroes only when needed to fit the 96-bit coefficient or scale.
    end = len(digits)
    while scale and digits[end - 1] == 0 and (scale > 28 or end >= 29):
        if scale <= 28 and end == 29 and digits[:end] <= _MAX_DECIMAL_DIGITS:
            break
        scale -= 1
        end -= 1
    if scale > 28 or end > 29:
        raise AxonError(f"Decimal {value!r} is outside the .NET Decimal range")
    coefficient = 0
    for digit in digits[:end]:
        coefficient = coefficient * 10 + digit
    if exponent > 0:
        coefficient *= 10 ** exponent
    if coefficient > _MAX_DECIMAL_COEFFICIENT:
        raise AxonError(f"Decimal {value!r} is outside the .NET Decimal range")
    return (
        coefficient & _UINT32_MAX,
        (coefficient >> 32) & _UINT32_MAX,
        coefficient >> 64,
        (sign << 31) | (scale << 16),
    )


def _read_decimal(low: int, mid: int, high: int, flags: int) -> Decimal:
    scale = (flags >> 16) & 0xFF
    if (flags & 0x7F00FFFF) or scale > 28:
        raise AxonError("Invalid .NET Decimal flags")
    coefficient = low | (mid << 32) | (high << 64)
    return Decimal((flags >> 31, Decimal(coefficient).as_tuple().digits, -scale))


def _timestamp_numbers(values: list[Scalar]) -> tuple[int, list[int]]:
    stamps = [timestamp_parts(value) for value in values]
    use_seconds = all(not (value.microsecond or extra) for value, extra in stamps)
    flags = _DELTA | _UNIFORM_KIND | _UTC_KIND
    if use_seconds:
        return flags | _WHOLE_SECONDS, [whole_seconds(value - _EPOCH) for value, _ in stamps]
    numbers = []
    for value, extra in stamps:
        if extra % 100:
            raise AxonError("Binary v3 timestamps require a multiple of 100 nanoseconds")
        offset = value - _EPOCH
        numbers.append(whole_seconds(offset) * _TICKS_PER_SECOND + offset.microseconds * 10 + extra // 100)
    return flags, numbers


def _decode_timestamp(value: int, flags: int) -> datetime | Timestamp:
    if (flags & (_DELTA | _UNIFORM_KIND)) == (_DELTA | _UNIFORM_KIND):
        if flags & _WHOLE_SECONDS:
            return _EPOCH + timedelta(seconds=value)
    else:
        # DateTime.ToBinary stores its kind in the top two bits and UTC ticks for local time.
        ticks = value & _TICK_MASK
        if value & (1 << 63) and ticks >= (1 << 62) - 864_000_000_000:
            ticks -= 1 << 62
        value = ticks
    microseconds, remainder = divmod(value, 10)
    time = _EPOCH + timedelta(microseconds=microseconds)
    return Timestamp(time, remainder * 100) if remainder else time


def _write_column(output: bytearray, field: Field, values: list[Scalar]) -> tuple[int, int]:
    kind = _AXON_TO_WIRE[field.type]
    flags = 0
    if None in values:
        flags = _COLUMN_NULLS
        output.extend(_pack_bits((value is None for value in values), len(values)))
        values = [value for value in values if value is not None]

    if kind == _STRING:
        for value in values:
            _write_string(output, value)
    elif kind == _INT64:
        flags |= _DELTA
        _write_deltas(output, map(require_int64, values))
    elif kind == _DOUBLE:
        output.extend(struct.pack(f"<{len(values)}d", *map(require_float, values)))
    elif kind == _BOOL:
        output.extend(_pack_bits(map(require_bool, values), len(values)))
    elif kind == _DATETIME:
        if values:
            time_flags, numbers = _timestamp_numbers(values)
            flags |= time_flags
            _write_deltas(output, numbers)
        else:
            flags |= _DELTA
    elif kind == _DECIMAL_KIND:
        for value in values:
            output.extend(_DECIMAL.pack(*_decimal_bits(value)))
    return kind, flags


def serialize_binary(
    schema: Schema, rows: Iterable[Row | None], *, compression: Compression = Compression.NONE
) -> bytes:
    """Encode an uncompressed or GZip AXON Columnar Binary v3 frame."""
    try:
        compression = Compression(compression)
    except ValueError as error:
        raise AxonError(f"Unsupported binary compression {compression!r}") from error
    rows = list(rows)
    if len(rows) > _UINT32_MAX:
        raise AxonError("Binary row count exceeds 32 bits")
    if rows and not schema.fields:
        raise AxonError("A binary block with rows requires at least one field")

    body = bytearray()
    _write_string(body, schema.name)
    _write_varuint(body, len(schema.fields))
    frame_flags = compression
    columns = bytearray()
    if None in rows:
        frame_flags |= _ROW_NULLS
        columns.extend(_pack_bits((row is None for row in rows), len(rows)))
        live_rows = [row for row in rows if row is not None]
    else:
        live_rows = rows

    for field in schema.fields:
        _write_string(body, field.name)
        try:
            values = [row.get(field.name) for row in live_rows]
            body.extend(_write_column(columns, field, values))
        except (ValueError, OverflowError, struct.error) as error:
            raise AxonError(f"Column {field.name!r}: {error}") from error

    _write_varuint(body, len(rows))
    body.extend(columns)
    frame = bytearray((_VERSION, frame_flags))
    if compression != Compression.NONE:
        if len(body) > _UINT32_MAX:
            raise AxonError("Uncompressed binary body length exceeds 32 bits")
        _write_varuint(frame, len(body))
        frame.extend(gzip.compress(body, mtime=0))
    else:
        frame.extend(body)
    return bytes(frame)


class _Reader:
    def __init__(self, data: bytes, offset: int = 0) -> None:
        self.data = data
        self.offset = offset

    def take(self, count: int) -> bytes:
        end = self.offset + count
        if end > len(self.data):
            raise AxonError("Truncated binary payload")
        chunk = self.data[self.offset:end]
        self.offset = end
        return chunk

    def byte(self) -> int:
        value = self.data[self.offset]
        self.offset += 1
        return value

    def varuint(self, bits: int = 32) -> int:
        byte = self.byte()
        if byte < 0x80:
            return byte
        value = byte & 0x7F
        for shift in range(7, bits, 7):
            byte = self.byte()
            value |= (byte & 0x7F) << shift
            if byte < 0x80 and value < 1 << bits:
                return value
            if byte < 0x80:
                break
        raise AxonError(f"Invalid VarUInt{bits}")

    def string(self) -> str:
        return self.take(self.varuint()).decode("utf-8")

    def bitmap(self, count: int) -> bytes:
        return self.take((count + 7) // 8)

    def deltas(self, count: int) -> Iterator[int]:
        previous = 0
        for _ in range(count):
            value = self.varuint(64)
            previous = _wrap_int64(previous + ((value >> 1) ^ -(value & 1)))
            yield previous


def _read_values(reader: _Reader, kind: int, flags: int, count: int) -> Sequence[Scalar]:
    if kind == _STRING:
        return [reader.string() for _ in range(count)]
    if kind == _BOOL:
        bits = reader.bitmap(count)
        return [_bit(bits, index) for index in range(count)]
    if kind == _DECIMAL_KIND:
        return [_read_decimal(*bits) for bits in _DECIMAL.iter_unpack(reader.take(count * _DECIMAL.size))]

    if flags & _DELTA and kind in {_INT32, _INT64, _DATETIME}:
        values = list(reader.deltas(count))
    else:
        fmt = _FIXED_WIDTH[kind]
        values = struct.unpack(f"<{count}{fmt}", reader.take(count * struct.calcsize("<" + fmt)))
    if kind == _DATETIME:
        return [_decode_timestamp(value, flags) for value in values]
    if kind == 15:
        return [chr(value) for value in values]
    if kind == _INT32 and flags & _DELTA:
        return [((value + (1 << 31)) & _UINT32_MAX) - (1 << 31) for value in values]
    return values


def _read_frame(data: bytes) -> Document:  # NOSONAR - S3776: binary frame decoder
    envelope = _Reader(data)
    if envelope.byte() != _VERSION:
        raise AxonError("Expected an AXON Binary v3 frame")
    flags = envelope.byte()
    if flags & ~(_COMPRESSION_MASK | _ROW_NULLS | _TEXT_FRAME):
        raise AxonError(f"Unknown binary frame flags {flags:#04x}")
    compression = flags & _COMPRESSION_MASK
    if compression == Compression.NONE:
        reader = envelope
    elif compression in (Compression.GZIP, Compression.GZIP_TAG_1):
        length = envelope.varuint()
        if not data.startswith(b"\x1f\x8b", envelope.offset):
            raise AxonError(f"Unsupported compression payload for tag {compression}")
        with gzip.GzipFile(fileobj=BytesIO(data[envelope.offset:])) as stream:
            body = stream.read(length + 1)
        if len(body) != length:
            raise AxonError("GZip body length differs from the AXON header")
        reader = _Reader(body)
    else:
        raise AxonError(f"Unsupported binary compression {compression}")
    if flags & _TEXT_FRAME:
        return parse(reader.data[reader.offset:])

    name = reader.string()
    fields, columns = [], []
    for _ in range(reader.varuint()):
        column_name = reader.string()
        kind, column_flags = reader.byte(), reader.byte()
        if kind not in _WIRE_TO_AXON:
            raise AxonError(f"Unsupported binary column kind {kind} for {column_name!r}")
        fields.append(Field(column_name, _WIRE_TO_AXON[kind], bool(column_flags & _COLUMN_NULLS)))
        columns.append((kind, column_flags))
    schema = Schema(name, tuple(fields))
    row_count = reader.varuint()
    if row_count and not fields:
        raise AxonError("A binary block with rows requires at least one field")
    if row_count > 8 * (len(reader.data) - reader.offset):
        raise AxonError("Truncated binary payload for declared row count")

    row_mask = reader.bitmap(row_count) if flags & _ROW_NULLS else b""
    if row_mask:
        rows = [None if _bit(row_mask, index) else {} for index in range(row_count)]
        live_rows = [row for row in rows if row is not None]
    else:
        rows = [{} for _ in range(row_count)]
        live_rows = rows
    for field, (kind, column_flags) in zip(fields, columns):
        count = len(live_rows)
        if column_flags & _COLUMN_NULLS:
            mask = reader.bitmap(count)
            present = [_bit(mask, index) for index in range(count)]
            values = iter(_read_values(reader, kind, column_flags, count - sum(present)))
            for row, is_null in zip(live_rows, present):
                row[field.name] = None if is_null else next(values)
        else:
            for row, value in zip(live_rows, _read_values(reader, kind, column_flags, count)):
                row[field.name] = value
    if reader.offset != len(reader.data):
        raise AxonError("Unexpected trailing bytes in binary frame")
    return Document([schema], [DataBlock(schema, rows)])


def deserialize_binary(data: bytes) -> Document:
    """Decode one Columnar Binary v3 frame, including Binary v3 text frames."""
    try:
        return _read_frame(data)
    except (IndexError, EOFError) as error:
        raise AxonError("Truncated binary payload") from error
    except (gzip.BadGzipFile, UnicodeDecodeError, OverflowError, struct.error, ZlibError) as error:
        raise AxonError(f"Invalid binary payload: {error}") from error
