using System.Collections;
using System.Globalization;
using System.Text;
using Tomlyn;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Backseat.Core.Config;

/// <summary>
/// Ordered table of parsed TOML values. Long/double/string/bool match the raw
/// value shapes tomllib exposes to Python config code.
/// </summary>
public sealed class TomlTableData : IEnumerable<KeyValuePair<string, object?>>
{
    private readonly List<string> _order = [];
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

    public int Count => _order.Count;

    public IReadOnlyList<string> Keys => _order;

    public bool ContainsKey(string key) => _values.ContainsKey(key);

    public bool TryGetValue(string key, out object? value) => _values.TryGetValue(key, out value);

    public void Set(string key, object? value)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!_values.ContainsKey(key))
        {
            _order.Add(key);
        }

        _values[key] = value;
    }

    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!_values.Remove(key))
        {
            return false;
        }

        _order.Remove(key);
        return true;
    }

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
    {
        foreach (string key in _order)
        {
            yield return new KeyValuePair<string, object?>(key, _values[key]);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Tomlyn syntax-tree TOML document with comment- and formatting-preserving patches.
/// </summary>
public sealed class TomlConfigDocument
{
    private readonly DocumentSyntax _syntax;

    internal TomlConfigDocument(DocumentSyntax syntax, TomlTableData root)
    {
        _syntax = syntax;
        Root = root;
    }

    public TomlTableData Root { get; }

    public bool HasTable(string section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return FindTable(section) is not null || FindModelTable(SplitSectionPath(section)) is not null;
    }

    /// <summary>Removes explicit [section] table(s) while preserving all other tables, comments, and formatting.</summary>
    public bool RemoveTable(string section)
    {
        ArgumentException.ThrowIfNullOrEmpty(section);

        var tables = new List<TableSyntax>();
        var matches = new List<TableSyntax>();
        foreach (TableSyntax? table in _syntax.Tables)
        {
            if (table is null)
            {
                continue;
            }

            tables.Add(table);
            string name = string.Join(".", DecodeKeyPath(table.Name));
            if (string.Equals(name, section, StringComparison.Ordinal))
            {
                matches.Add(table);
            }
        }

        if (matches.Count == 0)
        {
            return false;
        }

        var prependToNext = new Dictionary<TableSyntax, List<SyntaxTrivia>>();
        var carryToDocument = new List<SyntaxTrivia>();
        foreach (TableSyntax table in matches)
        {
            var carried = new List<SyntaxTrivia>();
            if (table.LeadingTrivia is { Count: > 0 } leading)
            {
                carried.AddRange(leading);
            }

            SyntaxToken? lastToken = table.Tokens(false).OfType<SyntaxToken>().LastOrDefault();
            if (lastToken is not null
                && lastToken.TokenKind == TokenKind.NewLine
                && lastToken.TrailingTrivia is { Count: > 0 } trailing)
            {
                carried.AddRange(trailing);
            }

            if (carried.Count == 0)
            {
                continue;
            }

            int index = tables.FindIndex(candidate => ReferenceEquals(candidate, table));
            TableSyntax? next = null;
            for (int i = index + 1; i < tables.Count; i++)
            {
                if (!matches.Contains(tables[i]))
                {
                    next = tables[i];
                    break;
                }
            }

            if (next is not null)
            {
                if (!prependToNext.TryGetValue(next, out List<SyntaxTrivia>? pending))
                {
                    pending = [];
                    prependToNext[next] = pending;
                }

                pending.AddRange(carried);
                continue;
            }

            TableSyntax? previous = null;
            for (int i = index - 1; i >= 0; i--)
            {
                if (!matches.Contains(tables[i]))
                {
                    previous = tables[i];
                    break;
                }
            }

            SyntaxToken? previousLast = previous?.Tokens(false).OfType<SyntaxToken>().LastOrDefault();
            if (previousLast is not null)
            {
                previousLast.TrailingTrivia ??= [];
                previousLast.TrailingTrivia.AddRange(carried);
            }
            else
            {
                carryToDocument.AddRange(carried);
            }
        }

        foreach (TableSyntax table in matches)
        {
            _syntax.Tables.RemoveChild(table);
        }

        foreach (KeyValuePair<TableSyntax, List<SyntaxTrivia>> pair in prependToNext)
        {
            pair.Key.LeadingTrivia ??= [];
            pair.Key.LeadingTrivia.InsertRange(0, pair.Value);
        }

        if (carryToDocument.Count > 0)
        {
            _syntax.LeadingTrivia ??= [];
            _syntax.LeadingTrivia.AddRange(carryToDocument);
        }

        RemoveModelTable(section);
        return true;
    }

    public IReadOnlyList<string> Keys(string section)
    {
        ArgumentNullException.ThrowIfNull(section);
        TableSyntax? table = FindTable(section);
        if (table is null)
        {
            TomlTableData? model = FindModelTable(SplitSectionPath(section));
            return model is null ? [] : [.. model.Keys];
        }

        var keys = new List<string>();
        foreach (KeyValueSyntax? kv in table.Items)
        {
            if (kv is null)
            {
                continue;
            }

            List<string> parts = DecodeKeyPath(kv.Key);
            if (parts.Count > 0)
            {
                keys.Add(string.Join(".", parts));
            }
        }

        return keys;
    }

    public void SetValue(string section, string key, object? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(section);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);

        string eol = DocumentEol();
        ValueSyntax valueNode = CreateValueNode(value);
        TableSyntax? table = FindTable(section);

        if (table is not null)
        {
            KeyValueSyntax? existing = FindItem(table, key);
            if (existing is not null)
            {
                if (existing.Value is not null)
                {
                    CopyValueTrivia(existing.Value, valueNode);
                }

                existing.Value = valueNode;
            }
            else
            {
                InsertIntoTable(table, key, valueNode, eol);
            }
        }
        else if (!TrySetRootSectionValue(section, key, valueNode, eol))
        {
            AppendTable(section, key, valueNode, eol);
        }

        UpdateModel(section, key, NormalizeRaw(value));
    }

    private bool TrySetRootSectionValue(
        string section,
        string key,
        ValueSyntax valueNode,
        string eol)
    {
        List<string> sectionParts = SplitSectionPath(section);
        if (sectionParts.Count == 0)
        {
            return false;
        }

        // Inline-table definition at root, optionally with nested inline tables.
        foreach (KeyValueSyntax? kv in _syntax.KeyValues)
        {
            if (kv is null)
            {
                continue;
            }

            List<string> path = DecodeKeyPath(kv.Key);
            if (path.Count == 0
                || path.Count > sectionParts.Count
                || !IsPathPrefix(path, sectionParts)
                || kv.Value is not InlineTableSyntax inline)
            {
                continue;
            }

            InlineTableSyntax? target = inline;
            for (int index = path.Count; index < sectionParts.Count && target is not null; index++)
            {
                target = FindInlineChildTable(target, sectionParts[index]);
            }

            if (target is not null)
            {
                SetInlineTableValue(target, key, valueNode);
                return true;
            }
        }

        // Root dotted-key group such as llm.max_turns = 20.
        bool hasDottedGroup = false;
        KeyValueSyntax? matching = null;
        foreach (KeyValueSyntax? kv in _syntax.KeyValues)
        {
            if (kv is null)
            {
                continue;
            }

            List<string> path = DecodeKeyPath(kv.Key);
            if (path.Count <= sectionParts.Count
                || !IsPathPrefix(sectionParts, path))
            {
                continue;
            }

            hasDottedGroup = true;
            if (path.Count == sectionParts.Count + 1
                && string.Equals(path[^1], key, StringComparison.Ordinal))
            {
                matching = kv;
                break;
            }
        }

        if (matching is not null)
        {
            if (matching.Value is not null)
            {
                CopyValueTrivia(matching.Value, valueNode);
            }

            matching.Value = valueNode;
            return true;
        }

        if (hasDottedGroup)
        {
            List<string> keyPath = [.. sectionParts, key];
            var added = new KeyValueSyntax(CreateKeySyntax(keyPath), valueNode)
            {
                EndOfLineToken = new SyntaxToken(TokenKind.NewLine, eol),
            };
            _syntax.KeyValues.Add(added);
            return true;
        }

        foreach (KeyValueSyntax? kv in _syntax.KeyValues)
        {
            if (kv is null)
            {
                continue;
            }

            List<string> path = DecodeKeyPath(kv.Key);
            if (path.Count == sectionParts.Count && IsPathPrefix(path, sectionParts))
            {
                throw new ConfigValidationException(
                    $"Config section '{section}' is already defined as a non-table value");
            }
        }

        return false;
    }

    private static void SetInlineTableValue(
        InlineTableSyntax inline,
        string key,
        ValueSyntax valueNode)
    {
        InlineTableItemSyntax? last = null;
        foreach (InlineTableItemSyntax? item in inline.Items)
        {
            if (item is null)
            {
                continue;
            }

            last = item;
            KeyValueSyntax? kv = item.KeyValue;
            if (kv is null)
            {
                continue;
            }

            List<string> parts = DecodeKeyPath(kv.Key);
            if (parts.Count == 1 && string.Equals(parts[0], key, StringComparison.Ordinal))
            {
                if (kv.Value is not null)
                {
                    CopyValueTrivia(kv.Value, valueNode);
                }

                kv.Value = valueNode;
                return;
            }
        }

        if (last is not null)
        {
            last.Comma ??= new SyntaxToken(TokenKind.Comma, ", ");
        }

        var added = new KeyValueSyntax(key, valueNode);
        inline.Items.Add(new InlineTableItemSyntax(added));
    }

    private static InlineTableSyntax? FindInlineChildTable(InlineTableSyntax parent, string segment)
    {
        foreach (InlineTableItemSyntax? item in parent.Items)
        {
            KeyValueSyntax? kv = item?.KeyValue;
            if (kv is null)
            {
                continue;
            }

            List<string> parts = DecodeKeyPath(kv.Key);
            if (parts.Count == 1
                && string.Equals(parts[0], segment, StringComparison.Ordinal)
                && kv.Value is InlineTableSyntax nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static KeySyntax CreateKeySyntax(IReadOnlyList<string> parts)
    {
        var key = new KeySyntax(parts[0]);
        for (int index = 1; index < parts.Count; index++)
        {
            key.DotKeys.Add(new DottedKeyItemSyntax(parts[index]));
        }

        return key;
    }

    private static List<string> SplitSectionPath(string section)
    {
        return [.. section.Split('.', StringSplitOptions.RemoveEmptyEntries)];
    }

    private static bool IsPathPrefix(IReadOnlyList<string> prefix, IReadOnlyList<string> path)
    {
        if (prefix.Count > path.Count)
        {
            return false;
        }

        for (int index = 0; index < prefix.Count; index++)
        {
            if (!string.Equals(prefix[index], path[index], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private TomlTableData? FindModelTable(IReadOnlyList<string> parts)
    {
        object? current = Root;
        foreach (string part in parts)
        {
            if (current is not TomlTableData table
                || !table.TryGetValue(part, out object? next))
            {
                return null;
            }

            current = next;
        }

        return current as TomlTableData;
    }

    public string ToToml() => _syntax.ToString();

    private void UpdateModel(string section, string key, object? value)
    {
        List<string> parts = SplitSectionPath(section);
        TomlTableData table = EnsureTable(Root, parts);
        table.Set(key, value);
    }

    private void RemoveModelTable(string section)
    {
        List<string> parts = SplitSectionPath(section);
        if (parts.Count == 0)
        {
            return;
        }

        TomlTableData? parent = Root;
        for (int index = 0; index < parts.Count - 1; index++)
        {
            if (parent is null
                || !parent.TryGetValue(parts[index], out object? next)
                || next is not TomlTableData nextTable)
            {
                return;
            }

            parent = nextTable;
        }

        parent?.Remove(parts[^1]);
    }

    private TableSyntax? FindTable(string section)
    {
        foreach (TableSyntax? table in _syntax.Tables)
        {
            if (table is null)
            {
                continue;
            }

            string name = string.Join(".", DecodeKeyPath(table.Name));
            if (string.Equals(name, section, StringComparison.Ordinal))
            {
                return table;
            }
        }

        return null;
    }

    private static KeyValueSyntax? FindItem(TableSyntax table, string key)
    {
        foreach (KeyValueSyntax? kv in table.Items)
        {
            if (kv is null)
            {
                continue;
            }

            List<string> parts = DecodeKeyPath(kv.Key);
            if (parts.Count == 1 && string.Equals(parts[0], key, StringComparison.Ordinal))
            {
                return kv;
            }
        }

        return null;
    }

    private void AppendTable(string section, string key, ValueSyntax valueNode, string eol)
    {
        EnsureBlankLineSeparator(eol);

        var table = new TableSyntax(CreateKeySyntax(SplitSectionPath(section)))
        {
            EndOfLineToken = new SyntaxToken(TokenKind.NewLine, eol),
        };

        var kv = new KeyValueSyntax(key, valueNode)
        {
            EndOfLineToken = new SyntaxToken(TokenKind.NewLine, eol),
        };

        table.Items.Add(kv);
        _syntax.Tables.Add(table);
    }

    private static void InsertIntoTable(TableSyntax table, string key, ValueSyntax valueNode, string eol)
    {
        KeyValueSyntax? last = null;
        foreach (KeyValueSyntax? item in table.Items)
        {
            if (item is not null)
            {
                last = item;
            }
        }

        string tableEol = eol;
        if (last is not null)
        {
            SyntaxToken? lastEol = last.EndOfLineToken;
            if (lastEol is null || string.IsNullOrEmpty(lastEol.Text))
            {
                lastEol = new SyntaxToken(TokenKind.NewLine, tableEol);
                last.EndOfLineToken = lastEol;
            }
            else
            {
                tableEol = lastEol.Text;
            }

            var kv = new KeyValueSyntax(key, valueNode)
            {
                EndOfLineToken = new SyntaxToken(TokenKind.NewLine, tableEol),
            };

            MoveTrailingTrivia(lastEol, kv.EndOfLineToken);
            table.Items.Add(kv);
            return;
        }

        SyntaxToken? headerEol = table.EndOfLineToken;
        if (headerEol is null || string.IsNullOrEmpty(headerEol.Text))
        {
            headerEol = new SyntaxToken(TokenKind.NewLine, tableEol);
            table.EndOfLineToken = headerEol;
        }
        else
        {
            tableEol = headerEol.Text;
        }

        var first = new KeyValueSyntax(key, valueNode)
        {
            EndOfLineToken = new SyntaxToken(TokenKind.NewLine, tableEol),
        };

        MoveTrailingTrivia(headerEol, first.EndOfLineToken);
        table.Items.Add(first);
    }

    private static void MoveTrailingTrivia(SyntaxToken from, SyntaxToken to)
    {
        if (from.TrailingTrivia is { Count: > 0 } trivia)
        {
            to.TrailingTrivia = trivia;
            from.TrailingTrivia = null;
        }
    }

    private void EnsureBlankLineSeparator(string eol)
    {
        string rendered = _syntax.ToString();
        if (rendered.Length == 0)
        {
            return;
        }

        if (!rendered.EndsWith('\n'))
        {
            AppendNewLineTrivia(eol);
            rendered += eol;
        }

        bool hasBlankLine = rendered.EndsWith("\n\n", StringComparison.Ordinal)
            || rendered.EndsWith("\r\n\r\n", StringComparison.Ordinal);
        if (!hasBlankLine)
        {
            AppendNewLineTrivia(eol);
        }
    }

    private void AppendNewLineTrivia(string eol)
    {
        SyntaxToken? lastToken = _syntax.Tokens(true).OfType<SyntaxToken>().LastOrDefault();
        if (lastToken is null)
        {
            return;
        }

        lastToken.TrailingTrivia ??= [];
        lastToken.TrailingTrivia.Add(new SyntaxTrivia(TokenKind.NewLine, eol));
    }

    private string DocumentEol()
    {
        foreach (SyntaxToken token in _syntax.Tokens(false).OfType<SyntaxToken>())
        {
            if (token.TokenKind == TokenKind.NewLine && !string.IsNullOrEmpty(token.Text))
            {
                return token.Text;
            }
        }

        return "\n";
    }

    private static void CopyValueTrivia(ValueSyntax oldValue, ValueSyntax newValue)
    {
        newValue.LeadingTrivia = oldValue.LeadingTrivia;
        newValue.TrailingTrivia = oldValue.TrailingTrivia;

        List<SyntaxToken> oldTokens = oldValue.Tokens(false).OfType<SyntaxToken>().ToList();
        List<SyntaxToken> newTokens = newValue.Tokens(false).OfType<SyntaxToken>().ToList();
        if (oldTokens.Count == 0 || newTokens.Count == 0)
        {
            return;
        }

        newTokens[0].LeadingTrivia = oldTokens[0].LeadingTrivia;
        newTokens[^1].TrailingTrivia = oldTokens[^1].TrailingTrivia;
    }

    private static ValueSyntax CreateValueNode(object value)
    {
        switch (value)
        {
            case string text:
                return new StringValueSyntax(text)
                {
                    Token = new SyntaxToken(TokenKind.String, TomlConfigCodec.FormatBasicString(text)),
                };
            case bool flag:
                return new BooleanValueSyntax(flag)
                {
                    Token = new SyntaxToken(flag ? TokenKind.True : TokenKind.False, flag ? "true" : "false"),
                };
            case int number:
                return CreateIntegerNode(number);
            case long number:
                return CreateIntegerNode(number);
            case double number:
                return CreateFloatNode(number);
            case float number:
                return CreateFloatNode(number);
            default:
                throw new ConfigValidationException($"Unsupported TOML value type: {value.GetType().Name}");
        }
    }

    private static IntegerValueSyntax CreateIntegerNode(long value)
    {
        return new IntegerValueSyntax(value)
        {
            Token = new SyntaxToken(TokenKind.Integer, value.ToString(CultureInfo.InvariantCulture)),
        };
    }

    private static FloatValueSyntax CreateFloatNode(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ConfigValidationException("Float values must be finite");
        }

        return new FloatValueSyntax(value)
        {
            Token = new SyntaxToken(TokenKind.Float, TomlConfigCodec.FormatFloat(value)),
        };
    }

    private static object? NormalizeRaw(object? value)
    {
        return value switch
        {
            int number => (long)number,
            float number => (double)number,
            _ => value,
        };
    }

    internal static List<string> DecodeKeyPath(KeySyntax? key)
    {
        var parts = new List<string>();
        if (key is null)
        {
            return parts;
        }

        if (key.Key is not null)
        {
            parts.Add(DecodeKeyPart(key.Key));
        }

        if (key.DotKeys is not null)
        {
            foreach (DottedKeyItemSyntax? item in key.DotKeys)
            {
                if (item?.Key is not null)
                {
                    parts.Add(DecodeKeyPart(item.Key));
                }
            }
        }

        return parts;
    }

    private static string DecodeKeyPart(BareKeyOrStringValueSyntax key)
    {
        return key switch
        {
            BareKeySyntax bare => bare.Key?.Text ?? string.Empty,
            StringValueSyntax str => str.Value ?? string.Empty,
            _ => key.ToString().Trim(),
        };
    }

    internal static object? ConvertValue(ValueSyntax? value)
    {
        switch (value)
        {
            case StringValueSyntax str:
                return str.Value ?? string.Empty;
            case IntegerValueSyntax integer:
                return integer.Value;
            case FloatValueSyntax number:
                return number.Value;
            case BooleanValueSyntax flag:
                return flag.Value;
            case DateTimeValueSyntax dateTime:
                return dateTime.Value;
            case ArraySyntax array:
            {
                var items = new List<object?>();
                foreach (ArrayItemSyntax? item in array.Items)
                {
                    items.Add(ConvertValue(item?.Value));
                }

                return items;
            }

            case InlineTableSyntax inline:
            {
                var table = new TomlTableData();
                foreach (InlineTableItemSyntax? item in inline.Items)
                {
                    KeyValueSyntax? kv = item?.KeyValue;
                    if (kv is not null)
                    {
                        AddKeyValue(table, kv);
                    }
                }

                return table;
            }

            default:
                return null;
        }
    }

    internal static void AddKeyValue(TomlTableData table, KeyValueSyntax kv)
    {
        List<string> parts = DecodeKeyPath(kv.Key);
        if (parts.Count == 0)
        {
            return;
        }

        TomlTableData target = parts.Count == 1 ? table : EnsureTable(table, parts, parts.Count - 1);
        target.Set(parts[^1], ConvertValue(kv.Value));
    }

    internal static TomlTableData EnsureTable(TomlTableData root, IReadOnlyList<string> path, int? length = null)
    {
        TomlTableData current = root;
        int count = length ?? path.Count;
        for (int i = 0; i < count; i++)
        {
            string segment = path[i];
            if (current.TryGetValue(segment, out object? existing) && existing is TomlTableData existingTable)
            {
                current = existingTable;
            }
            else
            {
                var created = new TomlTableData();
                current.Set(segment, created);
                current = created;
            }
        }

        return current;
    }
}

/// <summary>
/// Comment-preserving TOML codec built on Tomlyn's full-fidelity syntax tree.
/// </summary>
public static class TomlConfigCodec
{
    public static TomlConfigDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        DocumentSyntax syntax;
        try
        {
            syntax = SyntaxParser.ParseStrict(text, "config.toml", validate: true);
        }
        catch (TomlException ex)
        {
            throw new ConfigParseException($"Invalid TOML: {ex.Message}", ex);
        }

        var root = new TomlTableData();
        foreach (KeyValueSyntax? kv in syntax.KeyValues)
        {
            if (kv is not null)
            {
                TomlConfigDocument.AddKeyValue(root, kv);
            }
        }

        foreach (TableSyntax? table in syntax.Tables)
        {
            if (table is null)
            {
                continue;
            }

            List<string> path = TomlConfigDocument.DecodeKeyPath(table.Name);
            if (path.Count == 0)
            {
                continue;
            }

            TomlTableData target = TomlConfigDocument.EnsureTable(root, path);
            foreach (KeyValueSyntax? kv in table.Items)
            {
                if (kv is not null)
                {
                    TomlConfigDocument.AddKeyValue(target, kv);
                }
            }
        }

        return new TomlConfigDocument(syntax, root);
    }

    public static TomlConfigDocument CreateEmpty()
    {
        DocumentSyntax syntax = SyntaxParser.ParseStrict(string.Empty, "config.toml", validate: true);
        return new TomlConfigDocument(syntax, new TomlTableData());
    }

    public static string Patch(
        string? existingText,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        TomlConfigDocument doc = string.IsNullOrEmpty(existingText)
            ? CreateEmpty()
            : Parse(existingText);

        foreach (KeyValuePair<string, IReadOnlyDictionary<string, object>> section in values)
        {
            foreach (KeyValuePair<string, object> entry in section.Value)
            {
                doc.SetValue(section.Key, entry.Key, entry.Value);
            }
        }

        return doc.ToToml();
    }

    public static string FormatValue(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value switch
        {
            string text => FormatBasicString(text),
            bool flag => flag ? "true" : "false",
            int number => number.ToString(CultureInfo.InvariantCulture),
            long number => number.ToString(CultureInfo.InvariantCulture),
            double number => FormatFloat(number),
            float number => FormatFloat(number),
            _ => throw new ConfigValidationException($"Unsupported TOML value type: {value.GetType().Name}"),
        };
    }

    public static string FormatFloat(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ConfigValidationException("Float values must be finite");
        }

        string text = value.ToString("R", CultureInfo.InvariantCulture);
        if (text.Contains('E', StringComparison.Ordinal))
        {
            text = text.Replace("E", "e", StringComparison.Ordinal);
        }

        if (!text.Contains('.', StringComparison.Ordinal) && !text.Contains('e', StringComparison.Ordinal))
        {
            text += ".0";
        }

        return text;
    }

    public static string FormatBasicString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                default:
                    if (c < 0x20 || c == 0x7F)
                    {
                        builder.Append("\\u");
                        builder.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
