using System.Text;

namespace ManagerProfile.Core.Bulk;

public sealed record CsvRowRecord(int LineNumber, IReadOnlyList<string> Fields);

/// <summary>
/// Pure .NET 8 BCL RFC 4180 CSV parser and serializer supporting quoted fields,
/// escaped double quotes (<c>""</c>), commas, embedded CR/LF/CRLF newlines, and UTF-8 BOM.
/// </summary>
public static class CsvRfc4180
{
    public static IReadOnlyList<CsvRowRecord> ParseWithLineNumbers(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var rows = new List<CsvRowRecord>();
        if (content.Length == 0)
        {
            return rows;
        }

        var index = content[0] == '\uFEFF' ? 1 : 0;
        var line = 1;
        var length = content.Length;

        while (index < length)
        {
            var rowStartLine = line;
            var fields = new List<string>();
            var fieldBuilder = new StringBuilder();
            var rowHasContent = false;
            var endedWithComma = false;

            while (true)
            {
                if (index < length && content[index] == '"')
                {
                    rowHasContent = true;
                    endedWithComma = false;
                    var quoteStartLine = line;
                    index++; // skip opening quote
                    var closed = false;

                    while (index < length)
                    {
                        var ch = content[index];
                        if (ch == '"')
                        {
                            if (index + 1 < length && content[index + 1] == '"')
                            {
                                fieldBuilder.Append('"');
                                index += 2;
                                continue;
                            }

                            index++; // skip closing quote
                            closed = true;
                            break;
                        }

                        if (ch == '\r')
                        {
                            fieldBuilder.Append('\r');
                            index++;
                            if (index < length && content[index] == '\n')
                            {
                                fieldBuilder.Append('\n');
                                index++;
                            }

                            line++;
                            continue;
                        }

                        if (ch == '\n')
                        {
                            fieldBuilder.Append('\n');
                            index++;
                            line++;
                            continue;
                        }

                        fieldBuilder.Append(ch);
                        index++;
                    }

                    if (!closed)
                    {
                        throw new FormatException($"Dòng {quoteStartLine}: Trường CSV mở dấu ngoặc kép nhưng chưa được đóng.");
                    }

                    fields.Add(fieldBuilder.ToString());
                    fieldBuilder.Clear();

                    if (index >= length)
                    {
                        break;
                    }

                    var next = content[index];
                    if (next == ',')
                    {
                        endedWithComma = true;
                        index++;
                        continue;
                    }

                    if (next == '\r')
                    {
                        index++;
                        if (index < length && content[index] == '\n')
                        {
                            index++;
                        }

                        line++;
                        break;
                    }

                    if (next == '\n')
                    {
                        index++;
                        line++;
                        break;
                    }

                    throw new FormatException($"Dòng {line}: Ký tự không hợp lệ '{next}' sau dấu ngoặc kép đóng trong CSV.");
                }

                // Unquoted field
                endedWithComma = false;
                while (index < length)
                {
                    var ch = content[index];
                    if (ch == ',' || ch == '\r' || ch == '\n')
                    {
                        break;
                    }

                    if (ch == '"')
                    {
                        throw new FormatException($"Dòng {line}: Dấu ngoặc kép xuất hiện giữa trường CSV không được bao ngoặc.");
                    }

                    fieldBuilder.Append(ch);
                    rowHasContent = true;
                    index++;
                }

                fields.Add(fieldBuilder.ToString());
                fieldBuilder.Clear();

                if (index >= length)
                {
                    break;
                }

                var delimiter = content[index];
                if (delimiter == ',')
                {
                    rowHasContent = true;
                    endedWithComma = true;
                    index++;
                    continue;
                }

                if (delimiter == '\r')
                {
                    index++;
                    if (index < length && content[index] == '\n')
                    {
                        index++;
                    }

                    line++;
                    break;
                }

                if (delimiter == '\n')
                {
                    index++;
                    line++;
                    break;
                }
            }

            if (endedWithComma)
            {
                fields.Add(string.Empty);
            }

            if (rowHasContent || fields.Count > 1)
            {
                rows.Add(new CsvRowRecord(rowStartLine, fields));
            }
        }

        return rows;
    }

    public static IReadOnlyList<IReadOnlyList<string>> Parse(string content) =>
        ParseWithLineNumbers(content).Select(r => r.Fields).ToArray();

    public static string WriteRow(IEnumerable<string?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var sb = new StringBuilder();
        var first = true;
        foreach (var raw in fields)
        {
            if (!first)
            {
                sb.Append(',');
            }

            first = false;
            var value = raw ?? string.Empty;
            if (NeedsQuoting(value))
            {
                sb.Append('"');
                foreach (var ch in value)
                {
                    if (ch == '"')
                    {
                        sb.Append("\"\"");
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                }

                sb.Append('"');
            }
            else
            {
                sb.Append(value);
            }
        }

        return sb.ToString();
    }

    public static string Serialize(IEnumerable<IEnumerable<string?>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var sb = new StringBuilder();
        foreach (var row in rows)
        {
            sb.Append(WriteRow(row)).Append("\r\n");
        }

        return sb.ToString();
    }

    private static bool NeedsQuoting(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch is ',' or '"' or '\r' or '\n')
            {
                return true;
            }
        }

        return false;
    }
}
