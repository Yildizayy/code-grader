using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Text;

namespace ProgLab.Data;

/// <summary>
/// Tablo veya rapor verilerini Excel uyumlu (UTF-8 BOM) CSV dosyası olarak dışa aktarır.
/// </summary>
public static class CsvExporter
{
    public static void WriteCsv(
        string filePath,
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string>> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        if (string.IsNullOrEmpty(separator))
            separator = ",";

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(separator, headers.Select(h => EscapeField(h, separator))));

        foreach (var row in rows)
        {
            var cells = new string[headers.Count];
            for (int i = 0; i < headers.Count; i++)
            {
                string val = i < row.Count ? row[i] : "";
                cells[i] = EscapeField(val, separator);
            }
            sb.AppendLine(string.Join(separator, cells));
        }

        // UTF-8 BOM ile yazılarak Microsoft Excel'de Türkçe karakterlerin bozulması önlenir
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static void WriteDataTable(string filePath, DataTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var headers = new List<string>(table.Columns.Count);
        foreach (DataColumn col in table.Columns)
            headers.Add(col.ColumnName);

        var rows = new List<IReadOnlyList<string>>(table.Rows.Count);
        foreach (DataRow dr in table.Rows)
        {
            var row = new List<string>(table.Columns.Count);
            for (int i = 0; i < table.Columns.Count; i++)
                row.Add(dr[i]?.ToString() ?? "");
            rows.Add(row);
        }

        WriteCsv(filePath, headers, rows);
    }

    private static string EscapeField(string? value, string separator)
    {
        string text = value ?? "";
        bool mustQuote = text.Contains(separator, StringComparison.Ordinal) ||
                         text.Contains('"') ||
                         text.Contains('\r') ||
                         text.Contains('\n');

        if (!mustQuote)
            return text;

        return $"\"{text.Replace("\"", "\"\"")}\"";
    }
}
