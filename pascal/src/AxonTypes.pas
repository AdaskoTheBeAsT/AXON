unit AxonTypes;

{$IFDEF FPC}
  {$mode objfpc}{$H+}
  {$modeswitch advancedrecords}
{$ENDIF}

interface

uses
  SysUtils, Classes, DateUtils, Math;

const
  AxonUnixDateDelta: Double = 25569.0;
  AxonMSecsPerDay: Int64 = 86400000;
  AxonDotnetUnixEpochTicks: Int64 = 621355968000000000;
  AxonDotnetUnixEpochSeconds: Int64 = 62135596800;
  AxonTicksPerSecond: Int64 = 10000000;
  AxonTicksPerMilli: Int64 = 10000;

type
  EAxonParseError = class(Exception);

  TAxonType = (
    atString,
    atInteger,
    atFloat,
    atDecimal,
    atBoolean,
    atTimestamp
  );

  TAxonValueKind = (
    avNull,
    avString,
    avInteger,
    avFloat,
    avDecimal,
    avBoolean,
    avTimestamp
  );

  TAxonStringArray = array of string;

  TAxonValue = record
    Kind: TAxonValueKind;
    StrVal: string;
    IntVal: Int64;
    FloatVal: Double;
    BoolVal: Boolean;
    TimeVal: TDateTime;
    class function Null: TAxonValue; static;
    class function FromString(const V: string): TAxonValue; static;
    class function FromInt(V: Int64): TAxonValue; static;
    class function FromFloat(V: Double): TAxonValue; static;
    class function FromDecimal(V: Double): TAxonValue; static;
    class function FromBool(V: Boolean): TAxonValue; static;
    class function FromTimestamp(V: TDateTime): TAxonValue; static;
    function IsNull: Boolean;
    function AsString: string;
  end;

  TAxonValueArray = array of TAxonValue;

  TAxonFieldDef = record
    Name: string;
    FieldType: TAxonType;
    IsNullable: Boolean;
    IsDelta: Boolean;
    HasDefault: Boolean;
    DefaultValue: string;
    DefaultIsNull: Boolean;
    Dictionary: TAxonStringArray;
    class function Create(const AName: string; AType: TAxonType;
      ANullable: Boolean = False): TAxonFieldDef; static;
  end;

  TAxonFieldDefArray = array of TAxonFieldDef;

  TAxonSchema = record
    Name: string;
    Fields: TAxonFieldDefArray;
    Delimiter: Char;
    IsV2: Boolean;
    BaseDate: TDateTime;
    HasBaseDate: Boolean;
    DeclaredCount: Integer;
    function FindField(const AName: string): Integer;
  end;

  TAxonSchemaArray = array of TAxonSchema;

  TAxonRow = record
    Values: TAxonValueArray;
    IsNullRow: Boolean;
    class function Create(const AValues: array of TAxonValue): TAxonRow; static;
    class function NullRow: TAxonRow; static;
  end;

  TAxonRowArray = array of TAxonRow;

  TAxonDataBlock = record
    SchemaName: string;
    Schema: TAxonSchema;
    Count: Integer;
    Rows: TAxonRowArray;
    function GetCell(RowIdx: Integer; const FieldName: string): TAxonValue;
  end;

  TAxonDataBlockArray = array of TAxonDataBlock;

  TAxonParseResult = record
    Schemas: TAxonSchemaArray;
    DataBlocks: TAxonDataBlockArray;
  end;

  TAxonStringBuf = record
    Data: string;
    Len: Integer;
    procedure Init(InitialCap: Integer = 128);
    procedure Clear;
    procedure AppendChar(C: Char);
    procedure AppendStr(const S: string);
    function ToString: string;
  end;

function AxonInvariantFormatSettings: TFormatSettings;
function AxonTypeToCode(T: TAxonType): Char;
function AxonCodeToType(C: Char; out T: TAxonType): Boolean;
function AxonIsAsciiWhitespace(C: Char): Boolean;
function AxonTrimAscii(const S: string): string;
function AxonUnescapeChar(C: Char): Char;
function AxonUnescapeString(const S: string): string;
function AxonUnescapeQuotedString(const S: string): string;
function AxonDateTimeToUnixMillis(DT: TDateTime): Int64;
function AxonUnixMillisToDateTime(Ms: Int64): TDateTime;
function AxonFormatTimestampUtc(DT: TDateTime): string;
function AxonTryParseBaseDate(const S: string; out BaseDate: TDateTime): Boolean;
function AxonTryParseTimestamp(const S: string; HasBaseDate: Boolean;
  BaseDate: TDateTime; out DT: TDateTime): Boolean;
function AxonFormatFloatInvariant(V: Double): string;
function AxonFormatDecimalInvariant(V: Double): string;
function AxonTryParseFloatInvariant(const S: string; out V: Double): Boolean;
function AxonTryParseSignedInt64(const S: string; out V: Int64): Boolean;

implementation

{ TAxonValue }

class function TAxonValue.Null: TAxonValue;
begin
  Result.Kind := avNull;
  Result.StrVal := '';
  Result.IntVal := 0;
  Result.FloatVal := 0.0;
  Result.BoolVal := False;
  Result.TimeVal := 0.0;
end;

class function TAxonValue.FromString(const V: string): TAxonValue;
begin
  Result := TAxonValue.Null;
  Result.Kind := avString;
  Result.StrVal := V;
end;

class function TAxonValue.FromInt(V: Int64): TAxonValue;
begin
  Result := TAxonValue.Null;
  Result.Kind := avInteger;
  Result.IntVal := V;
end;

class function TAxonValue.FromFloat(V: Double): TAxonValue;
begin
  Result := TAxonValue.Null;
  Result.Kind := avFloat;
  Result.FloatVal := V;
end;

class function TAxonValue.FromDecimal(V: Double): TAxonValue;
begin
  Result := TAxonValue.Null;
  Result.Kind := avDecimal;
  Result.FloatVal := V;
end;

class function TAxonValue.FromBool(V: Boolean): TAxonValue;
begin
  Result := TAxonValue.Null;
  Result.Kind := avBoolean;
  Result.BoolVal := V;
end;

class function TAxonValue.FromTimestamp(V: TDateTime): TAxonValue;
begin
  Result := TAxonValue.Null;
  Result.Kind := avTimestamp;
  Result.TimeVal := V;
end;

function TAxonValue.IsNull: Boolean;
begin
  Result := Kind = avNull;
end;

function TAxonValue.AsString: string;
begin
  case Kind of
    avNull:
      Result := '_';
    avString:
      Result := StrVal;
    avInteger:
      Result := IntToStr(IntVal);
    avFloat:
      Result := AxonFormatFloatInvariant(FloatVal);
    avDecimal:
      Result := AxonFormatDecimalInvariant(FloatVal);
    avBoolean:
      if BoolVal then
        Result := '1'
      else
        Result := '0';
    avTimestamp:
      Result := AxonFormatTimestampUtc(TimeVal);
  else
    Result := '';
  end;
end;

{ TAxonFieldDef }

class function TAxonFieldDef.Create(const AName: string; AType: TAxonType;
  ANullable: Boolean): TAxonFieldDef;
begin
  Result.Name := AName;
  Result.FieldType := AType;
  Result.IsNullable := ANullable;
  Result.IsDelta := False;
  Result.HasDefault := False;
  Result.DefaultValue := '';
  Result.DefaultIsNull := False;
  SetLength(Result.Dictionary, 0);
end;

{ TAxonSchema }

function TAxonSchema.FindField(const AName: string): Integer;
var
  I: Integer;
begin
  for I := 0 to High(Fields) do
  begin
    if Fields[I].Name = AName then
    begin
      Result := I;
      Exit;
    end;
  end;
  Result := -1;
end;

{ TAxonRow }

class function TAxonRow.Create(const AValues: array of TAxonValue): TAxonRow;
var
  I: Integer;
begin
  Result.IsNullRow := False;
  SetLength(Result.Values, Length(AValues));
  for I := 0 to High(AValues) do
    Result.Values[I] := AValues[I];
end;

class function TAxonRow.NullRow: TAxonRow;
begin
  Result.IsNullRow := True;
  SetLength(Result.Values, 0);
end;

{ TAxonDataBlock }

function TAxonDataBlock.GetCell(RowIdx: Integer; const FieldName: string): TAxonValue;
var
  ColIdx: Integer;
begin
  if (RowIdx < 0) or (RowIdx > High(Rows)) or Rows[RowIdx].IsNullRow then
  begin
    Result := TAxonValue.Null;
    Exit;
  end;
  ColIdx := Schema.FindField(FieldName);
  if (ColIdx < 0) or (ColIdx > High(Rows[RowIdx].Values)) then
  begin
    Result := TAxonValue.Null;
    Exit;
  end;
  Result := Rows[RowIdx].Values[ColIdx];
end;

{ TAxonStringBuf }

procedure TAxonStringBuf.Init(InitialCap: Integer);
begin
  if InitialCap < 32 then
    InitialCap := 32;
  SetLength(Data, InitialCap);
  Len := 0;
end;

procedure TAxonStringBuf.Clear;
begin
  Len := 0;
end;

procedure TAxonStringBuf.AppendChar(C: Char);
var
  NewCap: Integer;
begin
  if Len >= Length(Data) then
  begin
    NewCap := Length(Data) * 2;
    if NewCap < 64 then
      NewCap := 64;
    SetLength(Data, NewCap);
  end;
  Inc(Len);
  Data[Len] := C;
end;

procedure TAxonStringBuf.AppendStr(const S: string);
var
  SLen: Integer;
  NewLen: Integer;
  NewCap: Integer;
begin
  SLen := Length(S);
  if SLen = 0 then
    Exit;
  NewLen := Len + SLen;
  if NewLen > Length(Data) then
  begin
    NewCap := Length(Data) * 2;
    if NewCap < NewLen then
      NewCap := NewLen + 64;
    SetLength(Data, NewCap);
  end;
  UniqueString(Data);
  Move(S[1], Data[Len + 1], SLen * SizeOf(Char));
  Len := NewLen;
end;

function TAxonStringBuf.ToString: string;
begin
  if Len <= 0 then
    Result := ''
  else
    Result := Copy(Data, 1, Len);
end;

{ Utility functions }

function AxonInvariantFormatSettings: TFormatSettings;
begin
  {$IFDEF FPC}
  Result := DefaultFormatSettings;
  {$ELSE}
  Result := TFormatSettings.Invariant;
  {$ENDIF}
  Result.DecimalSeparator := '.';
  Result.ThousandSeparator := #0;
end;

function AxonTypeToCode(T: TAxonType): Char;
begin
  case T of
    atString:    Result := 'S';
    atInteger:   Result := 'I';
    atFloat:     Result := 'F';
    atDecimal:   Result := 'D';
    atBoolean:   Result := 'B';
    atTimestamp: Result := 'T';
  else
    Result := 'S';
  end;
end;

function AxonCodeToType(C: Char; out T: TAxonType): Boolean;
begin
  Result := True;
  case C of
    'S', 's': T := atString;
    'I', 'i': T := atInteger;
    'F', 'f': T := atFloat;
    'D', 'd': T := atDecimal;
    'B', 'b': T := atBoolean;
    'T', 't': T := atTimestamp;
  else
    T := atString;
    Result := False;
  end;
end;

function AxonIsAsciiWhitespace(C: Char): Boolean;
begin
  Result := (C = ' ') or (C = #9) or (C = #10) or (C = #13);
end;

function AxonTrimAscii(const S: string): string;
var
  StartIdx: Integer;
  EndIdx: Integer;
begin
  StartIdx := 1;
  EndIdx := Length(S);
  while (StartIdx <= EndIdx) and AxonIsAsciiWhitespace(S[StartIdx]) do
    Inc(StartIdx);
  while (EndIdx >= StartIdx) and AxonIsAsciiWhitespace(S[EndIdx]) do
    Dec(EndIdx);
  if StartIdx > EndIdx then
    Result := ''
  else
    Result := Copy(S, StartIdx, EndIdx - StartIdx + 1);
end;

function AxonUnescapeChar(C: Char): Char;
begin
  case C of
    'n': Result := #10;
    'r': Result := #13;
    't': Result := #9;
    '"': Result := '"';
    '\': Result := '\';
  else
    Result := C;
  end;
end;

function AxonUnescapeString(const S: string): string;
var
  I: Integer;
  N: Integer;
  Buf: TAxonStringBuf;
begin
  if Pos('\', S) = 0 then
  begin
    Result := S;
    Exit;
  end;
  N := Length(S);
  Buf.Init(N);
  I := 1;
  while I <= N do
  begin
    if (S[I] = '\') and (I < N) then
    begin
      Inc(I);
      Buf.AppendChar(AxonUnescapeChar(S[I]));
    end
    else
      Buf.AppendChar(S[I]);
    Inc(I);
  end;
  Result := Buf.ToString;
end;

function AxonUnescapeQuotedString(const S: string): string;
var
  I: Integer;
  N: Integer;
  Buf: TAxonStringBuf;
begin
  N := Length(S);
  Buf.Init(N);
  I := 1;
  while I <= N do
  begin
    if (S[I] = '\') and (I < N) then
    begin
      Inc(I);
      Buf.AppendChar(AxonUnescapeChar(S[I]));
    end
    else if (S[I] = '"') and (I < N) and (S[I + 1] = '"') then
    begin
      Buf.AppendChar('"');
      Inc(I);
    end
    else
      Buf.AppendChar(S[I]);
    Inc(I);
  end;
  Result := Buf.ToString;
end;

function AxonDateTimeToUnixMillis(DT: TDateTime): Int64;
begin
  Result := Round((DT - AxonUnixDateDelta) * AxonMSecsPerDay);
end;

function AxonUnixMillisToDateTime(Ms: Int64): TDateTime;
var
  Days: Int64;
  RemMs: Int64;
begin
  Days := Ms div AxonMSecsPerDay;
  RemMs := Ms mod AxonMSecsPerDay;
  if RemMs < 0 then
  begin
    Inc(RemMs, AxonMSecsPerDay);
    Dec(Days);
  end;
  Result := (AxonUnixDateDelta + Days) + (RemMs / AxonMSecsPerDay);
end;

function AxonFormatTimestampUtc(DT: TDateTime): string;
var
  Y: Word;
  Mo: Word;
  D: Word;
  H: Word;
  Mi: Word;
  S: Word;
  Ms: Word;
  Frac: string;
begin
  DecodeDateTime(DT, Y, Mo, D, H, Mi, S, Ms);
  Result := Format('%.4d-%.2d-%.2dT%.2d:%.2d:%.2d', [Y, Mo, D, H, Mi, S]);
  if Ms = 0 then
    Result := Result + 'Z'
  else
  begin
    Frac := Format('%.3d', [Ms]);
    while (Length(Frac) > 1) and (Frac[Length(Frac)] = '0') do
      Delete(Frac, Length(Frac), 1);
    Result := Result + '.' + Frac + 'Z';
  end;
end;

function TryParse2Digits(const S: string; Offset: Integer; out Val: Integer): Boolean;
var
  C0: Char;
  C1: Char;
begin
  if (Offset < 1) or (Offset + 1 > Length(S)) then
  begin
    Val := 0;
    Result := False;
    Exit;
  end;
  C0 := S[Offset];
  C1 := S[Offset + 1];
  if (C0 < '0') or (C0 > '9') or (C1 < '0') or (C1 > '9') then
  begin
    Val := 0;
    Result := False;
    Exit;
  end;
  Val := (Ord(C0) - Ord('0')) * 10 + (Ord(C1) - Ord('0'));
  Result := True;
end;

function TryParse4Digits(const S: string; Offset: Integer; out Val: Integer): Boolean;
var
  Hi2: Integer;
  Lo2: Integer;
begin
  if TryParse2Digits(S, Offset, Hi2) and TryParse2Digits(S, Offset + 2, Lo2) then
  begin
    Val := Hi2 * 100 + Lo2;
    Result := True;
  end
  else
  begin
    Val := 0;
    Result := False;
  end;
end;

function AxonTryParseBaseDate(const S: string; out BaseDate: TDateTime): Boolean;
var
  Year: Integer;
  Month: Integer;
  Day: Integer;
begin
  BaseDate := 0.0;
  Result := False;
  if Length(S) = 6 then
  begin
    if not (TryParse2Digits(S, 1, Year) and TryParse2Digits(S, 3, Month) and TryParse2Digits(S, 5, Day)) then
      Exit;
    Year := 2000 + Year;
  end
  else if Length(S) = 8 then
  begin
    if not (TryParse4Digits(S, 1, Year) and TryParse2Digits(S, 5, Month) and TryParse2Digits(S, 7, Day)) then
      Exit;
  end
  else
    Exit;

  if (Year < 1) or (Year > 9999) or (Month < 1) or (Month > 12) then
    Exit;
  if (Day < 1) or (Day > DaysInAMonth(Word(Year), Word(Month))) then
    Exit;

  BaseDate := EncodeDate(Word(Year), Word(Month), Word(Day));
  Result := True;
end;

function TryParseCompactTimeOfDay(const S: string; BaseDate: TDateTime; out DT: TDateTime): Boolean; // NOSONAR
var
  H: Integer;
  Mi: Integer;
  Sec: Integer;
  PosIdx: Integer;
  N: Integer;
  Ms: Integer;
  Scale: Integer;
  Digits: Integer;
  Y: Word;
  Mo: Word;
  D: Word;
begin
  DT := 0.0;
  Result := False;
  N := Length(S);
  if (N < 8) or (S[3] <> ':') or (S[6] <> ':') then
    Exit;
  if not (TryParse2Digits(S, 1, H) and TryParse2Digits(S, 4, Mi) and TryParse2Digits(S, 7, Sec)) then
    Exit;
  if (H >= 24) or (Mi >= 60) or (Sec >= 60) then
    Exit;

  PosIdx := 9;
  Ms := 0;
  if (PosIdx <= N) and (S[PosIdx] = '.') then
  begin
    Inc(PosIdx);
    Scale := 100;
    Digits := 0;
    while (PosIdx <= N) and (S[PosIdx] >= '0') and (S[PosIdx] <= '9') do
    begin
      if Scale > 0 then
      begin
        Ms := Ms + (Ord(S[PosIdx]) - Ord('0')) * Scale;
        Scale := Scale div 10;
      end;
      Inc(PosIdx);
      Inc(Digits);
    end;
    if Digits = 0 then
      Exit;
  end;

  if (PosIdx <= N) and ((S[PosIdx] = 'Z') or (S[PosIdx] = 'z')) then
    Inc(PosIdx);
  if PosIdx <= N then
    Exit;

  DecodeDate(BaseDate, Y, Mo, D);
  DT := EncodeDateTime(Y, Mo, D, Word(H), Word(Mi), Word(Sec), Word(Ms));
  Result := True;
end;

function TryParseIso8601(const S: string; out DT: TDateTime): Boolean; // NOSONAR
var
  N: Integer;
  Year: Integer;
  Month: Integer;
  Day: Integer;
  H: Integer;
  Mi: Integer;
  Sec: Integer;
  Ms: Integer;
  PosIdx: Integer;
  Scale: Integer;
  Digits: Integer;
  TzSign: Integer;
  TzH: Integer;
  TzM: Integer;
  OffsetMins: Integer;
begin
  DT := 0.0;
  Result := False;
  N := Length(S);
  if N < 19 then
    Exit;
  if (S[5] <> '-') or (S[8] <> '-') or
     ((S[11] <> 'T') and (S[11] <> 't') and (S[11] <> ' ')) or
     (S[14] <> ':') or (S[17] <> ':') then
    Exit;

  if not (TryParse4Digits(S, 1, Year) and TryParse2Digits(S, 6, Month) and
          TryParse2Digits(S, 9, Day) and TryParse2Digits(S, 12, H) and
          TryParse2Digits(S, 15, Mi) and TryParse2Digits(S, 18, Sec)) then
    Exit;

  if (Year < 1) or (Year > 9999) or (Month < 1) or (Month > 12) then
    Exit;
  if (Day < 1) or (Day > DaysInAMonth(Word(Year), Word(Month))) then
    Exit;
  if (H >= 24) or (Mi >= 60) or (Sec >= 60) then
    Exit;

  PosIdx := 20;
  Ms := 0;
  if (PosIdx <= N) and (S[PosIdx] = '.') then
  begin
    Inc(PosIdx);
    Scale := 100;
    Digits := 0;
    while (PosIdx <= N) and (S[PosIdx] >= '0') and (S[PosIdx] <= '9') do
    begin
      if Scale > 0 then
      begin
        Ms := Ms + (Ord(S[PosIdx]) - Ord('0')) * Scale;
        Scale := Scale div 10;
      end;
      Inc(PosIdx);
      Inc(Digits);
    end;
    if Digits = 0 then
      Exit;
  end;

  OffsetMins := 0;
  if PosIdx <= N then
  begin
    if (S[PosIdx] = 'Z') or (S[PosIdx] = 'z') then
      Inc(PosIdx)
    else if (S[PosIdx] = '+') or (S[PosIdx] = '-') then
    begin
      if S[PosIdx] = '+' then
        TzSign := 1
      else
        TzSign := -1;
      Inc(PosIdx);
      if not TryParse2Digits(S, PosIdx, TzH) then
        Exit;
      Inc(PosIdx, 2);
      if (PosIdx <= N) and (S[PosIdx] = ':') then
        Inc(PosIdx);
      if not TryParse2Digits(S, PosIdx, TzM) then
        Exit;
      if (TzH >= 24) or (TzM >= 60) then
        Exit;
      Inc(PosIdx, 2);
      OffsetMins := TzSign * (TzH * 60 + TzM);
    end
    else
      Exit;
  end;

  if PosIdx <= N then
    Exit;

  DT := EncodeDateTime(Word(Year), Word(Month), Word(Day), Word(H), Word(Mi), Word(Sec), Word(Ms));
  if OffsetMins <> 0 then
    DT := IncMinute(DT, -OffsetMins);
  Result := True;
end;

function AxonTryParseTimestamp(const S: string; HasBaseDate: Boolean; // NOSONAR
  BaseDate: TDateTime; out DT: TDateTime): Boolean;
var
  PlusIdx: Integer;
  DaysInt: Integer;
  Y: Integer;
  Mo: Integer;
  D: Integer;
  H: Integer;
  Mi: Integer;
  Sec: Integer;
  SecPart: Int64;
  CompactDT: TDateTime;
begin
  DT := 0.0;
  Result := False;
  if Length(S) = 0 then
    Exit;

  if HasBaseDate then
  begin
    // HH:mm:ss[.fff][Z]
    if (Length(S) >= 8) and (S[3] = ':') and (S[6] = ':') and
       TryParseCompactTimeOfDay(S, BaseDate, DT) then
    begin
      Result := True;
      Exit;
    end;

    // days+secs (e.g. "0+3600", "2+45000")
    PlusIdx := Pos('+', S);
    if (PlusIdx > 1) and
       TryStrToInt(Copy(S, 1, PlusIdx - 1), DaysInt) and
       AxonTryParseSignedInt64(Copy(S, PlusIdx + 1, Length(S) - PlusIdx), SecPart) then
    begin
      DT := IncSecond(IncDay(BaseDate, DaysInt), SecPart);
      Result := True;
      Exit;
    end;

    // 12-digit compact yyMMddHHmmss (check before TryStrToInt for years 2000-2002)
    if (Length(S) = 12) and
       TryParse2Digits(S, 1, Y) and TryParse2Digits(S, 3, Mo) and
       TryParse2Digits(S, 5, D) and TryParse2Digits(S, 7, H) and
       TryParse2Digits(S, 9, Mi) and TryParse2Digits(S, 11, Sec) and
       (Mo >= 1) and (Mo <= 12) and (H < 24) and (Mi < 60) and (Sec < 60) and
       (D >= 1) and (D <= DaysInAMonth(Word(2000 + Y), Word(Mo))) then
    begin
      DT := EncodeDateTime(Word(2000 + Y), Word(Mo), Word(D), Word(H), Word(Mi), Word(Sec), 0);
      Result := True;
      Exit;
    end;

    // Plain integer days offset (or 6-digit yyMMdd date)
    if TryStrToInt(S, DaysInt) then
    begin
      if (Length(S) = 6) and (S[1] <> '-') and (S[1] <> '+') and AxonTryParseBaseDate(S, CompactDT) then
      begin
        DT := CompactDT;
        Result := True;
        Exit;
      end;
      DT := IncDay(BaseDate, DaysInt);
      Result := True;
      Exit;
    end;
  end;

  Result := TryParseIso8601(S, DT);
end;

function AxonFormatFloatInvariant(V: Double): string;
var
  FS: TFormatSettings;
begin
  FS := AxonInvariantFormatSettings;
  Result := FloatToStr(V, FS);
end;

function AxonFormatDecimalInvariant(V: Double): string; // NOSONAR
var
  FS: TFormatSettings;
begin
  FS := AxonInvariantFormatSettings;
  if IsNan(V) or IsInfinite(V) then
  begin
    Result := FloatToStr(V, FS);
    Exit;
  end;
  Result := FloatToStr(V, FS);
  if ((Pos('E', Result) > 0) or (Pos('e', Result) > 0)) and (Abs(V) < 1e15) then
  begin
    Result := FloatToStrF(V, ffFixed, 18, 10, FS);
    if Pos('.', Result) > 0 then
    begin
      while (Length(Result) > 1) and (Result[Length(Result)] = '0') do
        Delete(Result, Length(Result), 1);
      if (Length(Result) > 0) and (Result[Length(Result)] = '.') then
        Delete(Result, Length(Result), 1);
    end;
  end;
end;

function AxonTryParseFloatInvariant(const S: string; out V: Double): Boolean;
var
  FS: TFormatSettings;
  Work: string;
begin
  FS := AxonInvariantFormatSettings;
  Work := S;
  // Support compact v2 leading-dot forms like ".25" and "-.25"
  if (Length(Work) >= 2) and (Work[1] = '.') then
    Work := '0' + Work
  else if (Length(Work) >= 3) and (Work[1] = '-') and (Work[2] = '.') then
    Work := '-0' + Copy(Work, 2, Length(Work) - 1)
  else if (Length(Work) >= 3) and (Work[1] = '+') and (Work[2] = '.') then
    Work := '+0' + Copy(Work, 2, Length(Work) - 1);
  Result := TryStrToFloat(Work, V, FS);
end;

function AxonTryParseSignedInt64(const S: string; out V: Int64): Boolean;
begin
  if (Length(S) > 1) and (S[1] = '+') then
    Result := TryStrToInt64(Copy(S, 2, Length(S) - 1), V)
  else
    Result := TryStrToInt64(S, V);
end;

end.
