use std::hint::black_box;

use axon_parser::{
    AxonDecimal, AxonOptions, AxonRow, AxonTimestamp, CompressionAlgorithm,
    deserialize_binary, deserialize_binary_borrowed, deserialize_rows, deserialize_rows_borrowed,
    deserialize_zstd, serialize_binary, serialize_binary_compressed, serialize_rows,
    serialize_rows_into, serialize_rows_with_options, serialize_zstd,
};
use criterion::{BenchmarkId, Criterion, Throughput, criterion_group, criterion_main};
use serde::{Deserialize, Serialize};

#[cfg(feature = "mimalloc")]
#[global_allocator]
static GLOBAL: mimalloc::MiMalloc = mimalloc::MiMalloc;

// ============================================================================
// Benchmark Dataset 1: Employee (7 cols, 1,000 rows — matches C# Employee)
// ============================================================================

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "Employee")]
struct Employee {
    id: i32,
    name: String,
    email: String,
    department: String,
    salary: AxonDecimal,
    years_experience: i32,
    active: bool,
}

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "Employee")]
struct EmployeeBorrowed<'a> {
    id: i32,
    name: &'a str,
    email: &'a str,
    department: &'a str,
    salary: AxonDecimal,
    years_experience: i32,
    active: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct EmployeeSerde {
    id: i32,
    name: String,
    email: String,
    department: String,
    salary: f64,
    years_experience: i32,
    active: bool,
}

#[derive(Debug, Clone, Deserialize)]
#[allow(dead_code)]
struct EmployeeSerdeBorrowed<'a> {
    id: i32,
    name: &'a str,
    email: &'a str,
    department: &'a str,
    salary: f64,
    years_experience: i32,
    active: bool,
}

// ============================================================================
// Benchmark Dataset 2: GitHubRepo (22 cols, 500 rows — matches C# GitHubRepo)
// ============================================================================

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "GitHubRepo")]
struct GitHubRepo {
    id: i64,
    name: String,
    full_name: String,
    description: String,
    url: String,
    html_url: String,
    clone_url: String,
    language: String,
    default_branch: String,
    license: String,
    stars: i32,
    forks: i32,
    watchers: i32,
    open_issues: i32,
    size: i64,
    private: bool,
    fork: bool,
    archived: bool,
    disabled: bool,
    created_at: AxonTimestamp,
    updated_at: AxonTimestamp,
    pushed_at: AxonTimestamp,
}

#[derive(Debug, Clone, PartialEq, AxonRow)]
#[axon(name = "GitHubRepo")]
struct GitHubRepoBorrowed<'a> {
    id: i64,
    name: &'a str,
    full_name: &'a str,
    description: &'a str,
    url: &'a str,
    html_url: &'a str,
    clone_url: &'a str,
    language: &'a str,
    default_branch: &'a str,
    license: &'a str,
    stars: i32,
    forks: i32,
    watchers: i32,
    open_issues: i32,
    size: i64,
    private: bool,
    fork: bool,
    archived: bool,
    disabled: bool,
    created_at: AxonTimestamp,
    updated_at: AxonTimestamp,
    pushed_at: AxonTimestamp,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct GitHubRepoSerde {
    id: i64,
    name: String,
    full_name: String,
    description: String,
    url: String,
    html_url: String,
    clone_url: String,
    language: String,
    default_branch: String,
    license: String,
    stars: i32,
    forks: i32,
    watchers: i32,
    open_issues: i32,
    size: i64,
    private: bool,
    fork: bool,
    archived: bool,
    disabled: bool,
    created_at: String,
    updated_at: String,
    pushed_at: String,
}

#[derive(Debug, Clone, Deserialize)]
#[allow(dead_code)]
struct GitHubRepoSerdeBorrowed<'a> {
    id: i64,
    name: &'a str,
    full_name: &'a str,
    description: &'a str,
    url: &'a str,
    html_url: &'a str,
    clone_url: &'a str,
    language: &'a str,
    default_branch: &'a str,
    license: &'a str,
    stars: i32,
    forks: i32,
    watchers: i32,
    open_issues: i32,
    size: i64,
    private: bool,
    fork: bool,
    archived: bool,
    disabled: bool,
    created_at: &'a str,
    updated_at: &'a str,
    pushed_at: &'a str,
}

// ============================================================================
// Deterministic PRNG matching C# dataset shapes
// ============================================================================

struct Lcg(u64);

impl Lcg {
    fn new(seed: u64) -> Self {
        Self(seed)
    }

    fn next_u32(&mut self) -> u32 {
        self.0 = self.0.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
        (self.0 >> 32) as u32
    }

    fn range(&mut self, max: usize) -> usize {
        (self.next_u32() as usize) % max
    }
}

const FIRST_NAMES: &[&str] = &[
    "Alice", "Bob", "Carol", "Dave", "Eve", "Frank", "Grace", "Henry", "Ivy", "Jack", "Kate",
    "Leo", "Mia", "Noah", "Olivia", "Peter", "Quinn", "Rose", "Sam", "Tina",
];
const LAST_NAMES: &[&str] = &[
    "Smith", "Johnson", "Williams", "Brown", "Jones", "Garcia", "Miller", "Davis", "Rodriguez",
    "Martinez", "Hernandez", "Lopez", "Gonzalez", "Wilson", "Anderson",
];
const DEPARTMENTS: &[&str] = &[
    "Engineering", "Sales", "Marketing", "Finance", "HR", "Operations", "Legal", "Support",
];
const LANGUAGES: &[&str] = &[
    "TypeScript", "Python", "JavaScript", "Java", "C#", "Go", "Rust", "C++", "Ruby", "PHP",
];
const LICENSES: &[&str] = &[
    "MIT", "Apache-2.0", "GPL-3.0", "BSD-3-Clause", "ISC", "MPL-2.0",
];
const PROJECT_NAMES: &[&str] = &[
    "awesome-project", "data-toolkit", "web-framework", "ml-pipeline", "api-gateway",
    "cache-service", "message-queue", "analytics-engine", "config-manager", "auth-service",
    "log-aggregator", "task-scheduler", "file-processor", "notification-hub", "search-index",
];
const DESCRIPTIONS: &[&str] = &[
    "A comprehensive toolkit for modern development workflows",
    "High-performance library for data processing and analysis",
    "Lightweight framework for building scalable web applications",
    "Machine learning pipeline with automatic feature engineering",
    "Flexible API gateway with rate limiting and authentication",
    "Distributed cache service with automatic failover",
    "Message queue implementation with exactly-once delivery",
    "Real-time analytics engine for large-scale data",
    "Configuration management with hot reload support",
    "Authentication service with OAuth2 and OIDC support",
];

fn generate_employees(count: usize) -> (Vec<Employee>, Vec<EmployeeSerde>) {
    let mut rng = Lcg::new(42);
    let mut axon = Vec::with_capacity(count);
    let mut serde_rows = Vec::with_capacity(count);

    for i in 0..count {
        let first = FIRST_NAMES[rng.range(FIRST_NAMES.len())];
        let last = LAST_NAMES[rng.range(LAST_NAMES.len())];
        let name = format!("{first} {last}");
        let email = format!("{}.{}@example.com", first.to_ascii_lowercase(), last.to_ascii_lowercase());
        let department = DEPARTMENTS[rng.range(DEPARTMENTS.len())].to_string();
        let cents = 5_000_000i64 + (rng.range(15_000_000) as i64);
        let salary = AxonDecimal::from_scaled_i64(cents, 2);
        let years_experience = 1 + (rng.range(29) as i32);
        let active = rng.range(10) != 0;

        serde_rows.push(EmployeeSerde {
            id: (i + 1) as i32,
            name: name.clone(),
            email: email.clone(),
            department: department.clone(),
            salary: (cents as f64) / 100.0,
            years_experience,
            active,
        });
        axon.push(Employee {
            id: (i + 1) as i32,
            name,
            email,
            department,
            salary,
            years_experience,
            active,
        });
    }
    (axon, serde_rows)
}

fn generate_repos(count: usize) -> (Vec<GitHubRepo>, Vec<GitHubRepoSerde>) {
    let mut rng = Lcg::new(42);
    let mut axon = Vec::with_capacity(count);
    let mut serde_rows = Vec::with_capacity(count);
    let base = AxonTimestamp::from_utc_ymd_hms(2015, 1, 1, 0, 0, 0);

    for i in 0..count {
        let owner = LAST_NAMES[rng.range(LAST_NAMES.len())].to_ascii_lowercase();
        let project = PROJECT_NAMES[rng.range(PROJECT_NAMES.len())].to_string();
        let full_name = format!("{owner}/{project}");
        let description = DESCRIPTIONS[rng.range(DESCRIPTIONS.len())].to_string();
        let url = format!("https://api.github.com/repos/{owner}/{project}");
        let html_url = format!("https://github.com/{owner}/{project}");
        let clone_url = format!("https://github.com/{owner}/{project}.git");
        let language = LANGUAGES[rng.range(LANGUAGES.len())].to_string();
        let default_branch = if rng.range(10) >= 3 { "main" } else { "master" }.to_string();
        let license = LICENSES[rng.range(LICENSES.len())].to_string();
        let stars = rng.range(100_000) as i32;
        let forks = rng.range(10_000) as i32;
        let watchers = rng.range(5_000) as i32;
        let open_issues = rng.range(500) as i32;
        let size = (100 + rng.range(999_900)) as i64;
        let private = false;
        let fork = rng.range(10) == 0;
        let archived = rng.range(20) == 0;
        let disabled = false;

        let created_days = rng.range(3650) as i64;
        let updated_days = created_days + (rng.range((4015 - created_days as usize).max(1)) as i64);
        let pushed_days = updated_days - (rng.range(30) as i64);

        let created_at = AxonTimestamp {
            ticks: base.ticks + created_days * AxonTimestamp::TICKS_PER_DAY,
            kind: base.kind,
        };
        let updated_at = AxonTimestamp {
            ticks: base.ticks + updated_days * AxonTimestamp::TICKS_PER_DAY,
            kind: base.kind,
        };
        let pushed_at = AxonTimestamp {
            ticks: base.ticks + pushed_days * AxonTimestamp::TICKS_PER_DAY,
            kind: base.kind,
        };

        serde_rows.push(GitHubRepoSerde {
            id: 10_000_000 + i as i64,
            name: project.clone(),
            full_name: full_name.clone(),
            description: description.clone(),
            url: url.clone(),
            html_url: html_url.clone(),
            clone_url: clone_url.clone(),
            language: language.clone(),
            default_branch: default_branch.clone(),
            license: license.clone(),
            stars,
            forks,
            watchers,
            open_issues,
            size,
            private,
            fork,
            archived,
            disabled,
            created_at: created_at.to_iso8601_string(),
            updated_at: updated_at.to_iso8601_string(),
            pushed_at: pushed_at.to_iso8601_string(),
        });

        axon.push(GitHubRepo {
            id: 10_000_000 + i as i64,
            name: project,
            full_name,
            description,
            url,
            html_url,
            clone_url,
            language,
            default_branch,
            license,
            stars,
            forks,
            watchers,
            open_issues,
            size,
            private,
            fork,
            archived,
            disabled,
            created_at,
            updated_at,
            pushed_at,
        });
    }
    (axon, serde_rows)
}

fn bench_employees(c: &mut Criterion) {
    let (employees, emp_serde) = generate_employees(1_000);

    let axon_v1_bytes = serialize_rows(&employees);
    let axon_v1_str = String::from_utf8(axon_v1_bytes.clone()).unwrap();
    let axon_v2_bytes = serialize_rows_with_options(&employees, &AxonOptions::compact_llm()).unwrap();
    let axon_v2_str = String::from_utf8(axon_v2_bytes.clone()).unwrap();
    let axon_bin = serialize_binary(&employees).unwrap();
    let axon_bin_zstd = serialize_binary_compressed(&employees, CompressionAlgorithm::Zstandard, 3).unwrap();
    let axon_zstd = serialize_zstd(&employees, &AxonOptions::v1_default(), 3).unwrap();
    let json_bytes = serde_json::to_vec(&emp_serde).unwrap();
    let json_str = String::from_utf8(json_bytes.clone()).unwrap();

    let mut csv_buf = Vec::new();
    {
        let mut wtr = csv::Writer::from_writer(&mut csv_buf);
        for row in &emp_serde {
            wtr.serialize(row).unwrap();
        }
        wtr.flush().unwrap();
    }

    eprintln!(
        "\n[Employees 1,000 wire sizes] JSON: {} B | CSV: {} B | AXON v1: {} B | AXON v2 CompactLlm: {} B | Binary v3: {} B | AXON+Zstd: {} B | Binary v3+Zstd: {} B",
        json_bytes.len(),
        csv_buf.len(),
        axon_v1_bytes.len(),
        axon_v2_bytes.len(),
        axon_bin.len(),
        axon_zstd.len(),
        axon_bin_zstd.len(),
    );

    let mut ser = c.benchmark_group("employees_1000_serialize");
    ser.throughput(Throughput::Bytes(axon_v1_bytes.len() as u64));

    ser.bench_function(BenchmarkId::new("axon_v1", "alloc"), |b| {
        b.iter(|| black_box(serialize_rows(black_box(&employees))));
    });
    ser.bench_function(BenchmarkId::new("axon_v1", "reuse_buf"), |b| {
        let opts = AxonOptions::v1_default();
        let mut buf = Vec::with_capacity(axon_v1_bytes.len() + 1024);
        b.iter(|| {
            buf.clear();
            serialize_rows_into(black_box(&employees), &opts, &mut buf).unwrap();
            black_box(buf.len())
        });
    });
    ser.bench_function("axon_v2_compact_llm", |b| {
        let opts = AxonOptions::compact_llm();
        b.iter(|| black_box(serialize_rows_with_options(black_box(&employees), &opts).unwrap()));
    });
    ser.bench_function("axon_binary_v3", |b| {
        b.iter(|| black_box(serialize_binary(black_box(&employees)).unwrap()));
    });
    ser.bench_function("axon_binary_v3_zstd", |b| {
        b.iter(|| {
            black_box(
                serialize_binary_compressed(black_box(&employees), CompressionAlgorithm::Zstandard, 3)
                    .unwrap(),
            )
        });
    });
    ser.bench_function("axon_v1_zstd", |b| {
        let opts = AxonOptions::v1_default();
        b.iter(|| black_box(serialize_zstd(black_box(&employees), &opts, 3).unwrap()));
    });
    ser.bench_function("serde_json", |b| {
        b.iter(|| black_box(serde_json::to_vec(black_box(&emp_serde)).unwrap()));
    });
    ser.bench_function("csv", |b| {
        b.iter(|| {
            let mut out = Vec::with_capacity(csv_buf.len());
            {
                let mut wtr = csv::Writer::from_writer(&mut out);
                for row in black_box(&emp_serde) {
                    wtr.serialize(row).unwrap();
                }
                wtr.flush().unwrap();
            }
            black_box(out)
        });
    });
    ser.finish();

    let mut de = c.benchmark_group("employees_1000_deserialize");
    de.throughput(Throughput::Bytes(axon_v1_bytes.len() as u64));

    de.bench_function("axon_v1_borrowed_zero_copy", |b| {
        b.iter(|| black_box(deserialize_rows_borrowed::<EmployeeBorrowed<'_>>(black_box(&axon_v1_str), false).unwrap()));
    });
    de.bench_function("axon_v1_owned", |b| {
        b.iter(|| black_box(deserialize_rows::<Employee>(black_box(&axon_v1_str), false).unwrap()));
    });
    de.bench_function("axon_v2_compact_llm_owned", |b| {
        b.iter(|| black_box(deserialize_rows::<Employee>(black_box(&axon_v2_str), false).unwrap()));
    });
    de.bench_function("axon_binary_v3_borrowed", |b| {
        b.iter(|| {
            black_box(
                deserialize_binary_borrowed::<EmployeeBorrowed<'_>>(black_box(&axon_bin)).unwrap(),
            )
        });
    });
    de.bench_function("axon_binary_v3_owned", |b| {
        b.iter(|| black_box(deserialize_binary::<Employee>(black_box(&axon_bin)).unwrap()));
    });
    de.bench_function("axon_binary_v3_zstd_owned", |b| {
        b.iter(|| black_box(deserialize_binary::<Employee>(black_box(&axon_bin_zstd)).unwrap()));
    });
    de.bench_function("axon_v1_zstd_owned", |b| {
        b.iter(|| black_box(deserialize_zstd::<Employee>(black_box(&axon_zstd), false).unwrap()));
    });
    de.bench_function("serde_json_borrowed", |b| {
        b.iter(|| {
            let rows: Vec<EmployeeSerdeBorrowed<'_>> =
                serde_json::from_str(black_box(&json_str)).unwrap();
            black_box(rows)
        });
    });
    de.bench_function("serde_json_owned", |b| {
        b.iter(|| {
            let rows: Vec<EmployeeSerde> = serde_json::from_slice(black_box(&json_bytes)).unwrap();
            black_box(rows)
        });
    });
    de.bench_function("csv_owned", |b| {
        b.iter(|| {
            let mut rdr = csv::Reader::from_reader(black_box(csv_buf.as_slice()));
            let mut out = Vec::with_capacity(1000);
            for rec in rdr.deserialize::<EmployeeSerde>() {
                out.push(rec.unwrap());
            }
            black_box(out)
        });
    });
    de.finish();
}

fn bench_repos(c: &mut Criterion) {
    let (repos, repo_serde) = generate_repos(500);

    let axon_v1_bytes = serialize_rows(&repos);
    let axon_v1_str = String::from_utf8(axon_v1_bytes.clone()).unwrap();
    let axon_v2_bytes = serialize_rows_with_options(&repos, &AxonOptions::compact_llm()).unwrap();
    let axon_v2_str = String::from_utf8(axon_v2_bytes.clone()).unwrap();
    let axon_bin = serialize_binary(&repos).unwrap();
    let axon_bin_zstd = serialize_binary_compressed(&repos, CompressionAlgorithm::Zstandard, 3).unwrap();
    let axon_zstd = serialize_zstd(&repos, &AxonOptions::v1_default(), 3).unwrap();
    let json_bytes = serde_json::to_vec(&repo_serde).unwrap();
    let json_str = String::from_utf8(json_bytes.clone()).unwrap();

    eprintln!(
        "\n[GitHubRepos 500x22 wire sizes] JSON: {} B | AXON v1: {} B | AXON v2 CompactLlm: {} B | Binary v3: {} B | AXON+Zstd: {} B | Binary v3+Zstd: {} B",
        json_bytes.len(),
        axon_v1_bytes.len(),
        axon_v2_bytes.len(),
        axon_bin.len(),
        axon_zstd.len(),
        axon_bin_zstd.len(),
    );

    let mut ser = c.benchmark_group("repos_500_serialize");
    ser.throughput(Throughput::Bytes(axon_v1_bytes.len() as u64));

    ser.bench_function("axon_v1_alloc", |b| {
        b.iter(|| black_box(serialize_rows(black_box(&repos))));
    });
    ser.bench_function("axon_v1_reuse_buf", |b| {
        let opts = AxonOptions::v1_default();
        let mut buf = Vec::with_capacity(axon_v1_bytes.len() + 1024);
        b.iter(|| {
            buf.clear();
            serialize_rows_into(black_box(&repos), &opts, &mut buf).unwrap();
            black_box(buf.len())
        });
    });
    ser.bench_function("axon_v2_compact_llm", |b| {
        let opts = AxonOptions::compact_llm();
        b.iter(|| black_box(serialize_rows_with_options(black_box(&repos), &opts).unwrap()));
    });
    ser.bench_function("axon_binary_v3", |b| {
        b.iter(|| black_box(serialize_binary(black_box(&repos)).unwrap()));
    });
    ser.bench_function("axon_binary_v3_zstd", |b| {
        b.iter(|| {
            black_box(
                serialize_binary_compressed(black_box(&repos), CompressionAlgorithm::Zstandard, 3)
                    .unwrap(),
            )
        });
    });
    ser.bench_function("serde_json", |b| {
        b.iter(|| black_box(serde_json::to_vec(black_box(&repo_serde)).unwrap()));
    });
    ser.finish();

    let mut de = c.benchmark_group("repos_500_deserialize");
    de.throughput(Throughput::Bytes(axon_v1_bytes.len() as u64));

    de.bench_function("axon_v1_borrowed_zero_copy", |b| {
        b.iter(|| black_box(deserialize_rows_borrowed::<GitHubRepoBorrowed<'_>>(black_box(&axon_v1_str), false).unwrap()));
    });
    de.bench_function("axon_v1_owned", |b| {
        b.iter(|| black_box(deserialize_rows::<GitHubRepo>(black_box(&axon_v1_str), false).unwrap()));
    });
    de.bench_function("axon_v2_compact_llm_owned", |b| {
        b.iter(|| black_box(deserialize_rows::<GitHubRepo>(black_box(&axon_v2_str), false).unwrap()));
    });
    de.bench_function("axon_binary_v3_borrowed", |b| {
        b.iter(|| {
            black_box(
                deserialize_binary_borrowed::<GitHubRepoBorrowed<'_>>(black_box(&axon_bin)).unwrap(),
            )
        });
    });
    de.bench_function("axon_binary_v3_owned", |b| {
        b.iter(|| black_box(deserialize_binary::<GitHubRepo>(black_box(&axon_bin)).unwrap()));
    });
    de.bench_function("axon_binary_v3_zstd_owned", |b| {
        b.iter(|| black_box(deserialize_binary::<GitHubRepo>(black_box(&axon_bin_zstd)).unwrap()));
    });
    de.bench_function("serde_json_borrowed", |b| {
        b.iter(|| {
            let rows: Vec<GitHubRepoSerdeBorrowed<'_>> =
                serde_json::from_str(black_box(&json_str)).unwrap();
            black_box(rows)
        });
    });
    de.bench_function("serde_json_owned", |b| {
        b.iter(|| {
            let rows: Vec<GitHubRepoSerde> = serde_json::from_slice(black_box(&json_bytes)).unwrap();
            black_box(rows)
        });
    });
    de.finish();
}

criterion_group!(benches, bench_employees, bench_repos);
criterion_main!(benches);
