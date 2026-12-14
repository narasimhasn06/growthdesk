using System.Text;

namespace GrowthDesk.Crm.Api.Intake;

/// A small RFC 4180 reader for contact imports: quoted fields, "" inside quotes, line breaks inside quotes,
/// a UTF-8 byte-order mark, CRLF or LF, and comma or semicolon separators (Excel in many locales saves ";").
public sealed class CsvTable
{
    public IReadOnlyList<string> Headers { get; }
    public IReadOnlyList<string[]> Rows { get; }

    private CsvTable(IReadOnlyList<string> headers, IReadOnlyList<string[]> rows)
    {
        Headers = headers;
        Rows = rows;
    }

    public static CsvTable Parse(string text)
    {
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var firstLine = text.Split('\n', 2)[0];
        var separator = firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';

        var records = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var fieldStarted = false;

        void EndField()
        {
            fields.Add(field.ToString());
            field.Clear();
            fieldStarted = false;
        }
        void EndRecord()
        {
            EndField();
            if (!(fields.Count == 1 && fields[0].Length == 0)) records.Add([.. fields]);   // skip blank lines
            fields.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(ch);
            }
            else if (ch == '"' && !fieldStarted) { quoted = true; fieldStarted = true; }
            else if (ch == separator) EndField();
            else if (ch == '\r') { /* the \n that follows ends the record */ }
            else if (ch == '\n') EndRecord();
            else { field.Append(ch); fieldStarted = true; }
        }
        if (quoted) throw new FormatException("The file ends inside a quoted field. Check for a missing closing quote.");
        if (field.Length > 0 || fields.Count > 0) EndRecord();

        if (records.Count == 0) throw new FormatException("The file is empty.");
        var headers = records[0].Select(h => h.Trim()).ToList();
        var rows = records.Skip(1).Select(r => Pad(r, headers.Count)).ToList();
        return new CsvTable(headers, rows);
    }

    private static string[] Pad(string[] row, int width) =>
        row.Length >= width ? row : [.. row, .. Enumerable.Repeat("", width - row.Length)];

    /// The column whose header matches one of <paramref name="names"/> (ignoring case, spaces, _ and -), or -1.
    public int Column(params string[] names)
    {
        var wanted = names.Select(Key).ToHashSet();
        for (var i = 0; i < Headers.Count; i++)
            if (wanted.Contains(Key(Headers[i]))) return i;
        return -1;
    }

    private static string Key(string header) =>
        new(header.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
