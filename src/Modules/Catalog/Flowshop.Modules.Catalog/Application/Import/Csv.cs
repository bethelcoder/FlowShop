using System.Text;

namespace Flowshop.Modules.Catalog.Application.Import;

/// <summary>
/// A small RFC 4180 CSV reader: quoted fields may contain commas, doubled quotes and line breaks.
/// Shopify and WooCommerce both export this way (descriptions are full of commas and newlines).
/// </summary>
public static class Csv
{
    /// <summary>Reads text that may be UTF-8 (with or without BOM) or, from older Excel, Windows-1252.</summary>
    public static string Decode(byte[] bytes)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            var text = utf8.GetString(bytes);
            return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes); // close enough to Windows-1252 for product names
        }
    }

    /// <summary>All rows, including the header. Blank lines are skipped.</summary>
    public static List<string[]> Parse(string text, int maxRows)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var fieldStarted = false;

        void EndField()
        {
            row.Add(field.ToString());
            field.Clear();
            fieldStarted = false;
        }

        void EndRow()
        {
            EndField();
            if (row.Count > 1 || row[0].Length > 0) rows.Add(row.ToArray());
            row.Clear();
            if (rows.Count > maxRows) throw new CsvTooLargeException(maxRows);
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(c);
                continue;
            }

            switch (c)
            {
                case '"' when !fieldStarted:
                    quoted = true;
                    fieldStarted = true;
                    break;
                case ',':
                    EndField();
                    break;
                case '\r':
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    EndRow();
                    break;
                case '\n':
                    EndRow();
                    break;
                default:
                    field.Append(c);
                    fieldStarted = true;
                    break;
            }
        }
        if (fieldStarted || field.Length > 0 || row.Count > 0) EndRow();
        return rows;
    }
}

public sealed class CsvTooLargeException(int maxRows) : Exception($"The file has more than {maxRows:N0} rows.");

/// <summary>Looks up columns by header name (case- and space-insensitive), so column order doesn't matter.</summary>
public sealed class CsvTable
{
    private readonly Dictionary<string, int> _columns;

    public CsvTable(List<string[]> rows)
    {
        Header = rows.Count > 0 ? rows[0] : [];
        Rows = rows.Skip(1).ToList();
        _columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Header.Length; i++) _columns.TryAdd(Key(Header[i]), i);
    }

    public string[] Header { get; }
    public List<string[]> Rows { get; }

    public bool Has(string column) => _columns.ContainsKey(Key(column));

    /// <summary>The first of <paramref name="columns"/> that exists and has a value in this row; null if none.</summary>
    public string? Get(string[] row, params string[] columns)
    {
        foreach (var column in columns)
        {
            if (_columns.TryGetValue(Key(column), out var i) && i < row.Length && !string.IsNullOrWhiteSpace(row[i]))
                return row[i].Trim();
        }
        return null;
    }

    private static string Key(string header) => string.Concat(header.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
}
