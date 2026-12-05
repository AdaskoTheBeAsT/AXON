"""Time the AXON codecs on the 1,000-row Employee fixture used by C, Go, and Pascal."""

import argparse
import platform
from datetime import UTC, datetime, timedelta
from statistics import median
from timeit import Timer

from axon import Field, Schema, deserialize_binary, parse, serialize, serialize_binary, serialize_compact_llm


def employees() -> tuple[Schema, list[dict]]:
    schema = Schema("Employee", (
        Field("id", "I"),
        Field("name"),
        Field("email"),
        Field("department"),
        Field("salary", "F"),
        Field("active", "B"),
        Field("joined", "T"),
    ))
    departments = ("Engineering", "Product", "Operations", "Sales")
    base = datetime(2024, 1, 1, 9, tzinfo=UTC)
    rows = [
        {
            "id": 1001 + index,
            "name": f"Employee {index + 1}",
            "email": f"employee{index + 1}@company.example.com",
            "department": departments[index % len(departments)],
            "salary": 85_000.0 + (index % 50) * 1250.5,
            "active": index % 5 != 0,
            "joined": base + timedelta(hours=index),
        }
        for index in range(1000)
    ]
    return schema, rows


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iterations", type=int, default=100, help="operations per sample")
    parser.add_argument("--repeat", type=int, default=7, help="number of timed samples")
    args = parser.parse_args()
    if args.iterations < 1 or args.repeat < 1:
        parser.error("--iterations and --repeat must be positive")

    schema, rows = employees()
    v1 = serialize(schema, rows)
    v2 = serialize_compact_llm(schema, rows)
    binary = serialize_binary(schema, rows)
    for label, decoded in (
        ("v1", parse(v1)),
        ("v2 CompactLlm", parse(v2)),
        ("Binary v3", deserialize_binary(binary)),
    ):
        block, = decoded.blocks
        if block.schema != schema or block.rows != rows:
            raise RuntimeError(f"{label} round-trip failed")

    timers = [
        ("v1 Serialize", Timer(lambda: serialize(schema, rows))),
        ("v1 Parse", Timer(lambda: parse(v1))),
        ("v2 CompactLlm Serialize", Timer(lambda: serialize_compact_llm(schema, rows))),
        ("v2 CompactLlm Parse", Timer(lambda: parse(v2))),
        ("Binary v3 Encode", Timer(lambda: serialize_binary(schema, rows))),
        ("Binary v3 Decode", Timer(lambda: deserialize_binary(binary))),
    ]

    runtime = f"{platform.python_implementation()} {platform.python_version()}"
    print(f"{runtime} | {platform.system()} {platform.release()} {platform.machine()}", flush=True)
    print(
        f"{len(rows):,} Employees x {len(schema.fields)} columns, {args.repeat} x {args.iterations} operations",
        flush=True,
    )
    print(f"Payload bytes: v1 {len(v1.encode('utf-8')):,}, v2 {len(v2.encode('utf-8')):,}, Binary v3 {len(binary):,}")
    print("Round trips verified. Measuring median microseconds per operation.", flush=True)
    samples = {name: [] for name, _ in timers}
    for _, timer in timers:
        timer.timeit(number=5)
    for sample_index in range(args.repeat):
        offset = sample_index % len(timers)
        for name, timer in timers[offset:] + timers[:offset]:
            samples[name].append(timer.timeit(number=args.iterations))
    for name, elapsed in samples.items():
        print(f"{name:25} {median(elapsed) * 1_000_000 / args.iterations:9,.2f}")


if __name__ == "__main__":
    main()
