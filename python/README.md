# AXON for Python

AXON for Python 3.11+ uses the standard library. It reads legacy `@schema` and `@data` documents and reads and writes compact AXON v1, AXON v2 `CompactLlm`, and Columnar Binary v3.

## Usage

Run the example from this directory or install the package with `python -m pip install .`.

```python
from decimal import Decimal

from axon import Compression, Field, Schema, deserialize_binary, parse
from axon import serialize, serialize_binary, serialize_compact_llm

schema = Schema("Product", (
    Field("id", "I"),
    Field("name"),
    Field("price", "D"),
    Field("stock", "I", nullable=True),
))
rows = [{"id": 1, "name": "Widget", "price": Decimal("12.50"), "stock": None}]

v1 = serialize(schema, rows)
v2 = serialize_compact_llm(schema, rows)
frame = serialize_binary(schema, rows, compression=Compression.GZIP)

assert parse(v1).blocks[0].rows == rows
assert parse(v2.encode("utf-8")).blocks[0].rows == rows
assert deserialize_binary(frame).blocks[0].rows == rows
```

`parse` accepts `str` or UTF-8 `bytes`. Both decoders return a `Document` with its schemas and a list of blocks. Each block contains a schema and its rows as dictionaries. `serialize` defaults to pipe-delimited text, and `serialize_compact_llm` defaults to comma-delimited text. Both also accept tab or semicolon delimiters.

| AXON type | Python type |
|-----------|-------------|
| `I` | `int` (signed 64-bit on write) |
| `S` | `str` |
| `F` | `float` |
| `D` | `decimal.Decimal` |
| `B` | `bool` |
| `T` | UTC `datetime.datetime`, or `axon.Timestamp` for sub-microsecond precision |
| `?` | `None` for a null cell |

Text timestamps retain up to nine fractional digits. Binary v3 timestamps use 100 ns ticks. A `Timestamp` contains a `datetime` and its remaining nanoseconds. Writers normalize offset-aware times to UTC and interpret naive datetimes as UTC.

Binary v3 supports null rows, null-cell bitmaps, packed booleans, integer and timestamp deltas, and .NET Decimal storage. Its field nullability reflects the presence of a column null bitmap. Use `Compression.GZIP` for the C# and Rust tag (`2`) and `Compression.GZIP_TAG_1` for the Go, Java, and TypeScript tag (`1`). The decoder reads GZip frames with either tag.

## Test and benchmark

```bash
python -m unittest discover -s tests -v
python benchmark.py
```

The benchmark verifies every row before timing. It uses the same 1,000 Employee rows and seven fields as C, Go, and Free Pascal. The timings are medians from seven interleaved samples of 100 operations on CPython 3.14.4 x64, Windows 11, and an Intel Core i9-13980HX. Text operations use Python strings and Binary v3 uses uncompressed bytes. [Benchmark source](./benchmark.py)

| Format | Serialize / Encode | Parse / Decode | Wire size |
|--------|-------------------:|---------------:|----------:|
| AXON v1 | 6,732.82 µs | 5,955.84 µs | 89,875 B |
| AXON v2 CompactLlm | 5,356.79 µs | 8,589.72 µs | 56,089 B |
| Columnar Binary v3 | 4,049.83 µs | 4,345.05 µs | 65,240 B |
