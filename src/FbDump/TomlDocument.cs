using Tomlyn;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace FbDump;

/// <summary>
/// A TOML document this reader refuses: what is wrong — tomllib's wording for a redefined key, Tomlyn's
/// for broken syntax — and where, as a 1-based line and column (0 when unknown).
/// </summary>
internal sealed class TomlDocumentException(string message, int line = 0, int column = 0) : Exception(message)
{
    public int Line { get; } = line;

    public int Column { get; } = column;

    /// <summary>The message in tomllib's shape: "Cannot overwrite a value (at line 2, column 11)".</summary>
    public string Description => Line > 0 ? $"{Message} (at line {Line}, column {Column})" : Message;
}

/// <summary>
/// Reads a TOML document into nested tables the way Python's tomllib did for fb-dump 1.x — a superset of
/// what tomllib accepted, EXCEPT for the labelled known divergences (the <c>Known_divergence_</c> tests
/// in LayoutTomlTests), where the two differ in either direction. layout.py handed tomllib's output
/// straight to from_dict, so the shape of the result and — above all — the rules against redefining a
/// key have to be the same. This is the document-building half of
/// <c>tomllib/_parser.py</c> (<c>loads</c>, <c>Flags</c>, <c>NestedDict</c>, <c>create_dict_rule</c>,
/// <c>create_list_rule</c>, <c>key_value_rule</c>, <c>parse_inline_table</c>), running over Tomlyn's
/// syntax tree: Tomlyn 2.11's own semantic check lets a "[header]" through when the key it redefines
/// is not the last entry of its table, and its model deserializer does not check at all.
/// </summary>
internal static class TomlDocument
{
    /// <summary>
    /// The root table. A table is a <see cref="Dictionary{TKey,TValue}"/> in document order, an array a
    /// <see cref="List{T}"/>, a scalar a <see cref="string"/>, <see cref="long"/>, <see cref="double"/>
    /// or <see cref="bool"/> (date-times keep Tomlyn's own type).
    /// </summary>
    /// <exception cref="TomlDocumentException">The text is not TOML, or redefines a key.</exception>
    public static Dictionary<string, object> Parse(string toml)
    {
        DocumentSyntax syntax;
        try
        {
            syntax = SyntaxParser.Parse(toml, sourceName: null, validate: false);
        }
        catch (ArgumentOutOfRangeException)
        {
            // Tomlyn 2.11's parser throws this instead of reporting a diagnostic when a "\u"/"\U" escape
            // runs off the end of the input. Say what tomllib says about it.
            throw new TomlDocumentException("Unterminated string (at end of document)");
        }
        catch (TomlException ex)
        {
            // Tomlyn reports its nesting limit by throwing rather than by a diagnostic.
            throw new TomlDocumentException(ex.Diagnostics?.FirstOrDefault()?.Message ?? ex.Message, ex.Line ?? 0, ex.Column ?? 0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A parser defect on malformed input: refuse the document rather than crash on it.
            throw new TomlDocumentException(ex.Message);
        }
        if (syntax.HasErrors)
        {
            var error = syntax.Diagnostics.First(diagnostic => diagnostic.Kind == DiagnosticMessageKind.Error);
            throw new TomlDocumentException(error.Message, error.Span.Start.Line + 1, error.Span.Start.Column + 1);
        }
        return Builder.Load(syntax);
    }

    // The document builder — tomllib/_parser.py, class for class.
    // Tomlyn annotates every node, key and value of its tree as nullable; on a tree that has no syntax
    // error they are all set, hence the "!".
    private sealed class Builder
    {
        // Flags that map to parsed keys/namespaces.
        private const int Frozen = 0;       // Marks an immutable namespace (inline array or inline table).
        private const int ExplicitNest = 1; // Marks a nest that has been explicitly created and can no longer be opened using the "[table]" syntax.

        // The parsed content of the TOML document.
        private readonly Dictionary<string, object> data = new();

        private readonly Flags flags = new();

        // Statement by statement, as tomllib reads them: the root key/values, then each header and its own.
        public static Dictionary<string, object> Load(DocumentSyntax syntax)
        {
            var builder = new Builder();
            var header = Array.Empty<string>();
            foreach (var pair in syntax.KeyValues)
            {
                builder.KeyValue(pair!, header);
            }
            foreach (var table in syntax.Tables)
            {
                builder.flags.FinalizePending();
                header = table is TableArraySyntax ? builder.CreateList(table) : builder.CreateDict(table);
                foreach (var pair in table.Items)
                {
                    builder.KeyValue(pair!, header);
                }
            }
            return builder.data;
        }

        // create_dict_rule: "[a.b]" opens a.b for what follows — unless it was declared already, is
        // frozen, or holds a value.
        private string[] CreateDict(TableSyntaxBase table)
        {
            var key = Key(table.Name!);
            if (flags.Is(key, ExplicitNest) || flags.Is(key, Frozen))
            {
                throw Fail($"Cannot declare {PythonRepr.Tuple(key)} twice", table.Name!);
            }
            flags.Set(key, ExplicitNest, below: false);
            try
            {
                Nest(data, key);
            }
            catch (NoNestException)
            {
                throw Fail("Cannot overwrite a value", table.Name!);
            }
            return key;
        }

        // create_list_rule: "[[a.b]]" appends an empty table to the array a.b and opens it.
        private string[] CreateList(TableSyntaxBase table)
        {
            var key = Key(table.Name!);
            if (flags.Is(key, Frozen))
            {
                throw Fail($"Cannot mutate immutable namespace {PythonRepr.Tuple(key)}", table.Name!);
            }
            // Free the namespace now that it points to another empty list item...
            flags.UnsetAll(key);
            // ...but this key precisely is still prohibited from table declaration
            flags.Set(key, ExplicitNest, below: false);
            try
            {
                AppendNestToList(key);
            }
            catch (NoNestException)
            {
                throw Fail("Cannot overwrite a value", table.Name!);
            }
            return key;
        }

        // key_value_rule: "a.b = v" writes v into a.b of the current table.
        private void KeyValue(KeyValueSyntax pair, string[] header)
        {
            var key = Key(pair.Key!);
            var value = ReadValue(pair.Value!);
            var keyStem = key[^1];
            string[] absoluteParent = [.. header, .. key[..^1]];

            // Check that dotted key syntax does not redefine an existing table; the tables it creates
            // can't be opened by the table syntax in following sections.
            for (var i = 1; i < key.Length; i++)
            {
                string[] container = [.. header, .. key[..i]];
                if (flags.Is(container, ExplicitNest))
                {
                    throw Fail($"Cannot redefine namespace {PythonRepr.Tuple(container)}", pair.Value!);
                }
                flags.AddPending(container, ExplicitNest);
            }

            if (flags.Is(absoluteParent, Frozen))
            {
                throw Fail($"Cannot mutate immutable namespace {PythonRepr.Tuple(absoluteParent)}", pair.Value!);
            }

            Dictionary<string, object> nest;
            try
            {
                nest = Nest(data, absoluteParent);
            }
            catch (NoNestException)
            {
                throw Fail("Cannot overwrite a value", pair.Value!);
            }
            if (nest.ContainsKey(keyStem))
            {
                throw Fail("Cannot overwrite a value", pair.Value!);
            }
            // Mark inline table and array namespaces recursively immutable
            if (value is Dictionary<string, object> or List<object>)
            {
                flags.Set([.. header, .. key], Frozen, below: true);
            }
            nest[keyStem] = value;
        }

        // NestedDict.get_or_create_nest: the table at `key`, created on the way. Inside an array of
        // tables the last element is the open one.
        private static Dictionary<string, object> Nest(Dictionary<string, object> root, string[] key, bool accessLists = true)
        {
            object container = root;
            foreach (var part in key)
            {
                var table = (Dictionary<string, object>)container;
                if (!table.TryGetValue(part, out var next))
                {
                    table[part] = next = new Dictionary<string, object>();
                }
                container = next;
                if (accessLists && container is List<object> list)
                {
                    container = list[^1];
                }
                if (container is not Dictionary<string, object> open)
                {
                    throw new NoNestException(); // "There is no nest behind this key"
                }
                container = open;
            }
            return (Dictionary<string, object>)container;
        }

        // NestedDict.append_nest_to_list
        private void AppendNestToList(string[] key)
        {
            var container = Nest(data, key[..^1]);
            if (container.TryGetValue(key[^1], out var existing))
            {
                if (existing is not List<object> list)
                {
                    throw new NoNestException(); // "An object other than list found behind this key"
                }
                list.Add(new Dictionary<string, object>());
            }
            else
            {
                container[key[^1]] = new List<object> { new Dictionary<string, object>() };
            }
        }

        // parse_inline_table: a namespace of its own, closed the moment it is written. It tracks its
        // own frozen namespaces and names its own kind of duplicate.
        private static Dictionary<string, object> ReadInlineTable(InlineTableSyntax node)
        {
            var table = new Dictionary<string, object>();
            var flags = new Flags();
            foreach (var item in node.Items)
            {
                var pair = item!.KeyValue!;
                var key = Key(pair.Key!);
                var value = ReadValue(pair.Value!);
                if (flags.Is(key, Frozen))
                {
                    throw Fail($"Cannot mutate immutable namespace {PythonRepr.Tuple(key)}", pair.Value!);
                }
                Dictionary<string, object> nest;
                try
                {
                    nest = Nest(table, key[..^1], accessLists: false);
                }
                catch (NoNestException)
                {
                    throw Fail("Cannot overwrite a value", pair.Value!);
                }
                if (nest.ContainsKey(key[^1]))
                {
                    throw Fail($"Duplicate inline table key {PythonRepr.Text(key[^1])}", pair.Value!);
                }
                nest[key[^1]] = value;
                if (value is Dictionary<string, object> or List<object>)
                {
                    flags.Set(key, Frozen, below: true);
                }
            }
            return table;
        }

        // A key is the tuple of its parts, unquoted: a.b, "c.d".e.
        private static string[] Key(KeySyntax key) =>
            [Part(key.Key!), .. key.DotKeys.Select(item => Part(item!.Key!))];

        private static string Part(BareKeyOrStringValueSyntax part) =>
            part is StringValueSyntax quoted ? quoted.Value! : ((BareKeySyntax)part).Key!.Text!;

        private static object ReadValue(ValueSyntax value) => value switch
        {
            StringValueSyntax text => text.Value!,
            IntegerValueSyntax integer => integer.Value,
            FloatValueSyntax number => number.Value,
            BooleanValueSyntax boolean => boolean.Value,
            DateTimeValueSyntax dateTime => dateTime.Value,
            ArraySyntax array => new List<object>(array.Items.Select(item => ReadValue(item!.Value!))),
            InlineTableSyntax inline => ReadInlineTable(inline),
            _ => throw new InvalidOperationException($"unexpected {value.GetType().Name} in a TOML value"),
        };

        // tomllib points just past what it had just read — past the value for a key/value pair, past
        // the name for a header. Tomlyn's End is the last character itself (0-based), hence the +2.
        private static TomlDocumentException Fail(string message, SyntaxNode after) =>
            new(message, after.Span.End.Line + 1, after.Span.End.Column + 2);

        // Python: KeyError("There is no nest behind this key"), turned into tomllib's message by the caller.
        private sealed class NoNestException : Exception;
    }

    // tomllib Flags: per key path, which flags were set on the path itself and which on everything below it.
    private sealed class Flags
    {
        private sealed class Entry
        {
            public readonly HashSet<int> Own = new();

            public readonly HashSet<int> Below = new();

            public readonly Dictionary<string, Entry> Nested = new();
        }

        private readonly Dictionary<string, Entry> root = new();

        private readonly List<(string[] Key, int Flag)> pending = new();

        public void AddPending(string[] key, int flag) => pending.Add((key, flag));

        public void FinalizePending()
        {
            foreach (var (key, flag) in pending)
            {
                Set(key, flag, below: false);
            }
            pending.Clear();
        }

        public void UnsetAll(string[] key)
        {
            var entries = root;
            foreach (var part in key[..^1])
            {
                if (!entries.TryGetValue(part, out var entry))
                {
                    return;
                }
                entries = entry.Nested;
            }
            entries.Remove(key[^1]);
        }

        public void Set(string[] key, int flag, bool below)
        {
            var entries = root;
            foreach (var part in key[..^1])
            {
                if (!entries.TryGetValue(part, out var entry))
                {
                    entries[part] = entry = new Entry();
                }
                entries = entry.Nested;
            }
            if (!entries.TryGetValue(key[^1], out var last))
            {
                entries[key[^1]] = last = new Entry();
            }
            (below ? last.Below : last.Own).Add(flag);
        }

        public bool Is(string[] key, int flag)
        {
            if (key.Length == 0)
            {
                return false; // the document root has no flags
            }
            var entries = root;
            foreach (var part in key[..^1])
            {
                if (!entries.TryGetValue(part, out var entry))
                {
                    return false;
                }
                if (entry.Below.Contains(flag))
                {
                    return true;
                }
                entries = entry.Nested;
            }
            return entries.TryGetValue(key[^1], out var last) && (last.Own.Contains(flag) || last.Below.Contains(flag));
        }
    }
}
