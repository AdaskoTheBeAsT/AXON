import re
from collections import Counter
from collections.abc import Callable, Iterable, Iterator
from dataclasses import dataclass
from datetime import datetime, timedelta
from decimal import Decimal, DecimalException

from ._model import AxonError, DataBlock, Document, Field, Row, Scalar, Schema, Timestamp
from ._scalars import (
    INTEGER,
    MAX_INT64,
    MIN_INT64,
    format_relative_time,
    format_timestamp,
    parse_base_date,
    parse_bool,
    parse_int,
    parse_timestamp,
    require_bool,
    require_decimal,
    require_float,
    require_int64,
    timestamp_parts,
    whole_seconds,
)

_DELIMITERS = (",", "|", "\t", ";")
_SPACE = " \t"
_COMPACT = re.compile(r"\x60?([^\[\]\x60]+)\[([^\]]*)\]\s*(?:\((.*)\)|\{(.*)\})\x60?")
_DIRECTIVE = re.compile(r"(@schema|@data)[ \t]+([^ \t].*)")
_LEGACY_DATA = re.compile(r"([^\[\]]+)(?:\[([^\]]*)\])?")
_VERSION = re.compile(r"(?:^|(?<=[,|;\t]))v2([,|;\t]?)$", re.IGNORECASE)
_FIELD_SUFFIX = re.compile(r"[:?\[=]")
_MODIFIERS = re.compile(r"[+? \t]*")
_DICTIONARY = re.compile(r'\[((?:[^"\\\[\]]|\\.|"(?:[^"\\]|\\.)*")*)\]')
_QUOTED = re.compile(r'"(?:[^"\\]|\\.|"")*"')
_ESCAPED = re.compile(r'\\(.)|("")')
_CELL_SPECIAL = re.compile(r'["\\\r\n\t]')
_ESCAPE_VALUES = {"\\": "\\", '"': '"', "n": "\n", "r": "\r", "t": "\t"}
_ESCAPE = str.maketrans({value: "\\" + key for key, value in _ESCAPE_VALUES.items()})
_FLOAT_LITERALS = {"inf": "Infinity", "-inf": "-Infinity", "nan": "NaN"}


@dataclass(frozen=True, slots=True)
class _Column:
    field: Field
    delta: bool
    dictionary: tuple[str, ...]
    has_default: bool
    default: str | None


def _literal(token: str) -> str:
    if token.startswith('"'):
        if not _QUOTED.fullmatch(token):
            raise AxonError(f"Invalid quoted token {token!r}")
        token = token[1:-1]
    return _ESCAPED.sub(
        lambda match: _ESCAPE_VALUES.get(match[1], match[1]) if match[1] else '"', token
    )


def _split_tokens(text: str, delimiter: str, *, header: bool = False) -> list[str]:  # NOSONAR - S3776: tokenizer state machine
    if '"' not in text and "\\" not in text and (not header or "[" not in text):
        return text.split(delimiter)

    tokens = []
    start = depth = 0
    quoted = escaped = False
    for index, char in enumerate(text):
        if escaped:
            escaped = False
        elif char == "\\":
            escaped = True
        elif char == '"':
            quoted = not quoted
        elif not quoted:
            if header and char == "[":
                depth += 1
            elif header and char == "]":
                depth -= 1
            elif char == delimiter and depth == 0:
                tokens.append(text[start:index])
                start = index + 1
    if quoted or escaped or depth:
        raise AxonError(f"Unclosed token in {text!r}")
    tokens.append(text[start:])
    return tokens


def _metadata(text: str) -> tuple[str, bool, datetime | None]:
    count_and_delimiter, at, date = text.partition("@")
    base = parse_base_date(date.strip(_SPACE)) if at else None
    count_and_delimiter = count_and_delimiter.strip(" ").replace(r"\t", "\t")
    version = _VERSION.search(count_and_delimiter)
    trailing = ""
    if version:
        trailing = version[1]
        count_and_delimiter = count_and_delimiter[:version.start()]
        if count_and_delimiter.endswith(",") and count_and_delimiter[-2:-1] in _DELIMITERS:
            count_and_delimiter = count_and_delimiter[:-1]
    delimiter = "|"
    if count_and_delimiter[-1:] in _DELIMITERS:
        delimiter = count_and_delimiter[-1]
        count_and_delimiter = count_and_delimiter[:-1].removesuffix(",")
    count = count_and_delimiter.strip(_SPACE)
    if count and (not count.isascii() or not count.isdecimal()):
        raise AxonError(f"Invalid row count hint {count!r}")
    return trailing or delimiter, version is not None, base


def _parse_field(definition: str, *, ultra: bool, v2: bool) -> _Column:  # NOSONAR - S3776: field header grammar parser
    split = _FIELD_SUFFIX.search(definition)
    end = split.start() if split else len(definition)
    name = definition[:end].strip(_SPACE)
    suffix = definition[end:]
    kind = "S"
    if suffix.startswith(":"):
        suffix = suffix[1:].lstrip(_SPACE)
        kind, suffix = suffix[:1].upper(), suffix[1:]
    modifiers = _MODIFIERS.match(suffix)
    nullable = "?" in modifiers[0] or (ultra and split is None)
    delta = "+" in modifiers[0]
    suffix = suffix[modifiers.end():]

    dictionary = ()
    if v2 and suffix.startswith("["):
        match = _DICTIONARY.match(suffix)
        if match is None or kind != "S":
            raise AxonError(f"Invalid string dictionary for {name!r}")
        dictionary = tuple(_literal(token.strip(_SPACE)) for token in _split_tokens(match[1], ","))
        suffix = suffix[match.end():].lstrip(_SPACE)
        if suffix.startswith("?"):
            nullable = True
            suffix = suffix[1:].lstrip(_SPACE)

    has_default = v2 and suffix.startswith("=")
    default = None
    if delta and (not v2 or kind not in {"I", "T"}):
        raise AxonError(f"Invalid delta field {definition!r}")
    if has_default:
        raw = suffix[1:].strip(_SPACE)
        if raw != "_":
            default = _literal(raw)
    elif suffix:
        raise AxonError(f"Invalid field definition {definition!r}")
    return _Column(Field(name, kind, nullable), delta, dictionary, has_default, default)


def _parse_compact(match: re.Match[str]) -> tuple[Schema, list[_Column], str, bool, datetime | None]:
    name, metadata, parens, braces = match.groups()
    delimiter, v2, base = _metadata(metadata)
    fields = braces if braces is not None else parens
    columns = (
        [_parse_field(item, ultra=braces is not None, v2=v2) for item in _split_tokens(fields, ",", header=True)]
        if fields.strip(_SPACE)
        else []
    )
    return Schema(name.strip(_SPACE), tuple(column.field for column in columns)), columns, delimiter, v2, base


def _reader(kind: str, base: datetime | None) -> Callable[[str], Scalar]:
    if kind == "T":
        return lambda text: parse_timestamp(text, base)
    return {"I": parse_int, "S": str, "F": _parse_float, "D": _parse_decimal, "B": parse_bool}[kind]


def _parse_float(text: str) -> float:
    if text.startswith(("0x", "0X", "+0x", "+0X", "-0x", "-0X")):
        return float.fromhex(text)
    return float(text)


def _parse_decimal(text: str) -> Decimal:
    return require_decimal(Decimal(text))


class _V2Cell:
    def __init__(self, column: _Column, base: datetime | None) -> None:
        self.column = column
        self.base = base
        self.read_scalar = _reader(column.field.type, base)
        self.default = self.read_value(column.default) if column.default is not None else None
        self.previous: Scalar = None
        self.anchor: int | datetime | Timestamp | None = None
        self.seconds: int | None = None

    def read_value(self, text: str) -> Scalar:
        dictionary = self.column.dictionary
        if dictionary and text.isascii() and text.isdecimal():
            index = int(text)
            if index < len(dictionary):
                return dictionary[index]
        return self.read_scalar(text)

    def read(self, token: str) -> Scalar:
        if token == "^":
            return self.previous
        if token == "_":
            self.previous = None
        elif self.column.delta:
            self.previous = self.read_delta(token)
        elif token:
            if '"' in token or "\\" in token:
                token = _literal(token)
            self.previous = self.read_value(token)
        elif self.column.has_default:
            self.previous = self.default
        else:
            self.previous = "" if self.column.field.type == "S" else None
        return self.previous

    def read_delta(self, token: str) -> Scalar:  # NOSONAR - S3776: delta cell decoder
        if '"' in token or "\\" in token:
            token = _literal(token)
            if not token:
                raise AxonError("A quoted delta cannot be empty")
        if self.column.field.type == "I":
            delta = parse_int(token) if token else 1
            if self.anchor is not None:
                self.anchor = require_int64(self.anchor + delta)
            else:
                self.anchor = delta if token else 0
            return self.anchor

        if token and (self.anchor is None or not INTEGER.fullmatch(token)):
            self.anchor = parse_timestamp(token, self.base)
            self.seconds = None
            return self.anchor
        if self.anchor is None or (not token and self.seconds is None):
            return None
        self.seconds = parse_int(token) if token else self.seconds
        value, extra = timestamp_parts(self.anchor)
        value += timedelta(seconds=self.seconds)
        self.anchor = Timestamp(value, extra) if extra else value
        return self.anchor


def _v1_row(
    tokens: list[str], fields: tuple[Field, ...], readers: list[Callable[[str], Scalar]]
) -> dict[str, Scalar]:
    row: dict[str, Scalar] = {}
    for field, read, raw in zip(fields, readers, tokens):
        token = raw.strip(_SPACE)
        if token == "_" or (not token and field.type != "S"):
            row[field.name] = None
        else:
            if '"' in token or "\\" in token:
                token = _literal(token)
            row[field.name] = read(token)
    for field in fields[len(tokens):]:
        row[field.name] = None
    return row


def _read_block(  # NOSONAR - S3776: block row parser
    lines: Iterator[tuple[int, str]],
    schema: Schema,
    columns: list[_Column],
    delimiter: str,
    v2: bool,
    base: datetime | None,
    end: str,
) -> DataBlock:
    rows = []
    fields = schema.fields
    if v2:
        readers_v2 = [(field.name, _V2Cell(column, base).read) for field, column in zip(fields, columns)]
    else:
        readers_v1 = [_reader(field.type, base) for field in fields]
    for number, line in lines:
        trimmed = line.strip(_SPACE)
        if trimmed == end and (delimiter != "\t" or "\t" not in line):
            return DataBlock(schema, rows)
        if not trimmed and (delimiter != "\t" or "\t" not in line):
            continue
        try:
            tokens = _split_tokens(line, delimiter)
            if len(tokens) > len(fields):
                raise AxonError(f"Expected at most {len(fields)} fields, got {len(tokens)}")
            if v2:
                tokens.extend([""] * (len(fields) - len(tokens)))
                rows.append({name: read(token.strip(_SPACE)) for (name, read), token in zip(readers_v2, tokens)})
            else:
                rows.append(_v1_row(tokens, fields, readers_v1))
        except (ValueError, OverflowError, DecimalException) as error:
            raise AxonError(f"Line {number} in {schema.name!r}: {error}") from error
    raise AxonError(f"Missing {end!r} terminator for {schema.name!r}")


def _read_document(text: str) -> Document:  # NOSONAR - S3776: document parser
    if "\r" in text:
        text = text.replace("\r\n", "\n").replace("\r", "\n")
    lines = iter(enumerate(text.removeprefix("\ufeff").split("\n"), 1))
    document = Document([], [])
    legacy = {}
    for number, raw in lines:
        line = raw.strip(_SPACE)
        if not line:
            continue
        try:
            if match := _COMPACT.fullmatch(line):
                schema, columns, delimiter, v2, base = _parse_compact(match)
                document.schemas.append(schema)
                document.blocks.append(_read_block(lines, schema, columns, delimiter, v2, base, "~"))
                continue
            directive, rest = directive_match.groups() if (directive_match := _DIRECTIVE.fullmatch(line)) else ("", "")
            if directive == "@schema":
                columns = []
                for _, definition in lines:
                    definition = definition.strip(_SPACE)
                    if definition == "@end":
                        break
                    if definition:
                        columns.append(_parse_field(definition, ultra=False, v2=False))
                else:
                    raise AxonError("Missing '@end' terminator for schema")
                schema = Schema(rest.strip(_SPACE), tuple(column.field for column in columns))
                legacy[schema.name] = (schema, columns)
                document.schemas.append(schema)
            elif directive == "@data" and (match := _LEGACY_DATA.fullmatch(rest.strip(_SPACE))):
                name, metadata = match.groups()
                name = name.strip(_SPACE)
                if name not in legacy:
                    raise AxonError(f"Unknown schema {name!r}")
                schema, columns = legacy[name]
                delimiter, v2, base = _metadata(metadata or "")
                document.blocks.append(_read_block(lines, schema, columns, delimiter, v2, base, "@end"))
            else:
                raise AxonError(f"Expected an AXON header, got {line!r}")
        except (ValueError, OverflowError, DecimalException) as error:
            raise AxonError(f"Line {number}: {error}") from error
    return document


def parse(text: str | bytes) -> Document:
    """Parse compact v1, CompactLlm v2, or legacy AXON text."""
    if isinstance(text, bytes):
        try:
            text = text.decode("utf-8")
        except UnicodeDecodeError as error:
            raise AxonError("AXON text must be valid UTF-8") from error
    return _read_document(text)


def _validate_text_schema(schema: Schema, delimiter: str) -> None:
    if delimiter not in _DELIMITERS:
        raise AxonError(f"Unsupported delimiter {delimiter!r}")
    if schema.name != schema.name.strip(_SPACE) or any(char in schema.name for char in "[]\x60\r\n"):
        raise AxonError(f"Invalid text schema name {schema.name!r}")
    for field in schema.fields:
        if field.name != field.name.strip(_SPACE) or any(char in field.name for char in ',:[]{}()?="\\\r\n'):
            raise AxonError(f"Invalid text field name {field.name!r}")


def _quote_string(value: str) -> str:
    return '"' + value.translate(_ESCAPE) + '"'


def _cell_string(value: str, delimiter: str, first: bool) -> str:
    if not isinstance(value, str):
        raise AxonError(f"Expected a string, got {value!r}")
    if (
        value in ("", "_", "^", "~")
        or (first and value.startswith(("~", "@", "\x60")))
        or value[0].isspace()
        or value[-1].isspace()
        or delimiter in value
        or _CELL_SPECIAL.search(value)
    ):
        return _quote_string(value)
    return value


def _header_string(value: str) -> str:
    if value in ("", "_") or value != value.strip() or any(char in value for char in ',[]{}()="\\\r\n\t'):
        return _quote_string(value)
    return value


def _format_float(value: float) -> str:
    text = str(require_float(value))
    return _FLOAT_LITERALS.get(text, text.removesuffix(".0"))


def _format_decimal(value: Decimal) -> str:
    return format(require_decimal(value), "f")


def _format_bool(value: bool) -> str:
    return "1" if require_bool(value) else "0"


def _format_int(value: int) -> str:
    return str(require_int64(value))


_FORMAT = {"I": _format_int, "F": _format_float, "D": _format_decimal, "B": _format_bool}


def _declaration(field: Field, *, delta: bool = False, implicit_string: bool = False) -> str:
    kind = "" if implicit_string and field.type == "S" else ":" + field.type
    return field.name + kind + ("+" if delta else "") + ("?" if field.nullable else "")


def serialize(schema: Schema, rows: Iterable[Row], *, delimiter: str = "|") -> str:
    """Serialize rows as one compact AXON v1 block."""
    _validate_text_schema(schema, delimiter)
    fields = schema.fields
    writers = []
    for index, field in enumerate(fields):
        if field.type == "S":
            first = index == 0
            writer = lambda value, first=first: _cell_string(value, delimiter, first)
        elif field.type == "T":
            writer = lambda value: format_timestamp(*timestamp_parts(value))
        else:
            writer = _FORMAT[field.type]
        writers.append((field.name, writer))

    lines = []
    for row in rows:
        lines.append(delimiter.join(
            "_" if (value := row.get(name)) is None else write(value) for name, write in writers
        ))
    if lines and not fields:
        raise AxonError("A text block with rows requires at least one field")
    declarations = ",".join(map(_declaration, fields))
    metadata = delimiter if delimiter != "|" else ""
    return "\n".join([f"\x60{schema.name}[{len(lines)}{metadata}]({declarations})", *lines, "~", ""])


def _repeat_cells(tokens: list[str]) -> list[str]:
    previous = None
    result = []
    for token in tokens:
        result.append("^" if token == previous and len(token) > 1 else token)
        previous = token
    return result


def _cell_cost(suffix: str, tokens: list[str]) -> int:
    return len(suffix) + sum(map(len, tokens))


def _with_default(
    tokens: list[str], literals: list[str | None], elide: bool
) -> tuple[str, list[str]]:
    repeated = _repeat_cells(tokens)
    if not elide or len(tokens) < 3:
        return "", repeated
    default, count = Counter(literals).most_common(1)[0]
    if count < 3 or count * 2 < len(tokens):
        return "", repeated
    suffix = "=" + ("_" if default is None else _header_string(default))
    omitted = ["" if literal == default else token for literal, token in zip(literals, repeated)]
    if _cell_cost(suffix, omitted) < _cell_cost("", repeated):
        return suffix, omitted
    return "", repeated


def _string_plan(values: list[Scalar], delimiter: str, first: bool, elide: bool) -> tuple[str, list[str]]:
    tokens = ["_" if value is None else _cell_string(value, delimiter, first) for value in values]
    suffix, tokens = _with_default(tokens, values, elide)
    counts = Counter(value for value in values if value is not None)
    if len(values) < 4 or not 2 <= len(counts) <= 16:
        return suffix, tokens
    dictionary = [value for value, _ in counts.most_common()]
    lookup = {value: str(index) for index, value in enumerate(dictionary)}
    indices = [lookup.get(value) for value in values]
    dict_suffix, dict_tokens = _with_default(["_" if index is None else index for index in indices], indices, elide)
    dict_suffix = "[" + ",".join(map(_header_string, dictionary)) + "]" + dict_suffix
    if _cell_cost(dict_suffix, dict_tokens) < _cell_cost(suffix, tokens):
        return dict_suffix, dict_tokens
    return suffix, tokens


def _integer_deltas(values: list[Scalar], elide: bool) -> list[str]:
    previous = None
    tokens = []
    for value in values:
        if value is None:
            tokens.append("_")
            continue
        delta = value if previous is None else value - previous
        if not MIN_INT64 <= delta <= MAX_INT64:
            return []
        tokens.append("" if elide and previous is not None and delta == 1 else str(delta))
        previous = value
    return tokens


def _timestamp_deltas(
    values: list[tuple[datetime, int] | None], base: datetime, elide: bool
) -> list[str]:
    previous = None
    previous_delta = None
    tokens = []
    for timestamp in values:
        if timestamp is None:
            tokens.append("_")
            continue
        value, extra = timestamp
        if previous is None:
            tokens.append(format_relative_time(value, extra, base))
        elif value.microsecond != previous[0].microsecond or extra != previous[1]:
            tokens.append(format_relative_time(value, extra, base, reset=True))
            previous_delta = None
        else:
            delta = whole_seconds(value - previous[0])
            tokens.append("" if elide and delta == previous_delta else str(delta))
            previous_delta = delta
        previous = timestamp
    return tokens


def _compact_column(  # NOSONAR - S3776: compact column planner
    field: Field,
    values: list[Scalar],
    timestamps: list[tuple[datetime, int] | None] | None,
    base: datetime | None,
    delimiter: str,
    first: bool,
    elide: bool,
) -> tuple[str, list[str]]:
    header = _declaration(field, implicit_string=True)
    if field.type == "S":
        suffix, tokens = _string_plan(values, delimiter, first, elide)
        return header + suffix, tokens

    deltas = []
    if timestamps is not None:
        raw = [None if stamp is None else format_relative_time(*stamp, base) for stamp in timestamps]
        if base is not None and len(values) >= 3:
            deltas = _timestamp_deltas(timestamps, base, elide)
    else:
        formatter = _FORMAT[field.type]
        raw = [None if value is None else formatter(value) for value in values]
        if field.type in {"D", "F"}:
            raw = [
                value[1:] if value and value.startswith("0.") else
                "-" + value[2:] if value and value.startswith("-0.") else value
                for value in raw
            ]
        if field.type == "I" and len(values) >= 3:
            deltas = _integer_deltas(values, elide)
    suffix, tokens = _with_default(["_" if value is None else value for value in raw], raw, elide)
    if deltas and _cell_cost("+", deltas) < _cell_cost(suffix, tokens):
        return _declaration(field, delta=True), deltas
    return header + suffix, tokens


def serialize_compact_llm(schema: Schema, rows: Iterable[Row], *, delimiter: str = ",") -> str:
    """Serialize one AXON v2 CompactLlm block with automatic column compression."""
    _validate_text_schema(schema, delimiter)
    rows = list(rows)
    fields = schema.fields
    if rows and not fields:
        raise AxonError("A text block with rows requires at least one field")
    values = [[row.get(field.name) for row in rows] for field in fields]
    timestamps = {
        index: [None if value is None else timestamp_parts(value) for value in values[index]]
        for index, field in enumerate(fields)
        if field.type == "T"
    }
    base = min(
        (stamp[0] for column in timestamps.values() for stamp in column
         if stamp is not None and 2000 <= stamp[0].year <= 2099 and not stamp[0].microsecond and not stamp[1]),
        default=None,
    )
    metadata = delimiter + "v2"
    if base is not None:
        base = base.replace(hour=0, minute=0, second=0)
        metadata += "@" + base.strftime("%y%m%d")

    elide = len(fields) > 1
    headers, columns = [], []
    for index, field in enumerate(fields):
        first = index == 0
        # A tab-only row would be skipped as whitespace by some readers.
        omit = elide and (delimiter != "\t" or not first)
        header, tokens = _compact_column(field, values[index], timestamps.get(index), base, delimiter, first, omit)
        headers.append(header)
        columns.append(tokens)
    lines = [delimiter.join(tokens).rstrip(delimiter) or delimiter for tokens in zip(*columns)]
    declaration = ",".join(headers)
    return "\n".join([f"\x60{schema.name}[{len(rows)}{metadata}]({declaration})", *lines, "~", ""])
