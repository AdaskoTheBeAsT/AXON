program AxonBench;

{$IFDEF FPC}
  {$mode objfpc}{$H+}
  {$modeswitch advancedrecords}
{$ENDIF}
{$APPTYPE CONSOLE}

uses
  SysUtils,
  DateUtils,
  {$IFDEF MSWINDOWS}
  Windows,
  {$ENDIF}
  AxonTypes in '..\src\AxonTypes.pas',
  AxonParser in '..\src\AxonParser.pas',
  AxonSerializer in '..\src\AxonSerializer.pas',
  AxonBinary in '..\src\AxonBinary.pas';

function NowMicros: Double;
{$IFDEF MSWINDOWS}
var
  Freq, Cnt: Int64;
begin
  QueryPerformanceFrequency(Freq);
  QueryPerformanceCounter(Cnt);
  Result := (Double(Cnt) * 1000000.0) / Double(Freq);
end;
{$ELSE}
begin
  Result := Double(GetTickCount64) * 1000.0;
end;
{$ENDIF}

const
  ROW_COUNT = 1000;
  ITERS = 100;
  DEPTS: array[0..3] of string = ('Engineering', 'Product', 'Operations', 'Sales');

var
  Schema: TAxonSchema;
  Rows: TAxonRowArray;
  BaseDT: TDateTime;
  I, K: Integer;
  IdStr, V1Text, V2Text, TmpStr: string;
  BinData, TmpBin: TBytes;
  Parsed: TAxonParseResult;
  T0, Us: Double;
begin
  Schema.Name := 'Employee';
  Schema.Delimiter := '|';
  Schema.IsV2 := False;
  Schema.HasBaseDate := False;
  Schema.BaseDate := 0.0;
  Schema.DeclaredCount := ROW_COUNT;
  SetLength(Schema.Fields, 7);
  Schema.Fields[0] := TAxonFieldDef.Create('id', atInteger);
  Schema.Fields[1] := TAxonFieldDef.Create('name', atString);
  Schema.Fields[2] := TAxonFieldDef.Create('email', atString);
  Schema.Fields[3] := TAxonFieldDef.Create('department', atString);
  Schema.Fields[4] := TAxonFieldDef.Create('salary', atFloat);
  Schema.Fields[5] := TAxonFieldDef.Create('active', atBoolean);
  Schema.Fields[6] := TAxonFieldDef.Create('joined', atTimestamp);

  BaseDT := EncodeDateTime(2024, 1, 1, 9, 0, 0, 0);
  SetLength(Rows, ROW_COUNT);
  for I := 0 to ROW_COUNT - 1 do
  begin
    IdStr := IntToStr(I + 1);
    Rows[I] := TAxonRow.Create([
      TAxonValue.FromInt(1001 + I),
      TAxonValue.FromString('Employee ' + IdStr),
      TAxonValue.FromString('employee' + IdStr + '@company.example.com'),
      TAxonValue.FromString(DEPTS[I mod 4]),
      TAxonValue.FromFloat(85000.0 + (I mod 50) * 1250.5),
      TAxonValue.FromBool((I mod 5) <> 0),
      TAxonValue.FromTimestamp(IncHour(BaseDT, I))
    ]);
  end;

  V1Text := SerializeAxon(Schema, Rows);
  V2Text := SerializeAxonCompactLlm(Schema, Rows);
  BinData := SerializeAxonBinary(Schema, Rows, acNone);

  // Verify round-trip row counts
  Parsed := ParseAxon(V1Text);
  if Length(Parsed.DataBlocks[0].Rows) <> ROW_COUNT then Halt(1);
  Parsed := ParseAxon(V2Text);
  if Length(Parsed.DataBlocks[0].Rows) <> ROW_COUNT then Halt(2);
  Parsed := DeserializeAxonBinary(BinData);
  if Length(Parsed.DataBlocks[0].Rows) <> ROW_COUNT then Halt(3);

  WriteLn('=== Free Pascal AXON v2.0 Benchmark (1,000 Employees x 7 cols, ', ITERS, ' iters) ===');
  WriteLn('Payload Sizes:');
  WriteLn('  AXON v1 Text:       ', Length(V1Text), ' bytes');
  WriteLn('  AXON v2 CompactLlm: ', Length(V2Text), ' bytes');
  WriteLn('  AXON Binary v3:     ', Length(BinData), ' bytes');
  WriteLn('Throughput:');

  T0 := NowMicros;
  for K := 1 to ITERS do TmpStr := SerializeAxon(Schema, Rows);
  Us := (NowMicros - T0) / ITERS;
  WriteLn(Format('  AXON v1 Serialize:        %8.2f us  (%.1f MB/s)', [Us, Length(V1Text) / Us]));

  T0 := NowMicros;
  for K := 1 to ITERS do Parsed := ParseAxon(V1Text);
  Us := (NowMicros - T0) / ITERS;
  WriteLn(Format('  AXON v1 Parse:            %8.2f us  (%.1f MB/s)', [Us, Length(V1Text) / Us]));

  T0 := NowMicros;
  for K := 1 to ITERS do TmpStr := SerializeAxonCompactLlm(Schema, Rows);
  Us := (NowMicros - T0) / ITERS;
  WriteLn(Format('  AXON v2 CompactLlm Ser:   %8.2f us  (%.1f MB/s)', [Us, Length(V2Text) / Us]));

  T0 := NowMicros;
  for K := 1 to ITERS do Parsed := ParseAxon(V2Text);
  Us := (NowMicros - T0) / ITERS;
  WriteLn(Format('  AXON v2 CompactLlm Parse: %8.2f us  (%.1f MB/s)', [Us, Length(V2Text) / Us]));

  T0 := NowMicros;
  for K := 1 to ITERS do TmpBin := SerializeAxonBinary(Schema, Rows, acNone);
  Us := (NowMicros - T0) / ITERS;
  WriteLn(Format('  AXON Binary v3 Encode:    %8.2f us  (%.1f MB/s)', [Us, Length(BinData) / Us]));

  T0 := NowMicros;
  for K := 1 to ITERS do Parsed := DeserializeAxonBinary(BinData);
  Us := (NowMicros - T0) / ITERS;
  WriteLn(Format('  AXON Binary v3 Decode:    %8.2f us  (%.1f MB/s)', [Us, Length(BinData) / Us]));
end.
