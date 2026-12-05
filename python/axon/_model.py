from collections.abc import Mapping
from dataclasses import dataclass
from datetime import datetime
from decimal import Decimal


class AxonError(ValueError):
    """An invalid AXON document, schema, or value."""


@dataclass(frozen=True, slots=True)
class Field:
    name: str
    type: str = "S"
    nullable: bool = False

    def __post_init__(self) -> None:
        if not self.name or not self.name.strip():
            raise AxonError("A field requires a name")
        if self.type not in {"S", "I", "F", "D", "B", "T"}:
            raise AxonError(f"Unknown AXON type {self.type!r}")


@dataclass(frozen=True, slots=True)
class Schema:
    name: str
    fields: tuple[Field, ...]

    def __post_init__(self) -> None:
        if not self.name or not self.name.strip():
            raise AxonError("A schema requires a name")
        fields = tuple(self.fields)
        if len({field.name for field in fields}) != len(fields):
            raise AxonError(f"Duplicate field name in schema {self.name!r}")
        object.__setattr__(self, "fields", fields)


@dataclass(frozen=True, slots=True)
class Timestamp:
    """A datetime with additional nanoseconds within its last microsecond."""

    value: datetime
    extra_nanoseconds: int

    def __post_init__(self) -> None:
        if (
            not isinstance(self.value, datetime)
            or type(self.extra_nanoseconds) is not int
            or not 1 <= self.extra_nanoseconds <= 999
        ):
            raise AxonError("Timestamp requires a datetime and 1 to 999 extra nanoseconds")


Scalar = str | int | float | Decimal | bool | datetime | Timestamp | None
Row = Mapping[str, Scalar]


@dataclass(slots=True)
class DataBlock:
    schema: Schema
    rows: list[dict[str, Scalar] | None]


@dataclass(slots=True)
class Document:
    schemas: list[Schema]
    blocks: list[DataBlock]
