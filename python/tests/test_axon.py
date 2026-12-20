import gzip
import math
import unittest
from datetime import UTC, datetime, timedelta, timezone
from decimal import Decimal
from pathlib import Path

from axon import (
    AxonError,
    Compression,
    Field,
    Schema,
    Timestamp,
    deserialize_binary,
    parse,
    serialize,
    serialize_binary,
    serialize_compact_llm,
)


class TextTests(unittest.TestCase):
    def test_legacy_example(self):
        source = Path(__file__).resolve().parents[2] / "example.axon"
        document = parse(source.read_bytes())
        self.assertEqual([schema.name for schema in document.schemas], ["User", "Order", "OrderItem"])
        self.assertEqual([len(block.rows) for block in document.blocks], [5, 4, 7])
        self.assertIsNone(document.blocks[0].rows[1]["age"])
        self.assertEqual(document.blocks[1].rows[0]["timestamp"], datetime(2024, 11, 23, 10, 30, tzinfo=UTC))

    def test_legacy_tab_delimiter(self):
        source = "@schema R\nid:I\nname:S\n@end\n@data R[1\t]\n1\tBob\n@end\n"
        self.assertEqual(parse(source).blocks[0].rows, [{"id": 1, "name": "Bob"}])

    def test_text_formats_and_delimiters(self):
        schema = Schema("Escape", (Field("text", nullable=True), Field("id", "I", True)))
        rows = [
            {"text": value, "id": index if index % 2 else None}
            for index, value in enumerate(["éλ🦊", "_", "^", 'a"b', "c\\d", "~", "", "\t", "\r\n", "a,|;b", " x ", None])
        ]
        for encode in (serialize, serialize_compact_llm):
            for delimiter in ("|", ",", ";", "\t"):
                with self.subTest(format=encode.__name__, delimiter=delimiter):
                    wire = encode(schema, iter(rows), delimiter=delimiter).replace("\n", "\r\n")
                    document = parse(("\ufeff" + wire).encode("utf-8"))
                    self.assertEqual(document.blocks[0].schema, schema)
                    self.assertEqual(document.blocks[0].rows, rows)
        decoded = parse('X[2]{name,id:I}\n"a""b"|1\na\\|b|2\n~\n')
        self.assertEqual(decoded.blocks[0].rows, [{"name": 'a"b', "id": 1}, {"name": "a|b", "id": 2}])

    def test_v2_wire_markers(self):
        document = parse(
            'Events[6,v2@250301]{id:I+?,dept:S["A,B","q\\\"x","]"]?=0,active:B=1,ts:T+}\n'
            "100,,,0+28800\n"
            ",1,0,3600\n"
            "_,^,,\n"
            ",2,0,1+0\n"
            "-5,_\n"
            '0,"2",,08:00:00.123456789Z\n'
            "~\n"
        )
        base = datetime(2025, 3, 1, tzinfo=UTC)
        expected = [
            {"id": 100, "dept": "A,B", "active": True, "ts": base + timedelta(hours=8)},
            {"id": 101, "dept": 'q"x', "active": False, "ts": base + timedelta(hours=9)},
            {"id": None, "dept": 'q"x', "active": True, "ts": base + timedelta(hours=10)},
            {"id": 102, "dept": "]", "active": False, "ts": base + timedelta(days=1)},
            {"id": 97, "dept": None, "active": True, "ts": None},
            {"id": 97, "dept": "]", "active": True, "ts": Timestamp(base.replace(hour=8, microsecond=123456), 789)},
        ]
        self.assertEqual(document.blocks[0].rows, expected)

    def test_v2_encoder_uses_compression(self):
        schema = Schema("Events", (Field("id", "I"), Field("dept"), Field("ts", "T"), Field("enabled", "B")))
        base = datetime(2024, 1, 1, 9, tzinfo=UTC)
        rows = [
            {"id": 1000 + index, "dept": ["Engineering", "Operations", "Marketing"][index % 3],
             "ts": base + timedelta(hours=index), "enabled": index % 5 != 0}
            for index in range(30)
        ]
        text = serialize_compact_llm(schema, rows)
        header = text.split("\n", 1)[0]
        for marker in ("v2@240101", "id:I+", "dept[", "ts:T+", "enabled:B=1"):
            self.assertIn(marker, header)
        self.assertLess(len(text), len(serialize(schema, rows)))
        self.assertEqual(parse(text).blocks[0].rows, rows)

    def test_single_column_and_all_default_rows(self):
        for values in (["", "", None, "^"], ["default"] * 9):
            schema = Schema("S", (Field("value", nullable=True),))
            rows = [{"value": value} for value in values]
            self.assertEqual(parse(serialize_compact_llm(schema, rows)).blocks[0].rows, rows)
        schema = Schema("S", (Field("a", "B"), Field("b", "I", True)))
        rows = [{"a": True, "b": None}] * 8
        text = serialize_compact_llm(schema, rows, delimiter="\t")
        self.assertTrue(all(line.strip() for line in text.splitlines()))
        self.assertEqual(parse(text).blocks[0].rows, rows)

    def test_tab_after_omitted_cell_can_precede_tilde_value(self):
        source = "R[2\tv2](i:I+,s)\n1000\tx\n\t~\n~\n"
        self.assertEqual(parse(source).blocks[0].rows, [{"i": 1000, "s": "x"}, {"i": 1001, "s": "~"}])

    def test_float_text_wire_values(self):
        schema = Schema("F", (Field("f", "F"),))
        for encode in (serialize, serialize_compact_llm):
            wire = encode(schema, [{"f": float("inf")}, {"f": float("-inf")}, {"f": float("nan")}])
            self.assertIn("\nInfinity\n-Infinity\nNaN\n", wire)
            rows = parse(wire).blocks[0].rows
            self.assertEqual(rows[:2], [{"f": float("inf")}, {"f": float("-inf")}])
            self.assertTrue(math.isnan(rows[2]["f"]))
        wire = "F[2](f:F)\n-0x0p+0\n0x1.8p+1\n~\n"
        rows = parse(wire).blocks[0].rows
        self.assertEqual(math.copysign(1, rows[0]["f"]), -1)
        self.assertEqual(rows[1]["f"], 3.0)

    def test_fractional_seconds_and_signed_deltas(self):
        schema = Schema("R", (Field("i", "I"), Field("t", "T"), Field("d", "D")))
        utc = datetime(2025, 2, 1, tzinfo=UTC)
        zone = timezone(timedelta(hours=2))
        rows = [
            {"i": -(1 << 63), "t": utc.astimezone(zone), "d": Decimal("0.1250")},
            {"i": (1 << 63) - 1, "t": Timestamp(utc, 123), "d": Decimal("-0.1250")},
            {"i": 0, "t": Timestamp(utc - timedelta(days=1), 123), "d": Decimal("-0.1250")},
        ]
        for encode in (serialize, serialize_compact_llm):
            self.assertEqual(parse(encode(schema, rows)).blocks[0].rows, rows)

    def test_invalid_text(self):
        for wire in ('R[1](i:I,i:S)\n~', "R[1](i:I)\nNaN\n~", 'R[1](s:S)\n"abc\n~', "R[1](s:S)\nx"):
            with self.subTest(wire=wire):
                with self.assertRaises(AxonError):
                    parse(wire)


class BinaryTests(unittest.TestCase):
    def test_binary_all_scalars_and_null_bitmaps(self):
        schema = Schema("Sample", (
            Field("i", "I"), Field("s", "S", True), Field("f", "F"), Field("d", "D"),
            Field("b", "B", True), Field("t", "T"),
        ))
        base = datetime(1970, 1, 1, tzinfo=UTC)
        rows = [
            None if index == 2 else {
                "i": -(1 << 63) if index % 2 else (1 << 63) - 1,
                "s": "żółć" if index % 2 else None,
                "f": index / 8,
                "d": Decimal("-79228162514264337593543950335") if index % 2 else Decimal("1e-28"),
                "b": None if index == 10 else index % 3 == 0,
                "t": Timestamp(base + timedelta(seconds=index - 10), 700),
            }
            for index in range(18)
        ]
        for compression in Compression:
            with self.subTest(compression=compression):
                wire = serialize_binary(schema, iter(rows), compression=compression)
                self.assertEqual(wire[:2], bytes([3, 4 | compression]))
                self.assertEqual(deserialize_binary(wire).blocks[0].schema, schema)
                self.assertEqual(deserialize_binary(wire).blocks[0].rows, rows)

    def test_binary_empty_rows_and_text_frames(self):
        schema = Schema("S", (Field("b", "B"), Field("t", "T")))
        for rows in ([], [None, None]):
            self.assertEqual(deserialize_binary(serialize_binary(schema, rows)).blocks[0].rows, rows)
        body = b"\x60S[1](b:B,t:T)\n1|2025-03-01T00:00:00Z\n~\n"
        raw = b"\x03\x08" + body
        self.assertEqual(deserialize_binary(raw), parse(body))
        for compression in (Compression.GZIP, Compression.GZIP_TAG_1):
            gzipped = bytes([3, 8 | compression, len(body)]) + gzip.compress(body, mtime=0)
            self.assertEqual(deserialize_binary(gzipped), parse(body))

    def test_binary_int32_delta_and_float32(self):
        frame = bytes.fromhex("03 00 01 52 02 01 69 02 02 01 66 05 00 02 14 09 00 00 c0 3f 00 00 00 c0")
        block, = deserialize_binary(frame).blocks
        self.assertEqual(block.schema, Schema("R", (Field("i", "I"), Field("f", "F"))))
        self.assertEqual(block.rows, [{"i": 10, "f": 1.5}, {"i": 5, "f": -2.0}])

    def test_bad_binary_frames(self):
        schema = Schema("R", (Field("i", "I"),))
        binary = serialize_binary(schema, [{"i": 2000}, {"i": -4}])
        invalid = [binary[:end] for end in range(len(binary))]
        invalid.extend((b"\x03\x02", b"\x03\x01\x00bad-gzip", b"\x03\x00" + b"\x80" * 6, binary + b"\x00"))
        for frame in invalid:
            with self.subTest(frame=frame.hex()):
                with self.assertRaises(AxonError):
                    deserialize_binary(frame)

    def test_unrepresentable_decimal_and_timestamp(self):
        decimal_schema = Schema("D", (Field("d", "D"),))
        decimal_rows = [{"d": Decimal("1e-29")}]
        with self.assertRaises(AxonError):
            serialize_binary(decimal_schema, decimal_rows)
        ts_schema = Schema("T", (Field("t", "T"),))
        ts_rows = [{"t": Timestamp(datetime(2025, 1, 1, tzinfo=UTC), 1)}]
        with self.assertRaises(AxonError):
            serialize_binary(ts_schema, ts_rows)


if __name__ == "__main__":
    unittest.main()
