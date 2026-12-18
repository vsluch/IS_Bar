using System.Globalization;
using System.IO;
using System.Text;

namespace IS_Bar.Documents;

internal static class CsvExport
{
    internal static void Write(string path, IReadOnlyList<string> headers, IReadOnlyList<object[]> rows)
    {
        string target = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.csv.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                writer.NewLine = "\r\n";
                writer.WriteLine(string.Join(';', headers.Select(EncodeCell)));
                foreach (var row in rows)
                    writer.WriteLine(string.Join(';', row.Select(EncodeCell)));
            }

            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static string EncodeCell(object? value)
    {
        if (value is null or DBNull)
            return "";

        string text = Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
        var trimmed = text.AsSpan().TrimStart();
        if (value is string && !trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@')
            text = "'" + text;

        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
