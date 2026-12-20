program AxonExample;

{$IFDEF FPC}
  {$mode objfpc}{$H+}
  {$modeswitch advancedrecords}
{$ENDIF}
{$APPTYPE CONSOLE}

uses
  SysUtils,
  DateUtils,
  Math,
  AxonTypes in '..\src\AxonTypes.pas',
  AxonParser in '..\src\AxonParser.pas',
  AxonSerializer in '..\src\AxonSerializer.pas',
  AxonBinary in '..\src\AxonBinary.pas';

type
  EAxonTestFailure = class(Exception);

procedure PrintLine(const Msg: string);
begin
  WriteLn(Msg); // NOSONAR
end;

procedure AssertTrue(Cond: Boolean; const Msg: string);
begin
  if not Cond then
    raise EAxonTestFailure.Create('ASSERTION FAILED: ' + Msg);
end;

procedure TestLegacyFormat;
var
  Input: string;
  Res: TAxonParseResult;
  Block: TAxonDataBlock;
begin
  PrintLine('--- Test 1: Legacy @schema / @data ---');
  Input :=
    '@schema User' + #10 +
    'id:I' + #10 +
    'name:S' + #10 +
    'score:F' + #10 +
    'active:B' + #10 +
    'age:I?' + #10 +
    'created:T' + #10 +
    '@end' + #10 +
    #10 +
    '@data User[3]' + #10 +
    '1|Alice|98.5|1|28|2025-03-01T10:00:00Z' + #10 +
    '2|Bob|72.25|0|_|2025-03-01T11:30:00Z' + #10 +
    '3|Carol|85.0|1|35|2025-03-01T12:45:30.5Z' + #10 +
    '@end' + #10;

  Res := ParseAxon(Input);
  AssertTrue(Length(Res.Schemas) = 1, 'Expected 1 legacy schema');
  AssertTrue(Length(Res.DataBlocks) = 1, 'Expected 1 legacy data block');
  Block := Res.DataBlocks[0];
  AssertTrue(Length(Block.Rows) = 3, 'Expected 3 legacy rows');
  AssertTrue(Block.GetCell(0, 'id').IntVal = 1, 'Row 0 id');
  AssertTrue(Block.GetCell(0, 'name').StrVal = 'Alice', 'Row 0 name');
  AssertTrue(Abs(Block.GetCell(0, 'score').FloatVal - 98.5) < 1e-9, 'Row 0 score');
  AssertTrue(Block.GetCell(0, 'active').BoolVal = True, 'Row 0 active');
  AssertTrue(Block.GetCell(1, 'age').IsNull, 'Row 1 age should be null');
  AssertTrue(Block.GetCell(1, 'active').BoolVal = False, 'Row 1 active');
  AssertTrue(AxonDateTimeToUnixMillis(Block.GetCell(2, 'created').TimeVal) =
             AxonDateTimeToUnixMillis(EncodeDateTime(2025, 3, 1, 12, 45, 30, 500)),
             'Row 2 timestamp');
  PrintLine('PASS: Legacy parsed ' + IntToStr(Length(Block.Rows)) + ' rows.');
end;

procedure TestV1AndEscaping;
var
  Input: string;
  Encoded: string;
  Res1: TAxonParseResult;
  Res2: TAxonParseResult;
begin
  PrintLine('--- Test 2: AXON v1 + Custom Delimiter + Escaping ---');
  Input :=
    '`Product[3,;]{id:I,name:S,price:D,note:S?}' + #10 +
    '101;"Widget; A";19.99;"line1\nline2"' + #10 +
    '102;"Quote\"Slash\\";49.5;_' + #10 +
    '103;"_";0.75;"^"' + #10 +
    '~' + #10;

  Res1 := ParseAxon(Input);
  AssertTrue(Length(Res1.DataBlocks) = 1, 'Expected 1 v1 block');
  AssertTrue(Res1.Schemas[0].Delimiter = ';', 'Expected semicolon delimiter');
  AssertTrue(Res1.DataBlocks[0].GetCell(0, 'name').StrVal = 'Widget; A', 'Semicolon in string');
  AssertTrue(Res1.DataBlocks[0].GetCell(0, 'note').StrVal = 'line1' + #10 + 'line2', 'Escaped newline');
  AssertTrue(Res1.DataBlocks[0].GetCell(1, 'name').StrVal = 'Quote"Slash\', 'Escaped quote and backslash');
  AssertTrue(Res1.DataBlocks[0].GetCell(1, 'note').IsNull, 'Null note');
  AssertTrue(Res1.DataBlocks[0].GetCell(2, 'name').StrVal = '_', 'Quoted literal underscore');
  AssertTrue(Res1.DataBlocks[0].GetCell(2, 'note').StrVal = '^', 'Quoted literal caret');

  Encoded := SerializeAxon(Res1.Schemas[0], Res1.DataBlocks[0].Rows);
  Res2 := ParseAxon(Encoded);
  AssertTrue(Length(Res2.DataBlocks[0].Rows) = 3, 'v1 round-trip row count');
  AssertTrue(Res2.DataBlocks[0].GetCell(1, 'name').StrVal = 'Quote"Slash\', 'v1 round-trip escaping');
  AssertTrue(Res2.DataBlocks[0].GetCell(2, 'name').StrVal = '_', 'v1 round-trip literal underscore');
  PrintLine('PASS: v1 round-trip verified (' + IntToStr(Length(Encoded)) + ' chars).');
end;

procedure TestV2CompactLlm;
var
  Manual: string;
  V2Text: string;
  Res: TAxonParseResult;
  Parsed: TAxonParseResult;
  Schema: TAxonSchema;
  Rows: TAxonRowArray;
  BaseDT: TDateTime;
  RowDT: TDateTime;
  I: Integer;
  Dept: string;
begin
  PrintLine('--- Test 3: AXON v2.0 CompactLlm ---');
  Manual :=
    'Events[4,v2@250301]{id:I+,name:S,dept:S[Eng,Ops]?=0,active:B=1,ts:T+}' + #10 +
    '100,Alice,,1,08:00:00' + #10 +
    ',Bob,1,0,3600' + #10 +
    ',^,,,' + #10 +
    '5,Carol,_,0,12:30:00.250' + #10 +
    '~' + #10;

  Res := ParseAxon(Manual);
  AssertTrue(Res.Schemas[0].IsV2, 'Expected v2 schema');
  AssertTrue(Res.Schemas[0].HasBaseDate, 'Expected base date');
  AssertTrue(Res.DataBlocks[0].GetCell(0, 'id').IntVal = 100, 'Manual v2 row 0 id');
  AssertTrue(Res.DataBlocks[0].GetCell(0, 'dept').StrVal = 'Eng', 'Manual v2 row 0 default dict');
  AssertTrue(Res.DataBlocks[0].GetCell(1, 'id').IntVal = 101, 'Manual v2 row 1 delta id');
  AssertTrue(Res.DataBlocks[0].GetCell(1, 'dept').StrVal = 'Ops', 'Manual v2 row 1 dict');
  AssertTrue(Res.DataBlocks[0].GetCell(2, 'id').IntVal = 102, 'Manual v2 row 2 delta id');
  AssertTrue(Res.DataBlocks[0].GetCell(2, 'name').StrVal = 'Bob', 'Manual v2 row 2 repeat ^');
  AssertTrue(Res.DataBlocks[0].GetCell(2, 'active').BoolVal = True, 'Manual v2 row 2 default active');
  AssertTrue(Res.DataBlocks[0].GetCell(3, 'id').IntVal = 107, 'Manual v2 row 3 +5 delta id');
  AssertTrue(Res.DataBlocks[0].GetCell(3, 'dept').IsNull, 'Manual v2 row 3 explicit null');
  AssertTrue(AxonDateTimeToUnixMillis(Res.DataBlocks[0].GetCell(2, 'ts').TimeVal) =
             AxonDateTimeToUnixMillis(EncodeDateTime(2025, 3, 1, 10, 0, 0, 0)),
             'Manual v2 row 2 repeated T+ delta');
  AssertTrue(AxonDateTimeToUnixMillis(Res.DataBlocks[0].GetCell(3, 'ts').TimeVal) =
             AxonDateTimeToUnixMillis(EncodeDateTime(2025, 3, 1, 12, 30, 0, 250)),
             'Manual v2 row 3 HH:mm:ss.fff');

  // Auto-serialize dataset to CompactLlm and round-trip
  Schema.Name := 'Employee';
  Schema.Delimiter := ',';
  Schema.IsV2 := True;
  Schema.HasBaseDate := False;
  Schema.BaseDate := 0.0;
  Schema.DeclaredCount := 12;
  SetLength(Schema.Fields, 6);
  Schema.Fields[0] := TAxonFieldDef.Create('id', atInteger);
  Schema.Fields[1] := TAxonFieldDef.Create('name', atString);
  Schema.Fields[2] := TAxonFieldDef.Create('dept', atString);
  Schema.Fields[3] := TAxonFieldDef.Create('salary', atDecimal);
  Schema.Fields[4] := TAxonFieldDef.Create('active', atBoolean);
  Schema.Fields[5] := TAxonFieldDef.Create('hired', atTimestamp);

  BaseDT := EncodeDateTime(2025, 6, 1, 9, 0, 0, 0);
  SetLength(Rows, 12);
  for I := 0 to 11 do
  begin
    if (I mod 3) = 1 then
      Dept := 'Operations'
    else
      Dept := 'Engineering';
    RowDT := IncSecond(BaseDT, Int64(I) * 3600);
    Rows[I] := TAxonRow.Create([
      TAxonValue.FromInt(1000 + I),
      TAxonValue.FromString('Worker-' + IntToStr(I)),
      TAxonValue.FromString(Dept),
      TAxonValue.FromDecimal(0.75 + I * 100.5),
      TAxonValue.FromBool(I < 10),
      TAxonValue.FromTimestamp(RowDT)
    ]);
  end;

  V2Text := SerializeAxonCompactLlm(Schema, Rows);
  PrintLine(V2Text);
  AssertTrue(Pos(',v2@250601', V2Text) > 0, 'Expected v2@250601 header');
  AssertTrue(Pos('id:I+', V2Text) > 0, 'Expected id:I+ delta header');
  AssertTrue(Pos('hired:T+', V2Text) > 0, 'Expected hired:T+ delta header');
  AssertTrue(Pos('[Engineering,Operations]', V2Text) > 0, 'Expected dept inline dictionary');

  Parsed := ParseAxon(V2Text);
  AssertTrue(Length(Parsed.DataBlocks[0].Rows) = 12, 'v2 round-trip row count');
  for I := 0 to 11 do
  begin
    AssertTrue(Parsed.DataBlocks[0].GetCell(I, 'id').IntVal = 1000 + I, 'v2 id mismatch');
    AssertTrue(Parsed.DataBlocks[0].GetCell(I, 'name').StrVal = 'Worker-' + IntToStr(I), 'v2 name mismatch');
    if (I mod 3) = 1 then
      Dept := 'Operations'
    else
      Dept := 'Engineering';
    AssertTrue(Parsed.DataBlocks[0].GetCell(I, 'dept').StrVal = Dept, 'v2 dept mismatch');
    AssertTrue(Abs(Parsed.DataBlocks[0].GetCell(I, 'salary').FloatVal - (0.75 + I * 100.5)) < 1e-6, 'v2 salary mismatch');
    AssertTrue(Parsed.DataBlocks[0].GetCell(I, 'active').BoolVal = (I < 10), 'v2 active mismatch');
    AssertTrue(AxonDateTimeToUnixMillis(Parsed.DataBlocks[0].GetCell(I, 'hired').TimeVal) =
               AxonDateTimeToUnixMillis(IncSecond(BaseDT, Int64(I) * 3600)),
               'v2 hired timestamp mismatch');
  end;
  PrintLine('PASS: v2 CompactLlm auto-encoding & round-trip verified.');
end;

procedure TestBinaryV3;
var
  Schema: TAxonSchema;
  Rows: TAxonRowArray;
  Payload: TBytes;
  Res: TAxonParseResult;
  T0: TDateTime;
  T1: TDateTime;
  T2: TDateTime;
  CaughtCompressed: Boolean;
  FakeGzip: TBytes;
begin
  PrintLine('--- Test 4: Columnar Binary v3 Round-Trip ---');
  Schema.Name := 'Telemetry';
  Schema.Delimiter := '|';
  Schema.IsV2 := False;
  Schema.HasBaseDate := False;
  Schema.BaseDate := 0.0;
  Schema.DeclaredCount := 4;
  SetLength(Schema.Fields, 6);
  Schema.Fields[0] := TAxonFieldDef.Create('id', atInteger);
  Schema.Fields[1] := TAxonFieldDef.Create('host', atString, True);
  Schema.Fields[2] := TAxonFieldDef.Create('cpu', atFloat);
  Schema.Fields[3] := TAxonFieldDef.Create('cost', atDecimal, True);
  Schema.Fields[4] := TAxonFieldDef.Create('ok', atBoolean, True);
  Schema.Fields[5] := TAxonFieldDef.Create('ts', atTimestamp);

  T0 := EncodeDateTime(2025, 4, 15, 14, 30, 0, 0);
  T1 := EncodeDateTime(2025, 4, 15, 14, 30, 5, 250);
  T2 := EncodeDateTime(1969, 12, 31, 23, 59, 59, 500);

  SetLength(Rows, 4);
  Rows[0] := TAxonRow.Create([
    TAxonValue.FromInt(10),
    TAxonValue.FromString('srv-01'),
    TAxonValue.FromFloat(0.42),
    TAxonValue.FromDecimal(12.34),
    TAxonValue.FromBool(True),
    TAxonValue.FromTimestamp(T0)
  ]);
  Rows[1] := TAxonRow.Create([
    TAxonValue.FromInt(15),
    TAxonValue.Null,
    TAxonValue.FromFloat(0.88),
    TAxonValue.Null,
    TAxonValue.Null,
    TAxonValue.FromTimestamp(T1)
  ]);
  Rows[2] := TAxonRow.NullRow;
  Rows[3] := TAxonRow.Create([
    TAxonValue.FromInt(-42),
    TAxonValue.FromString('srv-03-prod'),
    TAxonValue.FromFloat(-3.14159),
    TAxonValue.FromDecimal(-99999.99),
    TAxonValue.FromBool(False),
    TAxonValue.FromTimestamp(T2)
  ]);

  Payload := SerializeAxonBinary(Schema, Rows, acNone);
  AssertTrue(Length(Payload) > 10, 'Binary payload length');
  AssertTrue(Payload[0] = $03, 'Expected Binary v3 version byte 0x03');
  AssertTrue((Payload[1] and $04) <> 0, 'Expected HAS_ROW_NULLS flag');

  Res := DeserializeAxonBinary(Payload);
  AssertTrue(Length(Res.DataBlocks) = 1, 'Decoded binary block count');
  AssertTrue(Length(Res.DataBlocks[0].Rows) = 4, 'Decoded binary row count');
  AssertTrue(Res.DataBlocks[0].Rows[2].IsNullRow, 'Row 2 must be null row');
  AssertTrue(Res.DataBlocks[0].GetCell(0, 'id').IntVal = 10, 'Row 0 id');
  AssertTrue(Res.DataBlocks[0].GetCell(0, 'host').StrVal = 'srv-01', 'Row 0 host');
  AssertTrue(Abs(Res.DataBlocks[0].GetCell(0, 'cost').FloatVal - 12.34) < 1e-6, 'Row 0 decimal');
  AssertTrue(Res.DataBlocks[0].GetCell(0, 'ok').BoolVal = True, 'Row 0 bool');
  AssertTrue(Res.DataBlocks[0].GetCell(1, 'host').IsNull, 'Row 1 null host');
  AssertTrue(Res.DataBlocks[0].GetCell(1, 'cost').IsNull, 'Row 1 null cost');
  AssertTrue(Res.DataBlocks[0].GetCell(1, 'ok').IsNull, 'Row 1 null bool');
  AssertTrue(AxonDateTimeToUnixMillis(Res.DataBlocks[0].GetCell(1, 'ts').TimeVal) =
             AxonDateTimeToUnixMillis(T1), 'Row 1 ms timestamp');
  AssertTrue(Res.DataBlocks[0].GetCell(3, 'id').IntVal = -42, 'Row 3 negative delta id');
  AssertTrue(Abs(Res.DataBlocks[0].GetCell(3, 'cost').FloatVal - (-99999.99)) < 1e-4, 'Row 3 negative decimal');
  AssertTrue(Res.DataBlocks[0].GetCell(3, 'ok').BoolVal = False, 'Row 3 bool false');
  AssertTrue(AxonDateTimeToUnixMillis(Res.DataBlocks[0].GetCell(3, 'ts').TimeVal) =
             AxonDateTimeToUnixMillis(T2), 'Row 3 pre-1970 timestamp');

  // Verify compressed stream raises clear EAxonParseError
  SetLength(FakeGzip, 4);
  FakeGzip[0] := $03;
  FakeGzip[1] := $01; // GZip flag
  FakeGzip[2] := 0;
  FakeGzip[3] := 0;
  CaughtCompressed := False;
  try
    DeserializeAxonBinary(FakeGzip);
  except
    on E: EAxonParseError do
      CaughtCompressed := True;
  end;
  AssertTrue(CaughtCompressed, 'Expected EAxonParseError for compressed binary stream');

  PrintLine('PASS: Binary v3 round-trip verified (' + IntToStr(Length(Payload)) + ' bytes).');
end;

begin
  try
    TestLegacyFormat;
    TestV1AndEscaping;
    TestV2CompactLlm;
    TestBinaryV3;
    PrintLine('');
    PrintLine('ALL AXON PASCAL SELF-TESTS PASSED!');
  except
    on E: EAxonTestFailure do
    begin
      PrintLine('ERROR: ' + E.ClassName + ': ' + E.Message);
      Halt(1);
    end;
    on E: EAxonParseError do
    begin
      PrintLine('ERROR: ' + E.ClassName + ': ' + E.Message);
      Halt(1);
    end;
  end;
end.
