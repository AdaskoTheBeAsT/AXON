import re
from datetime import UTC, datetime, time, timedelta
from decimal import Decimal

from ._model import AxonError, Timestamp

MIN_INT64 = -(1 << 63)
MAX_INT64 = (1 << 63) - 1
INTEGER = re.compile(r"[+-]?\d+", re.ASCII)
_RELATIVE_TIME = re.compile(r"([+-]?\d+)\+([+-]?\d+)", re.ASCII)
_FRACTION = re.compile(r"\d{2}:?\d{2}:?\d{2}[.,](\d{7,})", re.ASCII)
_SECONDS_PER_DAY = 86_400


def require_int64(value: int) -> int:
    if type(value) is not int or not MIN_INT64 <= value <= MAX_INT64:
        raise AxonError(f"Expected a signed 64-bit integer, got {value!r}")
    return value


def require_decimal(value: Decimal | int) -> Decimal:
    if type(value) is int:
        value = Decimal(value)
    if not isinstance(value, Decimal) or not value.is_finite():
        raise AxonError(f"Expected a finite Decimal, got {value!r}")
    return value


def require_float(value: float | int) -> float:
    if type(value) not in (float, int):
        raise AxonError(f"Expected a float, got {value!r}")
    return float(value)


def require_bool(value: bool) -> bool:
    if type(value) is not bool:
        raise AxonError(f"Expected a bool, got {value!r}")
    return value


def timestamp_parts(value: datetime | Timestamp) -> tuple[datetime, int]:
    extra = 0
    if isinstance(value, Timestamp):
        value, extra = value.value, value.extra_nanoseconds
    if not isinstance(value, datetime):
        raise AxonError(f"Expected a datetime, got {value!r}")
    if value.tzinfo is not UTC:
        value = value.replace(tzinfo=UTC) if value.utcoffset() is None else value.astimezone(UTC)
    return value, extra


def parse_int(text: str) -> int:
    if INTEGER.fullmatch(text) is None:
        raise AxonError(f"Invalid integer {text!r}")
    return require_int64(int(text))


def parse_bool(text: str) -> bool:
    match text.lower():
        case "1" | "+" | "true":
            return True
        case "0" | "-" | "false":
            return False
        case _:
            raise AxonError(f"Invalid boolean {text!r}")


def parse_base_date(text: str) -> datetime:
    if not text.isascii() or not text.isdigit() or len(text) not in (6, 8):
        raise AxonError(f"Invalid base date {text!r}")
    if len(text) == 6:
        text = "20" + text
    return datetime(int(text[:4]), int(text[4:6]), int(text[6:]), tzinfo=UTC)


def parse_timestamp(text: str, base: datetime | None) -> datetime | Timestamp:  # NOSONAR - S3776: multi-format timestamp parser
    if base is not None:
        if match := _RELATIVE_TIME.fullmatch(text):
            return base + timedelta(days=int(match[1]), seconds=int(match[2]))
        if INTEGER.fullmatch(text):
            if text.isdigit():
                if len(text) == 6:
                    try:
                        return parse_base_date(text)
                    except ValueError:
                        pass
                if len(text) == 12:
                    day = parse_base_date(text[:6])
                    return day.replace(hour=int(text[6:8]), minute=int(text[8:10]), second=int(text[10:]))
            return base + timedelta(days=int(text))

    extra = 0
    if "." in text or "," in text:
        if match := _FRACTION.search(text):
            digits = match[1]
            if digits[9:].strip("0"):
                raise AxonError("Timestamp precision exceeds nanoseconds")
            extra = int(digits[6:9].ljust(3, "0"))

    if text.endswith("z"):
        text = text[:-1] + "Z"
    if base is not None and len(text) >= 8 and text[2] == ":" and text[5] == ":":
        value = datetime.combine(base.date(), time.fromisoformat(text))
    else:
        value = datetime.fromisoformat(text)
    value, _ = timestamp_parts(value)
    return Timestamp(value, extra) if extra else value


def format_timestamp(value: datetime, extra: int) -> str:
    if extra:
        full = value.isoformat(timespec="microseconds")[:-6]
        return (full + f"{extra:03d}").rstrip("0") + "Z"
    return value.isoformat()[:-6] + "Z"


def format_relative_time(
    value: datetime, extra: int, base: datetime | None, *, reset: bool = False
) -> str:
    if base is None or value.microsecond or extra:
        return format_timestamp(value, extra)
    offset = value - base
    if reset or offset.seconds or 100_000 <= offset.days <= 999_999:
        return f"{offset.days}+{offset.seconds}"
    return str(offset.days)


def whole_seconds(offset: timedelta) -> int:
    return offset.days * _SECONDS_PER_DAY + offset.seconds
