unit AxonParser;

{$IFDEF FPC}
  {$mode objfpc}{$H+}
  {$modeswitch advancedrecords}
{$ENDIF}

interface

uses
  SysUtils, Classes, DateUtils, Math, AxonTypes;

function ParseAxon(const Input: string): TAxonParseResult;

implementation

const
  ErrInHeaderSuffix = '" in header: ';
  SchemaDirective = '@schema';
  ErrInFieldSuffix = '" in field "';

type
  TRawCell = record
    Text: string;
    Quoted: Boolean;
  end;

  TRawCellArray = array of TRawCell;

  TV2DecodeState = record
    Schema: TAxonSchema;
    PrevValues: array of string;
    PrevIsNull: array of Boolean;
    PrevInts: array of Int64;
    HasPrevInt: array of Boolean;
    PrevTs: array of TDateTime;
    HasPrevTs: array of Boolean;
    PrevTsDelta: array of Int64;
    HasPrevTsDelta: array of Boolean;
    RowIndex: Integer;
  end;

function ReadNextLine(const Input: string; var PosIdx: Integer): string;
var
  N: Integer;
  StartIdx: Integer;
begin
  N := Length(Input);
  StartIdx := PosIdx;
  while PosIdx <= N do
  begin
    if Input[PosIdx] = #10 then
    begin
      Result := Copy(Input, StartIdx, PosIdx - StartIdx);
      Inc(PosIdx);
      Exit;
    end;
    if Input[PosIdx] = #13 then
    begin
      Result := Copy(Input, StartIdx, PosIdx - StartIdx);
      Inc(PosIdx);
      if (PosIdx <= N) and (Input[PosIdx] = #10) then
        Inc(PosIdx);
      Exit;
    end;
    Inc(PosIdx);
  end;
  Result := Copy(Input, StartIdx, N - StartIdx + 1);
end;

function HasDirectivePrefix(const S, Prefix: string): Boolean;
var
  PLen: Integer;
begin
  PLen := Length(Prefix);
  if (Length(S) < PLen) or (Copy(S, 1, PLen) <> Prefix) then
  begin
    Result := False;
    Exit;
  end;
  Result := (Length(S) = PLen) or AxonIsAsciiWhitespace(S[PLen + 1]);
end;

function IsDelimiterChar(C: Char): Boolean;
begin
  Result := (C = ',') or (C = '|') or (C = #9) or (C = ';');
end;

function EndsWithV2Token(const S: string): Boolean;
var
  N: Integer;
  Prev: Char;
begin
  N := Length(S);
  if N < 2 then
  begin
    Result := False;
    Exit;
  end;
  if ((S[N - 1] <> 'v') and (S[N - 1] <> 'V')) or (S[N] <> '2') then
  begin
    Result := False;
    Exit;
  end;
  if N = 2 then
  begin
    Result := True;
    Exit;
  end;
  Prev := S[N - 2];
  Result := IsDelimiterChar(Prev) or ((N >= 4) and (S[N - 3] = '\') and (Prev = 't'));
end;

function LooksLikeBareCompactHeader(const Line: string): Boolean;
var
  BStart: Integer;
  BEnd: Integer;
  I: Integer;
  N: Integer;
  After: string;
begin
  Result := False;
  BStart := Pos('[', Line);
  if BStart <= 1 then
    Exit;
  N := Length(Line);
  BEnd := 0;
  for I := BStart + 1 to N do
  begin
    if Line[I] = ']' then
    begin
      BEnd := I;
      Break;
    end;
  end;
  if BEnd = 0 then
    Exit;
  After := AxonTrimAscii(Copy(Line, BEnd + 1, N - BEnd));
  if Length(After) < 2 then
    Exit;
  Result := ((After[1] = '(') and (After[Length(After)] = ')')) or
            ((After[1] = '{') and (After[Length(After)] = '}'));
end;

function FindMatchingHeaderClose(const S: string; OpenIdx: Integer; CloseChar: Char): Integer; // NOSONAR
var
  InQuotes: Boolean;
  BracketDepth: Integer;
  I: Integer;
  N: Integer;
  C: Char;
begin
  InQuotes := False;
  BracketDepth := 0;
  I := OpenIdx + 1;
  N := Length(S);
  while I <= N do // NOSONAR
  begin
    C := S[I];
    if InQuotes then
    begin
      if C = '\' then
      begin
        Inc(I, 2);
        Continue;
      end;
      if C = '"' then
        InQuotes := False;
      Inc(I);
      Continue;
    end;
    if C = '"' then
      InQuotes := True
    else if C = '[' then
      Inc(BracketDepth)
    else if (C = ']') and (BracketDepth > 0) then
      Dec(BracketDepth)
    else if (C = CloseChar) and (BracketDepth = 0) then
    begin
      Result := I;
      Exit;
    end;
    Inc(I);
  end;
  Result := 0;
end;

procedure ParseHeaderToken(const Tok: string; out Val: string; out IsNull: Boolean);
var
  N: Integer;
begin
  N := Length(Tok);
  if (N >= 2) and (Tok[1] = '"') and (Tok[N] = '"') then
  begin
    Val := AxonUnescapeString(Copy(Tok, 2, N - 2));
    IsNull := False;
    Exit;
  end;
  if Tok = '_' then
  begin
    Val := '';
    IsNull := True;
    Exit;
  end;
  Val := AxonUnescapeString(Tok);
  IsNull := False;
end;

function ParseHeaderDictionary(const Inner: string): TAxonStringArray; // NOSONAR
var
  N: Integer;
  StartIdx: Integer;
  I: Integer;
  BracketDepth: Integer;
  Count: Integer;
  InQuotes: Boolean;
  IsNull: Boolean;
  C: Char;
  Tok: string;
  Val: string;
begin
  SetLength(Result, 0);
  Count := 0;
  N := Length(Inner);
  if N = 0 then
    Exit;
  StartIdx := 1;
  InQuotes := False;
  BracketDepth := 0;
  I := 1;

  while I <= N + 1 do // NOSONAR
  begin
    if I <= N then
    begin
      C := Inner[I];
      if InQuotes then
      begin
        if C = '\' then
        begin
          Inc(I, 2);
          Continue;
        end;
        if C = '"' then
          InQuotes := False;
        Inc(I);
        Continue;
      end;
      if C = '"' then
      begin
        InQuotes := True;
        Inc(I);
        Continue;
      end;
      if C = '[' then
      begin
        Inc(BracketDepth);
        Inc(I);
        Continue;
      end;
      if (C = ']') and (BracketDepth > 0) then
      begin
        Dec(BracketDepth);
        Inc(I);
        Continue;
      end;
      if (C <> ',') or (BracketDepth <> 0) then
      begin
        Inc(I);
        Continue;
      end;
    end;

    Tok := AxonTrimAscii(Copy(Inner, StartIdx, I - StartIdx));
    ParseHeaderToken(Tok, Val, IsNull);
    SetLength(Result, Count + 1);
    Result[Count] := Val;
    Inc(Count);
    StartIdx := I + 1;
    Inc(I);
  end;
end;

function ParseFieldDef(const Fd: string; Ultra, IsV2: Boolean): TAxonFieldDef; // NOSONAR
var
  N: Integer;
  Idx: Integer;
  CloseIdx: Integer;
  NameStr: string;
  RawDef: string;
  DefVal: string;
  ParsedType: TAxonType;
  DefIsNull: Boolean;
begin
  N := Length(Fd);
  Idx := 1;
  while (Idx <= N) and (Fd[Idx] <> ':') and (Fd[Idx] <> '?') and
        (Fd[Idx] <> '[') and (Fd[Idx] <> '=') do
    Inc(Idx);

  NameStr := AxonTrimAscii(Copy(Fd, 1, Idx - 1));
  if NameStr = '' then
    raise EAxonParseError.Create('Invalid field definition: ' + Fd);

  Result := TAxonFieldDef.Create(NameStr, atString, False);
  if Ultra and (not IsV2) and (Idx > N) then
    Result.IsNullable := True;

  if (Idx <= N) and (Fd[Idx] = ':') then
  begin
    Inc(Idx);
    while (Idx <= N) and AxonIsAsciiWhitespace(Fd[Idx]) do
      Inc(Idx);
    if Idx > N then
      raise EAxonParseError.Create('Missing type in field definition: ' + Fd);
    if not AxonCodeToType(Fd[Idx], ParsedType) then
      raise EAxonParseError.Create('Unknown AXON type "' + Fd[Idx] + '" in field definition: ' + Fd);
    Result.FieldType := ParsedType;
    Inc(Idx);

    while Idx <= N do
    begin
      if Fd[Idx] = '+' then
      begin
        Result.IsDelta := True;
        Inc(Idx);
      end
      else if Fd[Idx] = '?' then
      begin
        Result.IsNullable := True;
        Inc(Idx);
      end
      else if AxonIsAsciiWhitespace(Fd[Idx]) then
        Inc(Idx)
      else
        Break;
    end;
  end
  else if (Idx <= N) and (Fd[Idx] = '?') then
  begin
    Result.IsNullable := True;
    Inc(Idx);
  end;

  if (Idx <= N) and (Fd[Idx] = '[') then
  begin
    CloseIdx := FindMatchingHeaderClose(Fd, Idx, ']');
    if CloseIdx = 0 then
      raise EAxonParseError.Create('Unclosed dictionary in field definition: ' + Fd);
    Result.Dictionary := ParseHeaderDictionary(Copy(Fd, Idx + 1, CloseIdx - Idx - 1));
    Idx := CloseIdx + 1;
    while (Idx <= N) and ((Fd[Idx] = '?') or AxonIsAsciiWhitespace(Fd[Idx])) do
    begin
      if Fd[Idx] = '?' then
        Result.IsNullable := True;
      Inc(Idx);
    end;
  end;

  if (Idx <= N) and (Fd[Idx] = '=') then
  begin
    Result.HasDefault := True;
    RawDef := AxonTrimAscii(Copy(Fd, Idx + 1, N - Idx));
    ParseHeaderToken(RawDef, DefVal, DefIsNull);
    Result.DefaultValue := DefVal;
    Result.DefaultIsNull := DefIsNull;
  end;
end;

function ParseHeaderFields(const FieldsSpan, Header: string; Ultra, IsV2: Boolean): TAxonFieldDefArray; // NOSONAR
var
  N: Integer;
  StartIdx: Integer;
  I: Integer;
  J: Integer;
  BracketDepth: Integer;
  Count: Integer;
  InQuotes: Boolean;
  C: Char;
  Fd: string;
  FieldDef: TAxonFieldDef;
begin
  SetLength(Result, 0);
  Count := 0;
  N := Length(FieldsSpan);
  StartIdx := 1;
  InQuotes := False;
  BracketDepth := 0;
  I := 1;

  while I <= N + 1 do // NOSONAR
  begin
    if I <= N then
    begin
      C := FieldsSpan[I];
      if InQuotes then
      begin
        if C = '\' then
        begin
          Inc(I, 2);
          Continue;
        end;
        if C = '"' then
          InQuotes := False;
        Inc(I);
        Continue;
      end;
      if C = '"' then
      begin
        InQuotes := True;
        Inc(I);
        Continue;
      end;
      if C = '[' then
      begin
        Inc(BracketDepth);
        Inc(I);
        Continue;
      end;
      if (C = ']') and (BracketDepth > 0) then
      begin
        Dec(BracketDepth);
        Inc(I);
        Continue;
      end;
      if (C <> ',') or (BracketDepth <> 0) then
      begin
        Inc(I);
        Continue;
      end;
    end;

    Fd := AxonTrimAscii(Copy(FieldsSpan, StartIdx, I - StartIdx));
    if Fd <> '' then
    begin
      FieldDef := ParseFieldDef(Fd, Ultra, IsV2);
      for J := 0 to Count - 1 do
      begin
        if Result[J].Name = FieldDef.Name then
          raise EAxonParseError.Create('Duplicate field name "' + FieldDef.Name + ErrInHeaderSuffix + Header);
      end;
      SetLength(Result, Count + 1);
      Result[Count] := FieldDef;
      Inc(Count);
    end;
    StartIdx := I + 1;
    Inc(I);
  end;
end;

procedure ParseBracketMetadata(const BracketSpan, FullHeader: string; // NOSONAR
  out DeclaredCount: Integer; out Delim: Char; out BaseDate: TDateTime;
  out HasBaseDate, IsV2: Boolean);
var
  Work: string;
  DateStr: string;
  BeforeStr: string;
  AtIdx: Integer;
  WLen: Integer;
  Cnt: Integer;
  HasTrailingDelim: Boolean;
begin
  DeclaredCount := -1;
  Delim := '|';
  BaseDate := 0.0;
  HasBaseDate := False;
  IsV2 := False;
  HasTrailingDelim := False;

  if BracketSpan = '' then
    Exit;

  Work := BracketSpan;

  // Extract optional @yyMMdd or @yyyyMMdd
  AtIdx := Pos('@', Work);
  if AtIdx > 0 then
  begin
    DateStr := Copy(Work, AtIdx + 1, Length(Work) - AtIdx);
    if not AxonTryParseBaseDate(DateStr, BaseDate) then
      raise EAxonParseError.Create('Invalid base date "@' + DateStr + ErrInHeaderSuffix + FullHeader);
    HasBaseDate := True;
    Work := Copy(Work, 1, AtIdx - 1);
  end;

  // Optional trailing delimiter after v2 (e.g. "10,v2,@250101" or "10,v2;@250101")
  WLen := Length(Work);
  if (WLen >= 3) and IsDelimiterChar(Work[WLen]) then
  begin
    BeforeStr := Copy(Work, 1, WLen - 1);
    if EndsWithV2Token(BeforeStr) then
    begin
      Delim := Work[WLen];
      HasTrailingDelim := True;
      Work := BeforeStr;
    end;
  end;

  // Optional v2 marker
  if EndsWithV2Token(Work) then
  begin
    IsV2 := True;
    Work := Copy(Work, 1, Length(Work) - 2);
    // Strip separator ',' before v2 when preceded by an explicit delimiter (e.g. "10,\t,v2" or "10,;,v2")
    WLen := Length(Work);
    if (WLen >= 2) and (Work[WLen] = ',') then
    begin
      BeforeStr := Copy(Work, 1, WLen - 1);
      if ((Length(BeforeStr) >= 2) and (BeforeStr[Length(BeforeStr) - 1] = '\') and (BeforeStr[Length(BeforeStr)] = 't')) or
         ((Length(BeforeStr) > 0) and IsDelimiterChar(BeforeStr[Length(BeforeStr)])) then
        Work := BeforeStr;
    end;
  end;

  // Optional delimiter ("\t" 2-char escape or ',', '|', ';', #9)
  WLen := Length(Work);
  if (WLen >= 2) and (Work[WLen - 1] = '\') and (Work[WLen] = 't') then
  begin
    if not HasTrailingDelim then
      Delim := #9;
    Work := Copy(Work, 1, WLen - 2);
    if (Length(Work) > 0) and (Work[Length(Work)] = ',') then
      Work := Copy(Work, 1, Length(Work) - 1);
  end
  else if (WLen > 0) and IsDelimiterChar(Work[WLen]) then
  begin
    if not HasTrailingDelim then
      Delim := Work[WLen];
    Work := Copy(Work, 1, WLen - 1);
    if (Length(Work) > 0) and (Work[Length(Work)] = ',') then
      Work := Copy(Work, 1, Length(Work) - 1);
  end;

  Work := AxonTrimAscii(Work);
  if Work <> '' then
  begin
    if (not TryStrToInt(Work, Cnt)) or (Cnt < 0) then
      raise EAxonParseError.Create('Invalid row count "' + Work + ErrInHeaderSuffix + FullHeader);
    DeclaredCount := Cnt;
  end;
end;

function ParseCompactHeader(const Header: string): TAxonSchema; // NOSONAR
var
  H: string;
  NameStr: string;
  BracketSpan: string;
  AfterBracket: string;
  BStart: Integer;
  BEnd: Integer;
  I: Integer;
  PStart: Integer;
  CStart: Integer;
  FStart: Integer;
  FEnd: Integer;
  Ultra: Boolean;
  CloseChar: Char;
begin
  Result.Name := '';
  SetLength(Result.Fields, 0);
  Result.Delimiter := '|';
  Result.IsV2 := False;
  Result.BaseDate := 0.0;
  Result.HasBaseDate := False;
  Result.DeclaredCount := -1;

  H := Header;
  if (Length(H) > 0) and (H[1] = '`') then
    H := Copy(H, 2, Length(H) - 1);
  if Length(H) < 3 then
    raise EAxonParseError.Create('Invalid AXON header: ' + Header);

  BStart := Pos('[', H);
  if BStart <= 1 then
    raise EAxonParseError.Create('Invalid AXON header (missing "["): ' + Header);

  NameStr := AxonTrimAscii(Copy(H, 1, BStart - 1));
  if NameStr = '' then
    raise EAxonParseError.Create('Invalid AXON header (empty schema name): ' + Header);

  BEnd := 0;
  for I := BStart + 1 to Length(H) do
  begin
    if H[I] = ']' then
    begin
      BEnd := I;
      Break;
    end;
  end;
  if BEnd = 0 then
    raise EAxonParseError.Create('Invalid AXON header (missing "]"): ' + Header);

  BracketSpan := Copy(H, BStart + 1, BEnd - BStart - 1);
  ParseBracketMetadata(BracketSpan, Header, Result.DeclaredCount, Result.Delimiter,
    Result.BaseDate, Result.HasBaseDate, Result.IsV2);

  AfterBracket := Copy(H, BEnd + 1, Length(H) - BEnd);
  PStart := Pos('(', AfterBracket);
  CStart := Pos('{', AfterBracket);
  Ultra := (CStart > 0) and ((PStart = 0) or (CStart < PStart));
  if Ultra then
  begin
    FStart := CStart;
    CloseChar := '}';
  end
  else
  begin
    FStart := PStart;
    CloseChar := ')';
  end;

  if FStart = 0 then
    raise EAxonParseError.Create('Invalid AXON header (missing field list): ' + Header);

  FEnd := FindMatchingHeaderClose(AfterBracket, FStart, CloseChar);
  if (FEnd = 0) or (FEnd <= FStart) then
    raise EAxonParseError.Create('Invalid AXON header (unclosed field list): ' + Header);

  Result.Name := NameStr;
  Result.Fields := ParseHeaderFields(Copy(AfterBracket, FStart + 1, FEnd - FStart - 1), Header, Ultra, Result.IsV2);
end;

function ParseLegacySchema(const Input: string; var PosIdx: Integer; const DirectiveLine: string): TAxonSchema;
var
  NameStr: string;
  RawLine: string;
  Trimmed: string;
  FieldDef: TAxonFieldDef;
  Count: Integer;
  J: Integer;
  N: Integer;
begin
  Result.Name := '';
  SetLength(Result.Fields, 0);
  Result.Delimiter := '|';
  Result.IsV2 := False;
  Result.BaseDate := 0.0;
  Result.HasBaseDate := False;
  Result.DeclaredCount := -1;

  NameStr := AxonTrimAscii(Copy(DirectiveLine, Length(SchemaDirective) + 1, Length(DirectiveLine)));
  if NameStr = '' then
    raise EAxonParseError.Create('Invalid @schema header: ' + DirectiveLine);
  Result.Name := NameStr;

  Count := 0;
  N := Length(Input);
  while PosIdx <= N do // NOSONAR
  begin
    RawLine := ReadNextLine(Input, PosIdx);
    Trimmed := AxonTrimAscii(RawLine);
    if Trimmed = '' then
      Continue;
    if Trimmed = '@end' then
      Break;
    FieldDef := ParseFieldDef(Trimmed, False, False);
    for J := 0 to Count - 1 do
    begin
      if Result.Fields[J].Name = FieldDef.Name then
        raise EAxonParseError.Create('Duplicate field "' + FieldDef.Name + '" in @schema ' + NameStr);
    end;
    SetLength(Result.Fields, Count + 1);
    Result.Fields[Count] := FieldDef;
    Inc(Count);
  end;
end;

function ResolveLegacyDataHeader(const DirectiveLine: string; const Schemas: TAxonSchemaArray): TAxonSchema;
var
  Rest: string;
  NameStr: string;
  BracketSpan: string;
  BStart: Integer;
  BEnd: Integer;
  I: Integer;
  FoundIdx: Integer;
  DeclaredCount: Integer;
  Delim: Char;
  BaseDate: TDateTime;
  HasBaseDate: Boolean;
  IsV2: Boolean;
begin
  Rest := AxonTrimAscii(Copy(DirectiveLine, Length('@data') + 1, Length(DirectiveLine)));
  if Rest = '' then
    raise EAxonParseError.Create('Invalid @data header: ' + DirectiveLine);

  DeclaredCount := -1;
  Delim := '|';
  BaseDate := 0.0;
  HasBaseDate := False;
  IsV2 := False;

  BStart := Pos('[', Rest);
  if BStart > 0 then
  begin
    NameStr := AxonTrimAscii(Copy(Rest, 1, BStart - 1));
    BEnd := 0;
    for I := BStart + 1 to Length(Rest) do
    begin
      if Rest[I] = ']' then
      begin
        BEnd := I;
        Break;
      end;
    end;
    if BEnd = 0 then
      raise EAxonParseError.Create('Invalid @data header (missing "]"): ' + DirectiveLine);
    BracketSpan := Copy(Rest, BStart + 1, BEnd - BStart - 1);
    ParseBracketMetadata(BracketSpan, DirectiveLine, DeclaredCount, Delim, BaseDate, HasBaseDate, IsV2);
  end
  else
    NameStr := Rest;

  FoundIdx := -1;
  for I := High(Schemas) downto 0 do
  begin
    if Schemas[I].Name = NameStr then
    begin
      FoundIdx := I;
      Break;
    end;
  end;
  if FoundIdx < 0 then
    raise EAxonParseError.Create('Schema not found: ' + NameStr);

  Result := Schemas[FoundIdx];
  Result.Delimiter := Delim;
  Result.IsV2 := IsV2 or Schemas[FoundIdx].IsV2;
  Result.BaseDate := BaseDate;
  Result.HasBaseDate := HasBaseDate;
  Result.DeclaredCount := DeclaredCount;
end;

function SchemaUsesV2(const S: TAxonSchema): Boolean;
var
  I: Integer;
begin
  if S.IsV2 then
  begin
    Result := True;
    Exit;
  end;
  for I := 0 to High(S.Fields) do
  begin
    if S.Fields[I].IsDelta or S.Fields[I].HasDefault or (Length(S.Fields[I].Dictionary) > 0) then
    begin
      Result := True;
      Exit;
    end;
  end;
  Result := False;
end;

procedure ScanRowCells(const Line: string; Delim: Char; out Cells: TRawCellArray); // NOSONAR
var
  N: Integer;
  I: Integer;
  StartIdx: Integer;
  Count: Integer;
  HasEscape: Boolean;
  C: Char;
  Raw: string;
  Val: string;

  procedure AddCell(const AText: string; AQuoted: Boolean);
  begin
    if Count >= Length(Cells) then
    begin
      if Length(Cells) = 0 then
        SetLength(Cells, 8)
      else
        SetLength(Cells, Length(Cells) * 2);
    end;
    Cells[Count].Text := AText;
    Cells[Count].Quoted := AQuoted;
    Inc(Count);
  end;

begin
  SetLength(Cells, 0);
  Count := 0;
  N := Length(Line);
  if N = 0 then
    Exit;

  I := 1;
  while True do // NOSONAR
  begin
    if (I <= N) and (Line[I] = '"') then
    begin
      Inc(I);
      StartIdx := I;
      HasEscape := False;
      while I <= N do // NOSONAR
      begin
        C := Line[I];
        if (C = '\') and (I < N) then
        begin
          HasEscape := True;
          Inc(I, 2);
          Continue;
        end;
        if C = '"' then
        begin
          if (I < N) and (Line[I + 1] = '"') then
          begin
            HasEscape := True;
            Inc(I, 2);
            Continue;
          end;
          Break;
        end;
        Inc(I);
      end;
      Raw := Copy(Line, StartIdx, I - StartIdx);
      if (I <= N) and (Line[I] = '"') then
        Inc(I);
      if HasEscape then
        Val := AxonUnescapeQuotedString(Raw)
      else
        Val := Raw;
      AddCell(Val, True);

      while (I <= N) and (Line[I] <> Delim) do
        Inc(I);
      if (I <= N) and (Line[I] = Delim) then
      begin
        Inc(I);
        if I > N then
        begin
          AddCell('', False);
          Break;
        end;
        Continue;
      end;
      Break;
    end;

    // Unquoted cell
    StartIdx := I;
    HasEscape := False;
    while I <= N do // NOSONAR
    begin
      C := Line[I];
      if (C = '\') and (I < N) then
      begin
        HasEscape := True;
        Inc(I, 2);
        Continue;
      end;
      if C = Delim then
        Break;
      Inc(I);
    end;
    Raw := Copy(Line, StartIdx, I - StartIdx);
    if HasEscape then
      Val := AxonUnescapeString(Raw)
    else
      Val := Raw;
    AddCell(Val, False);

    if (I <= N) and (Line[I] = Delim) then
    begin
      Inc(I);
      if I > N then
      begin
        AddCell('', False);
        Break;
      end;
      Continue;
    end;
    Break;
  end;

  SetLength(Cells, Count);
end;

function ParseScalarValue(const Value: string; FieldType: TAxonType;
  HasBaseDate: Boolean; BaseDate: TDateTime; const FieldName: string): TAxonValue;
var
  IV: Int64;
  FV: Double;
  DT: TDateTime;
begin
  case FieldType of
    atString:
      Result := TAxonValue.FromString(Value);
    atInteger:
      begin
        if not AxonTryParseSignedInt64(Value, IV) then
          raise EAxonParseError.Create('Invalid integer "' + Value + ErrInFieldSuffix + FieldName + '"');
        Result := TAxonValue.FromInt(IV);
      end;
    atFloat:
      begin
        if not AxonTryParseFloatInvariant(Value, FV) then
          raise EAxonParseError.Create('Invalid float "' + Value + ErrInFieldSuffix + FieldName + '"');
        Result := TAxonValue.FromFloat(FV);
      end;
    atDecimal:
      begin
        if not AxonTryParseFloatInvariant(Value, FV) then
          raise EAxonParseError.Create('Invalid decimal "' + Value + ErrInFieldSuffix + FieldName + '"');
        Result := TAxonValue.FromDecimal(FV);
      end;
    atBoolean:
      begin
        if (Value = '1') or (Value = '+') or SameText(Value, 'true') then
          Result := TAxonValue.FromBool(True)
        else if (Value = '0') or (Value = '-') or SameText(Value, 'false') then
          Result := TAxonValue.FromBool(False)
        else
          raise EAxonParseError.Create('Invalid boolean "' + Value + ErrInFieldSuffix + FieldName + '"');
      end;
    atTimestamp:
      begin
        if not AxonTryParseTimestamp(Value, HasBaseDate, BaseDate, DT) then
          raise EAxonParseError.Create('Invalid timestamp "' + Value + ErrInFieldSuffix + FieldName + '"');
        Result := TAxonValue.FromTimestamp(DT);
      end;
  else
    Result := TAxonValue.FromString(Value);
  end;
end;

function ResolveDictToken(const Tok: string; const Dict: TAxonStringArray): string;
var
  Idx: Integer;
begin
  if TryStrToInt(Tok, Idx) and (Idx >= 0) and (Idx <= High(Dict)) then
    Result := Dict[Idx]
  else
    Result := Tok;
end;

function DecodeV1Row(const Cells: TRawCellArray; const Schema: TAxonSchema): TAxonRow;
var
  I: Integer;
  FieldCount: Integer;
  F: TAxonFieldDef;
begin
  Result.IsNullRow := False;
  FieldCount := Length(Schema.Fields);
  SetLength(Result.Values, FieldCount);

  for I := 0 to FieldCount - 1 do // NOSONAR
  begin
    F := Schema.Fields[I];
    if I > High(Cells) then
    begin
      Result.Values[I] := TAxonValue.Null;
      Continue;
    end;
    if (not Cells[I].Quoted) and (Cells[I].Text = '_') then
    begin
      Result.Values[I] := TAxonValue.Null;
      Continue;
    end;
    if (not Cells[I].Quoted) and (Cells[I].Text = '') and (F.FieldType <> atString) then
    begin
      Result.Values[I] := TAxonValue.Null;
      Continue;
    end;
    Result.Values[I] := ParseScalarValue(Cells[I].Text, F.FieldType, Schema.HasBaseDate, Schema.BaseDate, F.Name);
  end;
end;

procedure InitV2DecodeState(out State: TV2DecodeState; const Schema: TAxonSchema);
var
  N: Integer;
  I: Integer;
begin
  State.Schema := Schema;
  State.RowIndex := 0;
  N := Length(Schema.Fields);
  SetLength(State.PrevValues, N);
  SetLength(State.PrevIsNull, N);
  SetLength(State.PrevInts, N);
  SetLength(State.HasPrevInt, N);
  SetLength(State.PrevTs, N);
  SetLength(State.HasPrevTs, N);
  SetLength(State.PrevTsDelta, N);
  SetLength(State.HasPrevTsDelta, N);
  for I := 0 to N - 1 do
  begin
    State.PrevValues[I] := '';
    State.PrevIsNull[I] := True;
    State.PrevInts[I] := 0;
    State.HasPrevInt[I] := False;
    State.PrevTs[I] := 0.0;
    State.HasPrevTs[I] := False;
    State.PrevTsDelta[I] := 0;
    State.HasPrevTsDelta[I] := False;
  end;
end;

procedure ResolveV2EmptyCell(var State: TV2DecodeState; Idx: Integer; // NOSONAR
  const F: TAxonFieldDef; out Val: TAxonValue; out ResolvedStr: string);
var
  NextInt: Int64;
  NextTs: TDateTime;
  RawDef: string;
  DictVal: string;
begin
  if F.IsDelta and (F.FieldType = atInteger) then
  begin
    if State.HasPrevInt[Idx] then
      NextInt := State.PrevInts[Idx] + 1
    else
      NextInt := 0;
    State.PrevInts[Idx] := NextInt;
    State.HasPrevInt[Idx] := True;
    Val := TAxonValue.FromInt(NextInt);
    ResolvedStr := IntToStr(NextInt);
    Exit;
  end;

  if F.IsDelta and (F.FieldType = atTimestamp) then
  begin
    if (not State.HasPrevTs[Idx]) or (not State.HasPrevTsDelta[Idx]) then
    begin
      Val := TAxonValue.Null;
      ResolvedStr := '';
      Exit;
    end;
    NextTs := IncSecond(State.PrevTs[Idx], State.PrevTsDelta[Idx]);
    State.PrevTs[Idx] := NextTs;
    Val := TAxonValue.FromTimestamp(NextTs);
    ResolvedStr := AxonFormatTimestampUtc(NextTs);
    Exit;
  end;

  if F.HasDefault then
  begin
    if F.DefaultIsNull then
    begin
      Val := TAxonValue.Null;
      ResolvedStr := '';
      Exit;
    end;
    RawDef := F.DefaultValue;
    if Length(F.Dictionary) > 0 then
    begin
      DictVal := ResolveDictToken(RawDef, F.Dictionary);
      Val := TAxonValue.FromString(DictVal);
      ResolvedStr := DictVal;
      Exit;
    end;
    Val := ParseScalarValue(RawDef, F.FieldType, State.Schema.HasBaseDate, State.Schema.BaseDate, F.Name);
    ResolvedStr := RawDef;
    Exit;
  end;

  if F.FieldType = atString then
  begin
    Val := TAxonValue.FromString('');
    ResolvedStr := '';
    Exit;
  end;

  Val := TAxonValue.Null;
  ResolvedStr := '';
end;

procedure ResolveV2Cell(var State: TV2DecodeState; Idx: Integer; // NOSONAR
  const F: TAxonFieldDef; HasToken: Boolean; const Cell: TRawCell;
  out Val: TAxonValue; out ResolvedStr: string);
var
  DeltaVal: Int64;
  ActualInt: Int64;
  DeltaSec: Int64;
  IsAbsolute: Boolean;
  TS: TDateTime;
  DictVal: string;
  PrevStr: string;
begin
  if not HasToken then
  begin
    ResolveV2EmptyCell(State, Idx, F, Val, ResolvedStr);
    Exit;
  end;

  // Repeat marker '^'
  if (not Cell.Quoted) and (Cell.Text = '^') then
  begin
    if (State.RowIndex = 0) or State.PrevIsNull[Idx] then
    begin
      Val := TAxonValue.Null;
      ResolvedStr := '';
      Exit;
    end;
    PrevStr := State.PrevValues[Idx];
    Val := ParseScalarValue(PrevStr, F.FieldType, State.Schema.HasBaseDate, State.Schema.BaseDate, F.Name);
    ResolvedStr := PrevStr;
    Exit;
  end;

  // Explicit null '_'
  if (not Cell.Quoted) and (Cell.Text = '_') then
  begin
    Val := TAxonValue.Null;
    ResolvedStr := '';
    Exit;
  end;

  // Empty unquoted cell
  if (not Cell.Quoted) and (Cell.Text = '') then
  begin
    ResolveV2EmptyCell(State, Idx, F, Val, ResolvedStr);
    Exit;
  end;

  // Dictionary lookup
  if Length(F.Dictionary) > 0 then
  begin
    DictVal := ResolveDictToken(Cell.Text, F.Dictionary);
    Val := TAxonValue.FromString(DictVal);
    ResolvedStr := DictVal;
    Exit;
  end;

  // Delta integer
  if F.IsDelta and (F.FieldType = atInteger) then
  begin
    if not AxonTryParseSignedInt64(Cell.Text, DeltaVal) then
      raise EAxonParseError.Create('Invalid integer delta "' + Cell.Text + ErrInFieldSuffix + F.Name + '"');
    if State.HasPrevInt[Idx] then
      ActualInt := State.PrevInts[Idx] + DeltaVal
    else
      ActualInt := DeltaVal;
    State.PrevInts[Idx] := ActualInt;
    State.HasPrevInt[Idx] := True;
    Val := TAxonValue.FromInt(ActualInt);
    ResolvedStr := IntToStr(ActualInt);
    Exit;
  end;

  // Delta timestamp
  if F.IsDelta and (F.FieldType = atTimestamp) then
  begin
    IsAbsolute := (not State.HasPrevTs[Idx]) or
                  (Pos('T', Cell.Text) > 0) or (Pos('t', Cell.Text) > 0) or
                  (Pos(':', Cell.Text) > 0) or (Pos('+', Cell.Text) > 1);
    if IsAbsolute then
    begin
      if not AxonTryParseTimestamp(Cell.Text, State.Schema.HasBaseDate, State.Schema.BaseDate, TS) then
        raise EAxonParseError.Create('Invalid timestamp "' + Cell.Text + ErrInFieldSuffix + F.Name + '"');
      State.PrevTs[Idx] := TS;
      State.HasPrevTs[Idx] := True;
      State.HasPrevTsDelta[Idx] := False;
      Val := TAxonValue.FromTimestamp(TS);
      ResolvedStr := AxonFormatTimestampUtc(TS);
      Exit;
    end;

    if not AxonTryParseSignedInt64(Cell.Text, DeltaSec) then
      raise EAxonParseError.Create('Invalid timestamp delta "' + Cell.Text + ErrInFieldSuffix + F.Name + '"');
    TS := IncSecond(State.PrevTs[Idx], DeltaSec);
    State.PrevTs[Idx] := TS;
    State.PrevTsDelta[Idx] := DeltaSec;
    State.HasPrevTsDelta[Idx] := True;
    Val := TAxonValue.FromTimestamp(TS);
    ResolvedStr := AxonFormatTimestampUtc(TS);
    Exit;
  end;

  // Standard scalar
  Val := ParseScalarValue(Cell.Text, F.FieldType, State.Schema.HasBaseDate, State.Schema.BaseDate, F.Name);
  ResolvedStr := Cell.Text;
end;

function DecodeV2Row(var State: TV2DecodeState; const Cells: TRawCellArray): TAxonRow;
var
  I: Integer;
  FieldCount: Integer;
  HasToken: Boolean;
  EmptyCell: TRawCell;
  Cell: TRawCell;
  Val: TAxonValue;
  ResolvedStr: string;
begin
  Result.IsNullRow := False;
  FieldCount := Length(State.Schema.Fields);
  SetLength(Result.Values, FieldCount);
  EmptyCell.Text := '';
  EmptyCell.Quoted := False;

  for I := 0 to FieldCount - 1 do
  begin
    HasToken := I <= High(Cells);
    if HasToken then
      Cell := Cells[I]
    else
      Cell := EmptyCell;

    ResolveV2Cell(State, I, State.Schema.Fields[I], HasToken, Cell, Val, ResolvedStr);
    Result.Values[I] := Val;
    if Val.IsNull then
    begin
      State.PrevIsNull[I] := True;
      State.PrevValues[I] := '';
    end
    else
    begin
      State.PrevIsNull[I] := False;
      State.PrevValues[I] := ResolvedStr;
    end;
  end;

  Inc(State.RowIndex);
end;

function ParseBlockRows(const Input: string; var PosIdx: Integer; // NOSONAR
  const Schema: TAxonSchema; IsLegacy: Boolean): TAxonDataBlock;
var
  Delim: Char;
  UseV2: Boolean;
  State: TV2DecodeState;
  Cells: TRawCellArray;
  N: Integer;
  LineStart: Integer;
  RowCount: Integer;
  RowCap: Integer;
  RawLine: string;
  Trimmed: string;
  Row: TAxonRow;
begin
  Result.SchemaName := Schema.Name;
  Result.Schema := Schema;
  Result.Count := 0;
  SetLength(Result.Rows, 0);

  Delim := Schema.Delimiter;
  if Delim = #0 then
    Delim := '|';

  UseV2 := SchemaUsesV2(Schema);
  if UseV2 then
    InitV2DecodeState(State, Schema);

  RowCount := 0;
  if Schema.DeclaredCount > 0 then
    RowCap := Schema.DeclaredCount
  else
    RowCap := 16;
  SetLength(Result.Rows, RowCap);

  N := Length(Input);
  while PosIdx <= N do // NOSONAR
  begin
    LineStart := PosIdx;
    RawLine := ReadNextLine(Input, PosIdx);
    Trimmed := AxonTrimAscii(RawLine);
    if Trimmed = '' then
      Continue;

    if IsLegacy then
    begin
      if Trimmed = '@end' then
        Break;
    end
    else
    begin
      if Trimmed = '~' then
        Break;
      if (Trimmed[1] = '`') or HasDirectivePrefix(Trimmed, SchemaDirective) or HasDirectivePrefix(Trimmed, '@data') then
      begin
        PosIdx := LineStart;
        Break;
      end;
      if (Schema.DeclaredCount >= 0) and (RowCount >= Schema.DeclaredCount) and LooksLikeBareCompactHeader(Trimmed) then
      begin
        PosIdx := LineStart;
        Break;
      end;
    end;

    ScanRowCells(RawLine, Delim, Cells);
    if UseV2 then
      Row := DecodeV2Row(State, Cells)
    else
      Row := DecodeV1Row(Cells, Schema);

    if RowCount >= RowCap then
    begin
      RowCap := RowCap * 2;
      SetLength(Result.Rows, RowCap);
    end;
    Result.Rows[RowCount] := Row;
    Inc(RowCount);
  end;

  SetLength(Result.Rows, RowCount);
  if Schema.DeclaredCount >= 0 then
    Result.Count := Schema.DeclaredCount
  else
    Result.Count := RowCount;
end;

function ParseAxon(const Input: string): TAxonParseResult;
var
  PosIdx: Integer;
  N: Integer;
  SchemaCount: Integer;
  BlockCount: Integer;
  RawLine: string;
  Trimmed: string;
  Schema: TAxonSchema;
  Block: TAxonDataBlock;
begin
  SetLength(Result.Schemas, 0);
  SetLength(Result.DataBlocks, 0);
  SchemaCount := 0;
  BlockCount := 0;

  PosIdx := 1;
  N := Length(Input);

  while PosIdx <= N do // NOSONAR
  begin
    RawLine := ReadNextLine(Input, PosIdx);
    Trimmed := AxonTrimAscii(RawLine);
    if Trimmed = '' then
      Continue;

    if Trimmed[1] = '`' then
    begin
      Schema := ParseCompactHeader(Trimmed);
      Block := ParseBlockRows(Input, PosIdx, Schema, False);
      SetLength(Result.Schemas, SchemaCount + 1);
      Result.Schemas[SchemaCount] := Schema;
      Inc(SchemaCount);
      SetLength(Result.DataBlocks, BlockCount + 1);
      Result.DataBlocks[BlockCount] := Block;
      Inc(BlockCount);
      Continue;
    end;

    if Trimmed[1] = '@' then
    begin
      if HasDirectivePrefix(Trimmed, SchemaDirective) then
      begin
        Schema := ParseLegacySchema(Input, PosIdx, Trimmed);
        SetLength(Result.Schemas, SchemaCount + 1);
        Result.Schemas[SchemaCount] := Schema;
        Inc(SchemaCount);
        Continue;
      end;
      if HasDirectivePrefix(Trimmed, '@data') then
      begin
        Schema := ResolveLegacyDataHeader(Trimmed, Result.Schemas);
        Block := ParseBlockRows(Input, PosIdx, Schema, True);
        SetLength(Result.DataBlocks, BlockCount + 1);
        Result.DataBlocks[BlockCount] := Block;
        Inc(BlockCount);
        Continue;
      end;
    end;

    if LooksLikeBareCompactHeader(Trimmed) then
    begin
      Schema := ParseCompactHeader(Trimmed);
      Block := ParseBlockRows(Input, PosIdx, Schema, False);
      SetLength(Result.Schemas, SchemaCount + 1);
      Result.Schemas[SchemaCount] := Schema;
      Inc(SchemaCount);
      SetLength(Result.DataBlocks, BlockCount + 1);
      Result.DataBlocks[BlockCount] := Block;
      Inc(BlockCount);
    end;
  end;
end;

end.
