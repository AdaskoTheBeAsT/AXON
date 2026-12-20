unit AxonSerializer;

{$IFDEF FPC}
  {$mode objfpc}{$H+}
  {$modeswitch advancedrecords}
{$ENDIF}

interface

uses
  SysUtils, Classes, DateUtils, Math, AxonTypes;

function SerializeAxon(const Schema: TAxonSchema; const Rows: TAxonRowArray): string;
function SerializeAxonCompactLlm(const Schema: TAxonSchema; const Rows: TAxonRowArray): string;

implementation

const
  V2MinRowsForDefaults = 3;
  V2MinRowsForDelta = 3;
  V2MinRowsForDictionary = 4;
  V2MaxDictionaryEntries = 16;
  V2MaxTimestampDeltaSecs: Int64 = 10000000;

type
  TV2DictEntry = record
    Val: string;
    Count: Integer;
  end;

  TV2DictEntryArray = array of TV2DictEntry;

  TV2ColumnPlan = record
    Field: TAxonFieldDef;
    IsDelta: Boolean;
    HasDefault: Boolean;
    DefaultIsNull: Boolean;
    DefaultRaw: string;
    DefaultDictIndex: Integer;
    DictValues: TAxonStringArray;
  end;

  TV2ColumnPlanArray = array of TV2ColumnPlan;

procedure WriteEscapedChars(var Buf: TAxonStringBuf; const S: string);
var
  I: Integer;
  C: Char;
begin
  for I := 1 to Length(S) do
  begin
    C := S[I];
    case C of
      '\': Buf.AppendStr('\\');
      '"': Buf.AppendStr('\"');
      #10: Buf.AppendStr('\n');
      #13: Buf.AppendStr('\r');
      #9:  Buf.AppendStr('\t');
    else
      Buf.AppendChar(C);
    end;
  end;
end;

procedure WriteCellString(var Buf: TAxonStringBuf; const S: string; Delim: Char; // NOSONAR
  IsFirstField, IsOnlyField, HasDefault: Boolean);
var
  NeedsQuote: Boolean;
  I: Integer;
  N: Integer;
  C: Char;
begin
  NeedsQuote := False;
  N := Length(S);
  if N = 0 then
  begin
    if HasDefault or IsOnlyField then
      NeedsQuote := True;
  end
  else if (S = '_') or (S = '^') then
    NeedsQuote := True
  else if IsFirstField and (S[1] = '~') then
    NeedsQuote := True
  else if AxonIsAsciiWhitespace(S[1]) or AxonIsAsciiWhitespace(S[N]) then
    NeedsQuote := True
  else
  begin
    for I := 1 to N do
    begin
      C := S[I];
      if (C = Delim) or (C = '"') or (C = '\') or (C = #10) or (C = #13) or (C = #9) then
      begin
        NeedsQuote := True;
        Break;
      end;
    end;
  end;

  if not NeedsQuote then
  begin
    Buf.AppendStr(S);
    Exit;
  end;

  Buf.AppendChar('"');
  WriteEscapedChars(Buf, S);
  Buf.AppendChar('"');
end;

function EscapeHeaderValue(const S: string): string;
var
  NeedsQuote: Boolean;
  I: Integer;
  N: Integer;
  C: Char;
  Buf: TAxonStringBuf;
begin
  N := Length(S);
  if (N = 0) or (S = '_') then
    NeedsQuote := True
  else
    NeedsQuote := AxonIsAsciiWhitespace(S[1]) or AxonIsAsciiWhitespace(S[N]);
  if not NeedsQuote then
  begin
    for I := 1 to N do
    begin
      C := S[I];
      if (C = ',') or (C = ']') or (C = '[') or (C = ')') or (C = '(') or
         (C = '}') or (C = '{') or (C = '=') or (C = '"') or (C = '\') or
         (C = #10) or (C = #13) or (C = #9) then
      begin
        NeedsQuote := True;
        Break;
      end;
    end;
  end;

  if not NeedsQuote then
  begin
    Result := S;
    Exit;
  end;

  Buf.Init(N + 4);
  Buf.AppendChar('"');
  WriteEscapedChars(Buf, S);
  Buf.AppendChar('"');
  Result := Buf.ToString;
end;

function TrimLeadingZeroNumeric(const S: string): string;
begin
  if (Length(S) >= 2) and (S[1] = '0') and (S[2] = '.') then
    Result := Copy(S, 2, Length(S) - 1)
  else if (Length(S) >= 3) and (S[1] = '-') and (S[2] = '0') and (S[3] = '.') then
    Result := '-' + Copy(S, 3, Length(S) - 2)
  else
    Result := S;
end;

function FormatValueScalar(const V: TAxonValue; TargetType: TAxonType): string; // NOSONAR
var
  DT: TDateTime;
begin
  case TargetType of
    atString:
      if V.Kind = avString then
        Result := V.StrVal
      else
        Result := V.AsString;
    atInteger:
      case V.Kind of
        avInteger: Result := IntToStr(V.IntVal);
        avFloat, avDecimal: Result := IntToStr(Round(V.FloatVal));
        avBoolean: if V.BoolVal then Result := '1' else Result := '0';
        avString: Result := V.StrVal;
      else
        Result := '0';
      end;
    atFloat:
      case V.Kind of
        avFloat, avDecimal: Result := AxonFormatFloatInvariant(V.FloatVal);
        avInteger: Result := IntToStr(V.IntVal);
        avString: Result := V.StrVal;
      else
        Result := '0';
      end;
    atDecimal:
      case V.Kind of
        avDecimal, avFloat: Result := AxonFormatDecimalInvariant(V.FloatVal);
        avInteger: Result := IntToStr(V.IntVal);
        avString: Result := V.StrVal;
      else
        Result := '0';
      end;
    atBoolean:
      case V.Kind of
        avBoolean: if V.BoolVal then Result := '1' else Result := '0';
        avInteger: if V.IntVal = 0 then Result := '0' else Result := '1';
        avString:
          if (V.StrVal = '1') or SameText(V.StrVal, 'true') then
            Result := '1'
          else
            Result := '0';
      else
        Result := '0';
      end;
    atTimestamp:
      case V.Kind of
        avTimestamp: Result := AxonFormatTimestampUtc(V.TimeVal);
        avString:
          if AxonTryParseTimestamp(V.StrVal, False, 0.0, DT) then
            Result := AxonFormatTimestampUtc(DT)
          else
            Result := V.StrVal;
      else
        Result := '';
      end;
  else
    Result := V.AsString;
  end;
end;

function CoerceValueInt64(const V: TAxonValue): Int64;
begin
  case V.Kind of
    avInteger: Result := V.IntVal;
    avFloat, avDecimal: Result := Round(V.FloatVal);
    avBoolean: if V.BoolVal then Result := 1 else Result := 0;
    avString:
      if not AxonTryParseSignedInt64(V.StrVal, Result) then
        raise EAxonParseError.Create('Cannot convert string "' + V.StrVal + '" to integer');
  else
    Result := 0;
  end;
end;

function CoerceValueTimestamp(const V: TAxonValue): TDateTime;
begin
  case V.Kind of
    avTimestamp: Result := V.TimeVal;
    avString:
      if not AxonTryParseTimestamp(V.StrVal, False, 0.0, Result) then
        raise EAxonParseError.Create('Cannot convert string "' + V.StrVal + '" to timestamp');
  else
    raise EAxonParseError.Create('Cannot convert value to timestamp');
  end;
end;

function FormatRelativeDate(DT, BaseDate: TDateTime; ForcePlus: Boolean): string;
var
  DiffMs: Int64;
  DiffSec: Int64;
  Days: Int64;
  RemSec: Int64;
begin
  DiffMs := AxonDateTimeToUnixMillis(DT) - AxonDateTimeToUnixMillis(BaseDate);
  DiffSec := DiffMs div 1000;
  Days := DiffSec div 86400;
  RemSec := DiffSec mod 86400;
  if RemSec < 0 then
  begin
    Inc(RemSec, 86400);
    Dec(Days);
  end;
  if (RemSec = 0) and (not ForcePlus) then
    Result := IntToStr(Days)
  else
    Result := IntToStr(Days) + '+' + IntToStr(RemSec);
end;

function IsWholeSecondTimestamp(DT: TDateTime): Boolean;
begin
  Result := (AxonDateTimeToUnixMillis(DT) mod 1000) = 0;
end;

function FindInEntries(const Entries: TV2DictEntryArray; Count: Integer; const Key: string): Integer;
var
  I: Integer;
begin
  for I := 0 to Count - 1 do
  begin
    if Entries[I].Val = Key then
    begin
      Result := I;
      Exit;
    end;
  end;
  Result := -1;
end;

function FindInStringArray(const Arr: TAxonStringArray; const Key: string): Integer;
var
  I: Integer;
begin
  for I := 0 to High(Arr) do
  begin
    if Arr[I] = Key then
    begin
      Result := I;
      Exit;
    end;
  end;
  Result := -1;
end;

procedure SortDictEntriesDesc(var Entries: TV2DictEntryArray; Count: Integer);
var
  I: Integer;
  J: Integer;
  Key: TV2DictEntry;
begin
  for I := 1 to Count - 1 do
  begin
    Key := Entries[I];
    J := I - 1;
    while (J >= 0) and
          ((Entries[J].Count < Key.Count) or
           ((Entries[J].Count = Key.Count) and (Entries[J].Val > Key.Val))) do
    begin
      Entries[J + 1] := Entries[J];
      Dec(J);
    end;
    Entries[J + 1] := Key;
  end;
end;

procedure WriteV2Header(var Buf: TAxonStringBuf; const Name: string; RowCount: Integer; // NOSONAR
  Delim: Char; BaseDate: TDateTime; HasBaseDate: Boolean; const Plans: TV2ColumnPlanArray);
var
  I: Integer;
  J: Integer;
  Y: Word;
  Mo: Word;
  D: Word;
begin
  Buf.AppendChar('`');
  Buf.AppendStr(Name);
  Buf.AppendChar('[');
  Buf.AppendStr(IntToStr(RowCount));
  Buf.AppendChar(Delim);
  Buf.AppendStr('v2');
  if HasBaseDate then
  begin
    DecodeDate(BaseDate, Y, Mo, D);
    Buf.AppendChar('@');
    Buf.AppendStr(Format('%.2d%.2d%.2d', [Y mod 100, Mo, D]));
  end;
  Buf.AppendStr('](');
  for I := 0 to High(Plans) do
  begin
    if I > 0 then
      Buf.AppendChar(',');
    Buf.AppendStr(Plans[I].Field.Name);
    if Plans[I].Field.FieldType <> atString then
    begin
      Buf.AppendChar(':');
      Buf.AppendChar(AxonTypeToCode(Plans[I].Field.FieldType));
      if Plans[I].IsDelta then
        Buf.AppendChar('+');
    end;
    if Plans[I].Field.IsNullable then
      Buf.AppendChar('?');
    if Length(Plans[I].DictValues) > 0 then
    begin
      Buf.AppendChar('[');
      for J := 0 to High(Plans[I].DictValues) do
      begin
        if J > 0 then
          Buf.AppendChar(',');
        Buf.AppendStr(EscapeHeaderValue(Plans[I].DictValues[J]));
      end;
      Buf.AppendChar(']');
    end;
    if Plans[I].HasDefault then
    begin
      Buf.AppendChar('=');
      if Plans[I].DefaultIsNull then
        Buf.AppendChar('_')
      else
        Buf.AppendStr(EscapeHeaderValue(Plans[I].DefaultRaw));
    end;
  end;
  Buf.AppendStr(')' + #10);
end;

function SerializeAxon(const Schema: TAxonSchema; const Rows: TAxonRowArray): string; // NOSONAR
var
  Delim: Char;
  Buf: TAxonStringBuf;
  I: Integer;
  R: Integer;
  C: Integer;
  ColCount: Integer;
  CellVal: TAxonValue;
  S: string;
begin
  if Schema.Name = '' then
    raise EAxonParseError.Create('Schema name must not be empty');

  Delim := Schema.Delimiter;
  if Delim = #0 then
    Delim := '|';

  ColCount := Length(Schema.Fields);
  Buf.Init(64 + Length(Rows) * Max(1, ColCount) * 12);

  Buf.AppendChar('`');
  Buf.AppendStr(Schema.Name);
  Buf.AppendChar('[');
  Buf.AppendStr(IntToStr(Length(Rows)));
  if Delim <> '|' then
    Buf.AppendChar(Delim);
  Buf.AppendStr('](');
  for I := 0 to ColCount - 1 do
  begin
    if I > 0 then
      Buf.AppendChar(',');
    Buf.AppendStr(Schema.Fields[I].Name);
    Buf.AppendChar(':');
    Buf.AppendChar(AxonTypeToCode(Schema.Fields[I].FieldType));
    if Schema.Fields[I].IsNullable then
      Buf.AppendChar('?');
  end;
  Buf.AppendStr(')' + #10);

  for R := 0 to High(Rows) do
  begin
    for C := 0 to ColCount - 1 do
    begin
      if C > 0 then
        Buf.AppendChar(Delim);
      if Rows[R].IsNullRow or (C > High(Rows[R].Values)) then
        CellVal := TAxonValue.Null
      else
        CellVal := Rows[R].Values[C];

      if CellVal.IsNull then
      begin
        Buf.AppendChar('_');
        Continue;
      end;

      S := FormatValueScalar(CellVal, Schema.Fields[C].FieldType);
      if Schema.Fields[C].FieldType = atString then
        WriteCellString(Buf, S, Delim, C = 0, ColCount = 1, False)
      else
        Buf.AppendStr(S);
    end;
    Buf.AppendChar(#10);
  end;

  Buf.AppendStr('~' + #10);
  Result := Buf.ToString;
end;

function SerializeAxonCompactLlm(const Schema: TAxonSchema; const Rows: TAxonRowArray): string; // NOSONAR
var
  Delim: Char;
  RowCount: Integer;
  ColCount: Integer;
  TotalCells: Integer;
  R: Integer;
  C: Integer;
  Idx: Integer;
  LastNonEmpty: Integer;
  EmitCount: Integer;
  CellText: array of string;
  CellNull: array of Boolean;
  CellInt: array of Int64;
  CellTime: array of TDateTime;
  CellTimeValid: array of Boolean;
  BaseDate: TDateTime;
  HasBaseDate: Boolean;
  Plans: TV2ColumnPlanArray;
  PrevInt: array of Int64;
  HasPrevInt: array of Boolean;
  PrevTs: array of TDateTime;
  HasPrevTs: array of Boolean;
  PrevTsDelta: array of Int64;
  HasPrevTsDelta: array of Boolean;
  RowCells: array of string;
  Buf: TAxonStringBuf;
  CellBuf: TAxonStringBuf;
  CellVal: TAxonValue;
  Y: Word;
  Mo: Word;
  D: Word;
  DayDT: TDateTime;
  Encoded: string;
  Logical: string;
  Wire: string;
  DictIdx: Integer;
  DeltaVal: Int64;
  DeltaSec: Int64;

  function SameAsPrev(ARow, ACol: Integer; AIsNull: Boolean; const ARaw: string): Boolean;
  var
    PIdx: Integer;
  begin
    PIdx := (ARow - 1) * ColCount + ACol;
    if CellNull[PIdx] <> AIsNull then
    begin
      Result := False;
      Exit;
    end;
    if AIsNull then
      Result := True
    else
      Result := CellText[PIdx] = ARaw;
  end;

  procedure EvalIntDelta(var Plan: TV2ColumnPlan; ACol: Integer);
  var
    AR: Integer;
    AIdx: Integer;
    NonNull: Integer;
    RawChars: Int64;
    DeltaChars: Int64;
    Cur: Int64;
    Prev: Int64;
    Diff: Int64;
    HasPrev: Boolean;
  begin
    RawChars := 0;
    DeltaChars := 0;
    HasPrev := False;
    Prev := 0;
    NonNull := 0;
    for AR := 0 to RowCount - 1 do
    begin
      AIdx := AR * ColCount + ACol;
      if CellNull[AIdx] then
      begin
        Inc(RawChars);
        Inc(DeltaChars);
        Continue;
      end;
      Cur := CellInt[AIdx];
      Inc(RawChars, Length(CellText[AIdx]));
      Inc(NonNull);
      if HasPrev then
      begin
        if ((Cur > 0) and (Prev < 0) and (Cur > High(Int64) + Prev)) or
           ((Cur < 0) and (Prev > 0) and (Cur < Low(Int64) + Prev)) then
          Exit;
        Diff := Cur - Prev;
        Prev := Cur;
        if Diff <> 1 then
          Inc(DeltaChars, Length(IntToStr(Diff)));
      end
      else
      begin
        Inc(DeltaChars, Length(CellText[AIdx]));
        Prev := Cur;
        HasPrev := True;
      end;
    end;
    if (NonNull >= V2MinRowsForDelta) and (DeltaChars + 2 < RawChars) then
      Plan.IsDelta := True;
  end;

  procedure EvalTsDelta(var Plan: TV2ColumnPlan; ACol: Integer); // NOSONAR
  var
    AR: Integer;
    AIdx: Integer;
    DeltaHits: Integer;
    BaseChars: Int64;
    DeltaChars: Int64;
    DSec: Int64;
    PrevDSec: Int64;
    HasPrev: Boolean;
    HasPrevD: Boolean;
    Repeated: Boolean;
    PrevDT: TDateTime;
    CurDT: TDateTime;
    Rel: string;
  begin
    BaseChars := 0;
    DeltaChars := 0;
    HasPrev := False;
    HasPrevD := False;
    PrevDT := 0.0;
    PrevDSec := 0;
    DeltaHits := 0;

    for AR := 0 to RowCount - 1 do // NOSONAR
    begin
      AIdx := AR * ColCount + ACol;
      if CellNull[AIdx] then
      begin
        Inc(BaseChars);
        Inc(DeltaChars);
        Continue;
      end;
      if (not CellTimeValid[AIdx]) or (not IsWholeSecondTimestamp(CellTime[AIdx])) then
        Exit;
      CurDT := CellTime[AIdx];
      Rel := FormatRelativeDate(CurDT, BaseDate, False);
      Inc(BaseChars, Length(Rel));
      if not HasPrev then
      begin
        Inc(DeltaChars, Length(Rel));
        PrevDT := CurDT;
        HasPrev := True;
        Continue;
      end;
      DSec := (AxonDateTimeToUnixMillis(CurDT) - AxonDateTimeToUnixMillis(PrevDT)) div 1000;
      PrevDT := CurDT;
      if (DSec > -V2MaxTimestampDeltaSecs) and (DSec < V2MaxTimestampDeltaSecs) then
      begin
        Repeated := HasPrevD and (DSec = PrevDSec) and (ColCount > 1);
        PrevDSec := DSec;
        HasPrevD := True;
        Inc(DeltaHits);
        if not Repeated then
          Inc(DeltaChars, Length(IntToStr(DSec)));
      end
      else
      begin
        HasPrevD := False;
        Inc(DeltaChars, Length(Rel) + 2);
      end;
    end;

    if (DeltaHits >= V2MinRowsForDelta - 1) and (DeltaChars + 3 < BaseChars) then
      Plan.IsDelta := True;
  end;

  procedure EvalStringDict(var Plan: TV2ColumnPlan; ACol: Integer); // NOSONAR
  var
    Entries: TV2DictEntryArray;
    EntryCount: Integer;
    AR: Integer;
    AIdx: Integer;
    PosE: Integer;
    NullCount: Integer;
    I: Integer;
    RawChars: Int64;
    HeaderCost: Int64;
    DictCellCost: Int64;
    BestPlainSaved: Int64;
    PlainNet: Int64;
    DictNet: Int64;
    IdxLen: Int64;
    DefNull: Boolean;
    DefZero: Boolean;
    ValStr: string;
  begin
    SetLength(Entries, V2MaxDictionaryEntries);
    EntryCount := 0;
    NullCount := 0;
    RawChars := 0;

    for AR := 0 to RowCount - 1 do
    begin
      AIdx := AR * ColCount + ACol;
      if CellNull[AIdx] then
      begin
        Inc(NullCount);
        Continue;
      end;
      ValStr := CellText[AIdx];
      Inc(RawChars, Length(ValStr));
      PosE := FindInEntries(Entries, EntryCount, ValStr);
      if PosE >= 0 then
        Inc(Entries[PosE].Count)
      else
      begin
        if EntryCount >= V2MaxDictionaryEntries then
          Exit;
        Entries[EntryCount].Val := ValStr;
        Entries[EntryCount].Count := 1;
        Inc(EntryCount);
      end;
    end;

    if EntryCount < 2 then
      Exit;

    SortDictEntriesDesc(Entries, EntryCount);

    HeaderCost := 2;
    DictCellCost := 0;
    for I := 0 to EntryCount - 1 do
    begin
      if I > 0 then
        Inc(HeaderCost);
      Inc(HeaderCost, Length(EscapeHeaderValue(Entries[I].Val)));
      if I < 10 then
        IdxLen := 1
      else
        IdxLen := 2;
      Inc(DictCellCost, Int64(Entries[I].Count) * IdxLen);
    end;

    DefNull := (NullCount >= V2MinRowsForDefaults) and (NullCount * 2 >= RowCount);
    DefZero := (not DefNull) and (Entries[0].Count >= V2MinRowsForDefaults) and (Entries[0].Count * 2 >= RowCount);
    if DefZero then
    begin
      Dec(DictCellCost, Entries[0].Count);
      Inc(HeaderCost, 2);
    end
    else if DefNull then
      Inc(HeaderCost, 2);

    BestPlainSaved := 0;
    if Entries[0].Count * 2 >= RowCount then
    begin
      BestPlainSaved := Int64(Entries[0].Count) * Int64(Length(Entries[0].Val)) -
                        Int64(Length(EscapeHeaderValue(Entries[0].Val))) - 1;
      if BestPlainSaved < 0 then
        BestPlainSaved := 0;
    end;
    PlainNet := RawChars - BestPlainSaved;
    DictNet := HeaderCost + DictCellCost;
    if DefNull then
      Dec(DictNet, NullCount);

    if DictNet + 4 < PlainNet then
    begin
      SetLength(Plan.DictValues, EntryCount);
      for I := 0 to EntryCount - 1 do
        Plan.DictValues[I] := Entries[I].Val;
      if DefNull then
      begin
        Plan.HasDefault := True;
        Plan.DefaultIsNull := True;
      end
      else if DefZero then
      begin
        Plan.HasDefault := True;
        Plan.DefaultIsNull := False;
        Plan.DefaultRaw := '0';
        Plan.DefaultDictIndex := 0;
      end;
    end;
  end;

  procedure EvalColumnDefault(var Plan: TV2ColumnPlan; ACol: Integer); // NOSONAR
  var
    Entries: TV2DictEntryArray;
    EntryCount: Integer;
    EntryCap: Integer;
    AR: Integer;
    AIdx: Integer;
    PosE: Integer;
    NullCount: Integer;
    BestCount: Integer;
    I: Integer;
    BestIsNull: Boolean;
    IsTsBase: Boolean;
    KeyStr: string;
    BestVal: string;
    CellLen: Int64;
    HeaderLen: Int64;
  begin
    EntryCap := 16;
    SetLength(Entries, EntryCap);
    EntryCount := 0;
    NullCount := 0;
    IsTsBase := (Plan.Field.FieldType = atTimestamp) and HasBaseDate;

    for AR := 0 to RowCount - 1 do
    begin
      AIdx := AR * ColCount + ACol;
      if CellNull[AIdx] then
      begin
        Inc(NullCount);
        Continue;
      end;
      KeyStr := CellText[AIdx];
      if IsTsBase and CellTimeValid[AIdx] and IsWholeSecondTimestamp(CellTime[AIdx]) then
        KeyStr := FormatRelativeDate(CellTime[AIdx], BaseDate, False)
      else if (Plan.Field.FieldType = atFloat) or (Plan.Field.FieldType = atDecimal) then
        KeyStr := TrimLeadingZeroNumeric(KeyStr);

      PosE := FindInEntries(Entries, EntryCount, KeyStr);
      if PosE >= 0 then
        Inc(Entries[PosE].Count)
      else
      begin
        if EntryCount >= EntryCap then
        begin
          EntryCap := EntryCap * 2;
          SetLength(Entries, EntryCap);
        end;
        Entries[EntryCount].Val := KeyStr;
        Entries[EntryCount].Count := 1;
        Inc(EntryCount);
      end;
    end;

    BestIsNull := NullCount > 0;
    BestCount := NullCount;
    BestVal := '';
    for I := 0 to EntryCount - 1 do
    begin
      if (Entries[I].Count > BestCount) or
         ((Entries[I].Count = BestCount) and (not BestIsNull) and (Entries[I].Val < BestVal)) then
      begin
        BestCount := Entries[I].Count;
        BestVal := Entries[I].Val;
        BestIsNull := False;
      end;
    end;

    if (BestCount * 2 < RowCount) or (BestCount < V2MinRowsForDefaults) or
       ((not BestIsNull) and (BestVal = '')) then
      Exit;

    if BestIsNull then
    begin
      CellLen := 1;
      HeaderLen := 2;
    end
    else
    begin
      CellLen := Length(BestVal);
      HeaderLen := 1 + Length(EscapeHeaderValue(BestVal));
    end;

    if Int64(BestCount) * CellLen > HeaderLen then
    begin
      Plan.HasDefault := True;
      Plan.DefaultIsNull := BestIsNull;
      Plan.DefaultRaw := BestVal;
    end;
  end;

begin
  if Schema.Name = '' then
    raise EAxonParseError.Create('Schema name must not be empty');

  Delim := Schema.Delimiter;
  if Delim = #0 then
    Delim := ',';

  RowCount := Length(Rows);
  ColCount := Length(Schema.Fields);

  SetLength(Plans, ColCount);
  for C := 0 to ColCount - 1 do
  begin
    Plans[C].Field := Schema.Fields[C];
    Plans[C].IsDelta := False;
    Plans[C].HasDefault := False;
    Plans[C].DefaultIsNull := False;
    Plans[C].DefaultRaw := '';
    Plans[C].DefaultDictIndex := -1;
    SetLength(Plans[C].DictValues, 0);
  end;

  if (RowCount = 0) or (ColCount = 0) then
  begin
    Buf.Init(128);
    WriteV2Header(Buf, Schema.Name, RowCount, Delim, 0.0, False, Plans);
    Buf.AppendStr('~' + #10);
    Result := Buf.ToString;
    Exit;
  end;

  TotalCells := RowCount * ColCount;
  SetLength(CellText, TotalCells);
  SetLength(CellNull, TotalCells);
  SetLength(CellInt, TotalCells);
  SetLength(CellTime, TotalCells);
  SetLength(CellTimeValid, TotalCells);

  for R := 0 to RowCount - 1 do
  begin
    for C := 0 to ColCount - 1 do
    begin
      Idx := R * ColCount + C;
      CellText[Idx] := '';
      CellNull[Idx] := False;
      CellInt[Idx] := 0;
      CellTime[Idx] := 0.0;
      CellTimeValid[Idx] := False;

      if Rows[R].IsNullRow or (C > High(Rows[R].Values)) then
        CellVal := TAxonValue.Null
      else
        CellVal := Rows[R].Values[C];

      if CellVal.IsNull then
      begin
        CellNull[Idx] := True;
        Continue;
      end;

      case Schema.Fields[C].FieldType of
        atInteger:
          begin
            CellInt[Idx] := CoerceValueInt64(CellVal);
            CellText[Idx] := IntToStr(CellInt[Idx]);
          end;
        atTimestamp:
          begin
            CellTime[Idx] := CoerceValueTimestamp(CellVal);
            CellTimeValid[Idx] := True;
            CellText[Idx] := AxonFormatTimestampUtc(CellTime[Idx]);
          end;
      else
        CellText[Idx] := FormatValueScalar(CellVal, Schema.Fields[C].FieldType);
      end;
    end;
  end;

  // Detect multi-column baseDate (@yyMMdd)
  BaseDate := 0.0;
  HasBaseDate := False;
  for C := 0 to ColCount - 1 do
  begin
    if Schema.Fields[C].FieldType <> atTimestamp then
      Continue;
    for R := 0 to RowCount - 1 do
    begin
      Idx := R * ColCount + C;
      if CellNull[Idx] or (not CellTimeValid[Idx]) then
        Continue;
      if IsWholeSecondTimestamp(CellTime[Idx]) then
      begin
        DecodeDate(CellTime[Idx], Y, Mo, D);
        if (Y >= 2000) and (Y <= 2099) then
        begin
          DayDT := EncodeDate(Y, Mo, D);
          if (not HasBaseDate) or (DayDT < BaseDate) then
          begin
            BaseDate := DayDT;
            HasBaseDate := True;
          end;
        end;
      end;
    end;
  end;

  // Analyze column plans
  for C := 0 to ColCount - 1 do
  begin
    if (Schema.Fields[C].FieldType = atTimestamp) and HasBaseDate and (RowCount >= V2MinRowsForDelta) then
      EvalTsDelta(Plans[C], C);
    if (Schema.Fields[C].FieldType = atInteger) and (RowCount >= V2MinRowsForDelta) then
      EvalIntDelta(Plans[C], C);
    if (Schema.Fields[C].FieldType = atString) and (RowCount >= V2MinRowsForDictionary) then
      EvalStringDict(Plans[C], C);
    if (not Plans[C].IsDelta) and (Length(Plans[C].DictValues) = 0) and (RowCount >= V2MinRowsForDefaults) then
      EvalColumnDefault(Plans[C], C);
  end;

  Buf.Init(64 + RowCount * ColCount * 8);
  WriteV2Header(Buf, Schema.Name, RowCount, Delim, BaseDate, HasBaseDate, Plans);

  SetLength(PrevInt, ColCount);
  SetLength(HasPrevInt, ColCount);
  SetLength(PrevTs, ColCount);
  SetLength(HasPrevTs, ColCount);
  SetLength(PrevTsDelta, ColCount);
  SetLength(HasPrevTsDelta, ColCount);
  SetLength(RowCells, ColCount);
  for C := 0 to ColCount - 1 do
  begin
    PrevInt[C] := 0;
    HasPrevInt[C] := False;
    PrevTs[C] := 0.0;
    HasPrevTs[C] := False;
    PrevTsDelta[C] := 0;
    HasPrevTsDelta[C] := False;
  end;

  CellBuf.Init(64);
  for R := 0 to RowCount - 1 do
  begin
    LastNonEmpty := -1;
    for C := 0 to ColCount - 1 do
    begin
      Idx := R * ColCount + C;
      Encoded := '';

      if Plans[C].IsDelta and (Plans[C].Field.FieldType = atInteger) then
      begin
        if CellNull[Idx] then
          Encoded := '_'
        else if not HasPrevInt[C] then
        begin
          PrevInt[C] := CellInt[Idx];
          HasPrevInt[C] := True;
          Encoded := IntToStr(CellInt[Idx]);
        end
        else
        begin
          DeltaVal := CellInt[Idx] - PrevInt[C];
          PrevInt[C] := CellInt[Idx];
          if (DeltaVal <> 1) or (ColCount = 1) then
            Encoded := IntToStr(DeltaVal);
        end;
      end
      else if Plans[C].IsDelta and (Plans[C].Field.FieldType = atTimestamp) then
      begin
        if CellNull[Idx] then
          Encoded := '_'
        else if (not CellTimeValid[Idx]) or (not IsWholeSecondTimestamp(CellTime[Idx])) then
        begin
          if CellTimeValid[Idx] then
          begin
            PrevTs[C] := CellTime[Idx];
            HasPrevTs[C] := True;
          end;
          HasPrevTsDelta[C] := False;
          Encoded := CellText[Idx];
        end
        else if not HasPrevTs[C] then
        begin
          PrevTs[C] := CellTime[Idx];
          HasPrevTs[C] := True;
          HasPrevTsDelta[C] := False;
          Encoded := FormatRelativeDate(CellTime[Idx], BaseDate, False);
        end
        else
        begin
          DeltaSec := (AxonDateTimeToUnixMillis(CellTime[Idx]) - AxonDateTimeToUnixMillis(PrevTs[C])) div 1000;
          PrevTs[C] := CellTime[Idx];
          if (DeltaSec > -V2MaxTimestampDeltaSecs) and (DeltaSec < V2MaxTimestampDeltaSecs) then
          begin
            if HasPrevTsDelta[C] and (DeltaSec = PrevTsDelta[C]) and (ColCount > 1) then
              Encoded := ''
            else
            begin
              PrevTsDelta[C] := DeltaSec;
              HasPrevTsDelta[C] := True;
              Encoded := IntToStr(DeltaSec);
            end;
          end
          else
          begin
            HasPrevTsDelta[C] := False;
            Encoded := FormatRelativeDate(CellTime[Idx], BaseDate, True);
          end;
        end;
      end
      else if Length(Plans[C].DictValues) > 0 then
      begin
        if CellNull[Idx] then
        begin
          if not (Plans[C].HasDefault and Plans[C].DefaultIsNull) then
            Encoded := '_';
        end
        else
        begin
          DictIdx := FindInStringArray(Plans[C].DictValues, CellText[Idx]);
          if Plans[C].HasDefault and (Plans[C].DefaultDictIndex = DictIdx) then
            Encoded := ''
          else if (R > 0) and (DictIdx >= 10) and SameAsPrev(R, C, False, CellText[Idx]) then
            Encoded := '^'
          else
            Encoded := IntToStr(DictIdx);
        end;
      end
      else
      begin
        if CellNull[Idx] then
        begin
          if not (Plans[C].HasDefault and Plans[C].DefaultIsNull) then
            Encoded := '_';
        end
        else
        begin
          Logical := CellText[Idx];
          if (Plans[C].Field.FieldType = atTimestamp) and HasBaseDate and
             CellTimeValid[Idx] and IsWholeSecondTimestamp(CellTime[Idx]) then
            Logical := FormatRelativeDate(CellTime[Idx], BaseDate, False)
          else if (Plans[C].Field.FieldType = atFloat) or (Plans[C].Field.FieldType = atDecimal) then
            Logical := TrimLeadingZeroNumeric(CellText[Idx]);

          if Plans[C].HasDefault and (not Plans[C].DefaultIsNull) and (Logical = Plans[C].DefaultRaw) then
            Encoded := ''
          else
          begin
            if Plans[C].Field.FieldType = atString then
            begin
              CellBuf.Clear;
              WriteCellString(CellBuf, Logical, Delim, C = 0, ColCount = 1, Plans[C].HasDefault);
              Wire := CellBuf.ToString;
            end
            else
              Wire := Logical;

            if (R > 0) and (Length(Wire) > 1) and SameAsPrev(R, C, False, CellText[Idx]) then
              Encoded := '^'
            else
              Encoded := Wire;
          end;
        end;
      end;

      RowCells[C] := Encoded;
      if Length(Encoded) > 0 then
        LastNonEmpty := C;
    end;

    EmitCount := LastNonEmpty + 1;
    if EmitCount = 0 then
    begin
      if ColCount >= 2 then
        Buf.AppendChar(Delim)
      else if Plans[0].HasDefault then
      begin
        if Plans[0].DefaultIsNull then
          Buf.AppendChar('_')
        else
          WriteCellString(Buf, Plans[0].DefaultRaw, Delim, True, True, True);
      end
      else
        Buf.AppendStr('""');
      Buf.AppendChar(#10);
      Continue;
    end;

    for C := 0 to EmitCount - 1 do
    begin
      if C > 0 then
        Buf.AppendChar(Delim);
      Buf.AppendStr(RowCells[C]);
    end;
    Buf.AppendChar(#10);
  end;

  Buf.AppendStr('~' + #10);
  Result := Buf.ToString;
end;

end.
