import {
  brotliCompressSync,
  brotliDecompressSync,
  gunzipSync,
  gzipSync,
  zstdCompressSync,
  zstdDecompressSync,
} from 'node:zlib';
import { AxonCompression, AxonParseError } from './types.js';

const VERSION_V3 = 3;
const FLAG_COMPRESSION_MASK = 0x03;
const FLAG_HAS_ROW_NULLS = 1 << 2;

const COL_FLAG_HAS_NULLS = 1;
const COL_FLAG_DELTA_ENCODED = 1 << 1;
const COL_FLAG_UNIFORM_DT_KIND = 1 << 2;
const COL_FLAG_WHOLE_SECOND_TICKS = 1 << 5;
const DT_KIND_UTC = 1;
const DT_KIND_SHIFT = 3;

const DOTNET_UNIX_EPOCH_TICKS = 621355968000000000n;
const TICKS_PER_MS = 10000n;
const TICKS_PER_SECOND = 10000000n;

export enum BinaryTypeKind {
  String = 1,
  Int32 = 2,
  Int64 = 3,
  Double = 4,
  Float = 5,
  Boolean = 6,
  DateTime = 7,
  Decimal = 8,
  Int16 = 9,
  Byte = 10,
  SByte = 11,
  UInt32 = 12,
  UInt64 = 13,
  UInt16 = 14,
  Char = 15,
  Guid = 16,
  DateTimeOffset = 17,
  DateOnly = 18,
  TimeOnly = 19,
  TimeSpan = 20,
  Half = 21,
}

const HAS_NODE_BUFFER = typeof Buffer !== 'undefined';
const textEncoder = new TextEncoder();
const textDecoder = new TextDecoder('utf-8');

class ByteWriter {
  buf: Uint8Array;
  view: DataView;
  pos = 0;

  constructor(initialCapacity: number) {
    this.buf = HAS_NODE_BUFFER
      ? Buffer.allocUnsafe(initialCapacity)
      : new Uint8Array(initialCapacity);
    this.view = new DataView(this.buf.buffer, this.buf.byteOffset, this.buf.byteLength);
  }

  ensure(needed: number): void {
    const req = this.pos + needed;
    if (req <= this.buf.length) return;
    let newCap = this.buf.length * 2;
    while (newCap < req) newCap *= 2;
    const next = HAS_NODE_BUFFER ? Buffer.allocUnsafe(newCap) : new Uint8Array(newCap);
    next.set(this.buf.subarray(0, this.pos));
    this.buf = next;
    this.view = new DataView(next.buffer, next.byteOffset, next.byteLength);
  }

  writeByte(b: number): void {
    this.ensure(1);
    this.buf[this.pos++] = b;
  }

  writeVarUInt32(v: number): void {
    this.ensure(5);
    let u = v >>> 0;
    while (u >= 0x80) {
      this.buf[this.pos++] = (u & 0x7f) | 0x80;
      u >>>= 7;
    }
    this.buf[this.pos++] = u;
  }

  writeVarUInt64Big(v: bigint): void {
    this.ensure(10);
    let u = BigInt.asUintN(64, v);
    while (u >= 0x80n) {
      this.buf[this.pos++] = Number(u & 0x7fn) | 0x80;
      u >>= 7n;
    }
    this.buf[this.pos++] = Number(u);
  }

  writeZigZag32(v: number): void {
    // Fast 32-bit ZigZag for Int32 deltas (no BigInt overhead!)
    const zz = ((v << 1) ^ (v >> 31)) >>> 0;
    this.writeVarUInt32(zz);
  }

  writeZigZag64Big(v: bigint): void {
    const s = BigInt.asIntN(64, v);
    const zz = BigInt.asUintN(64, (s << 1n) ^ (s >> 63n));
    this.writeVarUInt64Big(zz);
  }

  writeInt32(v: number): void {
    this.ensure(4);
    this.view.setInt32(this.pos, v, true);
    this.pos += 4;
  }

  writeInt64Big(v: bigint): void {
    this.ensure(8);
    this.view.setBigInt64(this.pos, v, true);
    this.pos += 8;
  }

  writeFloat64(v: number): void {
    this.ensure(8);
    this.view.setFloat64(this.pos, v, true);
    this.pos += 8;
  }

  writeUtf8String(s: string): void {
    const len = s.length;
    if (len === 0) {
      this.writeByte(0);
      return;
    }
    // Reserve max possible UTF-8 bytes + 5-byte varint
    const maxBytes = len * 3;
    this.ensure(maxBytes + 5);
    if (len < 128 && HAS_NODE_BUFFER) {
      // Fast ASCII/short path: write at pos+1, fix length if <= 127
      const start = this.pos + 1;
      const written = (this.buf as Buffer).write(s, start, maxBytes, 'utf8');
      if (written < 128) {
        this.buf[this.pos] = written;
        this.pos = start + written;
        return;
      }
      // Rare: UTF-8 length >= 128 -> shift right to fit multi-byte varint
      const temp = this.buf.slice(start, start + written);
      this.writeVarUInt32(written);
      this.buf.set(temp, this.pos);
      this.pos += written;
      return;
    }

    if (HAS_NODE_BUFFER) {
      const byteLen = Buffer.byteLength(s, 'utf8');
      this.writeVarUInt32(byteLen);
      this.ensure(byteLen);
      (this.buf as Buffer).write(s, this.pos, byteLen, 'utf8');
      this.pos += byteLen;
    } else {
      const encoded = textEncoder.encode(s);
      this.writeVarUInt32(encoded.length);
      this.ensure(encoded.length);
      this.buf.set(encoded, this.pos);
      this.pos += encoded.length;
    }
  }

  writeBytes(bytes: Uint8Array): void {
    this.ensure(bytes.length);
    this.buf.set(bytes, this.pos);
    this.pos += bytes.length;
  }

  toUint8Array(): Uint8Array {
    return this.buf.slice(0, this.pos);
  }
}

class ByteReader {
  readonly view: DataView;
  pos = 0;

  constructor(readonly buf: Uint8Array) {
    this.view = new DataView(buf.buffer, buf.byteOffset, buf.byteLength);
  }

  readByte(): number {
    return this.buf[this.pos++];
  }

  readVarUInt32(): number {
    let b = this.buf[this.pos++];
    if (b < 0x80) return b;
    let result = b & 0x7f;
    let shift = 7;
    while (true) {
      b = this.buf[this.pos++];
      result |= (b & 0x7f) << shift;
      if (b < 0x80) return result >>> 0;
      shift += 7;
    }
  }

  readVarUInt64Big(): bigint {
    let b = this.buf[this.pos++];
    if (b < 0x80) return BigInt(b);
    let result = BigInt(b & 0x7f);
    let shift = 7n;
    while (true) {
      b = this.buf[this.pos++];
      result |= BigInt(b & 0x7f) << shift;
      if (b < 0x80) return result;
      shift += 7n;
    }
  }

  readZigZagInt32(): number {
    const u = this.readVarUInt32();
    return (u >>> 1) ^ -(u & 1);
  }

  readZigZagInt64Big(): bigint {
    const u = this.readVarUInt64Big();
    return (u >> 1n) ^ -(u & 1n);
  }

  readInt32(): number {
    const v = this.view.getInt32(this.pos, true);
    this.pos += 4;
    return v;
  }

  readInt64Big(): bigint {
    const v = this.view.getBigInt64(this.pos, true);
    this.pos += 8;
    return v;
  }

  readFloat32(): number {
    const v = this.view.getFloat32(this.pos, true);
    this.pos += 4;
    return v;
  }

  readFloat64(): number {
    const v = this.view.getFloat64(this.pos, true);
    this.pos += 8;
    return v;
  }

  readUtf8String(): string {
    const len = this.readVarUInt32();
    const start = this.pos;
    this.pos += len;
    if (len === 0) return '';
    if (HAS_NODE_BUFFER && Buffer.isBuffer(this.buf)) {
      return (this.buf as Buffer).toString('utf8', start, start + len);
    }
    return textDecoder.decode(this.buf.subarray(start, start + len));
  }

  readSlice(len: number): Uint8Array {
    const slice = this.buf.subarray(this.pos, this.pos + len);
    this.pos += len;
    return slice;
  }
}

function bitMaskLength(count: number): number {
  return (count + 7) >>> 3;
}

function getBit(mask: Uint8Array, idx: number): boolean {
  return (mask[idx >>> 3] & (1 << (idx & 7))) !== 0;
}

function encodeCompressionCode(compression: AxonCompression): number {
  switch (compression) {
    case 'none':
      return 0;
    case 'gzip':
      return 1;
    case 'brotli':
      return 2;
    case 'zstd':
      return 3;
  }
}

function compressBody(body: Uint8Array, compression: AxonCompression): Uint8Array {
  switch (compression) {
    case 'gzip':
      return gzipSync(body);
    case 'brotli':
      return brotliCompressSync(body);
    case 'zstd':
      return zstdCompressSync(body);
    default:
      return body;
  }
}

function decompressBody(payload: Uint8Array, code: number): Uint8Array {
  switch (code) {
    case 1:
      return gunzipSync(payload);
    case 2:
      return brotliDecompressSync(payload);
    case 3:
      return zstdDecompressSync(payload);
    default:
      throw new AxonParseError(`Unsupported binary compression code: ${code}`);
  }
}

function inferColumnKind(items: readonly Record<string, unknown>[], key: string): BinaryTypeKind { // NOSONAR - S3776: column type inference scanner
  let sawInt = false;
  let sawFloat = false;
  let sawBool = false;
  let sawDate = false;
  let sawStr = false;
  let intOutOfI32 = false;

  for (const row of items) {
    if (row == null) continue;
    const v = row[key];
    if (v === null || v === undefined) continue;
    const t = typeof v;
    if (t === 'number') {
      if (Number.isInteger(v)) {
        sawInt = true;
        const num = v as number;
        if (num < -2147483648 || num > 2147483647) intOutOfI32 = true;
      } else {
        sawFloat = true;
      }
    } else if (t === 'boolean') {
      sawBool = true;
    } else if (v instanceof Date) {
      sawDate = true;
    } else {
      sawStr = true;
      break;
    }
  }

  if (sawStr) return BinaryTypeKind.String;
  if (sawFloat) return BinaryTypeKind.Double;
  if (sawInt) return intOutOfI32 ? BinaryTypeKind.Int64 : BinaryTypeKind.Int32;
  if (sawBool) return BinaryTypeKind.Boolean;
  if (sawDate) return BinaryTypeKind.DateTime;
  return BinaryTypeKind.String;
}

/**
 * Columnar Binary v3 serializer/deserializer 100% wire-compatible with C# `AxonBinarySerializer`
 * and Rust `axon-parser` Binary v3 (`0x03` header, bit-packed booleans, validity bitmaps,
 * ZigZag+VarInt deltas for integers & timestamps, raw IEEE-754 doubles, and optional GZip/Brotli/Zstd framing).
 */
export class AxonBinarySerializer {
  static serializeBinary<T extends object>( // NOSONAR - S3776: columnar binary v3 encoder
    items: readonly T[],
    name = 'Data',
    compression: AxonCompression = 'none'
  ): Uint8Array {
    const rowCount = items.length;
    if (rowCount === 0) {
      const w = new ByteWriter(32);
      w.writeByte(VERSION_V3);
      w.writeByte(0);
      w.writeUtf8String(name);
      w.writeVarUInt32(0);
      w.writeVarUInt32(0);
      return w.toUint8Array();
    }

    const sample = items.find((x) => x != null) as Record<string, unknown> | undefined;
    const keys = sample ? Object.keys(sample) : [];
    const colCount = keys.length;
    const records = items as readonly Record<string, unknown>[];

    // Row null bitmap check
    let hasRowNulls = false;
    let liveCount = rowCount;
    let rowNullMask: Uint8Array | null = null;
    for (let r = 0; r < rowCount; r++) {
      if (records[r] == null) {
        hasRowNulls = true;
        break;
      }
    }
    if (hasRowNulls) {
      rowNullMask = new Uint8Array(bitMaskLength(rowCount));
      liveCount = 0;
      for (let r = 0; r < rowCount; r++) {
        if (records[r] == null) {
          rowNullMask[r >>> 3] |= 1 << (r & 7);
        } else {
          liveCount++;
        }
      }
    }

    const colKinds: BinaryTypeKind[] = new Array(colCount);
    const colFlags: number[] = new Array(colCount);
    const colNullMasks: (Uint8Array | null)[] = new Array(colCount);

    for (let c = 0; c < colCount; c++) {
      const key = keys[c];
      const kind = inferColumnKind(records, key);
      colKinds[c] = kind;

      let hasNulls = false;
      let allWholeSec = kind === BinaryTypeKind.DateTime;
      for (let r = 0; r < rowCount; r++) {
        const rec = records[r];
        if (rec == null) continue;
        const v = rec[key];
        if (v === null || v === undefined) {
          hasNulls = true;
        } else if (allWholeSec && v instanceof Date && v.getUTCMilliseconds() !== 0) {
          allWholeSec = false;
        }
      }

      let flags = hasNulls ? COL_FLAG_HAS_NULLS : 0;
      if (kind === BinaryTypeKind.Int32 || kind === BinaryTypeKind.Int64) {
        flags |= COL_FLAG_DELTA_ENCODED;
      } else if (kind === BinaryTypeKind.DateTime) {
        flags |= COL_FLAG_DELTA_ENCODED | COL_FLAG_UNIFORM_DT_KIND | (DT_KIND_UTC << DT_KIND_SHIFT);
        if (allWholeSec) flags |= COL_FLAG_WHOLE_SECOND_TICKS;
      }
      colFlags[c] = flags;

      if (hasNulls) {
        const mask = new Uint8Array(bitMaskLength(liveCount));
        let li = 0;
        for (let r = 0; r < rowCount; r++) {
          const rec = records[r];
          if (rec == null) continue;
          const v = rec[key];
          if (v === null || v === undefined) {
            mask[li >>> 3] |= 1 << (li & 7);
          }
          li++;
        }
        colNullMasks[c] = mask;
      } else {
        colNullMasks[c] = null;
      }
    }

    const estBytes = Math.max(256, rowCount * Math.max(1, colCount) * 8 + 64);
    const body = new ByteWriter(estBytes);
    body.writeUtf8String(name);
    body.writeVarUInt32(colCount);
    for (let c = 0; c < colCount; c++) {
      body.writeUtf8String(keys[c]);
      body.writeByte(colKinds[c]);
      body.writeByte(colFlags[c]);
    }

    body.writeVarUInt32(rowCount);
    if (hasRowNulls && rowNullMask) {
      body.writeBytes(rowNullMask);
    }

    for (let c = 0; c < colCount; c++) {
      const key = keys[c];
      const kind = colKinds[c];
      const flags = colFlags[c];
      const nullMask = colNullMasks[c];
      if (nullMask) body.writeBytes(nullMask);

      if (kind === BinaryTypeKind.String) {
        for (let r = 0; r < rowCount; r++) {
          const rec = records[r];
          if (rec == null) continue;
          const v = rec[key];
          if (v === null || v === undefined) continue;
          body.writeUtf8String(typeof v === 'string' ? v : String(v)); // NOSONAR - S6551: generic dynamic cell stringification
        }
      } else if (kind === BinaryTypeKind.Int32) {
        let prev = 0;
        for (let r = 0; r < rowCount; r++) {
          const rec = records[r];
          if (rec == null) continue;
          const v = rec[key];
          if (v === null || v === undefined) continue;
          const n = Math.trunc(v as number);
          body.writeZigZag32(n - prev);
          prev = n;
        }
      } else if (kind === BinaryTypeKind.Int64) {
        let prev = 0n;
        for (let r = 0; r < rowCount; r++) {
          const rec = records[r];
          if (rec == null) continue;
          const v = rec[key];
          if (v === null || v === undefined) continue;
          const n = BigInt(Math.trunc(v as number));
          body.writeZigZag64Big(n - prev);
          prev = n;
        }
      } else if (kind === BinaryTypeKind.Double) {
        body.ensure(liveCount * 8);
        for (let r = 0; r < rowCount; r++) {
          const rec = records[r];
          if (rec == null) continue;
          const v = rec[key];
          if (v === null || v === undefined) continue;
          body.writeFloat64(v as number);
        }
      } else if (kind === BinaryTypeKind.Boolean) {
        let present = 0;
        if (!nullMask) {
          present = liveCount;
        } else {
          for (let r = 0; r < rowCount; r++) {
            const rec = records[r];
            if (rec?.[key] != null) present++;
          }
        }
        const packed = new Uint8Array(bitMaskLength(present));
        let pi = 0;
        for (let r = 0; r < rowCount; r++) {
          const rec = records[r];
          if (rec == null) continue;
          const v = rec[key];
          if (v === null || v === undefined) continue;
          if (v) packed[pi >>> 3] |= 1 << (pi & 7);
          pi++;
        }
        body.writeBytes(packed);
      } else if (kind === BinaryTypeKind.DateTime) {
        const wholeSec = (flags & COL_FLAG_WHOLE_SECOND_TICKS) !== 0;
        let prev = 0n;
        for (let r = 0; r < rowCount; r++) {
          const rec = records[r];
          if (rec == null) continue;
          const v = rec[key];
          if (v === null || v === undefined) continue;
          const ms = v instanceof Date ? v.getTime() : new Date(v as string | number).getTime();
          const ticks = DOTNET_UNIX_EPOCH_TICKS + BigInt(ms) * TICKS_PER_MS;
          const unit = wholeSec ? ticks / TICKS_PER_SECOND : ticks;
          body.writeZigZag64Big(unit - prev);
          prev = unit;
        }
      }
    }

    const bodySlice = body.buf.subarray(0, body.pos);
    const compCode = encodeCompressionCode(compression);
    const frameFlags = (hasRowNulls ? FLAG_HAS_ROW_NULLS : 0) | (compCode & FLAG_COMPRESSION_MASK);

    if (compression === 'none') {
      const out = HAS_NODE_BUFFER
        ? Buffer.allocUnsafe(2 + bodySlice.length)
        : new Uint8Array(2 + bodySlice.length);
      out[0] = VERSION_V3;
      out[1] = frameFlags;
      out.set(bodySlice, 2);
      return out;
    }

    const compressed = compressBody(bodySlice, compression);
    const env = new ByteWriter(8 + compressed.length);
    env.writeByte(VERSION_V3);
    env.writeByte(frameFlags);
    env.writeVarUInt32(bodySlice.length);
    env.writeBytes(compressed);
    return env.toUint8Array();
  }

  static deserializeBinary<T extends object = Record<string, unknown>>( // NOSONAR - S3776: columnar binary v3 decoder
    data: Uint8Array
  ): T[] {
    if (data.length === 0) return [];
    const buf = HAS_NODE_BUFFER && !Buffer.isBuffer(data)
      ? Buffer.from(data.buffer, data.byteOffset, data.byteLength)
      : data;

    const headerReader = new ByteReader(buf);
    const version = headerReader.readByte();
    if (version !== VERSION_V3) {
      throw new AxonParseError(`Unsupported AXON binary format version: ${version}`);
    }
    const frameFlags = headerReader.readByte();
    const compCode = frameFlags & FLAG_COMPRESSION_MASK;
    const hasRowNulls = (frameFlags & FLAG_HAS_ROW_NULLS) !== 0;

    let reader: ByteReader;
    if (compCode === 0) {
      reader = headerReader;
    } else {
      headerReader.readVarUInt32(); // uncompressed length
      const decompressed = decompressBody(buf.subarray(headerReader.pos), compCode);
      reader = new ByteReader(
        HAS_NODE_BUFFER && !Buffer.isBuffer(decompressed)
          ? Buffer.from(decompressed.buffer, decompressed.byteOffset, decompressed.byteLength)
          : decompressed
      );
    }

    reader.readUtf8String(); // typeName
    const colCount = reader.readVarUInt32();
    const colNames: string[] = new Array(colCount);
    const colKinds: BinaryTypeKind[] = new Array(colCount);
    const colFlags: number[] = new Array(colCount);

    for (let c = 0; c < colCount; c++) {
      colNames[c] = reader.readUtf8String();
      colKinds[c] = reader.readByte() as BinaryTypeKind;
      colFlags[c] = reader.readByte();
    }

    const rowCount = reader.readVarUInt32();
    const rowNullMask = hasRowNulls ? reader.readSlice(bitMaskLength(rowCount)) : null;

    let liveCount = rowCount;
    if (rowNullMask) {
      liveCount = 0;
      for (let r = 0; r < rowCount; r++) {
        if (!getBit(rowNullMask, r)) liveCount++;
      }
    }

    // Read all columns into flat columnar arrays first (maximizes L1 cache & allows fixed-shape object literal construction!)
    const colData: unknown[][] = new Array(colCount);

    for (let c = 0; c < colCount; c++) {
      const kind = colKinds[c];
      const flags = colFlags[c];
      const hasNulls = (flags & COL_FLAG_HAS_NULLS) !== 0;
      const isDelta = (flags & COL_FLAG_DELTA_ENCODED) !== 0;
      const nullMask = hasNulls ? reader.readSlice(bitMaskLength(liveCount)) : null;
      const values: unknown[] = new Array(liveCount);

      if (kind === BinaryTypeKind.String) {
        if (!nullMask) {
          for (let i = 0; i < liveCount; i++) values[i] = reader.readUtf8String();
        } else {
          for (let i = 0; i < liveCount; i++) {
            values[i] = getBit(nullMask, i) ? null : reader.readUtf8String();
          }
        }
      } else if (kind === BinaryTypeKind.Int32) {
        if (isDelta) {
          let prev = 0;
          if (!nullMask) {
            for (let i = 0; i < liveCount; i++) {
              prev += reader.readZigZagInt32();
              values[i] = prev;
            }
          } else {
            for (let i = 0; i < liveCount; i++) {
              if (getBit(nullMask, i)) values[i] = null;
              else {
                prev += reader.readZigZagInt32();
                values[i] = prev;
              }
            }
          }
        } else {
          for (let i = 0; i < liveCount; i++) {
            values[i] = nullMask && getBit(nullMask, i) ? null : reader.readInt32();
          }
        }
      } else if (kind === BinaryTypeKind.Int64) {
        if (isDelta) {
          let prev = 0n;
          for (let i = 0; i < liveCount; i++) {
            if (nullMask && getBit(nullMask, i)) values[i] = null;
            else {
              prev += reader.readZigZagInt64Big();
              values[i] = Number(prev);
            }
          }
        } else {
          for (let i = 0; i < liveCount; i++) {
            values[i] = nullMask && getBit(nullMask, i) ? null : Number(reader.readInt64Big());
          }
        }
      } else if (kind === BinaryTypeKind.Double) {
        if (!nullMask) {
          for (let i = 0; i < liveCount; i++) values[i] = reader.readFloat64();
        } else {
          for (let i = 0; i < liveCount; i++) {
            values[i] = getBit(nullMask, i) ? null : reader.readFloat64();
          }
        }
      } else if (kind === BinaryTypeKind.Float) {
        for (let i = 0; i < liveCount; i++) {
          values[i] = nullMask && getBit(nullMask, i) ? null : reader.readFloat32();
        }
      } else if (kind === BinaryTypeKind.Boolean) {
        let present = liveCount;
        if (nullMask) {
          present = 0;
          for (let i = 0; i < liveCount; i++) {
            if (!getBit(nullMask, i)) present++;
          }
        }
        const bits = reader.readSlice(bitMaskLength(present));
        if (!nullMask) {
          for (let i = 0; i < liveCount; i++) values[i] = getBit(bits, i);
        } else {
          let pi = 0;
          for (let i = 0; i < liveCount; i++) {
            values[i] = getBit(nullMask, i) ? null : getBit(bits, pi++);
          }
        }
      } else if (kind === BinaryTypeKind.DateTime) {
        const wholeSec = (flags & COL_FLAG_WHOLE_SECOND_TICKS) !== 0;
        if (isDelta) {
          let prev = 0n;
          for (let i = 0; i < liveCount; i++) {
            if (nullMask && getBit(nullMask, i)) {
              values[i] = null;
            } else {
              prev += reader.readZigZagInt64Big();
              const ticks = wholeSec ? prev * TICKS_PER_SECOND : prev;
              const ms = Number((ticks - DOTNET_UNIX_EPOCH_TICKS) / TICKS_PER_MS);
              values[i] = new Date(ms);
            }
          }
        } else {
          for (let i = 0; i < liveCount; i++) {
            if (nullMask && getBit(nullMask, i)) {
              values[i] = null;
            } else {
              const raw = reader.readInt64Big();
              const ticks = raw & 0x3fffffffffffffffn;
              const ms = Number((ticks - DOTNET_UNIX_EPOCH_TICKS) / TICKS_PER_MS);
              values[i] = new Date(ms);
            }
          }
        }
      } else if (kind === BinaryTypeKind.Decimal) {
        // .NET decimal: 16 bytes (lo:u32, mid:u32, hi:u32, flags:i32)
        for (let i = 0; i < liveCount; i++) {
          if (nullMask && getBit(nullMask, i)) {
            values[i] = null;
          } else {
            const lo = BigInt(reader.view.getUint32(reader.pos, true));
            const mid = BigInt(reader.view.getUint32(reader.pos + 4, true));
            const hi = BigInt(reader.view.getUint32(reader.pos + 8, true));
            const df = reader.view.getInt32(reader.pos + 12, true);
            reader.pos += 16;
            const scale = (df >> 16) & 0xff;
            const mantissa = lo | (mid << 32n) | (hi << 64n);
            const num = Number(mantissa) / Math.pow(10, scale);
            values[i] = df < 0 ? -num : num;
          }
        }
      } else {
        throw new AxonParseError(`Unsupported binary column kind: ${kind}`);
      }

      colData[c] = values;
    }

    // Materialize objects using compiled fixed-shape constructor for maximum V8 hidden-class speed
    const assembler = getColumnarAssembler(colNames);
    const out = new Array<T>(rowCount);
    if (!rowNullMask) {
      assembler(colData, out, rowCount);
    } else {
      let li = 0;
      for (let r = 0; r < rowCount; r++) {
        if (getBit(rowNullMask, r)) {
          out[r] = null as unknown as T;
        } else {
          const obj: Record<string, unknown> = {};
          for (let c = 0; c < colCount; c++) {
            obj[colNames[c]] = colData[c][li];
          }
          out[r] = obj as T;
          li++;
        }
      }
    }

    return out;
  }
}

type ColumnarAssemblerFn = (
  colData: unknown[][],
  out: unknown[],
  count: number
) => void;

const columnarAssemblerCache = new Map<string, ColumnarAssemblerFn>();

function getColumnarAssembler(colNames: string[]): ColumnarAssemblerFn {
  const key = colNames.join('\0');
  let fn = columnarAssemblerCache.get(key);
  if (fn) return fn;

  try {
    const vars = colNames.map((_, i) => `const c${i} = cols[${i}];`).join('\n');
    const props = colNames
      .map((name, i) => `${JSON.stringify(name)}: c${i}[i]`)
      .join(', ');
    const body = `${vars}\nfor (let i = 0; i < count; i++) { out[i] = { ${props} }; }`;
    fn = new Function('cols', 'out', 'count', body) as ColumnarAssemblerFn; // NOSONAR - S1523: JIT columnar object assembler with JSON-escaped keys and safe fallback
  } catch {
    fn = (cols, out, count) => {
      const cc = colNames.length;
      for (let i = 0; i < count; i++) {
        const obj: Record<string, unknown> = {};
        for (let c = 0; c < cc; c++) obj[colNames[c]] = cols[c][i];
        out[i] = obj;
      }
    };
  }

  if (columnarAssemblerCache.size > 512) columnarAssemblerCache.clear();
  columnarAssemblerCache.set(key, fn);
  return fn;
}
