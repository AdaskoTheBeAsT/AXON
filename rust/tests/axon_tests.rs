use std::borrow::Cow;

use axon_parser::{
    AxonDecimal, AxonError, AxonOptions, AxonRow, AxonTimestamp, AxonType, AxonValue,
    BorrowedValue, CompressionAlgorithm, Delimiter, TimestampKind, compress_gzip,
    compress_zstd, compress_zstd_with_dict, decompress_gzip,
    decompress_zstd_with_dict, deserialize_binary, deserialize_binary_borrowed, deserialize_rows,
    deserialize_rows_borrowed, deserialize_rows_borrowed_bytes, deserialize_rows_bytes,
    deserialize_zstd, for_each_row, parse, parse_borrowed, serialize_binary,
    serialize_binary_compressed, serialize_rows, serialize_rows_into, serialize_rows_to_string,
    serialize_rows_with_options, serialize_zstd, train_zstd_dictionary,
};

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "AllTypes")]
struct AllTypes {
    a_i8: i8,
    a_i16: i16,
    a_i32: i32,
    a_i64: i64,
    a_u8: u8,
    a_u16: u16,
    a_u32: u32,
    a_u64: u64,
    a_f32: f32,
    a_f64: f64,
    a_bool: bool,
    a_str: String,
    a_bytes: Vec<u8>,
    a_ts: AxonTimestamp,
    a_dec: AxonDecimal,
    opt_i32: Option<i32>,
    opt_str: Option<String>,
    opt_bool: Option<bool>,
    opt_ts: Option<AxonTimestamp>,
    opt_dec: Option<AxonDecimal>,
    #[axon(skip)]
    skipped: u32,
}

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "Person")]
struct Person {
    id: i32,
    #[axon(rename = "full_name")]
    name: String,
    dept: String,
    score: AxonDecimal,
    active: bool,
    created: AxonTimestamp,
}

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "Person")]
struct PersonBorrowed<'a> {
    id: i32,
    #[axon(rename = "full_name")]
    name: &'a str,
    dept: Cow<'a, str>,
    score: AxonDecimal,
    active: bool,
    created: AxonTimestamp,
}

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "Single")]
struct SingleCol {
    val: String,
}

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "RenamedSubset")]
struct PersonSubset<'a> {
    dept: &'a str,
    #[axon(rename = "full_name")]
    name: &'a str,
}

fn sample_people() -> Vec<Person> {
    vec![
        Person {
            id: 1001,
            name: "Alice Smith".into(),
            dept: "Engineering".into(),
            score: AxonDecimal::from_scaled_i64(9875, 2),
            active: true,
            created: AxonTimestamp::from_utc_ymd_hms(2025, 3, 15, 9, 0, 0),
        },
        Person {
            id: 1002,
            name: "Bob Johnson".into(),
            dept: "Engineering".into(),
            score: AxonDecimal::from_scaled_i64(8500, 2),
            active: true,
            created: AxonTimestamp::from_utc_ymd_hms(2025, 3, 16, 9, 0, 0),
        },
        Person {
            id: 1003,
            name: "Carol Davis".into(),
            dept: "Sales".into(),
            score: AxonDecimal::from_scaled_i64(50, 2),
            active: false,
            created: AxonTimestamp::from_utc_ymd_hms(2025, 3, 17, 9, 0, 0),
        },
        Person {
            id: 1004,
            name: "Dave Wilson".into(),
            dept: "Engineering".into(),
            score: AxonDecimal::from_scaled_i64(-25, 2),
            active: true,
            created: AxonTimestamp::from_utc_ymd_hms(2025, 3, 18, 9, 0, 0),
        },
    ]
}

#[test]
fn all_scalar_types_roundtrip_v1_v2_and_binary_v3() {
    let rows = vec![
        AllTypes {
            a_i8: i8::MIN,
            a_i16: i16::MIN,
            a_i32: i32::MIN,
            a_i64: i64::MIN,
            a_u8: u8::MAX,
            a_u16: u16::MAX,
            a_u32: u32::MAX,
            a_u64: u64::MAX,
            a_f32: 3.25,
            a_f64: -123456.7890123,
            a_bool: true,
            a_str: "Hello, World!".into(),
            a_bytes: vec![0, 1, 2, 254, 255, 42],
            a_ts: AxonTimestamp::from_utc_ymd_hms_ticks(2024, 2, 29, 23, 59, 59, 1_234_567),
            a_dec: AxonDecimal::new(123_456_789_012_345_678_901_234i128, 6),
            opt_i32: Some(-99),
            opt_str: Some("present".into()),
            opt_bool: Some(true),
            opt_ts: Some(AxonTimestamp::from_utc_ymd_hms(2000, 1, 1, 0, 0, 0)),
            opt_dec: Some(AxonDecimal::from_scaled_i64(-50, 2)),
            skipped: 0,
        },
        AllTypes {
            a_i8: i8::MAX,
            a_i16: i16::MAX,
            a_i32: i32::MAX,
            a_i64: i64::MAX,
            a_u8: 0,
            a_u16: 0,
            a_u32: 0,
            a_u64: 0,
            a_f32: -0.5,
            a_f64: 0.0,
            a_bool: false,
            a_str: "line1\nline2\t\"quoted\"\\pipe|comma,^".into(),
            a_bytes: vec![],
            a_ts: AxonTimestamp {
                ticks: AxonTimestamp::from_utc_ymd_hms(2026, 6, 1, 12, 30, 0).ticks,
                kind: TimestampKind::Unspecified,
            },
            a_dec: AxonDecimal::new(-9999999999999999999999999999i128, 28),
            opt_i32: None,
            opt_str: None,
            opt_bool: None,
            opt_ts: None,
            opt_dec: None,
            skipped: 0,
        },
    ];

    // v1 Pipe, Comma, Tab
    for delim in [Delimiter::Pipe, Delimiter::Comma, Delimiter::Tab] {
        let mut opts = AxonOptions::v1_default();
        opts.delimiter = delim;
        let text = serialize_rows_to_string(&rows, &opts).unwrap();
        let decoded: Vec<AllTypes> = deserialize_rows(&text, true).unwrap();
        assert_eq!(decoded, rows, "v1 roundtrip failed for {delim:?}");
    }

    // v2 CompactLlm
    let v2 = serialize_rows_to_string(&rows, &AxonOptions::compact_llm()).unwrap();
    let decoded_v2: Vec<AllTypes> = deserialize_rows(&v2, true).unwrap();
    assert_eq!(decoded_v2, rows);

    // Binary v3 (None, Zstd, GZip)
    for alg in [
        CompressionAlgorithm::None,
        CompressionAlgorithm::Zstandard,
        CompressionAlgorithm::GZip,
    ] {
        let bin = serialize_binary_compressed(&rows, alg, 3).unwrap();
        let decoded_bin: Vec<AllTypes> = deserialize_binary(&bin).unwrap();
        assert_eq!(decoded_bin, rows, "Binary v3 roundtrip failed for {alg:?}");
    }
}

#[test]
fn zero_copy_borrowed_pointers_alias_input_buffer() {
    let people = sample_people();
    let text = serialize_rows_to_string(&people, &AxonOptions::v1_default()).unwrap();
    let borrowed: Vec<PersonBorrowed<'_>> = deserialize_rows_borrowed(&text, true).unwrap();

    assert_eq!(borrowed.len(), people.len());
    let base_ptr = text.as_ptr() as usize;
    let end_ptr = base_ptr + text.len();

    for (b, o) in borrowed.iter().zip(people.iter()) {
        assert_eq!(b.id, o.id);
        assert_eq!(b.name, o.name);
        assert_eq!(b.dept.as_ref(), o.dept);
        assert!(matches!(b.dept, Cow::Borrowed(_)));
        assert_eq!(b.score, o.score);
        assert_eq!(b.active, o.active);
        assert_eq!(b.created, o.created);

        let name_ptr = b.name.as_ptr() as usize;
        assert!(
            name_ptr >= base_ptr && name_ptr + b.name.len() <= end_ptr,
            "Borrowed &str must point directly into input string"
        );
    }

    // Also test borrowed deserialization from raw UTF-8 bytes
    let borrowed_bytes: Vec<PersonBorrowed<'_>> =
        deserialize_rows_borrowed_bytes(text.as_bytes(), true).unwrap();
    assert_eq!(borrowed_bytes, borrowed);

    // Also test Binary v3 zero-copy borrowed!
    let bin = serialize_binary(&people).unwrap();
    let bin_borrowed: Vec<PersonBorrowed<'_>> = deserialize_binary_borrowed(&bin).unwrap();
    let bin_start = bin.as_ptr() as usize;
    let bin_end = bin_start + bin.len();
    for (b, o) in bin_borrowed.iter().zip(people.iter()) {
        assert_eq!(b.name, o.name);
        let p = b.name.as_ptr() as usize;
        assert!(p >= bin_start && p + b.name.len() <= bin_end);
    }
}

#[test]
fn reordered_and_subset_column_mapping() {
    let people = sample_people();
    let text = serialize_rows_to_string(&people, &AxonOptions::v1_default()).unwrap();

    // PersonSubset has fields in reversed order (dept, full_name) and ignores 4 other columns
    let sub: Vec<PersonSubset<'_>> = deserialize_rows_borrowed(&text, true).unwrap();
    assert_eq!(sub.len(), 4);
    assert_eq!(sub[0].name, "Alice Smith");
    assert_eq!(sub[0].dept, "Engineering");
    assert_eq!(sub[2].name, "Carol Davis");
    assert_eq!(sub[2].dept, "Sales");

    // Binary v3 column skipping + reordering
    let bin = serialize_binary(&people).unwrap();
    let sub_bin: Vec<PersonSubset<'_>> = deserialize_binary_borrowed(&bin).unwrap();
    assert_eq!(sub_bin, sub);
}

#[test]
fn escaping_quoting_and_special_edge_cases() {
    let tricky = vec![
        SingleCol { val: "".into() },
        SingleCol { val: "_".into() },
        SingleCol { val: "^".into() },
        SingleCol { val: "~end".into() },
        SingleCol { val: "@schema".into() },
        SingleCol { val: "`header".into() },
        SingleCol { val: " leading space".into() },
        SingleCol { val: "trailing space ".into() },
        SingleCol { val: "a|b,c\td".into() },
        SingleCol { val: "quote\"and\\slash".into() },
        SingleCol { val: "multi\nline\r\nvalue".into() },
        SingleCol { val: "UTF-8: café 日本語 🚀".into() },
    ];

    for delim in [Delimiter::Pipe, Delimiter::Comma, Delimiter::Tab] {
        let mut opts = AxonOptions::v1_default();
        opts.delimiter = delim;
        let text = serialize_rows_to_string(&tricky, &opts).unwrap();
        let decoded: Vec<SingleCol> = deserialize_rows(&text, true).unwrap();
        assert_eq!(decoded, tricky, "tricky v1 failed for {delim:?}:\n{text}");
    }

    let v2 = serialize_rows_to_string(&tricky, &AxonOptions::compact_llm()).unwrap();
    let decoded_v2: Vec<SingleCol> = deserialize_rows(&v2, true).unwrap();
    assert_eq!(decoded_v2, tricky, "tricky v2 failed:\n{v2}");
}

#[test]
fn simd_boundary_lengths_0_through_70() {
    // Tests scalar (<8), SWAR (8..15), SSE2 (16..31), AVX2 (32..63), and multi-vector (>=64)
    for len in 0..=70 {
        let s: String = (0..len)
            .map(|i| (b'a' + (i % 26) as u8) as char)
            .collect();
        let rows = vec![
            Person {
                id: len,
                name: s.clone(),
                dept: format!("D{len}"),
                score: AxonDecimal::from_scaled_i64(len as i64 * 100 + 5, 2),
                active: len % 2 == 0,
                created: AxonTimestamp::from_utc_ymd_hms(2025, 1, 1, 0, 0, 0),
            },
        ];
        let text = serialize_rows_to_string(&rows, &AxonOptions::v1_default()).unwrap();
        let borrowed: Vec<PersonBorrowed<'_>> = deserialize_rows_borrowed(&text, true).unwrap();
        assert_eq!(borrowed[0].name, s, "failed at string len={len}");
        assert_eq!(borrowed[0].id, len);
    }
}

#[test]
fn more_than_64_columns_uses_slow_path_cleanly() {
    let mut header = String::from("`Wide[2](");
    let mut r1 = String::new();
    let mut r2 = String::new();
    for c in 0..72 {
        if c > 0 {
            header.push(',');
            r1.push('|');
            r2.push('|');
        }
        header.push_str(&format!("c{c}:I"));
        r1.push_str(&c.to_string());
        r2.push_str(&(c * 10).to_string());
    }
    header.push_str(")\n");
    let doc_text = format!("{header}{r1}\n{r2}\n~");
    let doc = parse_borrowed(&doc_text, true).unwrap();
    assert_eq!(doc.blocks.len(), 1);
    assert_eq!(doc.blocks[0].row_count, 2);
    assert_eq!(doc.blocks[0].schema.fields.len(), 72);
    assert_eq!(doc.blocks[0].get(0, 71), &BorrowedValue::Integer(71));
    assert_eq!(doc.blocks[0].get(1, 71), &BorrowedValue::Integer(710));
}

#[test]
fn v2_compact_llm_features_active_and_lossless() {
    let mut rows = Vec::new();
    let base = AxonTimestamp::from_utc_ymd_hms(2025, 1, 1, 0, 0, 0);
    let depts = ["Engineering", "Engineering", "Engineering", "Sales", "Support"];
    for i in 0..40 {
        rows.push(Person {
            id: 100 + i,
            name: format!("User {}", i),
            dept: depts[(i as usize) % depts.len()].into(),
            score: AxonDecimal::from_scaled_i64(if i % 4 == 0 { 50 } else { 10000 + i as i64 }, 2),
            active: i % 10 != 0,
            created: AxonTimestamp {
                ticks: base.ticks + (i as i64) * AxonTimestamp::TICKS_PER_DAY,
                kind: TimestampKind::Utc,
            },
        });
    }

    let v1 = serialize_rows_to_string(&rows, &AxonOptions::v1_default()).unwrap();
    let v2 = serialize_rows_to_string(&rows, &AxonOptions::compact_llm()).unwrap();

    assert!(v2.contains(",v2"), "Expected v2 marker in header: {v2}");
    assert!(v2.contains("id:I+"), "Expected delta int column in header: {v2}");
    assert!(v2.contains("created:T+"), "Expected delta timestamp column in header: {v2}");
    assert!(v2.contains("active:B=1"), "Expected boolean default in header: {v2}");
    assert!(v2.len() < v1.len(), "v2 ({}) should be smaller than v1 ({})", v2.len(), v1.len());

    // Typed owned roundtrip
    let decoded: Vec<Person> = deserialize_rows(&v2, true).unwrap();
    assert_eq!(decoded, rows);

    // Dynamic BorrowedDocument parse of v2
    let doc = parse_borrowed(&v2, true).unwrap();
    assert_eq!(doc.blocks.len(), 1);
    assert_eq!(doc.blocks[0].row_count, 40);
    assert_eq!(doc.blocks[0].get(0, 0), &BorrowedValue::Integer(100));
    assert_eq!(doc.blocks[0].get(39, 0), &BorrowedValue::Integer(139));
    assert_eq!(doc.blocks[0].get(0, 4), &BorrowedValue::Boolean(false));
    assert_eq!(doc.blocks[0].get(1, 4), &BorrowedValue::Boolean(true));

    // Zero-copy borrowed mode should cleanly reject v2 dynamic blocks
    let err = deserialize_rows_borrowed::<PersonBorrowed<'_>>(&v2, true).unwrap_err();
    assert!(matches!(err, AxonError::InvalidV2Data(_)));
}

#[test]
fn legacy_schema_data_and_crlf_and_streaming() {
    let legacy = "@schema Users\r\n  id: I\r\n  name: S\r\n  active: B\r\n@end\r\n\r\n@data Users\r\n1|Alice|1\r\n2|Bob|0\r\n@end\r\n";

    let parsed = parse(legacy).unwrap();
    assert_eq!(parsed.schemas.len(), 1);
    assert_eq!(parsed.data_blocks.len(), 1);
    assert_eq!(parsed.data_blocks[0].rows.len(), 2);
    assert_eq!(parsed.data_blocks[0].rows[0].get("id"), Some(&AxonValue::Integer(1)));
    assert_eq!(parsed.data_blocks[0].rows[1].get("active"), Some(&AxonValue::Boolean(false)));

    let mut streamed = Vec::new();
    for_each_row(legacy.as_bytes(), true, |schema, row_idx, line| {
        assert_eq!(schema.name, "Users");
        streamed.push((row_idx, std::str::from_utf8(line).unwrap().to_owned()));
        Ok(())
    })
    .unwrap();
    assert_eq!(
        streamed,
        vec![
            (0, "1|Alice|1".to_owned()),
            (1, "2|Bob|0".to_owned()),
        ]
    );
}

#[test]
fn strict_mode_errors() {
    // Row count mismatch
    let bad_rows = "`T[3](id:I,name:S)\n1|A\n2|B\n~";
    assert!(matches!(
        parse_borrowed(bad_rows, true),
        Err(AxonError::RowCountMismatch { expected: 3, actual: 2, .. })
    ));

    // Column count mismatch
    let bad_cols = "`T[1](id:I,name:S)\n1|A|extra\n~";
    assert!(matches!(
        parse_borrowed(bad_cols, true),
        Err(AxonError::ColumnCountMismatch { expected: 2, .. })
    ));

    // Unclosed quote
    let unclosed = "`T[1](id:I,name:S)\n1|\"unclosed\n~";
    assert!(matches!(parse_borrowed(unclosed, true), Err(AxonError::MalformedEscaping(_))));

    // Invalid integer in strict mode
    let bad_int = "`T[1](id:I,name:S)\nnotanint|A\n~";
    assert!(matches!(parse_borrowed(bad_int, true), Err(AxonError::InvalidValue { .. })));

    // Non-nullable null in strict mode
    let bad_null = "`T[1](id:I,name:S)\n_|A\n~";
    assert!(matches!(parse_borrowed(bad_null, true), Err(AxonError::UnexpectedNull { .. })));
}

#[test]
fn zstd_gzip_and_zstd_dictionary_roundtrip() {
    let people = sample_people();
    let opts = AxonOptions::compact_llm();

    // Zstd direct
    let z = serialize_zstd(&people, &opts, 3).unwrap();
    let back: Vec<Person> = deserialize_zstd(&z, true).unwrap();
    assert_eq!(back, people);

    // GZip raw
    let raw = serialize_rows(&people);
    let gz = compress_gzip(&raw, 6).unwrap();
    let ungz = decompress_gzip(&gz).unwrap();
    assert_eq!(ungz, raw);

    // Zstd dictionary training & usage
    let mut samples = Vec::new();
    for i in 0..20 {
        let mut batch = sample_people();
        for p in &mut batch {
            p.id += i * 100;
        }
        samples.push(serialize_rows(&batch));
    }
    let dict = train_zstd_dictionary(&samples, 16 * 1024).unwrap();
    let c_plain = compress_zstd(&samples[0], 3).unwrap();
    let c_dict = compress_zstd_with_dict(&samples[0], &dict, 3).unwrap();
    assert!(c_dict.len() <= c_plain.len(), "Dictionary should compress at least as well");
    let d_dict = decompress_zstd_with_dict(&c_dict, &dict).unwrap();
    assert_eq!(d_dict, samples[0]);
}

#[test]
fn buffer_reuse_and_empty_slices() {
    let empty: Vec<Person> = Vec::new();
    let v1 = serialize_rows(&empty);
    assert_eq!(deserialize_rows_bytes::<Person>(&v1, true).unwrap(), empty);
    let v2 = serialize_rows_with_options(&empty, &AxonOptions::compact_llm()).unwrap();
    assert_eq!(deserialize_rows_bytes::<Person>(&v2, true).unwrap(), empty);
    let bin = serialize_binary(&empty).unwrap();
    assert_eq!(deserialize_binary::<Person>(&bin).unwrap(), empty);

    // Buffer reuse produces identical bytes across calls
    let people = sample_people();
    let mut buf = Vec::new();
    let opts = AxonOptions::v1_default();
    serialize_rows_into(&people, &opts, &mut buf).unwrap();
    let first = buf.clone();
    buf.clear();
    serialize_rows_into(&people, &opts, &mut buf).unwrap();
    assert_eq!(buf, first);
    assert_eq!(AxonType::from_code('D').unwrap(), AxonType::Decimal);
}

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "InteropRecord")]
struct InteropRecord {
    #[axon(rename = "Id")]
    id: i32,
    #[axon(rename = "Name")]
    name: String,
    #[axon(rename = "Department")]
    department: String,
    #[axon(rename = "Salary")]
    salary: AxonDecimal,
    #[axon(rename = "Active")]
    active: bool,
    #[axon(rename = "CreatedAt")]
    created_at: AxonTimestamp,
    #[axon(rename = "Note")]
    note: Option<String>,
}

fn build_interop_records() -> Vec<InteropRecord> {
    let base = AxonTimestamp::from_utc_ymd_hms(2025, 3, 15, 9, 0, 0);
    let depts = ["Engineering", "Engineering", "Engineering", "Sales", "Support", "Marketing"];
    (0..30)
        .map(|i| InteropRecord {
            id: 1000 + i,
            name: if i == 5 {
                "O'Neil, \"Ace\" | Jr".to_string()
            } else {
                format!("User {i}")
            },
            department: depts[(i as usize) % depts.len()].to_string(),
            salary: if i % 5 == 0 {
                AxonDecimal::from_scaled_i64(50, 2)
            } else {
                AxonDecimal::from_scaled_i64(5_000_025 + (i as i64) * 10_000, 2)
            },
            active: i % 7 != 0,
            created_at: AxonTimestamp {
                ticks: base.ticks + (i as i64) * AxonTimestamp::TICKS_PER_DAY,
                kind: TimestampKind::Utc,
            },
            note: if i % 3 == 0 { None } else { Some(format!("note-{i}")) },
        })
        .collect()
}

#[test]
fn parses_repository_example_axon_file() {
    let example_path = concat!(env!("CARGO_MANIFEST_DIR"), "/../example.axon");
    let content = std::fs::read_to_string(example_path).expect("example.axon should exist");
    let borrowed = parse_borrowed(&content, false).unwrap();
    assert_eq!(borrowed.schemas.len(), 3);
    assert_eq!(borrowed.blocks.len(), 3);
    assert_eq!(borrowed.blocks[0].schema.name, "User");
    assert_eq!(borrowed.blocks[0].row_count, 5);
    assert_eq!(borrowed.blocks[1].schema.name, "Order");
    assert_eq!(borrowed.blocks[1].row_count, 4);
    assert_eq!(borrowed.blocks[2].schema.name, "OrderItem");
    assert_eq!(borrowed.blocks[2].row_count, 7);

    let owned = parse(&content).unwrap();
    assert_eq!(owned.data_blocks.len(), 3);
    assert_eq!(owned.data_blocks[0].rows[1].get("age"), Some(&AxonValue::Null));
}

#[test]
fn v2_dictionary_repeat_and_leading_zero_decimals_from_csharp_wire_format() {
    // Exact AXON v2.0 payload emitted by C# AxonSerializer.Serialize(..., CompactLlm)
    let cs_v2 = "`InteropRecord[6,v2@250315](Id:I+,Name?,Department?[Engineering,Sales,Support,Marketing]=0,Salary:D,Active:B=1,CreatedAt:T+,Note?)\n\
1000,User 0,,.50,0,0+32400,_\n\
,User 1,,50100.25,,86400,note-1\n\
,User 2,,50200.25,,,note-2\n\
,User 3,1,50300.25,,,_\n\
,User 4,2,50400.25,,,note-4\n\
,O'Neil\\, \\\"Ace\\\" | Jr,3,.50,,,note-5\n\
~";

    let decoded: Vec<InteropRecord> = deserialize_rows(cs_v2, true).unwrap();
    let expected = &build_interop_records()[..6];
    assert_eq!(decoded, expected);

    // Repeat marker (`^`) across consecutive identical rows
    let with_repeat = "`InteropRecord[3,v2](Id:I,Name,Department,Salary:D,Active:B,CreatedAt:T,Note?)\n\
1,Alice,Engineering,-.25,1,2025-03-15T09:00:00Z,same\n\
2,^,^,^,^,^,^\n\
3,^,Sales,.75,0,2025-03-16T09:00:00Z,_\n\
~";
    let rep: Vec<InteropRecord> = deserialize_rows(with_repeat, true).unwrap();
    assert_eq!(rep[1].name, "Alice");
    assert_eq!(rep[1].department, "Engineering");
    assert_eq!(rep[1].salary, AxonDecimal::from_scaled_i64(-25, 2));
    assert_eq!(rep[1].note.as_deref(), Some("same"));
    assert_eq!(rep[2].name, "Alice");
    assert_eq!(rep[2].salary, AxonDecimal::from_scaled_i64(75, 2));
    assert_eq!(rep[2].note, None);
}

#[test]
fn csharp_rust_live_bidirectional_interop_if_configured() {
    let Ok(dir) = std::env::var("AXON_INTEROP_DIR") else {
        return;
    };
    let expected = build_interop_records();

    // 1. Verify Rust decodes ALL 4 C#-emitted wire payloads byte-for-byte
    let cs_v1 = std::fs::read_to_string(format!("{dir}/cs_v1.axon")).unwrap();
    let cs_v2 = std::fs::read_to_string(format!("{dir}/cs_v2.axon")).unwrap();
    let cs_bin = std::fs::read(format!("{dir}/cs_bin.axonb")).unwrap();
    let cs_bin_zstd = std::fs::read(format!("{dir}/cs_bin_zstd.axonb")).unwrap();
    let cs_bin_gzip = std::fs::read(format!("{dir}/cs_bin_gzip.axonb")).unwrap();

    assert_eq!(deserialize_rows::<InteropRecord>(&cs_v1, true).unwrap(), expected, "cs_v1 mismatch");
    assert_eq!(deserialize_rows::<InteropRecord>(&cs_v2, true).unwrap(), expected, "cs_v2 mismatch");
    assert_eq!(deserialize_binary::<InteropRecord>(&cs_bin).unwrap(), expected, "cs_bin mismatch");
    assert_eq!(deserialize_binary::<InteropRecord>(&cs_bin_zstd).unwrap(), expected, "cs_bin_zstd mismatch");
    assert_eq!(deserialize_binary::<InteropRecord>(&cs_bin_gzip).unwrap(), expected, "cs_bin_gzip mismatch");

    // 2. Emit ALL 5 Rust wire payloads for C# to verify
    std::fs::write(format!("{dir}/rs_v1.axon"), serialize_rows(&expected)).unwrap();
    std::fs::write(
        format!("{dir}/rs_v2.axon"),
        serialize_rows_with_options(&expected, &AxonOptions::compact_llm()).unwrap(),
    )
    .unwrap();
    std::fs::write(format!("{dir}/rs_bin.axonb"), serialize_binary(&expected).unwrap()).unwrap();
    std::fs::write(
        format!("{dir}/rs_bin_zstd.axonb"),
        serialize_binary_compressed(&expected, CompressionAlgorithm::Zstandard, 3).unwrap(),
    )
    .unwrap();
    std::fs::write(
        format!("{dir}/rs_bin_gzip.axonb"),
        serialize_binary_compressed(&expected, CompressionAlgorithm::GZip, 6).unwrap(),
    )
    .unwrap();
}
