use axon_parser::{
    AxonDecimal, AxonOptions, AxonRow, AxonTimestamp, CompressionAlgorithm, deserialize_binary,
    deserialize_rows, deserialize_rows_borrowed, parse, serialize_binary_compressed,
    serialize_rows_to_string,
};

#[derive(Debug, Default, Clone, PartialEq, AxonRow)]
#[axon(name = "Employee")]
struct Employee {
    id: i32,
    name: String,
    email: String,
    department: String,
    salary: AxonDecimal,
    active: bool,
    hire_date: AxonTimestamp,
}

#[derive(Debug, Default, Clone, PartialEq, AxonRow)]
#[axon(name = "Employee")]
struct EmployeeRef<'a> {
    id: i32,
    name: &'a str,
    email: &'a str,
    department: &'a str,
    salary: AxonDecimal,
    active: bool,
    hire_date: AxonTimestamp,
}

fn main() {
    let employees = vec![
        Employee {
            id: 1001,
            name: "Alice Johnson".into(),
            email: "alice@example.com".into(),
            department: "Engineering".into(),
            salary: AxonDecimal::from_scaled_i64(12841464, 2),
            active: true,
            hire_date: AxonTimestamp::from_utc_ymd_hms(2024, 3, 15, 9, 0, 0),
        },
        Employee {
            id: 1002,
            name: "Bob Smith".into(),
            email: "bob@example.com".into(),
            department: "Engineering".into(),
            salary: AxonDecimal::from_scaled_i64(11500000, 2),
            active: true,
            hire_date: AxonTimestamp::from_utc_ymd_hms(2024, 3, 16, 9, 0, 0),
        },
        Employee {
            id: 1003,
            name: "Carol Davis".into(),
            email: "carol@example.com".into(),
            department: "Engineering".into(),
            salary: AxonDecimal::from_scaled_i64(13250050, 2),
            active: true,
            hire_date: AxonTimestamp::from_utc_ymd_hms(2024, 3, 17, 9, 0, 0),
        },
    ];

    // 1. AXON v1.0 Compact + Zero-Copy Borrowed Deserialization
    let v1 = serialize_rows_to_string(&employees, &AxonOptions::v1_default()).unwrap();
    println!("=== AXON v1.0 Compact ({} bytes) ===\n{}\n", v1.len(), v1);
    let borrowed: Vec<EmployeeRef<'_>> = deserialize_rows_borrowed(&v1, true).unwrap();
    println!("Zero-copy borrowed row[0]: {:?}\n", borrowed[0]);

    // 2. AXON v2.0 CompactLlm
    let v2 = serialize_rows_to_string(&employees, &AxonOptions::compact_llm()).unwrap();
    println!("=== AXON v2.0 CompactLlm ({} bytes) ===\n{}\n", v2.len(), v2);
    let restored_v2: Vec<Employee> = deserialize_rows(&v2, true).unwrap();
    assert_eq!(employees, restored_v2);

    // 3. AXON Binary v3 Columnar + Zstandard
    let bin_zstd =
        serialize_binary_compressed(&employees, CompressionAlgorithm::Zstandard, 3).unwrap();
    let restored_bin: Vec<Employee> = deserialize_binary(&bin_zstd).unwrap();
    assert_eq!(employees, restored_bin);
    println!("Binary v3 + Zstandard: {} bytes (exact round-trip OK)", bin_zstd.len());

    // 4. Legacy @schema / @data backward compatibility
    let legacy = "@schema User\nid:I\nname:S\nactive:B\n@end\n@data User[2]\n1|Alice|1\n2|Bob|0\n@end\n";
    let parsed = parse(legacy).unwrap();
    println!(
        "Legacy parse OK: {} schema(s), {} row(s)",
        parsed.schemas.len(),
        parsed.data_blocks[0].rows.len()
    );
}
