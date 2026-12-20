//! AXON v2.0 `CompactLlm` encoder and decoder, 100% wire-compatible with C# `AxonV2Encoder` / `AxonV2Decoder`.
//!
//! Uses a flat byte-slice arena (`Vec<u8>`) + `FxHashMap<&[u8], usize>` during analysis so encoding
//! incurs zero per-cell `String` allocations.

use std::borrow::Cow;

use rustc_hash::FxHashMap;

use crate::error::{AxonError, Result};
use crate::fast_num::{parse_i64_fast, parse_u64_fast};
use crate::fast_time::{
    civil_from_days_0001, format_base_date_6, parse_iso8601_bytes, parse_timestamp_with_base,
};
use crate::parser::{parse_borrowed_value, parse_compact_header, try_read_next_block_row};
use crate::reader::{RawCell, RowReader};
use crate::types::{
    AxonOptions, AxonTimestamp, AxonType, BorrowedValue, Delimiter, FieldDefinition, Schema,
    TimestampKind,
};
use crate::writer::AxonWriter;

const MIN_ROWS_FOR_DEFAULTS: usize = 3;
const MIN_ROWS_FOR_DELTA: usize = 3;
const MIN_ROWS_FOR_DICTIONARY: usize = 20;
const MAX_DICTIONARY_ENTRIES: usize = 16;
const MAX_TIMESTAMP_DELTA_SECS: i64 = 10_000_000;

/// Compresses a raw v1 row body (separated by `options.delimiter`) into an AXON v2.0 block
/// (`v2` header flag, auto column defaults, `^` repeat markers, `I+`/`T+` deltas, `@yyMMdd`
/// multi-column timestamps, inline header dictionaries, omitted `:S`, and trailing default omission).
pub fn compress_raw_block(
    output: &mut Vec<u8>,
    block_name: &str,
    fields_suffix: &[u8],
    raw_rows_body: &[u8],
    row_count: usize,
    options: &AxonOptions,
) -> Result<()> {
    let base_fields = parse_suffix_fields(fields_suffix)?;
    let col_count = base_fields.len();
    let delim = options.delimiter;

    if row_count == 0 || col_count == 0 {
        let empty_plans: Vec<ColumnPlan> = base_fields.into_iter().map(ColumnPlan::new).collect();
        write_v2_header(output, block_name, row_count, delim, None, &empty_plans, options);
        output.push(b'~');
        return Ok(());
    }

    // Extract all decoded cell slices into a contiguous arena (zero per-cell String allocations!)
    let total_cells = row_count * col_count;
    let mut cell_offsets = vec![0u32; total_cells];
    let mut cell_lens = vec![-1i32; total_cells];
    let mut arena = Vec::with_capacity(raw_rows_body.len());

    let actual_rows = match delim {
        Delimiter::Pipe => extract_cell_matrix::<b'|'>(
            raw_rows_body,
            row_count,
            col_count,
            &mut arena,
            &mut cell_offsets,
            &mut cell_lens,
        )?,
        Delimiter::Comma => extract_cell_matrix::<b','>(
            raw_rows_body,
            row_count,
            col_count,
            &mut arena,
            &mut cell_offsets,
            &mut cell_lens,
        )?,
        Delimiter::Tab => extract_cell_matrix::<b'\t'>(
            raw_rows_body,
            row_count,
            col_count,
            &mut arena,
            &mut cell_offsets,
            &mut cell_lens,
        )?,
    };

    let base_date = if options.enable_multi_column_timestamps {
        find_multi_column_base_date(&base_fields, &arena, &cell_offsets, &cell_lens, actual_rows)
    } else {
        None
    };

    let plans = analyze_columns(
        base_fields,
        &arena,
        &cell_offsets,
        &cell_lens,
        actual_rows,
        base_date,
        options,
    );

    write_v2_header(output, block_name, actual_rows, delim, base_date, &plans, options);
    match delim {
        Delimiter::Pipe => write_v2_rows::<b'|'>(
            output,
            &arena,
            &cell_offsets,
            &cell_lens,
            actual_rows,
            &plans,
            base_date,
            options,
        ),
        Delimiter::Comma => write_v2_rows::<b','>(
            output,
            &arena,
            &cell_offsets,
            &cell_lens,
            actual_rows,
            &plans,
            base_date,
            options,
        ),
        Delimiter::Tab => write_v2_rows::<b'\t'>(
            output,
            &arena,
            &cell_offsets,
            &cell_lens,
            actual_rows,
            &plans,
            base_date,
            options,
        ),
    }
    output.push(b'~');
    Ok(())
}

fn parse_suffix_fields(fields_suffix: &[u8]) -> Result<Vec<FieldDefinition>> {
    let p_start = match memchr::memchr(b'(', fields_suffix) {
        Some(i) => i,
        None => return Ok(Vec::new()),
    };
    let p_end = match memchr::memrchr(b')', fields_suffix) {
        Some(i) if i > p_start => i,
        _ => return Ok(Vec::new()),
    };
    let mut synthetic = Vec::with_capacity(6 + (p_end - p_start + 1));
    synthetic.extend_from_slice(b"`X[0]");
    synthetic.extend_from_slice(&fields_suffix[p_start..=p_end]);
    Ok(parse_compact_header(&synthetic, false)?.fields)
}

fn extract_cell_matrix<const DELIM: u8>(
    raw_rows_body: &[u8],
    expected_rows: usize,
    col_count: usize,
    arena: &mut Vec<u8>,
    cell_offsets: &mut [u32],
    cell_lens: &mut [i32],
) -> Result<usize> {
    let mut pos = 0usize;
    let mut row = 0usize;

    while row < expected_rows {
        let Some(line) = try_read_next_block_row(raw_rows_body, &mut pos, false) else {
            break;
        };
        let mut reader = RowReader::<DELIM>::new(line);
        let row_base = row * col_count;
        for c in 0..col_count {
            match reader.next_cell(false)? {
                None => {
                    cell_lens[row_base + c] = -1;
                }
                Some(cell) if cell.is_null() => {
                    cell_lens[row_base + c] = -1;
                }
                Some(cell) => {
                    let b = cell.bytes.as_ref();
                    cell_offsets[row_base + c] = arena.len() as u32;
                    cell_lens[row_base + c] = b.len() as i32;
                    arena.extend_from_slice(b);
                }
            }
        }
        row += 1;
    }

    Ok(row)
}

#[inline(always)]
fn cell_slice<'a>(arena: &'a [u8], offsets: &[u32], lens: &[i32], idx: usize) -> Option<&'a [u8]> {
    let len = lens[idx];
    if len < 0 {
        None
    } else {
        let off = offsets[idx] as usize;
        Some(&arena[off..off + (len as usize)])
    }
}

#[inline]
fn try_parse_exact_utc_whole_second(bytes: &[u8]) -> Option<AxonTimestamp> {
    if bytes.len() == 20 && bytes[19] == b'Z' {
        let ts = parse_iso8601_bytes(bytes)?;
        if ts.kind == TimestampKind::Utc && ts.ticks % AxonTimestamp::TICKS_PER_SECOND == 0 {
            return Some(ts);
        }
    }
    None
}

fn find_multi_column_base_date(
    fields: &[FieldDefinition],
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    row_count: usize,
) -> Option<AxonTimestamp> {
    let col_count = fields.len();
    let mut min_day_ticks = i64::MAX;
    let mut eligible = 0usize;

    for (c, field) in fields.iter().enumerate() {
        if field.field_type != AxonType::Timestamp {
            continue;
        }
        for r in 0..row_count {
            if let Some(span) = cell_slice(arena, offsets, lens, r * col_count + c) {
                if let Some(ts) = try_parse_exact_utc_whole_second(span) {
                    let total_days = ts.ticks.div_euclid(AxonTimestamp::TICKS_PER_DAY);
                    let (year, _, _) = civil_from_days_0001(total_days);
                    if (2000..=2099).contains(&year) {
                        let day_ticks = total_days * AxonTimestamp::TICKS_PER_DAY;
                        if day_ticks < min_day_ticks {
                            min_day_ticks = day_ticks;
                        }
                        eligible += 1;
                    }
                }
            }
        }
    }

    if eligible > 0 {
        Some(AxonTimestamp {
            ticks: min_day_ticks,
            kind: TimestampKind::Utc,
        })
    } else {
        None
    }
}

struct ColumnPlan {
    field: FieldDefinition,
    is_delta: bool,
    has_default: bool,
    default_raw: Option<Vec<u8>>,
    default_dict_index: Option<usize>,
    dictionary: Option<Vec<Vec<u8>>>,
    dict_lookup: Option<FxHashMap<Vec<u8>, usize>>,
}

impl ColumnPlan {
    fn new(field: FieldDefinition) -> Self {
        Self {
            field,
            is_delta: false,
            has_default: false,
            default_raw: None,
            default_dict_index: None,
            dictionary: None,
            dict_lookup: None,
        }
    }
}

fn analyze_columns(
    fields: Vec<FieldDefinition>,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    row_count: usize,
    base_date: Option<AxonTimestamp>,
    options: &AxonOptions,
) -> Vec<ColumnPlan> {
    let col_count = fields.len();
    let mut plans = Vec::with_capacity(col_count);

    for (c, field) in fields.into_iter().enumerate() {
        let mut plan = ColumnPlan::new(field);

        if plan.field.field_type == AxonType::Timestamp
            && options.enable_multi_column_timestamps
            && row_count >= MIN_ROWS_FOR_DELTA
            && let Some(bd) = base_date
        {
            evaluate_timestamp_delta(
                &mut plan,
                c,
                col_count,
                row_count,
                arena,
                offsets,
                lens,
                bd,
            );
        }

        if plan.field.field_type == AxonType::Integer
            && options.enable_delta_integers
            && row_count >= MIN_ROWS_FOR_DELTA
        {
            evaluate_integer_delta(&mut plan, c, col_count, row_count, arena, offsets, lens);
        }

        if plan.field.field_type == AxonType::String
            && options.enable_column_dictionaries
            && row_count >= MIN_ROWS_FOR_DICTIONARY
        {
            evaluate_string_dictionary(
                &mut plan,
                c,
                col_count,
                row_count,
                arena,
                offsets,
                lens,
                options.auto_column_defaults,
            );
        }

        if options.auto_column_defaults
            && !plan.is_delta
            && plan.dictionary.is_none()
            && row_count >= MIN_ROWS_FOR_DEFAULTS
        {
            evaluate_column_default(
                &mut plan, c, col_count, row_count, arena, offsets, lens, base_date,
            );
        }

        plans.push(plan);
    }

    plans
}

fn evaluate_integer_delta(
    plan: &mut ColumnPlan,
    col: usize,
    col_count: usize,
    row_count: usize,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
) {
    let mut raw_bytes = 0usize;
    let mut delta_bytes = 0usize;
    let mut prev: Option<i64> = None;
    let mut non_null = 0usize;

    for r in 0..row_count {
        match cell_slice(arena, offsets, lens, r * col_count + col) {
            None => {
                raw_bytes += 1;
                delta_bytes += 1;
            }
            Some(span) => {
                let Some(cur) = parse_i64_fast(span) else {
                    return;
                };
                raw_bytes += span.len();
                non_null += 1;
                match prev {
                    None => {
                        delta_bytes += span.len();
                        prev = Some(cur);
                    }
                    Some(p) => {
                        let Some(delta) = cur.checked_sub(p) else {
                            return;
                        };
                        prev = Some(cur);
                        delta_bytes += if delta == 1 { 0 } else { count_i64_digits(delta) };
                    }
                }
            }
        }
    }

    if non_null >= MIN_ROWS_FOR_DELTA && delta_bytes + 2 < raw_bytes {
        plan.is_delta = true;
    }
}

#[allow(clippy::too_many_arguments)]
fn evaluate_timestamp_delta(
    plan: &mut ColumnPlan,
    col: usize,
    col_count: usize,
    row_count: usize,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    base_date: AxonTimestamp,
) {
    let mut base_bytes = 0usize;
    let mut delta_bytes = 0usize;
    let mut prev: Option<AxonTimestamp> = None;
    let mut prev_delta: Option<i64> = None;
    let mut delta_hits = 0usize;

    for r in 0..row_count {
        match cell_slice(arena, offsets, lens, r * col_count + col) {
            None => {
                base_bytes += 1;
                delta_bytes += 1;
            }
            Some(span) => {
                let Some(ts) = try_parse_exact_utc_whole_second(span) else {
                    base_bytes += span.len();
                    delta_bytes += span.len();
                    continue;
                };
                let rel_len = measure_relative_date_len(ts, base_date);
                base_bytes += rel_len;
                match prev {
                    None => {
                        delta_bytes += rel_len;
                        prev = Some(ts);
                    }
                    Some(p) => {
                        let dticks = ts.ticks - p.ticks;
                        let dsecs = dticks / AxonTimestamp::TICKS_PER_SECOND;
                        prev = Some(ts);
                        if dticks % AxonTimestamp::TICKS_PER_SECOND == 0
                            && dsecs.abs() < MAX_TIMESTAMP_DELTA_SECS
                        {
                            let repeated = prev_delta == Some(dsecs) && col_count > 1;
                            prev_delta = Some(dsecs);
                            delta_hits += 1;
                            delta_bytes += if repeated { 0 } else { count_i64_digits(dsecs) };
                        } else {
                            prev_delta = None;
                            delta_bytes += rel_len + 2;
                        }
                    }
                }
            }
        }
    }

    if delta_hits >= MIN_ROWS_FOR_DELTA - 1 && delta_bytes + 3 < base_bytes {
        plan.is_delta = true;
    }
}

#[allow(clippy::too_many_arguments)]
fn evaluate_string_dictionary( // NOSONAR - S3776: hot-path dictionary analysis
    plan: &mut ColumnPlan,
    col: usize,
    col_count: usize,
    row_count: usize,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    allow_default: bool,
) {
    // Zero-allocation slice map borrowing straight from `arena`!
    let mut counts: FxHashMap<&[u8], usize> =
        FxHashMap::with_capacity_and_hasher(MAX_DICTIONARY_ENTRIES + 1, Default::default());
    let mut null_count = 0usize;
    let mut raw_non_null_bytes = 0usize;

    for r in 0..row_count {
        match cell_slice(arena, offsets, lens, r * col_count + col) {
            None => null_count += 1,
            Some(span) => {
                raw_non_null_bytes += span.len();
                if let Some(cnt) = counts.get_mut(span) {
                    *cnt += 1;
                } else {
                    if counts.len() >= MAX_DICTIONARY_ENTRIES {
                        return;
                    }
                    counts.insert(span, 1);
                }
            }
        }
    }

    if counts.len() < 2 {
        return;
    }

    let mut ordered: Vec<(&[u8], usize)> = counts.into_iter().collect();
    ordered.sort_unstable_by_key(|a| std::cmp::Reverse(a.1));

    let mut header_cost = 2usize; // '[' and ']'
    let mut dict_cell_cost = 0usize;
    for (i, &(val, cnt)) in ordered.iter().enumerate() {
        if i > 0 {
            header_cost += 1;
        }
        header_cost += measure_header_value_len(val);
        dict_cell_cost += cnt * if i < 10 { 1 } else { 2 };
    }

    let default_null = allow_default && null_count >= MIN_ROWS_FOR_DEFAULTS && null_count * 2 >= row_count;
    let default_zero =
        allow_default && !default_null && ordered[0].1 >= MIN_ROWS_FOR_DEFAULTS && ordered[0].1 * 2 >= row_count;
    if default_zero {
        dict_cell_cost -= ordered[0].1;
        header_cost += 2; // "=0"
    } else if default_null {
        header_cost += 2; // "=_"
    }

    let best_plain_saved = if allow_default && ordered[0].1 * 2 >= row_count {
        (ordered[0].1 * ordered[0].0.len())
            .saturating_sub(measure_header_value_len(ordered[0].0) + 1)
    } else {
        0
    };
    let plain_net_cost = raw_non_null_bytes.saturating_sub(best_plain_saved);
    let dict_net_cost = (header_cost + dict_cell_cost).saturating_sub(if default_null {
        null_count
    } else {
        0
    });

    if dict_net_cost + 16 < plain_net_cost {
        let mut dict = Vec::with_capacity(ordered.len());
        let mut lookup = FxHashMap::with_capacity_and_hasher(ordered.len(), Default::default());
        for (i, &(val, _)) in ordered.iter().enumerate() {
            let owned = val.to_vec();
            lookup.insert(owned.clone(), i);
            dict.push(owned);
        }
        plan.dictionary = Some(dict);
        plan.dict_lookup = Some(lookup);
        if default_null {
            plan.has_default = true;
            plan.default_raw = None;
        } else if default_zero {
            plan.has_default = true;
            plan.default_raw = Some(b"0".to_vec());
            plan.default_dict_index = Some(0);
        }
    }
}

#[allow(clippy::too_many_arguments)]
fn evaluate_column_default( // NOSONAR - S3776: hot-path default analysis
    plan: &mut ColumnPlan,
    col: usize,
    col_count: usize,
    row_count: usize,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    base_date: Option<AxonTimestamp>,
) {
    // Boyer-Moore Majority Vote: finds any value occurring in >= 50% of rows
    // in O(N) time with ZERO HashMap and ZERO heap allocations on non-timestamp columns!
    let is_ts_base = plan.field.field_type == AxonType::Timestamp && base_date.is_some();
    if is_ts_base {
        evaluate_column_default_ts(plan, col, col_count, row_count, arena, offsets, lens, base_date.unwrap());
        return;
    }

    let mut null_count = 0usize;
    let mut cand: Option<&[u8]> = None;
    let mut votes = 0usize;
    let mut last_non_null: Option<&[u8]> = None;

    for r in 0..row_count {
        match cell_slice(arena, offsets, lens, r * col_count + col) {
            None => null_count += 1,
            Some(span) => {
                last_non_null = Some(span);
                if votes == 0 {
                    cand = Some(span);
                    votes = 1;
                } else if cand == Some(span) {
                    votes += 1;
                } else {
                    votes -= 1;
                }
            }
        }
    }

    // Check null majority first
    let mut best_is_null = false;
    let mut best_count = 0usize;
    let mut best_slice: Option<&[u8]> = None;

    if null_count * 2 >= row_count && null_count >= MIN_ROWS_FOR_DEFAULTS {
        best_is_null = true;
        best_count = null_count;
    }

    // Verify Boyer-Moore candidate (and last element for exact 50/50 split ties)
    let ftype = plan.field.field_type;
    for candidate in [cand, if last_non_null != cand { last_non_null } else { None }] {
        let Some(c_raw) = candidate else { continue };
        let c_norm = normalize_compact_numeric_key(ftype, c_raw);
        let c_bytes = c_norm.as_ref();
        if c_bytes.is_empty() {
            continue;
        }
        let mut cnt = 0usize;
        let is_num = matches!(ftype, AxonType::Float | AxonType::Decimal);
        for r in 0..row_count {
            if let Some(span) = cell_slice(arena, offsets, lens, r * col_count + col)
                && (span == c_raw || matches_default_numeric_aware(span, c_bytes, is_num))
            {
                cnt += 1;
            }
        }
        if cnt > best_count {
            best_count = cnt;
            best_is_null = false;
            best_slice = Some(c_raw);
        }
    }

    if best_count * 2 < row_count || best_count < MIN_ROWS_FOR_DEFAULTS {
        return;
    }

    if best_is_null {
        if best_count > 2 {
            plan.has_default = true;
            plan.default_raw = None;
        }
        return;
    }

    let Some(raw_winner) = best_slice else { return };
    let norm = normalize_compact_numeric_key(ftype, raw_winner);
    let val = norm.as_ref();
    if val.is_empty() {
        return;
    }
    let header_len = 1 + measure_header_value_len(val);
    if best_count * val.len() > header_len {
        plan.has_default = true;
        plan.default_raw = Some(val.to_vec());
    }
}

#[allow(clippy::too_many_arguments)]
fn evaluate_column_default_ts(
    plan: &mut ColumnPlan,
    col: usize,
    col_count: usize,
    row_count: usize,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    base_date: AxonTimestamp,
) {
    let mut counts: FxHashMap<Vec<u8>, usize> =
        FxHashMap::with_capacity_and_hasher(16, Default::default());
    let mut null_count = 0usize;

    for r in 0..row_count {
        match cell_slice(arena, offsets, lens, r * col_count + col) {
            None => null_count += 1,
            Some(span) => {
                let key = if let Some(ts) = try_parse_exact_utc_whole_second(span) {
                    format_relative_date_bytes(ts, base_date)
                } else {
                    span.to_vec()
                };
                *counts.entry(key).or_insert(0) += 1;
            }
        }
    }

    let mut best_is_null = null_count > 0;
    let mut best_count = null_count;
    let mut best_val: Option<Vec<u8>> = None;
    for (k, cnt) in counts {
        if cnt > best_count {
            best_count = cnt;
            best_val = Some(k);
            best_is_null = false;
        }
    }

    if best_count * 2 < row_count
        || best_count < MIN_ROWS_FOR_DEFAULTS
        || (!best_is_null && best_val.as_ref().is_none_or(Vec::is_empty))
    {
        return;
    }

    let cell_len = if best_is_null { 1 } else { best_val.as_ref().unwrap().len() };
    let header_len = 1 + if best_is_null {
        1
    } else {
        measure_header_value_len(best_val.as_ref().unwrap())
    };
    if best_count * cell_len > header_len {
        plan.has_default = true;
        plan.default_raw = if best_is_null { None } else { best_val };
    }
}

fn write_v2_header(
    output: &mut Vec<u8>,
    block_name: &str,
    row_count: usize,
    delim: Delimiter,
    base_date: Option<AxonTimestamp>,
    plans: &[ColumnPlan],
    options: &AxonOptions,
) {
    let mut w = AxonWriter::new(output);
    w.write_byte(b'`');
    w.write_raw(block_name.as_bytes());
    w.write_byte(b'[');
    w.write_usize(row_count);
    w.write_byte(delim.as_byte());
    w.write_raw(b"v2");
    if let Some(bd) = base_date {
        w.write_byte(b'@');
        let mut d6 = [0u8; 6];
        format_base_date_6(bd, &mut d6);
        w.write_raw(&d6);
    }
    w.write_raw(b"](");
    for (c, plan) in plans.iter().enumerate() {
        if c > 0 {
            w.write_byte(b',');
        }
        w.write_raw(plan.field.name.as_bytes());
        if !(plan.field.field_type == AxonType::String && options.omit_default_string_type) {
            w.write_byte(b':');
            w.write_byte(plan.field.field_type.to_byte());
            if plan.is_delta {
                w.write_byte(b'+');
            }
        }
        if plan.field.is_nullable {
            w.write_byte(b'?');
        }
        if let Some(dict) = &plan.dictionary {
            w.write_byte(b'[');
            for (i, entry) in dict.iter().enumerate() {
                if i > 0 {
                    w.write_byte(b',');
                }
                write_header_escaped_value(&mut w, entry);
            }
            w.write_byte(b']');
        }
        if plan.has_default {
            w.write_byte(b'=');
            match &plan.default_raw {
                None => w.write_byte(b'_'),
                Some(def) => write_header_escaped_value(&mut w, def),
            }
        }
    }
    w.write_raw(b")\n");
}

#[allow(clippy::too_many_arguments)]
fn write_v2_rows<const DELIM: u8>( // NOSONAR - S3776: hot-path v2 row writer
    output: &mut Vec<u8>,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    row_count: usize,
    plans: &[ColumnPlan],
    base_date: Option<AxonTimestamp>,
    options: &AxonOptions,
) {
    let col_count = plans.len();
    let mut prev_ints = vec![0i64; col_count];
    let mut has_prev_int = vec![false; col_count];
    let mut prev_ts = vec![AxonTimestamp::default(); col_count];
    let mut has_prev_ts = vec![false; col_count];
    let mut prev_ts_deltas = vec![0i64; col_count];
    let mut has_prev_ts_delta = vec![false; col_count];

    let mut cell_starts = vec![0usize; col_count];
    let mut cell_lens = vec![0usize; col_count];
    let mut row_scratch = Vec::with_capacity(256);

    for r in 0..row_count {
        row_scratch.clear();
        let mut last_non_empty: Option<usize> = None;

        for (c, plan) in plans.iter().enumerate() {
            cell_starts[c] = row_scratch.len();
            let idx = r * col_count + c;
            let cell = cell_slice(arena, offsets, lens, idx);

            if plan.is_delta && plan.field.field_type == AxonType::Integer {
                encode_delta_int(
                    &mut row_scratch,
                    cell,
                    col_count == 1,
                    &mut prev_ints[c],
                    &mut has_prev_int[c],
                );
            } else if plan.is_delta && plan.field.field_type == AxonType::Timestamp {
                encode_delta_ts(
                    &mut row_scratch,
                    cell,
                    col_count == 1,
                    base_date.unwrap(),
                    &mut prev_ts[c],
                    &mut has_prev_ts[c],
                    &mut prev_ts_deltas[c],
                    &mut has_prev_ts_delta[c],
                );
            } else if let Some(lookup) = &plan.dict_lookup {
                encode_dict_cell(
                    &mut row_scratch,
                    r,
                    c,
                    col_count,
                    cell,
                    arena,
                    offsets,
                    lens,
                    plan,
                    lookup,
                    options.enable_repeat_marker,
                );
            } else {
                encode_general_cell::<DELIM>(
                    &mut row_scratch,
                    r,
                    c,
                    col_count,
                    cell,
                    arena,
                    offsets,
                    lens,
                    plan,
                    base_date,
                    options.enable_repeat_marker,
                );
            }

            cell_lens[c] = row_scratch.len() - cell_starts[c];
            if cell_lens[c] > 0 {
                last_non_empty = Some(c);
            }
        }

        let emit_count = if options.omit_trailing_defaults {
            last_non_empty.map_or(0, |c| c + 1)
        } else {
            col_count
        };

        if emit_count == 0 {
            if col_count >= 2 {
                output.push(DELIM);
            } else if plans[0].has_default {
                match &plans[0].default_raw {
                    None => output.push(b'_'),
                    Some(def) => {
                        let mut w = AxonWriter::new(output);
                        w.write_str_v2::<DELIM>(
                            std::str::from_utf8(def).unwrap_or(""),
                            true,
                            true,
                            true,
                        );
                    }
                }
            } else {
                output.extend_from_slice(b"\"\"");
            }
            output.push(b'\n');
            continue;
        }

        for c in 0..emit_count {
            if c > 0 {
                output.push(DELIM);
            }
            let len = cell_lens[c];
            if len > 0 {
                let s = cell_starts[c];
                output.extend_from_slice(&row_scratch[s..s + len]);
            }
        }
        output.push(b'\n');
    }
}

fn encode_delta_int(
    dst: &mut Vec<u8>,
    cell: Option<&[u8]>,
    is_only_col: bool,
    prev: &mut i64,
    has_prev: &mut bool,
) {
    let Some(span) = cell else {
        dst.push(b'_');
        return;
    };
    let cur = parse_i64_fast(span).unwrap_or(0);
    let mut w = AxonWriter::new(dst);
    if !*has_prev {
        w.write_i64(cur);
        *prev = cur;
        *has_prev = true;
        return;
    }
    let delta = cur - *prev;
    *prev = cur;
    if delta != 1 || is_only_col {
        w.write_i64(delta);
    }
}

#[allow(clippy::too_many_arguments)]
fn encode_delta_ts(
    dst: &mut Vec<u8>,
    cell: Option<&[u8]>,
    is_only_col: bool,
    base_date: AxonTimestamp,
    prev: &mut AxonTimestamp,
    has_prev: &mut bool,
    prev_delta: &mut i64,
    has_prev_delta: &mut bool,
) {
    let Some(span) = cell else {
        dst.push(b'_');
        return;
    };
    let Some(ts) = try_parse_exact_utc_whole_second(span) else {
        dst.extend_from_slice(span);
        *has_prev_delta = false;
        return;
    };
    let mut w = AxonWriter::new(dst);
    if !*has_prev {
        write_relative_date(&mut w, ts, base_date, false);
        *prev = ts;
        *has_prev = true;
        *has_prev_delta = false;
        return;
    }
    let dticks = ts.ticks - prev.ticks;
    let dsecs = dticks / AxonTimestamp::TICKS_PER_SECOND;
    *prev = ts;
    if dticks % AxonTimestamp::TICKS_PER_SECOND == 0 && dsecs.abs() < MAX_TIMESTAMP_DELTA_SECS {
        if *has_prev_delta && dsecs == *prev_delta && !is_only_col {
            return;
        }
        w.write_i64(dsecs);
        *prev_delta = dsecs;
        *has_prev_delta = true;
        return;
    }
    *has_prev_delta = false;
    write_relative_date(&mut w, ts, base_date, true);
}

#[allow(clippy::too_many_arguments)]
fn encode_dict_cell(
    dst: &mut Vec<u8>,
    r: usize,
    c: usize,
    col_count: usize,
    cell: Option<&[u8]>,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    plan: &ColumnPlan,
    lookup: &FxHashMap<Vec<u8>, usize>,
    enable_repeat: bool,
) {
    let Some(span) = cell else {
        if !(plan.has_default && plan.default_raw.is_none()) {
            dst.push(b'_');
        }
        return;
    };
    let dict_idx = lookup[span];
    if plan.has_default && plan.default_dict_index == Some(dict_idx) {
        return;
    }
    if enable_repeat
        && r > 0
        && dict_idx >= 10
        && same_as_prev_cell(r, c, col_count, Some(span), arena, offsets, lens)
    {
        dst.push(b'^');
        return;
    }
    let mut w = AxonWriter::new(dst);
    w.write_usize(dict_idx);
}

#[allow(clippy::too_many_arguments)]
fn encode_general_cell<const DELIM: u8>(
    dst: &mut Vec<u8>,
    r: usize,
    c: usize,
    col_count: usize,
    cell: Option<&[u8]>,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
    plan: &ColumnPlan,
    base_date: Option<AxonTimestamp>,
    enable_repeat: bool,
) {
    let Some(span) = cell else {
        if !(plan.has_default && plan.default_raw.is_none()) {
            dst.push(b'_');
        }
        return;
    };

    let formatted_ts = if plan.field.field_type == AxonType::Timestamp {
        base_date.and_then(|bd| {
            try_parse_exact_utc_whole_second(span).map(|ts| format_relative_date_bytes(ts, bd))
        })
    } else {
        None
    };

    let logical: &[u8] = formatted_ts.as_deref().unwrap_or(span);
    let is_compact_num = formatted_ts.is_none()
        && matches!(plan.field.field_type, AxonType::Float | AxonType::Decimal);

    if plan.has_default {
        if let Some(def) = &plan.default_raw {
            if matches_default_numeric_aware(logical, def, is_compact_num) {
                return;
            }
        }
    }

    let wire_start = dst.len();
    if plan.field.field_type == AxonType::String {
        let mut w = AxonWriter::new(dst);
        w.write_str_v2::<DELIM>(
            std::str::from_utf8(logical).unwrap_or(""),
            c == 0,
            col_count == 1,
            plan.has_default,
        );
    } else if is_compact_num {
        write_trimmed_leading_zero(dst, logical);
    } else {
        dst.extend_from_slice(logical);
    }

    let wire_len = dst.len() - wire_start;
    if enable_repeat
        && r > 0
        && wire_len > 1
        && same_as_prev_cell(r, c, col_count, Some(span), arena, offsets, lens)
    {
        dst.truncate(wire_start);
        dst.push(b'^');
    }
}

#[inline(always)]
fn same_as_prev_cell(
    r: usize,
    c: usize,
    col_count: usize,
    cur: Option<&[u8]>,
    arena: &[u8],
    offsets: &[u32],
    lens: &[i32],
) -> bool {
    cell_slice(arena, offsets, lens, (r - 1) * col_count + c) == cur
}

fn write_header_escaped_value(w: &mut AxonWriter<'_>, bytes: &[u8]) {
    if !needs_header_quoting(bytes) {
        w.write_raw(bytes);
        return;
    }
    w.write_byte(b'"');
    for &b in bytes {
        match b {
            b'\\' => w.write_raw(b"\\\\"),
            b'"' => w.write_raw(b"\\\""),
            b'\n' => w.write_raw(b"\\n"),
            b'\r' => w.write_raw(b"\\r"),
            b'\t' => w.write_raw(b"\\t"),
            _ => w.write_byte(b),
        }
    }
    w.write_byte(b'"');
}

fn needs_header_quoting(bytes: &[u8]) -> bool {
    if bytes.is_empty() {
        return true;
    }
    if bytes.len() == 1 && matches!(bytes[0], b'_' | b'^') {
        return true;
    }
    if bytes[0].is_ascii_whitespace() || bytes[bytes.len() - 1].is_ascii_whitespace() {
        return true;
    }
    bytes.iter().any(|&b| {
        matches!(
            b,
            b',' | b']' | b')' | b'}' | b'[' | b'(' | b'=' | b'"' | b'\\' | b'\n' | b'\r' | b'\t'
        )
    })
}

fn measure_header_value_len(bytes: &[u8]) -> usize {
    if !needs_header_quoting(bytes) {
        return bytes.len();
    }
    let mut len = 2usize;
    for &b in bytes {
        len += if matches!(b, b'\\' | b'"' | b'\n' | b'\r' | b'\t') {
            2
        } else {
            1
        };
    }
    len
}

fn measure_relative_date_len(ts: AxonTimestamp, base: AxonTimestamp) -> usize {
    let diff_ticks = ts.ticks - base.ticks;
    let days = diff_ticks.div_euclid(AxonTimestamp::TICKS_PER_DAY);
    let secs = (diff_ticks - days * AxonTimestamp::TICKS_PER_DAY) / AxonTimestamp::TICKS_PER_SECOND;
    let dlen = count_i64_digits(days);
    if secs == 0 {
        dlen
    } else {
        dlen + 1 + count_i64_digits(secs)
    }
}

fn format_relative_date_bytes(ts: AxonTimestamp, base: AxonTimestamp) -> Vec<u8> {
    let mut out = Vec::with_capacity(16);
    let mut w = AxonWriter::new(&mut out);
    write_relative_date(&mut w, ts, base, false);
    out
}

fn write_relative_date(
    w: &mut AxonWriter<'_>,
    ts: AxonTimestamp,
    base: AxonTimestamp,
    force_plus: bool,
) {
    let diff_ticks = ts.ticks - base.ticks;
    let days = diff_ticks.div_euclid(AxonTimestamp::TICKS_PER_DAY);
    let secs = (diff_ticks - days * AxonTimestamp::TICKS_PER_DAY) / AxonTimestamp::TICKS_PER_SECOND;
    w.write_i64(days);
    if secs != 0 || force_plus {
        w.write_byte(b'+');
        w.write_i64(secs);
    }
}

fn count_i64_digits(v: i64) -> usize {
    if v == 0 {
        return 1;
    }
    let mut count = if v < 0 { 1 } else { 0 };
    let mut u = v.unsigned_abs();
    while u > 0 {
        u /= 10;
        count += 1;
    }
    count
}

fn normalize_compact_numeric_key(ft: AxonType, span: &[u8]) -> Cow<'_, [u8]> {
    if matches!(ft, AxonType::Float | AxonType::Decimal) {
        if span.len() > 2 && span[0] == b'0' && span[1] == b'.' {
            return Cow::Borrowed(&span[1..]);
        }
        if span.len() > 3 && span[0] == b'-' && span[1] == b'0' && span[2] == b'.' {
            let mut v = Vec::with_capacity(span.len() - 1);
            v.push(b'-');
            v.extend_from_slice(&span[2..]);
            return Cow::Owned(v);
        }
    }
    Cow::Borrowed(span)
}

fn matches_default_numeric_aware(logical: &[u8], def: &[u8], is_compact: bool) -> bool {
    if !is_compact {
        return logical == def;
    }
    if logical.len() > 2 && logical[0] == b'0' && logical[1] == b'.' {
        return &logical[1..] == def;
    }
    if logical.len() > 3 && logical[0] == b'-' && logical[1] == b'0' && logical[2] == b'.' {
        return def.len() == logical.len() - 1 && def[0] == b'-' && logical[2..] == def[1..];
    }
    logical == def
}

fn write_trimmed_leading_zero(dst: &mut Vec<u8>, span: &[u8]) {
    if span.len() > 2 && span[0] == b'0' && span[1] == b'.' {
        dst.extend_from_slice(&span[1..]);
    } else if span.len() > 3 && span[0] == b'-' && span[1] == b'0' && span[2] == b'.' {
        dst.push(b'-');
        dst.extend_from_slice(&span[2..]);
    } else {
        dst.extend_from_slice(span);
    }
}

/// Stateful per-block AXON v2.0 decoder maintaining reusable per-column buffers
/// (ZERO per-cell heap allocations across the entire block!).
pub struct V2RowState<'s> {
    schema: &'s Schema,
    prev_bufs: Vec<Vec<u8>>,
    prev_is_null: Vec<bool>,
    prev_ints: Vec<i64>,
    has_prev_int: Vec<bool>,
    prev_ts: Vec<AxonTimestamp>,
    has_prev_ts: Vec<bool>,
    prev_ts_deltas: Vec<i64>,
    has_prev_ts_delta: Vec<bool>,
    resolved_defaults: Vec<Option<Option<&'s [u8]>>>,
    row_index: usize,
}

impl<'s> V2RowState<'s> {
    /// Creates a new v2 row decoding state for `schema`.
    pub fn new(schema: &'s Schema) -> Self {
        let cols = schema.fields.len();
        let mut resolved_defaults = Vec::with_capacity(cols);
        for f in &schema.fields {
            if !f.has_default {
                resolved_defaults.push(None);
            } else {
                let d = match &f.default_raw {
                    None => Some(None),
                    Some(def) => {
                        if let Some(dict) = &f.dictionary {
                            if let Some(idx) = parse_u64_fast(def.as_bytes()) {
                                dict.get(idx as usize).map(|s| Some(s.as_bytes()))
                            } else {
                                None
                            }
                        } else {
                            Some(Some(def.as_bytes()))
                        }
                    }
                };
                resolved_defaults.push(d);
            }
        }
        Self {
            schema,
            prev_bufs: (0..cols).map(|_| Vec::with_capacity(32)).collect(),
            prev_is_null: vec![true; cols],
            prev_ints: vec![0; cols],
            has_prev_int: vec![false; cols],
            prev_ts: vec![AxonTimestamp::default(); cols],
            has_prev_ts: vec![false; cols],
            prev_ts_deltas: vec![0; cols],
            has_prev_ts_delta: vec![false; cols],
            resolved_defaults,
            row_index: 0,
        }
    }

    /// Creates a canonical v1 schema matching `v2_schema` for typed row readers.
    pub fn create_canonical_schema(v2_schema: &Schema) -> Schema {
        let fields = v2_schema
            .fields
            .iter()
            .map(|f| FieldDefinition::new(f.name.clone(), f.field_type, f.is_nullable))
            .collect();
        Schema {
            name: v2_schema.name.clone(),
            fields,
            expected_row_count: v2_schema.expected_row_count,
            delimiter: v2_schema.delimiter,
            base_date: v2_schema.base_date,
            version: 1,
        }
    }

    /// Expands a v2 row into a canonical v1 byte line in `out_line` (reusing allocation across rows).
    pub fn expand_row_to_canonical_line(
        &mut self,
        raw_line: &[u8],
        strict: bool,
        out_line: &mut Vec<u8>,
    ) -> Result<()> {
        out_line.clear();
        match self.schema.delimiter {
            Delimiter::Pipe => self.expand_row_delim::<b'|'>(raw_line, strict, out_line),
            Delimiter::Comma => self.expand_row_delim::<b','>(raw_line, strict, out_line),
            Delimiter::Tab => self.expand_row_delim::<b'\t'>(raw_line, strict, out_line),
        }
    }

    fn expand_row_delim<const DELIM: u8>(
        &mut self,
        raw_line: &[u8],
        strict: bool,
        out_line: &mut Vec<u8>,
    ) -> Result<()> {
        let mut reader = RowReader::<DELIM>::new(raw_line);
        let cols = self.schema.fields.len();

        for c in 0..cols {
            if c > 0 {
                out_line.push(DELIM);
            }
            let cell = reader.next_cell(strict)?;
            let is_null = self.resolve_cell_into_prev(c, cell, strict)?;
            let mut w = AxonWriter::new(out_line);
            if is_null {
                w.write_null();
            } else {
                let bytes = self.prev_bufs[c].as_slice();
                if self.schema.fields[c].field_type == AxonType::String {
                    w.write_str::<DELIM>(
                        std::str::from_utf8(bytes)?,
                        c == 0,
                        cols == 1,
                    );
                } else {
                    w.write_raw(bytes);
                }
            }
        }

        if strict && reader.remaining_count(strict)? > 0 {
            return Err(AxonError::ColumnCountMismatch {
                schema: self.schema.name.clone(),
                expected: cols,
                actual: cols + 1,
            });
        }
        self.row_index += 1;
        Ok(())
    }

    /// Parses one v2 row directly into [`BorrowedValue`] cells.
    pub fn parse_row_into_borrowed<'a>(
        &mut self,
        raw_line: &'a [u8],
        strict: bool,
        out_cells: &mut Vec<BorrowedValue<'a>>,
    ) -> Result<()> {
        match self.schema.delimiter {
            Delimiter::Pipe => self.parse_borrowed_delim::<b'|'>(raw_line, strict, out_cells),
            Delimiter::Comma => self.parse_borrowed_delim::<b','>(raw_line, strict, out_cells),
            Delimiter::Tab => self.parse_borrowed_delim::<b'\t'>(raw_line, strict, out_cells),
        }
    }

    fn parse_borrowed_delim<'a, const DELIM: u8>(
        &mut self,
        raw_line: &'a [u8],
        strict: bool,
        out_cells: &mut Vec<BorrowedValue<'a>>,
    ) -> Result<()> {
        let mut reader = RowReader::<DELIM>::new(raw_line);
        let cols = self.schema.fields.len();

        for c in 0..cols {
            let cell = reader.next_cell(strict)?;
            let is_null = self.resolve_cell_into_prev(c, cell, strict)?;
            let field = &self.schema.fields[c];
            if is_null {
                if strict && !field.is_nullable {
                    return Err(AxonError::UnexpectedNull {
                        field: field.name.clone(),
                    });
                }
                out_cells.push(BorrowedValue::Null);
            } else {
                out_cells.push(parse_borrowed_value(
                    Cow::Owned(self.prev_bufs[c].clone()),
                    field,
                    self.schema.base_date,
                    strict,
                )?);
            }
        }

        if strict && reader.remaining_count(strict)? > 0 {
            return Err(AxonError::ColumnCountMismatch {
                schema: self.schema.name.clone(),
                expected: cols,
                actual: cols + 1,
            });
        }
        self.row_index += 1;
        Ok(())
    }

    /// Resolves column `c` directly into `self.prev_bufs[c]` (zero heap allocation after row 0!).
    /// Returns `Ok(true)` if the resolved value is null, `Ok(false)` if bytes are in `self.prev_bufs[c]`.
    #[inline(always)]
    fn resolve_cell_into_prev(
        &mut self,
        c: usize,
        cell: Option<RawCell<'_>>,
        strict: bool,
    ) -> Result<bool> {
        match cell {
            None => self.resolve_cell_inner(c, false, false, &[], strict),
            Some(rc) => self.resolve_cell_inner(c, true, rc.quoted, rc.bytes.as_ref(), strict),
        }
    }

    #[inline(always)]
    fn resolve_cell_inner( // NOSONAR - S3776: hot-path v2 cell decoder
        &mut self,
        c: usize,
        present: bool,
        quoted: bool,
        raw: &[u8],
        strict: bool,
    ) -> Result<bool> {
        let field = &self.schema.fields[c];

        // 1. Explicit unquoted `_` -> null
        if present && !quoted && raw == b"_" {
            self.prev_is_null[c] = true;
            return Ok(true);
        }

        // 2. Unquoted `^` -> repeat previous row (bytes already live in prev_bufs[c]!)
        if present && !quoted && raw == b"^" {
            if self.row_index == 0 {
                return Err(AxonError::InvalidV2Data(format!(
                    "Repeat marker '^' cannot appear on row 0 for field '{}'",
                    field.name
                )));
            }
            return Ok(self.prev_is_null[c]);
        }

        // 3. Delta integer column (`I+`)
        if field.is_delta && field.field_type == AxonType::Integer {
            let val = if !present || (!quoted && raw.is_empty()) {
                if !self.has_prev_int[c] {
                    return Err(AxonError::InvalidV2Data(format!(
                        "Empty delta cell on first integer row for '{}'",
                        field.name
                    )));
                }
                self.prev_ints[c] + 1
            } else {
                let parsed = parse_i64_fast(raw).ok_or_else(|| AxonError::InvalidValue {
                    field: field.name.clone(),
                    message: format!("Invalid I+ delta '{}'", String::from_utf8_lossy(raw)),
                })?;
                if self.has_prev_int[c] {
                    self.prev_ints[c] + parsed
                } else {
                    parsed
                }
            };
            self.prev_ints[c] = val;
            self.has_prev_int[c] = true;
            self.prev_is_null[c] = false;
            self.prev_bufs[c].clear();
            AxonWriter::new(&mut self.prev_bufs[c]).write_i64(val);
            return Ok(false);
        }

        // 4. Delta timestamp column (`T+`)
        if field.is_delta && field.field_type == AxonType::Timestamp {
            let ts = if !present || (!quoted && raw.is_empty()) {
                if !self.has_prev_ts[c] || !self.has_prev_ts_delta[c] {
                    return Err(AxonError::InvalidV2Data(format!(
                        "Empty T+ cell without previous delta for '{}'",
                        field.name
                    )));
                }
                AxonTimestamp {
                    ticks: self.prev_ts[c].ticks
                        + self.prev_ts_deltas[c] * AxonTimestamp::TICKS_PER_SECOND,
                    kind: self.prev_ts[c].kind,
                }
            } else if !self.has_prev_ts[c] || raw.len() >= 19 || memchr::memchr(b'+', raw).is_some()
            {
                let parsed =
                    parse_timestamp_with_base(raw, self.schema.base_date).ok_or_else(|| {
                        AxonError::InvalidValue {
                            field: field.name.clone(),
                            message: format!(
                                "Invalid T+ timestamp '{}'",
                                String::from_utf8_lossy(raw)
                            ),
                        }
                    })?;
                self.has_prev_ts_delta[c] = false;
                parsed
            } else {
                let dsecs = parse_i64_fast(raw).ok_or_else(|| AxonError::InvalidValue {
                    field: field.name.clone(),
                    message: format!("Invalid T+ delta '{}'", String::from_utf8_lossy(raw)),
                })?;
                self.prev_ts_deltas[c] = dsecs;
                self.has_prev_ts_delta[c] = true;
                AxonTimestamp {
                    ticks: self.prev_ts[c].ticks + dsecs * AxonTimestamp::TICKS_PER_SECOND,
                    kind: self.prev_ts[c].kind,
                }
            };
            self.prev_ts[c] = ts;
            self.has_prev_ts[c] = true;
            self.prev_is_null[c] = false;
            self.prev_bufs[c].clear();
            AxonWriter::new(&mut self.prev_bufs[c]).write_timestamp(ts);
            return Ok(false);
        }

        // 5. Omitted trailing cell or empty unquoted cell -> apply pre-resolved default
        if !present || (!quoted && raw.is_empty()) {
            if field.has_default {
                match self.resolved_defaults[c] {
                    Some(None) => {
                        self.prev_is_null[c] = true;
                        return Ok(true);
                    }
                    Some(Some(def_bytes)) => {
                        self.prev_is_null[c] = false;
                        self.prev_bufs[c].clear();
                        self.prev_bufs[c].extend_from_slice(def_bytes);
                        return Ok(false);
                    }
                    None => {
                        return Err(AxonError::InvalidV2Data(format!(
                            "Invalid default value for '{}'",
                            field.name
                        )));
                    }
                }
            }
            if !present {
                if strict && !field.is_nullable && field.field_type != AxonType::String {
                    return Err(AxonError::ColumnCountMismatch {
                        schema: self.schema.name.clone(),
                        expected: self.schema.fields.len(),
                        actual: c,
                    });
                }
                if field.is_nullable {
                    self.prev_is_null[c] = true;
                    return Ok(true);
                }
                self.prev_is_null[c] = false;
                self.prev_bufs[c].clear();
                return Ok(false);
            }
            // Empty cell on non-default string column -> ""
            self.prev_is_null[c] = false;
            self.prev_bufs[c].clear();
            return Ok(false);
        }

        // 6. Dictionary lookup (`col[v0,v1,...]`)
        if let Some(dict) = &field.dictionary {
            let idx = parse_u64_fast(raw).ok_or_else(|| AxonError::InvalidV2Data(format!(
                "Invalid dictionary index '{}' for '{}'",
                String::from_utf8_lossy(raw),
                field.name
            )))? as usize;
            let entry = dict.get(idx).ok_or_else(|| AxonError::InvalidV2Data(format!(
                "Dictionary index {idx} out of range (len {}) for '{}'",
                dict.len(),
                field.name
            )))?;
            self.prev_is_null[c] = false;
            self.prev_bufs[c].clear();
            self.prev_bufs[c].extend_from_slice(entry.as_bytes());
            return Ok(false);
        }

        // 7. Standard literal cell
        self.prev_is_null[c] = false;
        self.prev_bufs[c].clear();
        self.prev_bufs[c].extend_from_slice(raw);
        Ok(false)
    }
}
