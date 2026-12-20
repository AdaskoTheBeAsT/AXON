//! Zero-regex, zero-copy AXON v1.0, v2.0, and legacy `@schema`/`@data` parser.

use std::borrow::Cow;
use std::collections::HashMap;

use crate::error::{AxonError, Result};
use crate::fast_num::{parse_bool_fast, parse_f64_fast, parse_i64_fast, parse_u64_fast};
use crate::fast_time::{parse_base_date_6, parse_timestamp_with_base};
use crate::reader::{RowReader, unescape_byte};
use crate::simd::read_next_line;
use crate::types::{
    AxonDecimal, AxonTimestamp, AxonType, AxonValue, BorrowedDataBlock, BorrowedDocument,
    BorrowedValue, DataBlock, Delimiter, FieldDefinition, ParseResult, Schema,
};
use crate::v2::V2RowState;

/// Parses an AXON document (compact v1, compact v2, or legacy `@schema`/`@data`) into a zero-copy
/// [`BorrowedDocument`] backed by a flat contiguous cell buffer (zero per-row `HashMap`s).
pub fn parse_borrowed<'a>(input: &'a str, strict: bool) -> Result<BorrowedDocument<'a>> {
    parse_borrowed_bytes(input.as_bytes(), strict)
}

/// Parses UTF-8 AXON bytes into a zero-copy [`BorrowedDocument`].
pub fn parse_borrowed_bytes<'a>(input: &'a [u8], strict: bool) -> Result<BorrowedDocument<'a>> {
    if strict {
        std::str::from_utf8(input)?;
    }
    let mut schemas: Vec<Schema> = Vec::new();
    let mut blocks: Vec<BorrowedDataBlock<'a>> = Vec::new();
    let mut pos = 0usize;
    let len = input.len();

    while pos < len {
        let (raw_line, next_pos) = read_next_line(input, pos);
        pos = next_pos;
        let trimmed = trim_ascii_bytes(raw_line);
        if trimmed.is_empty() {
            continue;
        }

        if trimmed[0] == b'`' {
            let schema = parse_compact_header(trimmed, strict)?;
            let block = parse_block_rows_borrowed(input, &mut pos, &schema, false, strict)?;
            schemas.push(schema);
            blocks.push(block);
        } else if trimmed.starts_with(b"@schema") {
            let schema = parse_legacy_schema(input, &mut pos, trimmed, strict)?;
            schemas.push(schema);
        } else if trimmed.starts_with(b"@data") {
            let schema = resolve_legacy_data_header(trimmed, &schemas, strict)?;
            let block = parse_block_rows_borrowed(input, &mut pos, &schema, true, strict)?;
            blocks.push(block);
        } else if strict {
            return Err(AxonError::InvalidHeader(
                String::from_utf8_lossy(trimmed).into_owned(),
            ));
        }
    }

    Ok(BorrowedDocument { schemas, blocks })
}

/// Backward-compatible dynamic owned parser (`ParseResult` with `HashMap<String, AxonValue>` rows),
/// now supporting compact v1, compact v2, and legacy `@schema`/`@data` syntax.
pub fn parse(input: &str) -> Result<ParseResult> {
    let doc = parse_borrowed(input, false)?;
    let mut data_blocks = Vec::with_capacity(doc.blocks.len());

    for block in doc.blocks {
        let cols = block.schema.fields.len();
        let mut rows = Vec::with_capacity(block.row_count);
        for r in 0..block.row_count {
            let mut map = HashMap::with_capacity(cols);
            let row_slice = block.row(r);
            for (c, field) in block.schema.fields.iter().enumerate() {
                let owned = match &row_slice[c] {
                    BorrowedValue::Null => AxonValue::Null,
                    BorrowedValue::String(s) => AxonValue::String(s.as_ref().to_owned()),
                    BorrowedValue::Integer(v) => AxonValue::Integer(*v),
                    BorrowedValue::Float(v) => AxonValue::Float(*v),
                    BorrowedValue::Decimal(d) => AxonValue::Decimal(*d),
                    BorrowedValue::Boolean(b) => AxonValue::Boolean(*b),
                    BorrowedValue::Timestamp(t) => AxonValue::Timestamp(t.as_ref().to_owned()),
                };
                map.insert(field.name.clone(), owned);
            }
            rows.push(map);
        }
        data_blocks.push(DataBlock {
            schema_name: block.schema.name,
            count: block.schema.expected_row_count.unwrap_or(block.row_count),
            rows,
        });
    }

    Ok(ParseResult {
        schemas: doc.schemas,
        data_blocks,
    })
}

/// Zero-allocation streaming callback parser over all rows in all blocks.
///
/// The callback receives `(&Schema, row_index, raw_line_bytes)`.
pub fn for_each_row<'a, F>(input: &'a [u8], strict: bool, mut on_row: F) -> Result<()> // NOSONAR - S3776: hot-path streaming parser
where
    F: FnMut(&Schema, usize, &'a [u8]) -> Result<()>,
{
    let mut schemas: Vec<Schema> = Vec::new();
    let mut pos = 0usize;
    let len = input.len();

    while pos < len {
        let (raw_line, next_pos) = read_next_line(input, pos);
        pos = next_pos;
        let trimmed = trim_ascii_bytes(raw_line);
        if trimmed.is_empty() {
            continue;
        }

        if trimmed[0] == b'`' {
            let schema = parse_compact_header(trimmed, strict)?;
            let mut row_idx = 0usize;
            while let Some(line) = try_read_next_block_row(input, &mut pos, false) {
                on_row(&schema, row_idx, line)?;
                row_idx += 1;
            }
            if strict {
                if let Some(expected) = schema.expected_row_count {
                    if row_idx != expected {
                        return Err(AxonError::RowCountMismatch {
                            schema: schema.name,
                            expected,
                            actual: row_idx,
                        });
                    }
                }
            }
            schemas.push(schema);
        } else if trimmed.starts_with(b"@schema") {
            schemas.push(parse_legacy_schema(input, &mut pos, trimmed, strict)?);
        } else if trimmed.starts_with(b"@data") {
            let schema = resolve_legacy_data_header(trimmed, &schemas, strict)?;
            let mut row_idx = 0usize;
            while let Some(line) = try_read_next_block_row(input, &mut pos, true) {
                on_row(&schema, row_idx, line)?;
                row_idx += 1;
            }
            if strict {
                if let Some(expected) = schema.expected_row_count {
                    if row_idx != expected {
                        return Err(AxonError::RowCountMismatch {
                            schema: schema.name,
                            expected,
                            actual: row_idx,
                        });
                    }
                }
            }
        }
    }
    Ok(())
}

/// Advances `pos` to the next non-blank data row in the current block, returning `None` at `~`, `@end`, or EOF.
#[inline(always)]
pub fn try_read_next_block_row<'a>(
    input: &'a [u8],
    pos: &mut usize,
    is_legacy: bool,
) -> Option<&'a [u8]> {
    let len = input.len();
    while *pos < len {
        let (line, next_pos) = read_next_line(input, *pos);
        *pos = next_pos;
        if line.is_empty() {
            continue;
        }
        if is_block_end(line, is_legacy) {
            return None;
        }
        if line[0].is_ascii_whitespace() && trim_ascii_bytes(line).is_empty() {
            continue;
        }
        return Some(line);
    }
    None
}

#[inline(always)]
pub(crate) fn is_block_end(raw_line: &[u8], is_legacy: bool) -> bool {
    if is_legacy {
        trim_ascii_bytes(raw_line) == b"@end"
    } else {
        !raw_line.is_empty() && raw_line[0] == b'~' && trim_ascii_bytes(raw_line).len() == 1
    }
}

#[inline(always)]
pub(crate) fn trim_ascii_bytes(mut s: &[u8]) -> &[u8] {
    while let Some(&first) = s.first() {
        if first.is_ascii_whitespace() {
            s = &s[1..];
        } else {
            break;
        }
    }
    while let Some(&last) = s.last() {
        if last.is_ascii_whitespace() {
            s = &s[..s.len() - 1];
        } else {
            break;
        }
    }
    s
}

/// Parses a compact v1 or v2 block header (`` `Name[count,v2,@yyMMdd](fields) ``).
pub fn parse_compact_header(header: &[u8], strict: bool) -> Result<Schema> {
    if header.len() < 4 || header[0] != b'`' {
        return Err(AxonError::InvalidHeader(
            String::from_utf8_lossy(header).into_owned(),
        ));
    }

    let h = &header[1..];
    let b_start = memchr::memchr(b'[', h).ok_or_else(|| {
        AxonError::InvalidHeader(String::from_utf8_lossy(header).into_owned())
    })?;
    if b_start == 0 {
        return Err(AxonError::InvalidHeader(
            String::from_utf8_lossy(header).into_owned(),
        ));
    }

    let name_bytes = trim_ascii_bytes(&h[..b_start]);
    if name_bytes.is_empty() {
        return Err(AxonError::InvalidHeader(
            String::from_utf8_lossy(header).into_owned(),
        ));
    }
    let name = std::str::from_utf8(name_bytes)?.to_owned();

    let after_b_start = &h[b_start + 1..];
    let b_end = memchr::memchr(b']', after_b_start).ok_or_else(|| {
        AxonError::InvalidHeader(String::from_utf8_lossy(header).into_owned())
    })?;

    let bracket_span = &after_b_start[..b_end];
    let (expected_row_count, delimiter, base_date, version) =
        parse_bracket_metadata(bracket_span, header, strict)?;

    let after_bracket = &after_b_start[b_end + 1..];
    let p_start = memchr::memchr(b'(', after_bracket);
    let c_start = memchr::memchr(b'{', after_bracket);
    let (ultra, f_start, close_byte) = match (p_start, c_start) {
        (Some(p), Some(c)) if c < p => (true, c, b'}'),
        (Some(p), _) => (false, p, b')'),
        (None, Some(c)) => (true, c, b'}'),
        (None, None) => {
            return Err(AxonError::InvalidHeader(
                String::from_utf8_lossy(header).into_owned(),
            ));
        }
    };

    let f_end = find_matching_header_close(after_bracket, f_start, close_byte).ok_or_else(|| {
        AxonError::InvalidHeader(String::from_utf8_lossy(header).into_owned())
    })?;

    let fields = parse_header_fields(&after_bracket[f_start + 1..f_end], header, ultra, version, strict)?;
    Ok(Schema {
        name,
        fields,
        expected_row_count,
        delimiter,
        base_date,
        version,
    })
}

pub(crate) fn parse_legacy_schema(
    input: &[u8],
    pos: &mut usize,
    directive: &[u8],
    strict: bool,
) -> Result<Schema> {
    let name_bytes = trim_ascii_bytes(&directive["@schema".len()..]);
    if name_bytes.is_empty() {
        return Err(AxonError::InvalidHeader(
            String::from_utf8_lossy(directive).into_owned(),
        ));
    }
    let name = std::str::from_utf8(name_bytes)?.to_owned();
    let mut fields = Vec::with_capacity(8);

    while *pos < input.len() {
        let (raw, next_pos) = read_next_line(input, *pos);
        *pos = next_pos;
        let trimmed = trim_ascii_bytes(raw);
        if trimmed.is_empty() {
            continue;
        }
        if trimmed == b"@end" {
            break;
        }
        let field = parse_field_def(trimmed, false, 1, strict)?;
        fields.push(field);
    }

    Ok(Schema {
        name,
        fields,
        expected_row_count: None,
        delimiter: Delimiter::Pipe,
        base_date: None,
        version: 1,
    })
}

pub(crate) fn resolve_legacy_data_header(
    directive: &[u8],
    schemas: &[Schema],
    strict: bool,
) -> Result<Schema> {
    let rest = trim_ascii_bytes(&directive["@data".len()..]);
    let (name_bytes, expected_row_count, delimiter, base_date, version) =
        if let Some(b_start) = memchr::memchr(b'[', rest) {
            let after = &rest[b_start + 1..];
            let b_end = memchr::memchr(b']', after).ok_or_else(|| {
                AxonError::InvalidHeader(String::from_utf8_lossy(directive).into_owned())
            })?;
            let (cnt, delim, bd, ver) = parse_bracket_metadata(&after[..b_end], directive, strict)?;
            (trim_ascii_bytes(&rest[..b_start]), cnt, delim, bd, ver)
        } else {
            (rest, None, Delimiter::Pipe, None, 1)
        };

    let name = std::str::from_utf8(name_bytes)?;
    let base = schemas
        .iter()
        .find(|s| s.name == name)
        .ok_or_else(|| AxonError::UnknownSchema(name.to_owned()))?;

    Ok(Schema {
        name: base.name.clone(),
        fields: base.fields.clone(),
        expected_row_count,
        delimiter,
        base_date,
        version,
    })
}

fn parse_bracket_metadata(
    bracket: &[u8],
    full_header: &[u8],
    strict: bool,
) -> Result<(Option<usize>, Delimiter, Option<AxonTimestamp>, u8)> {
    let mut expected_count = None;
    let mut delimiter = Delimiter::Pipe;
    let mut base_date = None;
    let mut version = 1u8;

    if bracket.is_empty() {
        return Ok((expected_count, delimiter, base_date, version));
    }

    // 1. Optional @yyMMdd base date
    let mut rest = if let Some(at_idx) = memchr::memchr(b'@', bracket) {
        let date_bytes = &bracket[at_idx + 1..];
        match parse_base_date_6(date_bytes) {
            Some(dt) => base_date = Some(dt),
            None if strict => {
                return Err(AxonError::InvalidHeader(
                    String::from_utf8_lossy(full_header).into_owned(),
                ));
            }
            None => {}
        }
        &bracket[..at_idx]
    } else {
        bracket
    };

    // Strip optional trailing comma before @base
    if rest.ends_with(b",") && base_date.is_some() && !rest.ends_with(b"v2,") {
        // Only strip separator if it separated `count` from `@base` (not delimiter `,`)
        if rest.len() >= 2 && rest[rest.len() - 2].is_ascii_digit() {
            // Check: in C# `WriteHeader`, pipe delimiter writes `[100,@240101]`, comma writes `[100,@240101]` or `[100,v2@240101]`.
            // Wait: C# leaves delimiter check below on `countSpan`! Let's match C# `ParseBracketMetadata` identically.
        }
    }

    // 2. Optional `v2` tag (with optional preceding delimiter byte: `[500,v2]`, `[500|v2]`, `[500\tv2]`, `[500;v2]`, `[v2]`)
    if let Some(v_pos) = find_v2_tag(rest) {
        version = 2;
        let before_v = &rest[..v_pos];
        if let Some(&last) = before_v.last() {
            if let Some(d) = Delimiter::from_byte(last) {
                delimiter = d;
                rest = &before_v[..before_v.len() - 1];
            } else if last == b';' {
                delimiter = Delimiter::Pipe;
                rest = &before_v[..before_v.len() - 1];
            } else {
                rest = before_v;
            }
        } else {
            rest = before_v;
        }
    }

    // 3. Trailing delimiter char on countSpan (`,`, `\t`, `|`)
    if let Some(&last) = rest.last() {
        if let Some(d) = Delimiter::from_byte(last) {
            delimiter = d;
            rest = &rest[..rest.len() - 1];
        }
    }

    // 4. Optional integer row count
    if !rest.is_empty() {
        match parse_u64_fast(rest) {
            Some(n) => expected_count = Some(n as usize),
            None if strict => {
                return Err(AxonError::InvalidHeader(
                    String::from_utf8_lossy(full_header).into_owned(),
                ));
            }
            None => {}
        }
    }

    Ok((expected_count, delimiter, base_date, version))
}

#[inline]
fn find_v2_tag(s: &[u8]) -> Option<usize> {
    if s.len() < 2 {
        return None;
    }
    let trimmed = if s.ends_with(b",") { &s[..s.len() - 1] } else { s };
    if trimmed.len() >= 2 && trimmed[trimmed.len() - 2] == b'v' && trimmed[trimmed.len() - 1] == b'2'
    {
        return Some(trimmed.len() - 2);
    }
    None
}

fn find_matching_header_close(span: &[u8], open_idx: usize, close_byte: u8) -> Option<usize> {
    let mut in_quotes = false;
    let mut bracket_depth = 0usize;
    let mut i = open_idx + 1;
    while i < span.len() {
        let b = span[i];
        if in_quotes {
            if b == b'\\' {
                i += 2;
                continue;
            }
            if b == b'"' {
                in_quotes = false;
            }
            i += 1;
            continue;
        }
        match b {
            b'"' => in_quotes = true,
            b'[' => bracket_depth += 1,
            b']' if bracket_depth > 0 => bracket_depth -= 1,
            c if c == close_byte && bracket_depth == 0 => return Some(i),
            _ => {}
        }
        i += 1;
    }
    None
}

fn parse_header_fields(
    fields_span: &[u8],
    header: &[u8],
    ultra: bool,
    version: u8,
    strict: bool,
) -> Result<Vec<FieldDefinition>> {
    let mut fields = Vec::with_capacity(8);
    let mut start = 0usize;
    let mut i = 0usize;
    let mut in_quotes = false;
    let mut bracket_depth = 0usize;

    while i <= fields_span.len() {
        if i < fields_span.len() {
            let b = fields_span[i];
            if in_quotes {
                if b == b'\\' {
                    i += 2;
                    continue;
                }
                if b == b'"' {
                    in_quotes = false;
                }
                i += 1;
                continue;
            }
            match b {
                b'"' => {
                    in_quotes = true;
                    i += 1;
                    continue;
                }
                b'[' => {
                    bracket_depth += 1;
                    i += 1;
                    continue;
                }
                b']' if bracket_depth > 0 => {
                    bracket_depth -= 1;
                    i += 1;
                    continue;
                }
                b',' if bracket_depth == 0 => {}
                _ => {
                    i += 1;
                    continue;
                }
            }
        }

        let fd = trim_ascii_bytes(&fields_span[start..i]);
        if !fd.is_empty() {
            fields.push(parse_field_def(fd, ultra, version, strict)?);
        }
        start = i + 1;
        i += 1;
    }

    if strict && (fields.is_empty() || in_quotes || bracket_depth != 0) {
        return Err(AxonError::InvalidHeader(
            String::from_utf8_lossy(header).into_owned(),
        ));
    }

    Ok(fields)
}

fn parse_field_def(fd: &[u8], ultra: bool, version: u8, strict: bool) -> Result<FieldDefinition> {
    if version >= 2 {
        return parse_v2_field_def(fd, strict);
    }

    if ultra {
        let name = std::str::from_utf8(fd)?.to_owned();
        return Ok(FieldDefinition::new(name, AxonType::String, true));
    }

    let colon = memchr::memchr(b':', fd);
    match colon {
        Some(c_idx) => {
            let name = std::str::from_utf8(trim_ascii_bytes(&fd[..c_idx]))?.to_owned();
            let mut type_part = trim_ascii_bytes(&fd[c_idx + 1..]);
            let is_nullable = type_part.ends_with(b"?");
            if is_nullable {
                type_part = &type_part[..type_part.len() - 1];
            }
            if type_part.is_empty() {
                return Err(AxonError::InvalidHeader(
                    String::from_utf8_lossy(fd).into_owned(),
                ));
            }
            let field_type = AxonType::from_byte(type_part[0])
                .ok_or(AxonError::UnknownTypeCode(type_part[0] as char))?;
            Ok(FieldDefinition::new(name, field_type, is_nullable))
        }
        None => {
            if strict {
                return Err(AxonError::InvalidHeader(
                    String::from_utf8_lossy(fd).into_owned(),
                ));
            }
            let name = std::str::from_utf8(fd)?.to_owned();
            Ok(FieldDefinition::new(name, AxonType::String, false))
        }
    }
}

/// Parses AXON v2.0 field definitions:
/// `name[:T[+]][?][[v0,v1,...]][?][=default]`
fn parse_v2_field_def(fd: &[u8], strict: bool) -> Result<FieldDefinition> {
    // 1. Split off optional `=default` outside quotes/brackets
    let eq_idx = find_top_level_byte(fd, b'=');
    let (lhs, has_default, default_raw) = match eq_idx {
        Some(eq) => {
            let def_span = trim_ascii_bytes(&fd[eq + 1..]);
            let val = if def_span == b"_" {
                None
            } else {
                Some(parse_header_token(def_span)?)
            };
            (trim_ascii_bytes(&fd[..eq]), true, val)
        }
        None => (fd, false, None),
    };

    // 2. Check for trailing `?` after `[...]` (e.g., `dept[Eng,Sales]?=0`)
    let mut is_nullable = false;
    let mut spec = lhs;
    if spec.ends_with(b"?") {
        is_nullable = true;
        spec = trim_ascii_bytes(&spec[..spec.len() - 1]);
    }

    // 3. Extract optional inline dictionary `[v0,v1,...]`
    let mut dictionary = None;
    if let Some(lb) = find_top_level_byte(spec, b'[') {
        let rb = find_matching_header_close(spec, lb, b']').ok_or_else(|| {
            AxonError::InvalidHeader(String::from_utf8_lossy(fd).into_owned())
        })?;
        dictionary = Some(parse_dictionary_entries(&spec[lb + 1..rb])?);
        spec = trim_ascii_bytes(&spec[..lb]);
    }

    // 4. Check for `?` before `[...]` (e.g., `dept?[Eng,Sales]=0` or `age:I?`)
    if spec.ends_with(b"?") {
        is_nullable = true;
        spec = trim_ascii_bytes(&spec[..spec.len() - 1]);
    }

    // 5. Extract optional `:T[+]` (omitted `:S` defaults to String)
    let (name_bytes, field_type, is_delta) = if let Some(colon) = memchr::memchr(b':', spec) {
        let name_b = trim_ascii_bytes(&spec[..colon]);
        let mut type_b = trim_ascii_bytes(&spec[colon + 1..]);
        let delta = type_b.ends_with(b"+");
        if delta {
            type_b = &type_b[..type_b.len() - 1];
        }
        if type_b.is_empty() {
            return Err(AxonError::InvalidHeader(
                String::from_utf8_lossy(fd).into_owned(),
            ));
        }
        let ft = AxonType::from_byte(type_b[0])
            .ok_or(AxonError::UnknownTypeCode(type_b[0] as char))?;
        (name_b, ft, delta)
    } else {
        (spec, AxonType::String, false)
    };

    if strict && name_bytes.is_empty() {
        return Err(AxonError::InvalidHeader(
            String::from_utf8_lossy(fd).into_owned(),
        ));
    }

    Ok(FieldDefinition {
        name: std::str::from_utf8(name_bytes)?.to_owned(),
        field_type,
        is_nullable,
        has_default,
        default_raw,
        dictionary,
        is_delta,
    })
}

fn find_top_level_byte(span: &[u8], target: u8) -> Option<usize> {
    let mut in_quotes = false;
    let mut bracket_depth = 0usize;
    let mut i = 0usize;
    while i < span.len() {
        let b = span[i];
        if in_quotes {
            if b == b'\\' {
                i += 2;
                continue;
            }
            if b == b'"' {
                in_quotes = false;
            }
            i += 1;
            continue;
        }
        if b == b'"' {
            in_quotes = true;
        } else if b == b'[' {
            if target == b'[' && bracket_depth == 0 {
                return Some(i);
            }
            bracket_depth += 1;
        } else if b == b']' && bracket_depth > 0 {
            bracket_depth -= 1;
        } else if b == target && bracket_depth == 0 {
            return Some(i);
        }
        i += 1;
    }
    None
}

fn parse_dictionary_entries(span: &[u8]) -> Result<Vec<String>> {
    let mut entries = Vec::with_capacity(8);
    let mut start = 0usize;
    let mut i = 0usize;
    let mut in_quotes = false;

    while i <= span.len() {
        if i < span.len() {
            let b = span[i];
            if in_quotes {
                if b == b'\\' {
                    i += 2;
                    continue;
                }
                if b == b'"' {
                    in_quotes = false;
                }
                i += 1;
                continue;
            }
            if b == b'"' {
                in_quotes = true;
                i += 1;
                continue;
            }
            if b != b',' {
                i += 1;
                continue;
            }
        }
        let tok = trim_ascii_bytes(&span[start..i]);
        entries.push(parse_header_token(tok)?);
        start = i + 1;
        i += 1;
    }
    Ok(entries)
}

fn parse_header_token(tok: &[u8]) -> Result<String> {
    if tok.len() >= 2 && tok[0] == b'"' && tok[tok.len() - 1] == b'"' {
        let inner = &tok[1..tok.len() - 1];
        let mut out = Vec::with_capacity(inner.len());
        let mut i = 0usize;
        while i < inner.len() {
            if inner[i] == b'\\' && i + 1 < inner.len() {
                out.push(unescape_byte(inner[i + 1]));
                i += 2;
            } else {
                out.push(inner[i]);
                i += 1;
            }
        }
        return String::from_utf8(out).map_err(|e| AxonError::InvalidUtf8 {
            valid_up_to: e.utf8_error().valid_up_to(),
        });
    }
    Ok(std::str::from_utf8(tok)?.to_owned())
}

fn parse_block_rows_borrowed<'a>(
    input: &'a [u8],
    pos: &mut usize,
    schema: &Schema,
    is_legacy: bool,
    strict: bool,
) -> Result<BorrowedDataBlock<'a>> {
    if schema.has_v2_features() {
        return parse_v2_block_rows_borrowed(input, pos, schema, is_legacy, strict);
    }

    match schema.delimiter {
        Delimiter::Pipe => parse_v1_block_rows_delim::<b'|'>(input, pos, schema, is_legacy, strict),
        Delimiter::Comma => parse_v1_block_rows_delim::<b','>(input, pos, schema, is_legacy, strict),
        Delimiter::Tab => parse_v1_block_rows_delim::<b'\t'>(input, pos, schema, is_legacy, strict),
    }
}

fn parse_v1_block_rows_delim<'a, const DELIM: u8>( // NOSONAR - S3776: hot-path v1 row parser
    input: &'a [u8],
    pos: &mut usize,
    schema: &Schema,
    is_legacy: bool,
    strict: bool,
) -> Result<BorrowedDataBlock<'a>> {
    let cols = schema.fields.len();
    let cap_rows = schema.expected_row_count.unwrap_or(16);
    let mut cells = Vec::with_capacity(cap_rows.saturating_mul(cols));
    let mut row_count = 0usize;

    while let Some(line) = try_read_next_block_row(input, pos, is_legacy) {
        let mut reader = RowReader::<DELIM>::new(line);
        if strict {
            if let Some(fc) = reader.fast_field_count() {
                if fc != cols {
                    return Err(AxonError::ColumnCountMismatch {
                        schema: schema.name.clone(),
                        expected: cols,
                        actual: fc,
                    });
                }
            }
        }

        for field in &schema.fields {
            match reader.next_cell(strict)? {
                None => {
                    if strict {
                        return Err(AxonError::ColumnCountMismatch {
                            schema: schema.name.clone(),
                            expected: cols,
                            actual: cells.len() % cols.max(1),
                        });
                    }
                    cells.push(BorrowedValue::Null);
                }
                Some(cell) => {
                    if cell.is_null() {
                        if strict && !field.is_nullable {
                            return Err(AxonError::UnexpectedNull {
                                field: field.name.clone(),
                            });
                        }
                        cells.push(BorrowedValue::Null);
                    } else {
                        cells.push(parse_borrowed_value(cell.bytes, field, schema.base_date, strict)?);
                    }
                }
            }
        }

        if strict && reader.remaining_count(strict)? > 0 {
            return Err(AxonError::ColumnCountMismatch {
                schema: schema.name.clone(),
                expected: cols,
                actual: cols + 1,
            });
        }
        row_count += 1;
    }

    if strict {
        if let Some(expected) = schema.expected_row_count {
            if row_count != expected {
                return Err(AxonError::RowCountMismatch {
                    schema: schema.name.clone(),
                    expected,
                    actual: row_count,
                });
            }
        }
    }

    Ok(BorrowedDataBlock {
        schema: schema.clone(),
        row_count,
        cells,
    })
}

fn parse_v2_block_rows_borrowed<'a>(
    input: &'a [u8],
    pos: &mut usize,
    schema: &Schema,
    is_legacy: bool,
    strict: bool,
) -> Result<BorrowedDataBlock<'a>> {
    let cols = schema.fields.len();
    let cap_rows = schema.expected_row_count.unwrap_or(16);
    let mut cells = Vec::with_capacity(cap_rows.saturating_mul(cols));
    let mut state = V2RowState::new(schema);
    let mut row_count = 0usize;

    while let Some(line) = try_read_next_block_row(input, pos, is_legacy) {
        state.parse_row_into_borrowed(line, strict, &mut cells)?;
        row_count += 1;
    }

    if strict {
        if let Some(expected) = schema.expected_row_count {
            if row_count != expected {
                return Err(AxonError::RowCountMismatch {
                    schema: schema.name.clone(),
                    expected,
                    actual: row_count,
                });
            }
        }
    }

    Ok(BorrowedDataBlock {
        schema: schema.clone(),
        row_count,
        cells,
    })
}

#[inline(always)]
pub(crate) fn parse_borrowed_value<'a>(
    raw: Cow<'a, [u8]>,
    field: &FieldDefinition,
    base_date: Option<AxonTimestamp>,
    strict: bool,
) -> Result<BorrowedValue<'a>> {
    let bytes = raw.as_ref();
    if bytes.is_empty() {
        return Ok(if field.field_type == AxonType::String {
            BorrowedValue::String(Cow::Borrowed(""))
        } else {
            BorrowedValue::Null
        });
    }

    match field.field_type {
        AxonType::String => {
            let s = match raw {
                Cow::Borrowed(b) => Cow::Borrowed(std::str::from_utf8(b)?),
                Cow::Owned(v) => Cow::Owned(String::from_utf8(v).map_err(|e| {
                    AxonError::InvalidUtf8 {
                        valid_up_to: e.utf8_error().valid_up_to(),
                    }
                })?),
            };
            Ok(BorrowedValue::String(s))
        }
        AxonType::Integer => match parse_i64_fast(bytes) {
            Some(v) => Ok(BorrowedValue::Integer(v)),
            None if strict => Err(AxonError::InvalidValue {
                field: field.name.clone(),
                message: format!("Invalid integer '{}'", String::from_utf8_lossy(bytes)),
            }),
            None => Ok(BorrowedValue::Integer(0)),
        },
        AxonType::Float => match parse_f64_fast(bytes) {
            Some(v) => Ok(BorrowedValue::Float(v)),
            None if strict => Err(AxonError::InvalidValue {
                field: field.name.clone(),
                message: format!("Invalid float '{}'", String::from_utf8_lossy(bytes)),
            }),
            None => Ok(BorrowedValue::Float(0.0)),
        },
        AxonType::Decimal => match AxonDecimal::parse_bytes(bytes) {
            Some(d) => Ok(BorrowedValue::Decimal(d)),
            None if strict => Err(AxonError::InvalidValue {
                field: field.name.clone(),
                message: format!("Invalid decimal '{}'", String::from_utf8_lossy(bytes)),
            }),
            None => Ok(BorrowedValue::Decimal(AxonDecimal::default())),
        },
        AxonType::Boolean => match parse_bool_fast(bytes) {
            Some(b) => Ok(BorrowedValue::Boolean(b)),
            None if strict => Err(AxonError::InvalidValue {
                field: field.name.clone(),
                message: format!("Invalid boolean '{}'", String::from_utf8_lossy(bytes)),
            }),
            None => Ok(BorrowedValue::Boolean(false)),
        },
        AxonType::Timestamp => {
            if base_date.is_some() && bytes.len() < 19 {
                if let Some(ts) = parse_timestamp_with_base(bytes, base_date) {
                    return Ok(BorrowedValue::Timestamp(Cow::Owned(ts.to_iso8601_string())));
                }
            }
            if strict && parse_timestamp_with_base(bytes, base_date).is_none() {
                return Err(AxonError::InvalidValue {
                    field: field.name.clone(),
                    message: format!("Invalid timestamp '{}'", String::from_utf8_lossy(bytes)),
                });
            }
            let s = match raw {
                Cow::Borrowed(b) => Cow::Borrowed(std::str::from_utf8(b)?),
                Cow::Owned(v) => Cow::Owned(String::from_utf8(v).map_err(|e| {
                    AxonError::InvalidUtf8 {
                        valid_up_to: e.utf8_error().valid_up_to(),
                    }
                })?),
            };
            Ok(BorrowedValue::Timestamp(s))
        }
    }
}
