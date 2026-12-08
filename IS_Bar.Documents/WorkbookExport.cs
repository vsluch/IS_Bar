using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace IS_Bar.Documents;

internal static class WorkbookExport
{
    private const string SheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    internal static void Write(string path, IReadOnlyList<string> headers, IReadOnlyList<object[]> rows)
    {
        string target = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.xlsx.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            using (var package = new ZipArchive(file, ZipArchiveMode.Create))
            {
                AddPart(package, "[Content_Types].xml", """
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                      <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                      <Default Extension="xml" ContentType="application/xml"/>
                      <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                      <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                    </Types>
                    """);
                AddPart(package, "_rels/.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                    </Relationships>
                    """);
                AddPart(package, "xl/workbook.xml", """
                    <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                              xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                      <sheets><sheet name="Документ" sheetId="1" r:id="rId1"/></sheets>
                    </workbook>
                    """);
                AddPart(package, "xl/_rels/workbook.xml.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                    </Relationships>
                    """);
                WriteWorksheet(package, headers, rows);
            }

            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static void AddPart(ZipArchive package, string path, string body)
    {
        using var entry = package.CreateEntry(path).Open();
        using var writer = new StreamWriter(entry, new UTF8Encoding(false));
        writer.Write(body);
    }

    private static void WriteWorksheet(
        ZipArchive package, IReadOnlyList<string> headers, IReadOnlyList<object[]> rows)
    {
        using var sheet = package.CreateEntry("xl/worksheets/sheet1.xml").Open();
        using var xml = XmlWriter.Create(sheet, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        xml.WriteStartElement("worksheet", SheetNamespace);
        xml.WriteStartElement("sheetViews", SheetNamespace);
        xml.WriteStartElement("sheetView", SheetNamespace);
        xml.WriteAttributeString("workbookViewId", "0");
        xml.WriteStartElement("pane", SheetNamespace);
        xml.WriteAttributeString("ySplit", "1");
        xml.WriteAttributeString("topLeftCell", "A2");
        xml.WriteAttributeString("activePane", "bottomLeft");
        xml.WriteAttributeString("state", "frozen");
        xml.WriteEndElement();
        xml.WriteEndElement();
        xml.WriteEndElement();

        xml.WriteStartElement("cols", SheetNamespace);
        for (int index = 0; index < headers.Count; index++)
        {
            xml.WriteStartElement("col", SheetNamespace);
            string column = (index + 1).ToString(CultureInfo.InvariantCulture);
            xml.WriteAttributeString("min", column);
            xml.WriteAttributeString("max", column);
            xml.WriteAttributeString("width", Math.Clamp(headers[index].Length + 8, 18, 45).ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("customWidth", "1");
            xml.WriteEndElement();
        }
        xml.WriteEndElement();

        xml.WriteStartElement("sheetData", SheetNamespace);
        WriteRow(1, headers.Cast<object>().ToArray());
        for (int index = 0; index < rows.Count; index++)
            WriteRow(index + 2, rows[index]);
        xml.WriteEndElement();

        xml.WriteStartElement("autoFilter", SheetNamespace);
        xml.WriteAttributeString("ref", FormattableString.Invariant($"A1:{ColumnName(headers.Count - 1)}{rows.Count + 1}"));
        xml.WriteEndElement();
        xml.WriteEndElement();

        void WriteRow(int rowNumber, IReadOnlyList<object> values)
        {
            xml.WriteStartElement("row", SheetNamespace);
            xml.WriteAttributeString("r", rowNumber.ToString(CultureInfo.InvariantCulture));
            for (int columnIndex = 0; columnIndex < values.Count; columnIndex++)
            {
                object value = values[columnIndex];
                if (value is null or DBNull)
                    continue;

                xml.WriteStartElement("c", SheetNamespace);
                xml.WriteAttributeString("r", FormattableString.Invariant($"{ColumnName(columnIndex)}{rowNumber}"));

                if (value is int or long or decimal or short or double or float)
                {
                    xml.WriteElementString("v", SheetNamespace, Convert.ToString(value, CultureInfo.InvariantCulture));
                }
                else
                {
                    xml.WriteAttributeString("t", "inlineStr");
                    xml.WriteStartElement("is", SheetNamespace);
                    xml.WriteStartElement("t", SheetNamespace);
                    xml.WriteAttributeString("xml", "space", null, "preserve");
                    string content = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    foreach (var rune in content.EnumerateRunes())
                    {
                        if (rune.Value > char.MaxValue || XmlConvert.IsXmlChar((char)rune.Value))
                            xml.WriteString(rune.ToString());
                    }
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
    }

    private static string ColumnName(int zeroBased)
    {
        var result = new StringBuilder();
        int column = zeroBased + 1;
        while (column > 0)
        {
            column--;
            result.Insert(0, (char)('A' + column % 26));
            column /= 26;
        }
        return result.ToString();
    }
}
