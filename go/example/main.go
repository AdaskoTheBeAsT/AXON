package main

import (
	"fmt"
	"log"
	"time"

	"github.com/axon/axon"
)

func main() {
	// 1. Legacy @schema / @data format
	legacyData := `
@schema User
id:I
name:S
email:S
active:B
age:I?
@end

@data User[3]
1|Alice|alice@example.com|1|28
2|Bob|bob@example.com|0|_
3|Carol|carol@example.com|1|35
@end
`
	legacyRes, err := axon.Parse(legacyData)
	if err != nil {
		log.Fatal(err)
	}
	fmt.Printf("=== Legacy ===\nParsed %d schema(s), %d row(s)\n\n",
		len(legacyRes.Schemas), len(legacyRes.DataBlocks[0].Rows))

	// 2. Build a dataset and demonstrate v1, v2 CompactLlm, and Binary v3
	schema := axon.Schema{
		Name: "Employee",
		Fields: []axon.FieldDefinition{
			{Name: "id", Type: axon.TypeInteger},
			{Name: "name", Type: axon.TypeString},
			{Name: "dept", Type: axon.TypeString},
			{Name: "salary", Type: axon.TypeDecimal},
			{Name: "active", Type: axon.TypeBoolean},
			{Name: "hired", Type: axon.TypeTimestamp},
		},
	}

	base := time.Date(2025, 3, 1, 9, 0, 0, 0, time.UTC)
	rows := []map[string]any{
		{"id": int64(100), "name": "Alice", "dept": "Engineering", "salary": 135000.50, "active": true, "hired": base},
		{"id": int64(101), "name": "Bob", "dept": "Engineering", "salary": 128000.00, "active": true, "hired": base.Add(1 * time.Hour)},
		{"id": int64(102), "name": "Carol", "dept": "Operations", "salary": 115000.25, "active": true, "hired": base.Add(2 * time.Hour)},
		{"id": int64(103), "name": "Dave", "dept": "Engineering", "salary": 142000.75, "active": false, "hired": base.Add(3 * time.Hour)},
		{"id": int64(104), "name": "Eve", "dept": "Operations", "salary": 118500.00, "active": true, "hired": base.Add(4 * time.Hour)},
		{"id": int64(105), "name": "Frank", "dept": "Engineering", "salary": 139000.00, "active": true, "hired": base.Add(5 * time.Hour)},
	}

	v1Text, err := axon.Serialize(schema, rows)
	if err != nil {
		log.Fatal(err)
	}
	fmt.Printf("=== AXON v1 (%d bytes) ===\n%s\n", len(v1Text), v1Text)

	v2Text, err := axon.SerializeCompactLlm(schema, rows)
	if err != nil {
		log.Fatal(err)
	}
	fmt.Printf("=== AXON v2 CompactLlm (%d bytes) ===\n%s\n", len(v2Text), v2Text)

	v2Res, err := axon.Parse(v2Text)
	if err != nil {
		log.Fatal(err)
	}
	fmt.Printf("v2 round-trip rows: %d (last employee: %v, dept=%v)\n\n",
		len(v2Res.DataBlocks[0].Rows),
		v2Res.DataBlocks[0].Rows[5]["name"],
		v2Res.DataBlocks[0].Rows[5]["dept"])

	rawBin, err := axon.SerializeBinary(schema, rows, axon.CompressionNone)
	if err != nil {
		log.Fatal(err)
	}
	gzBin, err := axon.SerializeBinary(schema, rows, axon.CompressionGZip)
	if err != nil {
		log.Fatal(err)
	}
	binRes, err := axon.DeserializeBinary(gzBin)
	if err != nil {
		log.Fatal(err)
	}
	fmt.Printf("=== Columnar Binary v3 ===\nRaw: %d bytes, GZip: %d bytes, Decoded rows: %d\n",
		len(rawBin), len(gzBin), len(binRes.DataBlocks[0].Rows))
}
