unit AxonBinary;

{$IFDEF FPC}
  {$mode objfpc}{$H+}
  {$modeswitch advancedrecords}
{$ENDIF}

interface

uses
  SysUtils, Classes, DateUtils, Math, AxonTypes, AxonParser;

type
  TAxonCompression = (
    acNone   = 0,
    acGZip   = 1,
    acBrotli = 2,
    acZstd   = 3
  );

function SerializeAxonBinary(const Schema: TAxonSchema; const Rows: TAxonRowArray;
  Compression: TAxonCompression = acNone): TBytes;
function DeserializeAxonBinary(const Data: TBytes): TAxonParseResult;

implementation

const
  BinaryVersionV3: Byte = $03;
  FlagCompressionMask: Byte = $03;
  FlagHasRowNulls: Byte = $04;
  FlagAotAxonFrame: Byte = $08;

  ColFlagHasNulls: Byte = $01;
  ColFlagDeltaEncoded: Byte = $02;
  ColFlagUniformDateTimeKind: Byte = $04;
  ColFlagWholeSecondTicks: Byte = $20;
  DtKindShift: Byte = 3;
  DtKindUtc: Byte = 1;

  BinKindString: Byte = 1;
  BinKindInt32: Byte = 2;
  BinKindInt64: Byte = 3;
  BinKindDouble: Byte = 4;
  BinKindFloat: Byte = 5;
  BinKindBoolean: Byte = 6;
  BinKindDateTime: Byte = 7;
  BinKindDecimal: Byte = 8;
  BinKindInt16: Byte = 9;
  BinKindByte: Byte = 10;
  BinKindSByte: Byte = 11;
  BinKindUInt32: Byte = 12;
  BinKindUInt64: Byte = 13;
  BinKindUInt16: Byte = 14;
  BinKindChar: Byte = 15;
  BinKindGuid: Byte = 16;
  BinKindDateTimeOffset: Byte = 17;
  BinKindDateOnly: Byte = 18;
  BinKindTimeOnly: Byte = 19;
  BinKindTimeSpan: Byte = 20;

type
  TDotnetDecimalBits = array[0..3] of UInt32;

  TBinWriter = record
    Buf: TBytes;
    Len: Integer;
    procedure Init(InitialCap: Integer);
    procedure Ensure(Additional: Integer);
    procedure WriteByte(V: Byte);
    procedure WriteBytes(const B: TBytes; Count: Integer);
    procedure WriteUInt32LE(V: UInt32);
    procedure WriteUInt64LE(V: UInt64);
    procedure WriteVarUInt32(V: UInt32);
    procedure WriteVarUInt64(V: UInt64);
    procedure WriteZigZagInt64(V: Int64);
    procedure WriteUtf8String(const S: string);
    function ToBytes: TBytes;
  end;

  TBinReader = record
    Data: TBytes;
    Pos: Integer;
    procedure Init(const AData: TBytes; StartPos: Integer);
    procedure EnsureAvailable(Count: Integer);
    function ReadByte: Byte;
    function ReadUInt16LE: UInt16;
    function ReadUInt32LE: UInt32;
    function ReadUInt64LE: UInt64;
    function ReadVarUInt32: UInt32;
    function ReadVarUInt64: UInt64;
    function ReadZigZagInt64: Int64;
    function ReadUtf8String: string;
    function ReadSlice(Count: Integer): TBytes;
  end;

function BitMaskByteLen(BitCount: Integer): Integer;
begin
  Result := (BitCount + 7) shr 3;
end;

procedure SetBit(var Mask: TBytes; Idx: Integer);
begin
  Mask[Idx shr 3] := Mask[Idx shr 3] or Byte(1 shl (Idx and 7));
end;

function GetBit(const Mask: TBytes; Idx: Integer): Boolean;
begin
  Result := (Mask[Idx shr 3] and Byte(1 shl (Idx and 7))) <> 0;
end;

function CountPresentBits(const NullMask: TBytes; TotalBits: Integer): Integer;
var
  I: Integer;
  Nulls: Integer;
begin
  Nulls := 0;
  for I := 0 to TotalBits - 1 do
  begin
    if GetBit(NullMask, I) then
      Inc(Nulls);
  end;
  Result := TotalBits - Nulls;
end;

// Explicit sign-safe ZigZag64 (Pascal shr on Int64 is logical, not arithmetic)
function ZigZagEncode64(Value: Int64): UInt64;
begin
  if Value >= 0 then
    Result := UInt64(Value) shl 1
  else
    Result := (UInt64(not Value) shl 1) or UInt64(1);
end;

function ZigZagDecode64(Value: UInt64): Int64;
begin
  if (Value and UInt64(1)) = 0 then
    Result := Int64(Value shr 1)
  else
    Result := not Int64(Value shr 1);
end;

function StringToUtf8Bytes(const S: string): TBytes;
var
  U: UTF8String;
  Len: Integer;
begin
  U := UTF8String(S);
  Len := Length(U);
  SetLength(Result, Len);
  if Len > 0 then
    Move(U[1], Result[0], Len);
end;

function Utf8BytesToString(const Data: TBytes; Offset, Count: Integer): string;
var
  U: UTF8String;
begin
  if Count <= 0 then
  begin
    Result := '';
    Exit;
  end;
  SetLength(U, Count);
  Move(Data[Offset], U[1], Count);
  Result := string(U);
end;

function DoubleToUInt64Bits(V: Double): UInt64;
begin
  Result := 0;
  Move(V, Result, SizeOf(UInt64));
end;

function UInt64BitsToDouble(U: UInt64): Double;
begin
  Result := 0.0;
  Move(U, Result, SizeOf(Double));
end;

function SingleToUInt32Bits(V: Single): UInt32;
begin
  Result := 0;
  Move(V, Result, SizeOf(UInt32));
end;

function UInt32BitsToSingle(U: UInt32): Single;
begin
  Result := 0.0;
  Move(U, Result, SizeOf(Single));
end;

function Int32ToUInt32Bits(V: Int32): UInt32;
begin
  Result := 0;
  Move(V, Result, SizeOf(UInt32));
end;

function UInt32BitsToInt32(U: UInt32): Int32;
begin
  Result := 0;
  Move(U, Result, SizeOf(Int32));
end;

function Int64ToUInt64Bits(V: Int64): UInt64;
begin
  Result := 0;
  Move(V, Result, SizeOf(UInt64));
end;

function UInt64BitsToInt64(U: UInt64): Int64;
begin
  Result := 0;
  Move(U, Result, SizeOf(Int64));
end;

function UInt16BitsToInt16(U: UInt16): SmallInt;
begin
  Result := 0;
  Move(U, Result, SizeOf(SmallInt));
end;

function ByteBitsToSByte(B: Byte): ShortInt;
begin
  Result := 0;
  Move(B, Result, SizeOf(ShortInt));
end;

function DoubleToDotnetDecimal(V: Double): TDotnetDecimalBits; // NOSONAR
var
  IsNeg: Boolean;
  S: string;
  IntPart: string;
  FracPart: string;
  DotIdx: Integer;
  I: Integer;
  AllowedFrac: Integer;
  Lo: UInt32;
  Mid: UInt32;
  Hi: UInt32;
  Flags: UInt32;
  T0: UInt64;
  T1: UInt64;
  T2: UInt64;
  D: UInt64;
begin
  Result[0] := 0;
  Result[1] := 0;
  Result[2] := 0;
  Result[3] := 0;
  if IsNan(V) or IsInfinite(V) or (V = 0.0) then // NOSONAR
    Exit;

  IsNeg := V < 0.0;
  if IsNeg then
    V := -V;

  S := AxonFormatDecimalInvariant(V);
  DotIdx := Pos('.', S);
  if DotIdx > 0 then
  begin
    IntPart := Copy(S, 1, DotIdx - 1);
    FracPart := Copy(S, DotIdx + 1, Length(S) - DotIdx);
  end
  else
  begin
    IntPart := S;
    FracPart := '';
  end;

  while (Length(IntPart) > 0) and (IntPart[1] = '0') do
    Delete(IntPart, 1, 1);
  while (Length(FracPart) > 0) and (FracPart[Length(FracPart)] = '0') do
    Delete(FracPart, Length(FracPart), 1);

  if Length(IntPart) + Length(FracPart) > 28 then
  begin
    AllowedFrac := 28 - Length(IntPart);
    if AllowedFrac < 0 then
      AllowedFrac := 0;
    if AllowedFrac < Length(FracPart) then
      SetLength(FracPart, AllowedFrac);
  end;

  Lo := 0;
  Mid := 0;
  Hi := 0;
  for I := 1 to Length(IntPart) do
  begin
    if (IntPart[I] >= '0') and (IntPart[I] <= '9') then
    begin
      D := UInt64(Ord(IntPart[I]) - Ord('0'));
      T0 := UInt64(Lo) * 10 + D;
      Lo := UInt32(T0 and UInt64($FFFFFFFF));
      T1 := UInt64(Mid) * 10 + (T0 shr 32);
      Mid := UInt32(T1 and UInt64($FFFFFFFF));
      T2 := UInt64(Hi) * 10 + (T1 shr 32);
      Hi := UInt32(T2 and UInt64($FFFFFFFF));
    end;
  end;
  for I := 1 to Length(FracPart) do
  begin
    if (FracPart[I] >= '0') and (FracPart[I] <= '9') then
    begin
      D := UInt64(Ord(FracPart[I]) - Ord('0'));
      T0 := UInt64(Lo) * 10 + D;
      Lo := UInt32(T0 and UInt64($FFFFFFFF));
      T1 := UInt64(Mid) * 10 + (T0 shr 32);
      Mid := UInt32(T1 and UInt64($FFFFFFFF));
      T2 := UInt64(Hi) * 10 + (T1 shr 32);
      Hi := UInt32(T2 and UInt64($FFFFFFFF));
    end;
  end;

  Flags := UInt32(Length(FracPart)) shl 16;
  if IsNeg then
    Flags := Flags or UInt32($80000000);

  Result[0] := Lo;
  Result[1] := Mid;
  Result[2] := Hi;
  Result[3] := Flags;
end;

function DotnetDecimalToDouble(const Bits: TDotnetDecimalBits): Double;
var
  Scale: Integer;
  IsNeg: Boolean;
  Mag: Double;
begin
  Scale := Integer((Bits[3] shr 16) and $FF);
  IsNeg := (Bits[3] and UInt32($80000000)) <> 0;
  Mag := Double(Bits[0]) +
         Double(Bits[1]) * 4294967296.0 +
         Double(Bits[2]) * 18446744073709551616.0;
  if Scale > 0 then
    Mag := Mag / Power(10.0, Scale);
  if IsNeg then
    Result := -Mag
  else
    Result := Mag;
end;

function DotnetTicksToDateTime(Ticks: Int64): TDateTime;
var
  Rel: Int64;
  Ms: Int64;
  Rem: Int64;
begin
  Rel := Ticks - AxonDotnetUnixEpochTicks;
  Ms := Rel div AxonTicksPerMilli;
  Rem := Rel mod AxonTicksPerMilli;
  if Rem < 0 then
    Dec(Ms);
  Result := AxonUnixMillisToDateTime(Ms);
end;

function FormatDotnetGuid(const G: TBytes): string;
var
  D1: UInt32;
  D2: UInt16;
  D3: UInt16;
begin
  D1 := UInt32(G[0]) or (UInt32(G[1]) shl 8) or (UInt32(G[2]) shl 16) or (UInt32(G[3]) shl 24);
  D2 := UInt16(G[4]) or (UInt16(G[5]) shl 8);
  D3 := UInt16(G[6]) or (UInt16(G[7]) shl 8);
  Result := LowerCase(Format('%.8x-%.4x-%.4x-%.2x%.2x-%.2x%.2x%.2x%.2x%.2x%.2x',
    [D1, D2, D3, G[8], G[9], G[10], G[11], G[12], G[13], G[14], G[15]]));
end;

function AxonTypeToBinaryKind(T: TAxonType): Byte;
begin
  case T of
    atString:    Result := BinKindString;
    atInteger:   Result := BinKindInt64;
    atFloat:     Result := BinKindDouble;
    atDecimal:   Result := BinKindDecimal;
    atBoolean:   Result := BinKindBoolean;
    atTimestamp: Result := BinKindDateTime;
  else
    Result := BinKindString;
  end;
end;

function BinaryKindToAxonType(Kind: Byte): TAxonType;
begin
  case Kind of
    1, 15, 16:
      Result := atString;
    2, 3, 9, 10, 11, 12, 13, 14, 19, 20:
      Result := atInteger;
    4, 5:
      Result := atFloat;
    8:
      Result := atDecimal;
    6:
      Result := atBoolean;
    7, 17, 18:
      Result := atTimestamp;
  else
    Result := atString;
  end;
end;

{ TBinWriter }

procedure TBinWriter.Init(InitialCap: Integer);
begin
  if InitialCap < 64 then
    InitialCap := 64;
  SetLength(Buf, InitialCap);
  Len := 0;
end;

procedure TBinWriter.Ensure(Additional: Integer);
var
  Req: Integer;
  NewCap: Integer;
begin
  Req := Len + Additional;
  if Req > Length(Buf) then
  begin
    NewCap := Length(Buf) * 2;
    if NewCap < Req then
      NewCap := Req + 64;
    SetLength(Buf, NewCap);
  end;
end;

procedure TBinWriter.WriteByte(V: Byte);
begin
  Ensure(1);
  Buf[Len] := V;
  Inc(Len);
end;

procedure TBinWriter.WriteBytes(const B: TBytes; Count: Integer);
begin
  if Count <= 0 then
    Exit;
  Ensure(Count);
  Move(B[0], Buf[Len], Count);
  Inc(Len, Count);
end;

procedure TBinWriter.WriteUInt32LE(V: UInt32);
begin
  Ensure(4);
  Buf[Len]     := Byte(V and $FF);
  Buf[Len + 1] := Byte((V shr 8) and $FF);
  Buf[Len + 2] := Byte((V shr 16) and $FF);
  Buf[Len + 3] := Byte((V shr 24) and $FF);
  Inc(Len, 4);
end;

procedure TBinWriter.WriteUInt64LE(V: UInt64);
begin
  Ensure(8);
  Buf[Len]     := Byte(V and $FF);
  Buf[Len + 1] := Byte((V shr 8) and $FF);
  Buf[Len + 2] := Byte((V shr 16) and $FF);
  Buf[Len + 3] := Byte((V shr 24) and $FF);
  Buf[Len + 4] := Byte((V shr 32) and $FF);
  Buf[Len + 5] := Byte((V shr 40) and $FF);
  Buf[Len + 6] := Byte((V shr 48) and $FF);
  Buf[Len + 7] := Byte((V shr 56) and $FF);
  Inc(Len, 8);
end;

procedure TBinWriter.WriteVarUInt32(V: UInt32);
begin
  Ensure(5);
  while V >= $80 do
  begin
    Buf[Len] := Byte((V and $7F) or $80);
    Inc(Len);
    V := V shr 7;
  end;
  Buf[Len] := Byte(V);
  Inc(Len);
end;

procedure TBinWriter.WriteVarUInt64(V: UInt64);
begin
  Ensure(10);
  while V >= $80 do
  begin
    Buf[Len] := Byte((V and $7F) or $80);
    Inc(Len);
    V := V shr 7;
  end;
  Buf[Len] := Byte(V);
  Inc(Len);
end;

procedure TBinWriter.WriteZigZagInt64(V: Int64);
begin
  WriteVarUInt64(ZigZagEncode64(V));
end;

procedure TBinWriter.WriteUtf8String(const S: string);
var
  B: TBytes;
begin
  B := StringToUtf8Bytes(S);
  WriteVarUInt32(UInt32(Length(B)));
  if Length(B) > 0 then
    WriteBytes(B, Length(B));
end;

function TBinWriter.ToBytes: TBytes;
begin
  SetLength(Result, Len);
  if Len > 0 then
    Move(Buf[0], Result[0], Len);
end;

{ TBinReader }

procedure TBinReader.Init(const AData: TBytes; StartPos: Integer);
begin
  Data := AData;
  Pos := StartPos;
end;

procedure TBinReader.EnsureAvailable(Count: Integer);
begin
  if (Count < 0) or (Pos + Count > Length(Data)) then
    raise EAxonParseError.CreateFmt('Unexpected end of AXON binary payload (need %d bytes at offset %d)', [Count, Pos]);
end;

function TBinReader.ReadByte: Byte;
begin
  EnsureAvailable(1);
  Result := Data[Pos];
  Inc(Pos);
end;

function TBinReader.ReadUInt16LE: UInt16;
begin
  EnsureAvailable(2);
  Result := UInt16(Data[Pos]) or (UInt16(Data[Pos + 1]) shl 8);
  Inc(Pos, 2);
end;

function TBinReader.ReadUInt32LE: UInt32;
begin
  EnsureAvailable(4);
  Result := UInt32(Data[Pos]) or
            (UInt32(Data[Pos + 1]) shl 8) or
            (UInt32(Data[Pos + 2]) shl 16) or
            (UInt32(Data[Pos + 3]) shl 24);
  Inc(Pos, 4);
end;

function TBinReader.ReadUInt64LE: UInt64;
begin
  EnsureAvailable(8);
  Result := UInt64(Data[Pos]) or
            (UInt64(Data[Pos + 1]) shl 8) or
            (UInt64(Data[Pos + 2]) shl 16) or
            (UInt64(Data[Pos + 3]) shl 24) or
            (UInt64(Data[Pos + 4]) shl 32) or
            (UInt64(Data[Pos + 5]) shl 40) or
            (UInt64(Data[Pos + 6]) shl 48) or
            (UInt64(Data[Pos + 7]) shl 56);
  Inc(Pos, 8);
end;

function TBinReader.ReadVarUInt32: UInt32;
var
  Shift: Integer;
  B: Byte;
begin
  Result := 0;
  Shift := 0;
  while Shift < 35 do
  begin
    B := ReadByte;
    Result := Result or (UInt32(B and $7F) shl Shift);
    if (B and $80) = 0 then
      Exit;
    Inc(Shift, 7);
  end;
  raise EAxonParseError.Create('Malformed VarUInt32 in AXON binary payload');
end;

function TBinReader.ReadVarUInt64: UInt64;
var
  Shift: Integer;
  B: Byte;
begin
  Result := 0;
  Shift := 0;
  while Shift < 70 do
  begin
    B := ReadByte;
    Result := Result or (UInt64(B and $7F) shl Shift);
    if (B and $80) = 0 then
      Exit;
    Inc(Shift, 7);
  end;
  raise EAxonParseError.Create('Malformed VarUInt64 in AXON binary payload');
end;

function TBinReader.ReadZigZagInt64: Int64;
begin
  Result := ZigZagDecode64(ReadVarUInt64);
end;

function TBinReader.ReadUtf8String: string;
var
  RawLen: UInt32;
  ByteLen: Integer;
begin
  RawLen := ReadVarUInt32;
  if RawLen = 0 then
  begin
    Result := '';
    Exit;
  end;
  if RawLen > UInt32(Length(Data) - Pos) then
    raise EAxonParseError.CreateFmt('Unexpected end of AXON binary payload (string length %u at offset %d)', [RawLen, Pos]);
  ByteLen := Integer(RawLen);
  Result := Utf8BytesToString(Data, Pos, ByteLen);
  Inc(Pos, ByteLen);
end;

function TBinReader.ReadSlice(Count: Integer): TBytes;
begin
  EnsureAvailable(Count);
  SetLength(Result, Count);
  if Count > 0 then
    Move(Data[Pos], Result[0], Count);
  Inc(Pos, Count);
end;

procedure WriteColumnScalar(var W: TBinWriter; const V: TAxonValue; // NOSONAR
  Kind, ColFlags: Byte; var PrevDelta: Int64);
var
  IV: Int64;
  Ms: Int64;
  Cur: Int64;
  FV: Double;
  DecBits: TDotnetDecimalBits;
begin
  if Kind = BinKindString then
  begin
    if V.Kind = avString then
      W.WriteUtf8String(V.StrVal)
    else
      W.WriteUtf8String(V.AsString);
  end
  else if (Kind = BinKindInt64) or (Kind = BinKindInt32) then
  begin
    if V.Kind = avInteger then
      IV := V.IntVal
    else if (V.Kind = avFloat) or (V.Kind = avDecimal) then
      IV := Round(V.FloatVal)
    else if V.Kind = avBoolean then
    begin
      if V.BoolVal then IV := 1 else IV := 0;
    end
    else
      IV := StrToInt64(V.StrVal);

    if (ColFlags and ColFlagDeltaEncoded) <> 0 then
    begin
      W.WriteZigZagInt64(IV - PrevDelta);
      PrevDelta := IV;
    end
    else if Kind = BinKindInt32 then
      W.WriteUInt32LE(Int32ToUInt32Bits(Int32(IV)))
    else
      W.WriteUInt64LE(Int64ToUInt64Bits(IV));
  end
  else if Kind = BinKindDouble then
  begin
    if (V.Kind = avFloat) or (V.Kind = avDecimal) then
      FV := V.FloatVal
    else if V.Kind = avInteger then
      FV := Double(V.IntVal)
    else
      FV := 0.0;
    W.WriteUInt64LE(DoubleToUInt64Bits(FV));
  end
  else if Kind = BinKindFloat then
  begin
    if (V.Kind = avFloat) or (V.Kind = avDecimal) then
      FV := V.FloatVal
    else if V.Kind = avInteger then
      FV := Double(V.IntVal)
    else
      FV := 0.0;
    W.WriteUInt32LE(SingleToUInt32Bits(Single(FV)));
  end
  else if Kind = BinKindDateTime then
  begin
    Ms := AxonDateTimeToUnixMillis(V.TimeVal);
    if (ColFlags and ColFlagUniformDateTimeKind) = 0 then
      Cur := (Ms * AxonTicksPerMilli + AxonDotnetUnixEpochTicks) or (Int64(DtKindUtc) shl 62)
    else if (ColFlags and ColFlagWholeSecondTicks) = 0 then
      Cur := Ms * AxonTicksPerMilli + AxonDotnetUnixEpochTicks
    else
      Cur := (Ms div 1000) + AxonDotnetUnixEpochSeconds;

    if (ColFlags and ColFlagDeltaEncoded) = 0 then
      W.WriteUInt64LE(Int64ToUInt64Bits(Cur))
    else
    begin
      W.WriteZigZagInt64(Cur - PrevDelta);
      PrevDelta := Cur;
    end;
  end
  else if Kind = BinKindDecimal then
  begin
    if (V.Kind = avDecimal) or (V.Kind = avFloat) then
      FV := V.FloatVal
    else if V.Kind = avInteger then
      FV := Double(V.IntVal)
    else
      FV := 0.0;
    DecBits := DoubleToDotnetDecimal(FV);
    W.WriteUInt32LE(DecBits[0]);
    W.WriteUInt32LE(DecBits[1]);
    W.WriteUInt32LE(DecBits[2]);
    W.WriteUInt32LE(DecBits[3]);
  end
  else
    W.WriteUtf8String(V.AsString);
end;

function ReadColumnScalar(var R: TBinReader; Kind, ColFlags: Byte; // NOSONAR
  var PrevDelta: Int64): TAxonValue;
var
  IsDelta: Boolean;
  D: Int64;
  Ticks: Int64;
  U16: UInt16;
  U32: UInt32;
  U64: UInt64;
  DecBits: TDotnetDecimalBits;
  G: TBytes;
begin
  IsDelta := (ColFlags and ColFlagDeltaEncoded) <> 0;

  if Kind = BinKindString then
    Result := TAxonValue.FromString(R.ReadUtf8String)
  else if Kind = BinKindInt32 then
  begin
    if IsDelta then
    begin
      D := R.ReadZigZagInt64;
      PrevDelta := PrevDelta + D;
      Result := TAxonValue.FromInt(Int64(Int32(PrevDelta)));
    end
    else
      Result := TAxonValue.FromInt(Int64(UInt32BitsToInt32(R.ReadUInt32LE)));
  end
  else if Kind = BinKindInt64 then
  begin
    if IsDelta then
    begin
      D := R.ReadZigZagInt64;
      PrevDelta := PrevDelta + D;
      Result := TAxonValue.FromInt(PrevDelta);
    end
    else
      Result := TAxonValue.FromInt(UInt64BitsToInt64(R.ReadUInt64LE));
  end
  else if Kind = BinKindDouble then
    Result := TAxonValue.FromFloat(UInt64BitsToDouble(R.ReadUInt64LE))
  else if Kind = BinKindFloat then
    Result := TAxonValue.FromFloat(Double(UInt32BitsToSingle(R.ReadUInt32LE)))
  else if Kind = BinKindBoolean then
    Result := TAxonValue.FromBool(R.ReadByte <> 0)
  else if Kind = BinKindDateTime then
  begin
    if IsDelta then
    begin
      D := R.ReadZigZagInt64;
      PrevDelta := PrevDelta + D;
      if (ColFlags and ColFlagUniformDateTimeKind) = 0 then
      begin
        Ticks := Int64(Int64ToUInt64Bits(PrevDelta) and UInt64($3FFFFFFFFFFFFFFF));
        Result := TAxonValue.FromTimestamp(DotnetTicksToDateTime(Ticks));
      end
      else if (ColFlags and ColFlagWholeSecondTicks) = 0 then
        Result := TAxonValue.FromTimestamp(DotnetTicksToDateTime(PrevDelta))
      else
        Result := TAxonValue.FromTimestamp(AxonUnixMillisToDateTime((PrevDelta - AxonDotnetUnixEpochSeconds) * 1000));
    end
    else
    begin
      U64 := R.ReadUInt64LE;
      Ticks := Int64(U64 and UInt64($3FFFFFFFFFFFFFFF));
      Result := TAxonValue.FromTimestamp(DotnetTicksToDateTime(Ticks));
    end;
  end
  else if Kind = BinKindDecimal then
  begin
    DecBits[0] := R.ReadUInt32LE;
    DecBits[1] := R.ReadUInt32LE;
    DecBits[2] := R.ReadUInt32LE;
    DecBits[3] := R.ReadUInt32LE;
    Result := TAxonValue.FromDecimal(DotnetDecimalToDouble(DecBits));
  end
  else if Kind = BinKindInt16 then
  begin
    U16 := R.ReadUInt16LE;
    Result := TAxonValue.FromInt(Int64(UInt16BitsToInt16(U16)));
  end
  else if Kind = BinKindByte then
    Result := TAxonValue.FromInt(Int64(R.ReadByte))
  else if Kind = BinKindSByte then
    Result := TAxonValue.FromInt(Int64(ByteBitsToSByte(R.ReadByte)))
  else if Kind = BinKindUInt32 then
    Result := TAxonValue.FromInt(Int64(R.ReadUInt32LE))
  else if Kind = BinKindUInt64 then
    Result := TAxonValue.FromInt(UInt64BitsToInt64(R.ReadUInt64LE))
  else if Kind = BinKindUInt16 then
    Result := TAxonValue.FromInt(Int64(R.ReadUInt16LE))
  else if Kind = BinKindChar then
  begin
    {$IFDEF FPC}
    Result := TAxonValue.FromString(UTF8Encode(UnicodeString(WideChar(R.ReadUInt16LE))));
    {$ELSE}
    Result := TAxonValue.FromString(Char(R.ReadUInt16LE));
    {$ENDIF}
  end
  else if Kind = BinKindGuid then
  begin
    G := R.ReadSlice(16);
    Result := TAxonValue.FromString(FormatDotnetGuid(G));
  end
  else if Kind = BinKindDateTimeOffset then
  begin
    U64 := R.ReadUInt64LE;
    R.ReadUInt64LE; // offset ticks
    Result := TAxonValue.FromTimestamp(DotnetTicksToDateTime(UInt64BitsToInt64(U64)));
  end
  else if Kind = BinKindDateOnly then
  begin
    U32 := R.ReadUInt32LE;
    Ticks := Int64(UInt32BitsToInt32(U32)) * 86400 * AxonTicksPerSecond;
    Result := TAxonValue.FromTimestamp(DotnetTicksToDateTime(Ticks));
  end
  else if (Kind = BinKindTimeOnly) or (Kind = BinKindTimeSpan) then
    Result := TAxonValue.FromInt(UInt64BitsToInt64(R.ReadUInt64LE))
  else
    raise EAxonParseError.CreateFmt('Unsupported AXON binary column kind: %d', [Kind]);
end;

function SerializeAxonBinary(const Schema: TAxonSchema; const Rows: TAxonRowArray; // NOSONAR
  Compression: TAxonCompression): TBytes;
var
  RowCount: Integer;
  ColCount: Integer;
  LiveCount: Integer;
  R: Integer;
  C: Integer;
  LiveIdx: Integer;
  PIdx: Integer;
  PresentCount: Integer;
  HasRowNulls: Boolean;
  HasNulls: Boolean;
  HasAnyTime: Boolean;
  WholeSeconds: Boolean;
  RowNullMask: TBytes;
  ColNullMask: TBytes;
  BoolBits: TBytes;
  Kinds: array of Byte;
  ColFlags: array of Byte;
  Flags: Byte;
  FrameFlags: Byte;
  W: TBinWriter;
  PrevDelta: Int64;
  Ms: Int64;
  CellVal: TAxonValue;
begin
  if Schema.Name = '' then
    raise EAxonParseError.Create('Schema name must not be empty');
  if Compression <> acNone then
    raise EAxonParseError.CreateFmt('Compressed AXON Binary v3 streams (algorithm=%d) are not supported without external decompression; use acNone (0)', [Ord(Compression)]);

  RowCount := Length(Rows);
  ColCount := Length(Schema.Fields);

  HasRowNulls := False;
  LiveCount := RowCount;
  SetLength(RowNullMask, 0);
  for R := 0 to RowCount - 1 do
  begin
    if Rows[R].IsNullRow then
    begin
      HasRowNulls := True;
      Break;
    end;
  end;

  if HasRowNulls then
  begin
    SetLength(RowNullMask, BitMaskByteLen(RowCount));
    FillChar(RowNullMask[0], Length(RowNullMask), 0);
    LiveCount := 0;
    for R := 0 to RowCount - 1 do
    begin
      if Rows[R].IsNullRow then
        SetBit(RowNullMask, R)
      else
        Inc(LiveCount);
    end;
  end;

  SetLength(Kinds, ColCount);
  SetLength(ColFlags, ColCount);
  for C := 0 to ColCount - 1 do
  begin
    Kinds[C] := AxonTypeToBinaryKind(Schema.Fields[C].FieldType);
    HasNulls := False;
    HasAnyTime := False;
    WholeSeconds := True;

    for R := 0 to RowCount - 1 do
    begin
      if HasRowNulls and GetBit(RowNullMask, R) then
        Continue;
      if C > High(Rows[R].Values) then
        CellVal := TAxonValue.Null
      else
        CellVal := Rows[R].Values[C];

      if CellVal.IsNull then
        HasNulls := True
      else if Kinds[C] = BinKindDateTime then
      begin
        HasAnyTime := True;
        Ms := AxonDateTimeToUnixMillis(CellVal.TimeVal);
        if (Ms mod 1000) <> 0 then
          WholeSeconds := False;
      end;
    end;

    Flags := 0;
    if HasNulls then
      Flags := Flags or ColFlagHasNulls;
    if (Kinds[C] = BinKindInt64) or (Kinds[C] = BinKindInt32) then
      Flags := Flags or ColFlagDeltaEncoded
    else if Kinds[C] = BinKindDateTime then
    begin
      Flags := Flags or ColFlagDeltaEncoded;
      if HasAnyTime then
      begin
        Flags := Flags or ColFlagUniformDateTimeKind or Byte(DtKindUtc shl DtKindShift);
        if WholeSeconds then
          Flags := Flags or ColFlagWholeSecondTicks;
      end;
    end;
    ColFlags[C] := Flags;
  end;

  W.Init(64 + RowCount * Max(1, ColCount) * 8);

  FrameFlags := Byte(Ord(Compression)) and FlagCompressionMask;
  if HasRowNulls then
    FrameFlags := FrameFlags or FlagHasRowNulls;

  W.WriteByte(BinaryVersionV3);
  W.WriteByte(FrameFlags);

  W.WriteUtf8String(Schema.Name);
  W.WriteVarUInt32(UInt32(ColCount));
  for C := 0 to ColCount - 1 do
  begin
    W.WriteUtf8String(Schema.Fields[C].Name);
    W.WriteByte(Kinds[C]);
    W.WriteByte(ColFlags[C]);
  end;

  W.WriteVarUInt32(UInt32(RowCount));
  if HasRowNulls then
    W.WriteBytes(RowNullMask, Length(RowNullMask));

  for C := 0 to ColCount - 1 do
  begin
    HasNulls := (ColFlags[C] and ColFlagHasNulls) <> 0;
    PresentCount := LiveCount;

    if HasNulls then
    begin
      SetLength(ColNullMask, BitMaskByteLen(LiveCount));
      if Length(ColNullMask) > 0 then
        FillChar(ColNullMask[0], Length(ColNullMask), 0);
      LiveIdx := 0;
      PresentCount := 0;
      for R := 0 to RowCount - 1 do
      begin
        if HasRowNulls and GetBit(RowNullMask, R) then
          Continue;
        if (C > High(Rows[R].Values)) or Rows[R].Values[C].IsNull then
          SetBit(ColNullMask, LiveIdx)
        else
          Inc(PresentCount);
        Inc(LiveIdx);
      end;
      W.WriteBytes(ColNullMask, Length(ColNullMask));
    end;

    if Kinds[C] = BinKindBoolean then
    begin
      SetLength(BoolBits, BitMaskByteLen(PresentCount));
      if Length(BoolBits) > 0 then
        FillChar(BoolBits[0], Length(BoolBits), 0);
      PIdx := 0;
      for R := 0 to RowCount - 1 do
      begin
        if (HasRowNulls and GetBit(RowNullMask, R)) or
           (C > High(Rows[R].Values)) or Rows[R].Values[C].IsNull then
          Continue;
        if Rows[R].Values[C].BoolVal then
          SetBit(BoolBits, PIdx);
        Inc(PIdx);
      end;
      W.WriteBytes(BoolBits, Length(BoolBits));
      Continue;
    end;

    PrevDelta := 0;
    for R := 0 to RowCount - 1 do
    begin
      if (HasRowNulls and GetBit(RowNullMask, R)) or
         (C > High(Rows[R].Values)) or Rows[R].Values[C].IsNull then
        Continue;
      WriteColumnScalar(W, Rows[R].Values[C], Kinds[C], ColFlags[C], PrevDelta);
    end;
  end;

  Result := W.ToBytes;
end;

function DeserializeAxonBinary(const Data: TBytes): TAxonParseResult; // NOSONAR
var
  Flags: Byte;
  CompCode: Byte;
  HasRowNulls: Boolean;
  IsAotFrame: Boolean;
  HasNulls: Boolean;
  IsNullCell: Boolean;
  R: TBinReader;
  SchemaName: string;
  ColName: string;
  TextPayload: string;
  RawCount: UInt32;
  ColCount: Integer;
  RowCount: Integer;
  LiveCount: Integer;
  PresentCount: Integer;
  C: Integer;
  RowIdx: Integer;
  LiveIdx: Integer;
  PIdx: Integer;
  Kinds: array of Byte;
  ColFlags: array of Byte;
  RowNullMask: TBytes;
  ColNullMask: TBytes;
  BoolBits: TBytes;
  Schema: TAxonSchema;
  Block: TAxonDataBlock;
  PrevDelta: Int64;
begin
  SetLength(Result.Schemas, 0);
  SetLength(Result.DataBlocks, 0);

  if Length(Data) < 2 then
    raise EAxonParseError.CreateFmt('AXON binary payload too short (%d bytes)', [Length(Data)]);
  if Data[0] <> BinaryVersionV3 then
    raise EAxonParseError.CreateFmt('Unsupported AXON binary format version: %d (expected 3)', [Data[0]]);

  Flags := Data[1];
  CompCode := Flags and FlagCompressionMask;
  HasRowNulls := (Flags and FlagHasRowNulls) <> 0;
  IsAotFrame := (Flags and FlagAotAxonFrame) <> 0;

  if CompCode <> 0 then
    raise EAxonParseError.CreateFmt('Compressed AXON Binary v3 payload (compression=%d) is not supported in native Pascal decoder; decompress the frame body first or encode with acNone (0)', [CompCode]);

  if IsAotFrame then
  begin
    TextPayload := Utf8BytesToString(Data, 2, Length(Data) - 2);
    Result := ParseAxon(TextPayload);
    Exit;
  end;

  R.Init(Data, 2);
  SchemaName := R.ReadUtf8String;
  RawCount := R.ReadVarUInt32;
  if RawCount > UInt32(MaxInt) then
    raise EAxonParseError.CreateFmt('Invalid AXON binary column count: %u', [RawCount]);
  ColCount := Integer(RawCount);

  Schema.Name := SchemaName;
  Schema.Delimiter := '|';
  Schema.IsV2 := False;
  Schema.BaseDate := 0.0;
  Schema.HasBaseDate := False;
  Schema.DeclaredCount := 0;
  SetLength(Schema.Fields, ColCount);
  SetLength(Kinds, ColCount);
  SetLength(ColFlags, ColCount);

  for C := 0 to ColCount - 1 do
  begin
    ColName := R.ReadUtf8String;
    Kinds[C] := R.ReadByte;
    ColFlags[C] := R.ReadByte;
    Schema.Fields[C] := TAxonFieldDef.Create(
      ColName,
      BinaryKindToAxonType(Kinds[C]),
      (ColFlags[C] and ColFlagHasNulls) <> 0
    );
    Schema.Fields[C].IsDelta := (ColFlags[C] and ColFlagDeltaEncoded) <> 0;
  end;

  RawCount := R.ReadVarUInt32;
  if RawCount > UInt32(MaxInt) then
    raise EAxonParseError.CreateFmt('Invalid AXON binary row count: %u', [RawCount]);
  RowCount := Integer(RawCount);
  Schema.DeclaredCount := RowCount;

  LiveCount := RowCount;
  SetLength(RowNullMask, 0);
  if HasRowNulls then
  begin
    RowNullMask := R.ReadSlice(BitMaskByteLen(RowCount));
    LiveCount := CountPresentBits(RowNullMask, RowCount);
  end;

  Block.SchemaName := SchemaName;
  Block.Schema := Schema;
  Block.Count := RowCount;
  SetLength(Block.Rows, RowCount);
  for RowIdx := 0 to RowCount - 1 do
  begin
    if HasRowNulls and GetBit(RowNullMask, RowIdx) then
      Block.Rows[RowIdx] := TAxonRow.NullRow
    else
    begin
      Block.Rows[RowIdx].IsNullRow := False;
      SetLength(Block.Rows[RowIdx].Values, ColCount);
    end;
  end;

  for C := 0 to ColCount - 1 do
  begin
    HasNulls := (ColFlags[C] and ColFlagHasNulls) <> 0;
    PresentCount := LiveCount;
    SetLength(ColNullMask, 0);
    if HasNulls then
    begin
      ColNullMask := R.ReadSlice(BitMaskByteLen(LiveCount));
      PresentCount := CountPresentBits(ColNullMask, LiveCount);
    end;

    if Kinds[C] = BinKindBoolean then
    begin
      BoolBits := R.ReadSlice(BitMaskByteLen(PresentCount));
      LiveIdx := 0;
      PIdx := 0;
      for RowIdx := 0 to RowCount - 1 do
      begin
        if HasRowNulls and GetBit(RowNullMask, RowIdx) then
          Continue;
        IsNullCell := HasNulls and GetBit(ColNullMask, LiveIdx);
        Inc(LiveIdx);
        if IsNullCell then
          Block.Rows[RowIdx].Values[C] := TAxonValue.Null
        else
        begin
          Block.Rows[RowIdx].Values[C] := TAxonValue.FromBool(GetBit(BoolBits, PIdx));
          Inc(PIdx);
        end;
      end;
      Continue;
    end;

    PrevDelta := 0;
    LiveIdx := 0;
    for RowIdx := 0 to RowCount - 1 do
    begin
      if HasRowNulls and GetBit(RowNullMask, RowIdx) then
        Continue;
      IsNullCell := HasNulls and GetBit(ColNullMask, LiveIdx);
      Inc(LiveIdx);
      if IsNullCell then
        Block.Rows[RowIdx].Values[C] := TAxonValue.Null
      else
        Block.Rows[RowIdx].Values[C] := ReadColumnScalar(R, Kinds[C], ColFlags[C], PrevDelta);
    end;
  end;

  SetLength(Result.Schemas, 1);
  Result.Schemas[0] := Schema;
  SetLength(Result.DataBlocks, 1);
  Result.DataBlocks[0] := Block;
end;

end.
