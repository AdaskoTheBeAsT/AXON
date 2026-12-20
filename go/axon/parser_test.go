package axon

import (
	"fmt"
	"math"
	"strings"
	"testing"
	"time"
)

func TestLegacy(t *testing.T) {
	input := `
@schema User
id:I
name:S
score:F
active:B
age:I?
created:T
@end

@data User[3]
1|Alice|98.5|1|28|2025-03-01T10:00:00Z
2|Bob|72.25|0|_|2025-03-01T11:30:00Z
3|Carol|85.0|1|35|2025-03-01T12:45:30.5Z
@end
`
	res, err := Parse(input)
	if err != nil {
		t.Fatalf("Parse failed: %v", err)
	}
	if len(res.Schemas) != 1 || len(res.DataBlocks) != 1 {
		t.Fatalf("expected 1 schema and 1 block, got %d and %d", len(res.Schemas), len(res.DataBlocks))
	}

	s := res.Schemas[0]
	if s.Name != "User" || len(s.Fields) != 6 {
		t.Fatalf("unexpected schema: %+v", s)
	}
	if !s.Fields[4].IsNullable || s.Fields[0].IsNullable {
		t.Fatalf("unexpected nullable flags: %+v", s.Fields)
	}

	b := res.DataBlocks[0]
	if b.SchemaName != "User" || b.Count != 3 || len(b.Rows) != 3 {
		t.Fatalf("unexpected data block: name=%s count=%d rows=%d", b.SchemaName, b.Count, len(b.Rows))
	}
	if b.Rows[0]["id"] != int64(1) || b.Rows[0]["name"] != "Alice" || b.Rows[0]["active"] != true {
		t.Fatalf("unexpected row 0: %+v", b.Rows[0])
	}
	if b.Rows[1]["age"] != nil || b.Rows[1]["active"] != false {
		t.Fatalf("unexpected row 1: %+v", b.Rows[1])
	}
	expectedTs := time.Date(2025, 3, 1, 12, 45, 30, 500_000_000, time.UTC)
	if gotTs, ok := b.Rows[2]["created"].(time.Time); !ok || !gotTs.Equal(expectedTs) {
		t.Fatalf("expected timestamp %v, got %v", expectedTs, b.Rows[2]["created"])
	}
}

func TestV1(t *testing.T) {
	// Test both backtick/curly and custom delimiter syntax
	input := "`Product[2,;]{id:I,name:S,price:D,inStock:B}\n" +
		"101;Widget A;19.99;1\n" +
		"102;Gadget B;49.5;0\n" +
		"~\n"

	res, err := Parse(input)
	if err != nil {
		t.Fatalf("Parse v1 failed: %v", err)
	}
	if len(res.Schemas) != 1 || len(res.DataBlocks) != 1 {
		t.Fatalf("expected 1 schema and 1 block")
	}
	if res.Schemas[0].Delimiter != ';' {
		t.Fatalf("expected ';' delimiter, got %q", res.Schemas[0].Delimiter)
	}

	rows := res.DataBlocks[0].Rows
	if len(rows) != 2 {
		t.Fatalf("expected 2 rows, got %d", len(rows))
	}
	if rows[0]["id"] != int64(101) || rows[0]["name"] != "Widget A" || rows[0]["inStock"] != true {
		t.Fatalf("unexpected row 0: %+v", rows[0])
	}
	if math.Abs(rows[0]["price"].(float64)-19.99) > 1e-9 {
		t.Fatalf("unexpected price: %v", rows[0]["price"])
	}

	// Round-trip through Serialize
	encoded, err := Serialize(res.Schemas[0], rows)
	if err != nil {
		t.Fatalf("Serialize failed: %v", err)
	}
	res2, err := Parse(encoded)
	if err != nil {
		t.Fatalf("Parse after Serialize failed: %v", err)
	}
	if len(res2.DataBlocks) != 1 || len(res2.DataBlocks[0].Rows) != 2 {
		t.Fatalf("unexpected round-trip result: %+v", res2)
	}
	if res2.DataBlocks[0].Rows[1]["name"] != "Gadget B" {
		t.Fatalf("unexpected row 1 name: %v", res2.DataBlocks[0].Rows[1]["name"])
	}
}

func TestV2CompactLlm(t *testing.T) { // NOSONAR - S3776: comprehensive v2 integration test
	// Manual v2 syntax covering bare header, curly braces, v2@yyMMdd, I+, T+, [dict], =default, ^, HH:mm:ss
	manual := "Events[4,v2@250301]{id:I+,name:S,dept:S[Eng,Ops]?=0,active:B=1,ts:T+}\n" +
		"100,Alice,,1,08:00:00\n" +
		",Bob,1,0,3600\n" +
		",^,,,\n" +
		"5,Carol,_,0,12:30:00.250\n" +
		"~\n"

	res, err := Parse(manual)
	if err != nil {
		t.Fatalf("Parse manual v2 failed: %v", err)
	}
	if len(res.Schemas) != 1 || !res.Schemas[0].IsV2 || !res.Schemas[0].HasBaseDate {
		t.Fatalf("expected v2 schema with base date, got %+v", res.Schemas)
	}
	rows := res.DataBlocks[0].Rows
	if len(rows) != 4 {
		t.Fatalf("expected 4 rows, got %d", len(rows))
	}

	if rows[0]["id"] != int64(100) || rows[0]["dept"] != "Eng" || rows[0]["active"] != true {
		t.Fatalf("unexpected row 0: %+v", rows[0])
	}
	if rows[1]["id"] != int64(101) || rows[1]["dept"] != "Ops" || rows[1]["active"] != false {
		t.Fatalf("unexpected row 1: %+v", rows[1])
	}
	if rows[2]["id"] != int64(102) || rows[2]["name"] != "Bob" || rows[2]["dept"] != "Eng" || rows[2]["active"] != true {
		t.Fatalf("unexpected row 2: %+v", rows[2])
	}
	if rows[3]["id"] != int64(107) || rows[3]["dept"] != nil || rows[3]["active"] != false {
		t.Fatalf("unexpected row 3: %+v", rows[3])
	}

	wantTs0 := time.Date(2025, 3, 1, 8, 0, 0, 0, time.UTC)
	wantTs1 := time.Date(2025, 3, 1, 9, 0, 0, 0, time.UTC)
	wantTs2 := time.Date(2025, 3, 1, 10, 0, 0, 0, time.UTC)
	wantTs3 := time.Date(2025, 3, 1, 12, 30, 0, 250_000_000, time.UTC)
	if !rows[0]["ts"].(time.Time).Equal(wantTs0) ||
		!rows[1]["ts"].(time.Time).Equal(wantTs1) ||
		!rows[2]["ts"].(time.Time).Equal(wantTs2) ||
		!rows[3]["ts"].(time.Time).Equal(wantTs3) {
		t.Fatalf("timestamp mismatch: got %v, %v, %v, %v", rows[0]["ts"], rows[1]["ts"], rows[2]["ts"], rows[3]["ts"])
	}

	// Auto-encoding via SerializeCompactLlm and full round-trip
	schema := Schema{
		Name: "Employee",
		Fields: []FieldDefinition{
			{Name: "id", Type: TypeInteger},
			{Name: "name", Type: TypeString},
			{Name: "dept", Type: TypeString},
			{Name: "salary", Type: TypeDecimal},
			{Name: "active", Type: TypeBoolean},
			{Name: "hired", Type: TypeTimestamp},
			{Name: "note", Type: TypeString, IsNullable: true},
		},
	}

	base := time.Date(2025, 6, 1, 9, 0, 0, 0, time.UTC)
	depts := []string{"Engineering", "Operations", "Platform"}
	srcRows := make([]map[string]any, 24)
	for i := 0; i < 24; i++ {
		var note any
		if i%6 == 0 {
			note = "special, \"quoted\""
		} else if i%6 == 1 {
			note = "_"
		} else if i%6 == 2 {
			note = "^"
		}
		dept := depts[0]
		if i%3 == 1 {
			dept = depts[1]
		} else if i%5 == 0 {
			dept = depts[2]
		}
		srcRows[i] = map[string]any{
			"id":     int64(1000 + i),
			"name":   "Employee " + string(rune('A'+(i%26))),
			"dept":   dept,
			"salary": 0.75 + float64(i)*100.5,
			"active": i < 20,
			"hired":  base.Add(time.Duration(i) * time.Hour),
			"note":   note,
		}
	}

	v2Text, err := SerializeCompactLlm(schema, srcRows)
	if err != nil {
		t.Fatalf("SerializeCompactLlm failed: %v", err)
	}
	if !strings.Contains(v2Text, ",v2@250601") {
		t.Fatalf("expected v2@250601 in header, got:\n%s", v2Text)
	}
	if !strings.Contains(v2Text, "id:I+") || !strings.Contains(v2Text, "hired:T+") {
		t.Fatalf("expected I+ and T+ delta encoding in header, got:\n%s", v2Text)
	}
	if !strings.Contains(v2Text, "[Engineering,") {
		t.Fatalf("expected inline dictionary for dept in header, got:\n%s", v2Text)
	}

	parsed, err := Parse(v2Text)
	if err != nil {
		t.Fatalf("Parse(v2Text) failed: %v\n%s", err, v2Text)
	}
	if len(parsed.DataBlocks) != 1 || len(parsed.DataBlocks[0].Rows) != len(srcRows) {
		t.Fatalf("row count mismatch after v2 round-trip")
	}

	for i, want := range srcRows {
		got := parsed.DataBlocks[0].Rows[i]
		if got["id"] != want["id"] || got["name"] != want["name"] || got["dept"] != want["dept"] || got["active"] != want["active"] || got["note"] != want["note"] {
			t.Fatalf("row %d mismatch:\nwant: %+v\ngot:  %+v", i, want, got)
		}
		if math.Abs(got["salary"].(float64)-want["salary"].(float64)) > 1e-6 {
			t.Fatalf("row %d salary mismatch: want %v got %v", i, want["salary"], got["salary"])
		}
		if !got["hired"].(time.Time).Equal(want["hired"].(time.Time)) {
			t.Fatalf("row %d hired mismatch: want %v got %v", i, want["hired"], got["hired"])
		}
	}
}

func TestBinaryV3RoundTrip(t *testing.T) {
	schema := Schema{
		Name: "Telemetry",
		Fields: []FieldDefinition{
			{Name: "id", Type: TypeInteger},
			{Name: "host", Type: TypeString, IsNullable: true},
			{Name: "cpu", Type: TypeFloat},
			{Name: "cost", Type: TypeDecimal, IsNullable: true},
			{Name: "ok", Type: TypeBoolean, IsNullable: true},
			{Name: "ts", Type: TypeTimestamp},
		},
	}

	t0 := time.Date(2025, 4, 15, 14, 30, 0, 0, time.UTC)
	t1 := time.Date(2025, 4, 15, 14, 30, 5, 250_000_000, time.UTC)
	t2 := time.Date(1969, 12, 31, 23, 59, 59, 500_000_000, time.UTC)

	rows := []map[string]any{
		{"id": int64(10), "host": "srv-01", "cpu": 0.42, "cost": 12.34, "ok": true, "ts": t0},
		{"id": int64(15), "host": nil, "cpu": 0.88, "cost": nil, "ok": nil, "ts": t1},
		nil, // row-level null
		{"id": int64(-42), "host": "srv-03-utf8-λ", "cpu": -3.14159, "cost": -99999.99, "ok": false, "ts": t2},
	}

	payload, err := SerializeBinary(schema, rows, CompressionNone)
	if err != nil {
		t.Fatalf("SerializeBinary failed: %v", err)
	}
	if payload[0] != 0x03 || (payload[1]&flagHasRowNulls) == 0 {
		t.Fatalf("unexpected v3 header bytes: %x %x", payload[0], payload[1])
	}

	res, err := DeserializeBinary(payload)
	if err != nil {
		t.Fatalf("DeserializeBinary failed: %v", err)
	}
	if len(res.DataBlocks) != 1 || len(res.DataBlocks[0].Rows) != 4 {
		t.Fatalf("unexpected decoded row count: %+v", res)
	}

	got := res.DataBlocks[0].Rows
	if got[2] != nil {
		t.Fatalf("expected row 2 to be nil, got %+v", got[2])
	}
	if got[0]["id"] != int64(10) || got[0]["host"] != "srv-01" || got[0]["ok"] != true {
		t.Fatalf("row 0 mismatch: %+v", got[0])
	}
	if math.Abs(got[0]["cost"].(float64)-12.34) > 1e-9 {
		t.Fatalf("row 0 cost mismatch: %v", got[0]["cost"])
	}
	if got[1]["host"] != nil || got[1]["cost"] != nil || got[1]["ok"] != nil {
		t.Fatalf("row 1 null mismatch: %+v", got[1])
	}
	if !got[1]["ts"].(time.Time).Equal(t1) {
		t.Fatalf("row 1 ts mismatch: want %v got %v", t1, got[1]["ts"])
	}
	if got[3]["id"] != int64(-42) || got[3]["host"] != "srv-03-utf8-λ" || got[3]["ok"] != false {
		t.Fatalf("row 3 mismatch: %+v", got[3])
	}
	if math.Abs(got[3]["cost"].(float64)-(-99999.99)) > 1e-6 {
		t.Fatalf("row 3 cost mismatch: %v", got[3]["cost"])
	}
	if !got[3]["ts"].(time.Time).Equal(t2) {
		t.Fatalf("row 3 pre-1970 ts mismatch: want %v got %v", t2, got[3]["ts"])
	}
}

func TestBinaryV3GZip(t *testing.T) {
	schema := Schema{
		Name: "Metrics",
		Fields: []FieldDefinition{
			{Name: "seq", Type: TypeInteger},
			{Name: "tag", Type: TypeString},
			{Name: "val", Type: TypeFloat},
			{Name: "flag", Type: TypeBoolean},
			{Name: "at", Type: TypeTimestamp},
		},
	}

	base := time.Date(2025, 1, 1, 0, 0, 0, 0, time.UTC)
	rows := make([]map[string]any, 100)
	for i := 0; i < 100; i++ {
		rows[i] = map[string]any{
			"seq":  int64(i * 10),
			"tag":  "service-alpha-prod",
			"val":  float64(i) * 1.25,
			"flag": i%2 == 0,
			"at":   base.Add(time.Duration(i*60) * time.Second),
		}
	}

	raw, err := SerializeBinary(schema, rows, CompressionNone)
	if err != nil {
		t.Fatalf("SerializeBinary(None) failed: %v", err)
	}
	gz, err := SerializeBinary(schema, rows, CompressionGZip)
	if err != nil {
		t.Fatalf("SerializeBinary(GZip) failed: %v", err)
	}
	if gz[0] != 0x03 || (gz[1]&0x03) != byte(CompressionGZip) {
		t.Fatalf("unexpected gzip header bytes: %x %x", gz[0], gz[1])
	}
	if len(gz) >= len(raw) {
		t.Fatalf("expected gzip (%d bytes) to be smaller than raw (%d bytes)", len(gz), len(raw))
	}

	res, err := DeserializeBinary(gz)
	if err != nil {
		t.Fatalf("DeserializeBinary(GZip) failed: %v", err)
	}
	if len(res.DataBlocks[0].Rows) != 100 {
		t.Fatalf("expected 100 rows, got %d", len(res.DataBlocks[0].Rows))
	}
	last := res.DataBlocks[0].Rows[99]
	if last["seq"] != int64(990) || last["tag"] != "service-alpha-prod" || last["flag"] != false {
		t.Fatalf("last row mismatch: %+v", last)
	}
	if !last["at"].(time.Time).Equal(base.Add(99 * 60 * time.Second)) {
		t.Fatalf("last row timestamp mismatch: %v", last["at"])
	}
}

func TestEscapingAndNulls(t *testing.T) {
	schema := Schema{
		Name:      "EdgeCases",
		Delimiter: '|',
		Fields: []FieldDefinition{
			{Name: "id", Type: TypeInteger},
			{Name: "text", Type: TypeString, IsNullable: true},
		},
	}

	rows := []map[string]any{
		{"id": int64(1), "text": "pipe|inside"},
		{"id": int64(2), "text": "line1\nline2\r\ttab"},
		{"id": int64(3), "text": `quote"and\slash`},
		{"id": int64(4), "text": "_"},
		{"id": int64(5), "text": "^"},
		{"id": int64(6), "text": ""},
		{"id": int64(7), "text": nil},
		{"id": int64(8), "text": "  padded  "},
	}

	v1, err := Serialize(schema, rows)
	if err != nil {
		t.Fatalf("Serialize failed: %v", err)
	}
	res1, err := Parse(v1)
	if err != nil {
		t.Fatalf("Parse(v1) failed: %v\n%s", err, v1)
	}
	for i, want := range rows {
		got := res1.DataBlocks[0].Rows[i]
		if got["text"] != want["text"] {
			t.Fatalf("v1 row %d mismatch: want %#v got %#v", i, want["text"], got["text"])
		}
	}

	v2, err := SerializeCompactLlm(schema, rows)
	if err != nil {
		t.Fatalf("SerializeCompactLlm failed: %v", err)
	}
	res2, err := Parse(v2)
	if err != nil {
		t.Fatalf("Parse(v2) failed: %v\n%s", err, v2)
	}
	for i, want := range rows {
		got := res2.DataBlocks[0].Rows[i]
		if got["text"] != want["text"] {
			t.Fatalf("v2 row %d mismatch: want %#v got %#v", i, want["text"], got["text"])
		}
	}
}

func makeBenchmarkDataset(n int) (Schema, []map[string]any) {
	schema := Schema{
		Name: "Record",
		Fields: []FieldDefinition{
			{Name: "id", Type: TypeInteger},
			{Name: "name", Type: TypeString},
			{Name: "dept", Type: TypeString},
			{Name: "salary", Type: TypeDecimal},
			{Name: "active", Type: TypeBoolean},
			{Name: "ts", Type: TypeTimestamp},
		},
	}
	base := time.Date(2025, 1, 1, 0, 0, 0, 0, time.UTC)
	depts := []string{"Engineering", "Operations", "Sales", "Support"}
	rows := make([]map[string]any, n)
	for i := 0; i < n; i++ {
		rows[i] = map[string]any{
			"id":     int64(1000 + i),
			"name":   "User-" + string(rune('A'+(i%26))),
			"dept":   depts[i%len(depts)],
			"salary": 75000.50 + float64(i),
			"active": i%5 != 0,
			"ts":     base.Add(time.Duration(i*60) * time.Second),
		}
	}
	return schema, rows
}

func BenchmarkParse(b *testing.B) {
	schema, rows := makeBenchmarkDataset(500)
	text, err := SerializeCompactLlm(schema, rows)
	if err != nil {
		b.Fatal(err)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := Parse(text); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkSerializeV2(b *testing.B) {
	schema, rows := makeBenchmarkDataset(500)
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := SerializeCompactLlm(schema, rows); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkBinaryV3(b *testing.B) {
	schema, rows := makeBenchmarkDataset(500)
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		bin, err := SerializeBinary(schema, rows, CompressionNone)
		if err != nil {
			b.Fatal(err)
		}
		if _, err := DeserializeBinary(bin); err != nil {
			b.Fatal(err)
		}
	}
}

func makeEmployees1000() (Schema, []map[string]any) {
	schema := Schema{
		Name: "Employee",
		Fields: []FieldDefinition{
			{Name: "id", Type: TypeInteger},
			{Name: "name", Type: TypeString},
			{Name: "email", Type: TypeString},
			{Name: "department", Type: TypeString},
			{Name: "salary", Type: TypeFloat},
			{Name: "active", Type: TypeBoolean},
			{Name: "joined", Type: TypeTimestamp},
		},
	}
	base := time.Date(2024, 1, 1, 9, 0, 0, 0, time.UTC)
	depts := []string{"Engineering", "Product", "Operations", "Sales"}
	rows := make([]map[string]any, 1000)
	for i := 0; i < 1000; i++ {
		idStr := fmt.Sprintf("%d", i+1)
		rows[i] = map[string]any{
			"id":         int64(1001 + i),
			"name":       "Employee " + idStr,
			"email":      "employee" + idStr + "@company.example.com",
			"department": depts[i%4],
			"salary":     85000.0 + float64(i%50)*1250.5,
			"active":     i%5 != 0,
			"joined":     base.Add(time.Duration(i) * time.Hour),
		}
	}
	return schema, rows
}

func BenchmarkEmployees1000_V1Serialize(b *testing.B) {
	schema, rows := makeEmployees1000()
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := Serialize(schema, rows); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkEmployees1000_V1Parse(b *testing.B) {
	schema, rows := makeEmployees1000()
	txt, err := Serialize(schema, rows)
	if err != nil {
		b.Fatal(err)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := Parse(txt); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkEmployees1000_V2Serialize(b *testing.B) {
	schema, rows := makeEmployees1000()
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := SerializeCompactLlm(schema, rows); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkEmployees1000_V2Parse(b *testing.B) {
	schema, rows := makeEmployees1000()
	txt, err := SerializeCompactLlm(schema, rows)
	if err != nil {
		b.Fatal(err)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := Parse(txt); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkEmployees1000_BinaryV3Encode(b *testing.B) {
	schema, rows := makeEmployees1000()
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := SerializeBinary(schema, rows, CompressionNone); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkEmployees1000_BinaryV3Decode(b *testing.B) {
	schema, rows := makeEmployees1000()
	bin, err := SerializeBinary(schema, rows, CompressionNone)
	if err != nil {
		b.Fatal(err)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := DeserializeBinary(bin); err != nil {
			b.Fatal(err)
		}
	}
}
