using System.Text.Json;
using System.Text.RegularExpressions;

namespace HereSprint;

internal sealed class MarkdownContinuation
{
    private static readonly Regex TableDivider = new(
        @"^\s*\|?\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)+\|?\s*$", RegexOptions.Compiled);
    private static readonly Regex Pipe = new(@"(?<!\\)\|", RegexOptions.Compiled);
    private readonly int _columns;
    private readonly string? _rowKey;
    private readonly string[] _knownCells = [];
    public string Prefix { get; }

    public MarkdownContinuation(string existing)
    {
        Prefix = existing;
        var lines = existing.TrimEnd('\r', '\n').Split('\n');
        if (lines.Length < 2 || !Pipe.IsMatch(lines[^1])) return;
        int divider = Array.FindLastIndex(lines, TableDivider.IsMatch);
        if (divider < 1 || !Pipe.IsMatch(lines[divider - 1]) ||
            lines.Skip(divider + 1).Any(line => string.IsNullOrWhiteSpace(line) || !Pipe.IsMatch(line))) return;
        // A pipe in a code fence is code rather than a Markdown table.
        if (lines.Take(divider).Count(line => line.TrimStart().StartsWith("```") || line.TrimStart().StartsWith("~~~")) % 2 != 0) return;
        _columns = Cells(lines[divider]).Length;
        var lastCells = Cells(lines[^1]);
        if (divider == lines.Length - 1 || existing.EndsWith('\n') ||
            (lines[^1].TrimEnd().EndsWith('|') && lastCells.Length == _columns)) return;
        int last = existing.LastIndexOf('\n');
        Prefix = existing[..(last + 1)];
        _knownCells = lastCells.Take(Math.Min(lastCells.Length - 1, _columns - 1)).ToArray();
        _rowKey = _knownCells.FirstOrDefault();
        if (_rowKey?.Length > 64) _rowKey = null;
    }

    public string Instructions => _columns == 0
        ? "Continue the answer from its exact stopping point. Put only new Markdown in the JSON text field, including any needed leading spaces or newlines. Do not repeat earlier text or introduce the answer."
        : $"Resume the Markdown table with complete rows of {_columns} cells and no header or divider. " +
          (_rowKey is null ? "" : $"Rewrite the omitted last row, preserving these completed cells: {string.Join(" | ", _knownCells)}. ") +
          "Fill every missing cell on the same line and end each row with a vertical bar. " +
          "After the table, put a blank line before any other text. Return the Markdown in the JSON text field.";

    public static string? Decode(string json, bool limited)
    {
        if (TryText(json) is { } text) return text;
        if (!limited) return null;
        // At a token limit, finish only the JSON wrapper around the received text.
        // An incomplete escape at the boundary can consume up to five trailing characters.
        for (int trim = 0; trim <= 5 && trim < json.Length; trim++)
            if (TryText(json[..(json.Length - trim)] + "\"}") is { } partial) return partial;
        return null;
    }

    private static string? TryText(string json)
    {
        try
        {
            using var parsed = JsonDocument.Parse(json);
            return parsed.RootElement.ValueKind == JsonValueKind.Object &&
                parsed.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString() : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }

    private static string[] Cells(string line) => Pipe.Split(line.Trim().Trim('|')).Select(cell => cell.Trim()).ToArray();
    private static string RowKey(string cell) => cell.Trim().Trim('*', '_', '`').Trim();

    public string? ValidatedText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) ||
            text.Contains("The user says \"Continue the previous answer", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("The user asks \"Continue the previous answer", StringComparison.OrdinalIgnoreCase)) return null;
        if (_columns == 0) return text;
        var candidate = text.TrimStart('\r', '\n');
        var rows = candidate.Split('\n');
        if (rows.Length >= 2 && TableDivider.IsMatch(rows[1])) rows = rows[2..];
        if (rows.Length == 0 || !Pipe.IsMatch(rows[0])) return null;
        var first = Cells(rows[0]);
        if (first.Length == _columns - 1 && rows.Length > 2 && Pipe.IsMatch(rows[2]))
        {
            var lastCell = rows[1].Trim().TrimEnd('|').Trim();
            if (lastCell.Length > 0 && !Pipe.IsMatch(lastCell))
            {
                first = [.. first, lastCell];
                rows = [rows[0], .. rows.Skip(2)];
            }
        }
        if (first.Length != _columns) return null;
        if (_rowKey is not null)
        {
            if (!RowKey(first[0]).Equals(RowKey(_rowKey), StringComparison.OrdinalIgnoreCase)) return null;
            Array.Copy(_knownCells, first, _knownCells.Length);
        }
        rows[0] = "| " + string.Join(" | ", first) + " |";
        // Separate prose with a blank line so a Markdown renderer cannot treat it as another cell.
        int prose = Array.FindIndex(rows, row => !string.IsNullOrWhiteSpace(row) && !Pipe.IsMatch(row));
        if (prose > 0 && !string.IsNullOrWhiteSpace(rows[prose - 1])) rows[prose] = "\n" + rows[prose];
        return (Prefix.EndsWith('\n') ? "" : "\n") + string.Join("\n", rows);
    }
}
