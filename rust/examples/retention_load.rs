use std::env;
use std::hint::black_box;
use std::sync::{Arc, Barrier};
use std::thread;
use std::time::{Duration, Instant};

use axon_parser::{
    AxonDecimal, AxonRow, deserialize_binary, deserialize_binary_borrowed, deserialize_rows,
    deserialize_rows_borrowed, serialize_binary, serialize_rows,
};
use serde::{Deserialize, Serialize};

#[cfg(feature = "mimalloc")]
#[global_allocator]
static GLOBAL: mimalloc::MiMalloc = mimalloc::MiMalloc;

const EMPLOYEE_COUNT: usize = 1_000;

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

struct Lcg(u64);

impl Lcg {
    const fn new(seed: u64) -> Self {
        Self(seed)
    }

    fn next_u32(&mut self) -> u32 {
        self.0 = self
            .0
            .wrapping_mul(6364136223846793005)
            .wrapping_add(1442695040888963407);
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

fn generate_employees(count: usize) -> (Vec<Employee>, Vec<EmployeeSerde>) {
    let mut rng = Lcg::new(42);
    let mut axon = Vec::with_capacity(count);
    let mut serde_rows = Vec::with_capacity(count);

    for i in 0..count {
        let first = FIRST_NAMES[rng.range(FIRST_NAMES.len())];
        let last = LAST_NAMES[rng.range(LAST_NAMES.len())];
        let name = format!("{first} {last}");
        let email = format!(
            "{}.{}@example.com",
            first.to_ascii_lowercase(),
            last.to_ascii_lowercase()
        );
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

const TIER0_COUNT: usize = 2_000;
const TIER1_COUNT: usize = 1_800;
const TIER2_COUNT: usize = 1_800;
const TIER3_COUNT: usize = 9_900;
const TOTAL_BUCKETS: usize = TIER0_COUNT + TIER1_COUNT + TIER2_COUNT + TIER3_COUNT + 1;

struct LatencyHistogram {
    buckets: Vec<u64>,
    count: u64,
    sum_ns: u128,
    max_ns: u64,
}

impl LatencyHistogram {
    fn new() -> Self {
        Self {
            buckets: vec![0u64; TOTAL_BUCKETS],
            count: 0,
            sum_ns: 0,
            max_ns: 0,
        }
    }

    #[inline]
    fn record_ns(&mut self, ns: u64) {
        self.count += 1;
        self.sum_ns += u128::from(ns);
        if ns > self.max_ns {
            self.max_ns = ns;
        }

        let us = (ns as f64) * 0.001;
        let idx = if us < 1_000.0 {
            (us * 2.0) as usize
        } else if us < 10_000.0 {
            TIER0_COUNT + ((us - 1_000.0) * 0.2) as usize
        } else if us < 100_000.0 {
            TIER0_COUNT + TIER1_COUNT + ((us - 10_000.0) * 0.02) as usize
        } else if us < 10_000_000.0 {
            TIER0_COUNT + TIER1_COUNT + TIER2_COUNT + ((us - 100_000.0) * 0.001) as usize
        } else {
            TOTAL_BUCKETS - 1
        };

        self.buckets[idx] += 1;
    }

    fn merge_from(&mut self, other: &Self) {
        self.count += other.count;
        self.sum_ns += other.sum_ns;
        if other.max_ns > self.max_ns {
            self.max_ns = other.max_ns;
        }
        for (dst, src) in self.buckets.iter_mut().zip(other.buckets.iter()) {
            *dst += *src;
        }
    }

    fn mean_us(&self) -> f64 {
        if self.count == 0 {
            return 0.0;
        }
        (self.sum_ns as f64) / (self.count as f64) / 1_000.0
    }

    fn max_us(&self) -> f64 {
        (self.max_ns as f64) / 1_000.0
    }

    fn percentile_us(&self, quantile: f64) -> f64 {
        if self.count == 0 {
            return 0.0;
        }
        let target = ((self.count as f64) * quantile).ceil() as u64;
        let mut cumulative = 0u64;
        for (i, &c) in self.buckets.iter().enumerate() {
            cumulative += c;
            if cumulative >= target {
                return Self::bucket_upper_bound_us(i).min(self.max_us());
            }
        }
        self.max_us()
    }

    fn bucket_upper_bound_us(mut idx: usize) -> f64 {
        if idx < TIER0_COUNT {
            return ((idx + 1) as f64) * 0.5;
        }
        idx -= TIER0_COUNT;
        if idx < TIER1_COUNT {
            return 1_000.0 + ((idx + 1) as f64) * 5.0;
        }
        idx -= TIER1_COUNT;
        if idx < TIER2_COUNT {
            return 10_000.0 + ((idx + 1) as f64) * 50.0;
        }
        idx -= TIER2_COUNT;
        if idx < TIER3_COUNT {
            return 100_000.0 + ((idx + 1) as f64) * 1_000.0;
        }
        10_000_000.0
    }
}

fn format_latency(us: f64) -> String {
    if us >= 10_000.0 {
        format!("{:.2}ms", us / 1_000.0)
    } else {
        format!("{us:.1}us")
    }
}

fn run_scenario<T, F>( // NOSONAR - S3776: benchmark harness loop
    name: &str,
    threads: usize,
    retain_per_thread: usize,
    warmup: Duration,
    duration: Duration,
    work: F,
) where
    T: Send + 'static,
    F: Fn() -> (T, i32) + Send + Sync + 'static,
{
    let barrier = Arc::new(Barrier::new(threads));
    let work = Arc::new(work);
    let min_warmup_ops = if retain_per_thread > 0 {
        retain_per_thread * 2
    } else {
        64
    };

    let mut handles = Vec::with_capacity(threads);
    for _ in 0..threads {
        let barrier = Arc::clone(&barrier);
        let work = Arc::clone(&work);
        handles.push(thread::spawn(move || {
            let mut ring: Vec<Option<T>> = if retain_per_thread > 0 {
                (0..retain_per_thread).map(|_| None).collect()
            } else {
                Vec::new()
            };
            let mut ring_idx = 0usize;
            let mut sink = 0i32;

            let warm_start = Instant::now();
            let mut warm_ops = 0usize;
            while warm_ops < min_warmup_ops || warm_start.elapsed() < warmup {
                let (val, chk) = work();
                sink ^= chk;
                if !ring.is_empty() {
                    ring[ring_idx] = Some(val);
                    ring_idx += 1;
                    if ring_idx == ring.len() {
                        ring_idx = 0;
                    }
                } else {
                    drop(black_box(val));
                }
                warm_ops += 1;
            }

            barrier.wait();
            let measure_start = Instant::now();
            let mut hist = LatencyHistogram::new();

            while measure_start.elapsed() < duration {
                let t0 = Instant::now();
                let (val, chk) = work();
                sink ^= chk;
                if !ring.is_empty() {
                    ring[ring_idx] = Some(val);
                    ring_idx += 1;
                    if ring_idx == ring.len() {
                        ring_idx = 0;
                    }
                } else {
                    drop(black_box(val));
                }
                let elapsed = t0.elapsed();
                hist.record_ns(elapsed.as_nanos().min(u128::from(u64::MAX)) as u64);
            }

            let wall = measure_start.elapsed();
            barrier.wait();
            black_box(sink);
            drop(ring);
            (hist, wall)
        }));
    }

    let mut merged = LatencyHistogram::new();
    let mut wall_sec = 0.0f64;
    for h in handles {
        let (hist, wall) = h.join().expect("worker thread panicked");
        merged.merge_from(&hist);
        wall_sec = wall_sec.max(wall.as_secs_f64());
    }

    let ops_per_sec = if wall_sec > 0.0 {
        (merged.count as f64) / wall_sec
    } else {
        0.0
    };

    println!(
        "{name:<41} | {ops_per_sec:>9.0} | {:>8} | {:>8} | {:>8} | {:>8} | {:>9} | {:>9}",
        format_latency(merged.mean_us()),
        format_latency(merged.percentile_us(0.50)),
        format_latency(merged.percentile_us(0.95)),
        format_latency(merged.percentile_us(0.99)),
        format_latency(merged.percentile_us(0.999)),
        format_latency(merged.max_us()),
    );
}

fn print_header() {
    println!(
        "{:<41} | {:>9} | {:>8} | {:>8} | {:>8} | {:>8} | {:>9} | {:>9}",
        "Scenario", "Ops/s", "Mean", "p50", "p95", "p99", "p99.9", "Max"
    );
    println!("{}", "-".repeat(118));
}

fn main() {
    let mut threads = 8usize;
    let mut retain_per_thread = 256usize;
    let mut duration_secs = 4.0f64;
    let mut warmup_secs = 1.5f64;

    let args: Vec<String> = env::args().collect();
    let mut idx = 1;
    while idx < args.len() {
        match args[idx].as_str() {
            "--threads" if idx + 1 < args.len() => {
                idx += 1;
                threads = args[idx].parse::<usize>().expect("invalid --threads").max(1);
            }
            "--retain" if idx + 1 < args.len() => {
                idx += 1;
                retain_per_thread = args[idx].parse::<usize>().expect("invalid --retain");
            }
            "--duration" if idx + 1 < args.len() => {
                idx += 1;
                duration_secs = args[idx].parse::<f64>().expect("invalid --duration").max(0.5);
            }
            "--warmup" if idx + 1 < args.len() => {
                idx += 1;
                warmup_secs = args[idx].parse::<f64>().expect("invalid --warmup").max(0.2);
            }
            _ => {}
        }
        idx += 1;
    }

    let warmup = Duration::from_secs_f64(warmup_secs);
    let duration = Duration::from_secs_f64(duration_secs);

    let (employees, emp_serde) = generate_employees(EMPLOYEE_COUNT);
    let v1_bytes = serialize_rows(&employees);
    let v1_str: Arc<String> = Arc::new(String::from_utf8(v1_bytes).expect("valid utf8"));
    let bin_v3: Arc<Vec<u8>> = Arc::new(serialize_binary(&employees).expect("binv3 serialize"));
    let json_bytes: Arc<Vec<u8>> = Arc::new(serde_json::to_vec(&emp_serde).expect("json serialize"));

    let alloc_name = if cfg!(feature = "mimalloc") {
        "mimalloc"
    } else {
        "system (default)"
    };
    let total_batches = threads * retain_per_thread;
    println!("{}", "=".repeat(118));
    println!("AXON Rust Retention & Tail-Latency Load Probe ({EMPLOYEE_COUNT} Employees/op)");
    println!(
        "Allocator={alloc_name} | Threads={threads} | RetainPerThread={retain_per_thread} ({total_batches} live batches = {} live rows) | Warmup={warmup_secs:.1}s | Duration={duration_secs:.1}s",
        total_batches * EMPLOYEE_COUNT
    );
    println!(
        "Wire sizes: v1={} B | BinV3={} B | JSON={} B",
        v1_str.len(),
        bin_v3.len(),
        json_bytes.len()
    );
    println!("{}", "=".repeat(118));

    println!("\n--- MODE A: Short-Lived / Ephemeral (retain = 0, {threads} concurrent threads) ---");
    print_header();

    {
        let payload = Arc::clone(&v1_str);
        run_scenario("v1: Rust AXON owned String", threads, 0, warmup, duration, move || {
            let rows = deserialize_rows::<Employee>(black_box(payload.as_str()), false).unwrap();
            let chk = rows[0].id ^ rows[rows.len() - 1].id;
            (rows, chk)
        });
    }
    {
        let payload = Arc::clone(&v1_str);
        run_scenario(
            "v1: Rust AXON borrowed &str (zero-copy)",
            threads,
            0,
            warmup,
            duration,
            move || {
                let rows =
                    deserialize_rows_borrowed::<EmployeeBorrowed<'_>>(black_box(payload.as_str()), false)
                        .unwrap();
                let chk = rows[0].id ^ rows[rows.len() - 1].id;
                (rows.len(), chk)
            },
        );
    }
    {
        let payload = Arc::clone(&json_bytes);
        run_scenario("v1: Rust serde_json owned String", threads, 0, warmup, duration, move || {
            let rows: Vec<EmployeeSerde> = serde_json::from_slice(black_box(payload.as_slice())).unwrap();
            let chk = rows[0].id ^ rows[rows.len() - 1].id;
            (rows, chk)
        });
    }
    {
        let payload = Arc::clone(&bin_v3);
        run_scenario("BinV3: Rust AXON owned String", threads, 0, warmup, duration, move || {
            let rows = deserialize_binary::<Employee>(black_box(payload.as_slice())).unwrap();
            let chk = rows[0].id ^ rows[rows.len() - 1].id;
            (rows, chk)
        });
    }
    {
        let payload = Arc::clone(&bin_v3);
        run_scenario(
            "BinV3: Rust AXON borrowed &str (0-copy)",
            threads,
            0,
            warmup,
            duration,
            move || {
                let rows =
                    deserialize_binary_borrowed::<EmployeeBorrowed<'_>>(black_box(payload.as_slice()))
                        .unwrap();
                let chk = rows[0].id ^ rows[rows.len() - 1].id;
                (rows.len(), chk)
            },
        );
    }

    if retain_per_thread > 0 {
        println!(
            "\n--- MODE B: Retained Ring Buffer ({retain_per_thread}/thread x {threads} threads = {total_batches} live batches) ---"
        );
        print_header();

        {
            let payload = Arc::clone(&v1_str);
            run_scenario(
                "v1: Rust AXON owned String",
                threads,
                retain_per_thread,
                warmup,
                duration,
                move || {
                    let rows =
                        deserialize_rows::<Employee>(black_box(payload.as_str()), false).unwrap();
                    let chk = rows[0].id ^ rows[rows.len() - 1].id;
                    (rows, chk)
                },
            );
        }
        {
            let payload = Arc::clone(&json_bytes);
            run_scenario(
                "v1: Rust serde_json owned String",
                threads,
                retain_per_thread,
                warmup,
                duration,
                move || {
                    let rows: Vec<EmployeeSerde> =
                        serde_json::from_slice(black_box(payload.as_slice())).unwrap();
                    let chk = rows[0].id ^ rows[rows.len() - 1].id;
                    (rows, chk)
                },
            );
        }
        {
            let payload = Arc::clone(&bin_v3);
            run_scenario(
                "BinV3: Rust AXON owned String",
                threads,
                retain_per_thread,
                warmup,
                duration,
                move || {
                    let rows =
                        deserialize_binary::<Employee>(black_box(payload.as_slice())).unwrap();
                    let chk = rows[0].id ^ rows[rows.len() - 1].id;
                    (rows, chk)
                },
            );
        }
    }
}
