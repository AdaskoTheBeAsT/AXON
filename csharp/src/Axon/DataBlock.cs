using System.Collections;
using System.Runtime.CompilerServices;

namespace Axon;

/// <summary>
/// High-performance data block using array-backed rows for cache-friendly access.
/// </summary>
public sealed class DataBlock
{
    private readonly Schema _schema;
    private readonly List<object?[]> _rows;
    private readonly RowList _rowList;

    /// <summary>
    /// Initializes a new instance of the <see cref="DataBlock"/> class.
    /// </summary>
    /// <param name="schema">The schema describing the block columns.</param>
    public DataBlock(Schema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        _schema = schema;
        SchemaName = schema.Name;
        var initialCapacity = schema.ExpectedRowCount > 0 ? Math.Min(schema.ExpectedRowCount, 1_000_000) : 16;
        _rows = new List<object?[]>(initialCapacity);
        _rowList = new RowList(_schema, _rows);
    }

    /// <summary>
    /// Gets the schema name for this data block.
    /// </summary>
    public string SchemaName { get; }

    /// <summary>
    /// Gets the schema describing the rows in this block.
    /// </summary>
    public Schema Schema => _schema;

    /// <summary>
    /// Gets the number of parsed rows in this block.
    /// </summary>
    public int Count => _rows.Count;

    /// <summary>
    /// Gets the rows in this block.
    /// </summary>
    public IReadOnlyList<Row> Rows => _rowList;

    /// <summary>
    /// Gets the raw array-backed rows for fast indexed access.
    /// </summary>
    internal List<object?[]> RawRows => _rows;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void AddRow(object?[] row) => _rows.Add(row);

    /// <summary>
    /// High-performance row accessor implementing dictionary interface.
    /// </summary>
    public readonly struct Row : IReadOnlyDictionary<string, object?>
    {
        private readonly Schema _schema;
        private readonly object?[] _values;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Row(Schema schema, object?[] values)
        {
            _schema = schema;
            _values = values;
        }

        /// <summary>
        /// Gets the number of fields in this row.
        /// </summary>
        public int Count => _values.Length;

        /// <summary>
        /// Gets the ordered field names of this row.
        /// </summary>
        public IEnumerable<string> Keys => _schema.Fields.Select(f => f.Name);

        /// <summary>
        /// Gets the ordered values of this row.
        /// </summary>
        public IEnumerable<object?> Values => _values;

        /// <summary>
        /// Gets the value at the specified column index.
        /// </summary>
        /// <param name="index">The 0-based column index.</param>
        public object? this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _values[index];
        }

        /// <summary>
        /// Gets the value for the specified field name, or <c>null</c> if not present.
        /// </summary>
        /// <param name="key">The field name.</param>
        public object? this[string key]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var idx = _schema.GetFieldIndex(key);
                return idx >= 0 && idx < _values.Length ? _values[idx] : null;
            }
        }

        /// <summary>
        /// Determines whether the schema contains the specified field name.
        /// </summary>
        /// <param name="key">The field name.</param>
        /// <returns><c>true</c> if the field exists; otherwise <c>false</c>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool ContainsKey(string key) => _schema.GetFieldIndex(key) >= 0;

        /// <summary>
        /// Attempts to get the value for the specified field name.
        /// </summary>
        /// <param name="key">The field name.</param>
        /// <param name="value">When this method returns, contains the field value if found.</param>
        /// <returns><c>true</c> if the field exists; otherwise <c>false</c>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetValue(string key, out object? value)
        {
            var idx = _schema.GetFieldIndex(key);
            if (idx >= 0 && idx < _values.Length)
            {
                value = _values[idx];
                return true;
            }

            value = null;
            return false;
        }

        /// <summary>
        /// Returns an enumerator over the key-value pairs in this row.
        /// </summary>
        /// <returns>A struct enumerator over the row fields.</returns>
        public Enumerator GetEnumerator() => new(_schema.Fields, _values);

        IEnumerator<KeyValuePair<string, object?>> IEnumerable<KeyValuePair<string, object?>>.GetEnumerator() => GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>
        /// Allocation-free enumerator for <see cref="Row"/>.
        /// </summary>
        public struct Enumerator : IEnumerator<KeyValuePair<string, object?>>
        {
            private readonly FieldDefinition[] _fields;
            private readonly object?[] _values;
            private int _index;

            internal Enumerator(FieldDefinition[] fields, object?[] values)
            {
                _fields = fields;
                _values = values;
                _index = -1;
            }

            /// <inheritdoc />
            public readonly KeyValuePair<string, object?> Current => new(_fields[_index].Name, _values[_index]);

            readonly object IEnumerator.Current => Current;

            /// <inheritdoc />
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext() => ++_index < _values.Length;

            /// <inheritdoc />
            public void Reset() => _index = -1;

            /// <inheritdoc />
            public readonly void Dispose()
            {
            }
        }
    }

    private sealed class RowList : IReadOnlyList<Row>
    {
        private readonly Schema _schema;
        private readonly List<object?[]> _rows;

        public RowList(Schema schema, List<object?[]> rows)
        {
            _schema = schema;
            _rows = rows;
        }

        public int Count => _rows.Count;

        public Row this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => new(_schema, _rows[index]);
        }

        public Enumerator GetEnumerator() => new(_schema, _rows);

        IEnumerator<Row> IEnumerable<Row>.GetEnumerator() => GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public struct Enumerator : IEnumerator<Row>
        {
            private readonly Schema _schema;
            private readonly List<object?[]> _rows;
            private int _index;

            internal Enumerator(Schema schema, List<object?[]> rows)
            {
                _schema = schema;
                _rows = rows;
                _index = -1;
            }

            public readonly Row Current => new(_schema, _rows[_index]);

            readonly object IEnumerator.Current => Current;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext() => ++_index < _rows.Count;

            public void Reset() => _index = -1;

            public readonly void Dispose()
            {
            }
        }
    }
}
