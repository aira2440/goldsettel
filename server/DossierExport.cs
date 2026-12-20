using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;

internal sealed record DossierFile(byte[] Bytes, string ContentType, string Name);

internal static class DossierExport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    internal static DossierFile Write(string customerCode, DossierRow[] rows, string format) => format switch
    {
        "json" => new(JsonSerializer.SerializeToUtf8Bytes(new { customerCode, unit = "IRR", items = rows }, Json),
            "application/json", "partner-dossier.json"),
        "csv" => new(Csv(Table(customerCode, rows)), "text/csv; charset=utf-8", "partner-dossier.csv"),
        "xlsx" => new(Workbook(Table(customerCode, rows), rows.Length + 1), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "partner-dossier.xlsx"),
        _ => throw new PilotException("فرمت خروجی نامعتبر است.")
    };

    private static IEnumerable<string?[]> Table(string customerCode, DossierRow[] rows)
    {
        yield return ["customerCode", "unit", "section", "kind", "id", "status", "at", "instructionId", "paymentId", "parentId",
            "channel", "tracking", "trackingLabel", "bank", "bankTimeTehran", "amountIrr", "amountState", "refA", "refB",
            "collectionStatus", "evidenceId", "deliveryId", "followUp", "bankStatus", "evidenceRevision", "evidenceSlipId"];
        foreach (var row in rows)
            yield return [customerCode, "IRR", row.Section, row.Kind, row.Id, row.Status,
                row.At is { } at ? TimeZoneInfo.ConvertTime(at, TehranClock.Zone).ToString("O") : null,
                row.InstructionId, row.PaymentId, row.ParentId, row.Channel, row.Tracking, row.TrackingLabel, row.Bank, row.BankTime,
                row.AmountIrr, row.AmountState, row.RefA, row.RefB, row.CollectionStatus, row.EvidenceId, row.DeliveryId,
                row.FollowUp?.ToString(), row.BankStatus, row.EvidenceRevision, row.EvidenceSlipId];
    }

    private static byte[] Csv(IEnumerable<string?[]> table)
    {
        // Quote all fields. Prefix formula-shaped values without changing ordinary string IDs.
        static string Cell(string? value)
        {
            value ??= "";
            var first = value.FirstOrDefault(c => !char.IsWhiteSpace(c) && !char.IsControl(c) &&
                char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format);
            bool signedNumber = first is '-' or '−' && value.Length > 1 &&
                value[0] == first && value.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;
            if (value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n') ||
                !signedNumber && first is '=' or '+' or '-' or '−' or '@' or '＝' or '＋' or '－' or '＠')
                value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        using var buffer = new MemoryStream();
        using (var writer = new StreamWriter(buffer, new UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" })
            foreach (var row in table) writer.WriteLine(string.Join(',', row.Select(Cell)));
        return buffer.ToArray();
    }

    private static byte[] Workbook(IEnumerable<string?[]> table, int rowCount)
    {
        const string sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string path, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
            Part("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/dossier.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Part("_rels/.rels", $"""<Relationships xmlns="{pkg}"><Relationship Id="rId1" Type="{rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Part("xl/workbook.xml", $"""<workbook xmlns="{sheet}" xmlns:r="{rel}"><sheets><sheet name="Dossier" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Part("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="{pkg}"><Relationship Id="rId1" Type="{rel}/worksheet" Target="worksheets/dossier.xml"/></Relationships>""");
            using var xml = XmlWriter.Create(zip.CreateEntry("xl/worksheets/dossier.xml").Open(),
                new XmlWriterSettings { CloseOutput = true, Encoding = new UTF8Encoding(false) });
            xml.WriteStartElement("worksheet", sheet);
            xml.WriteStartElement("dimension", sheet);
            xml.WriteAttributeString("ref", "A1:Z" + rowCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            xml.WriteEndElement();
            xml.WriteStartElement("sheetData", sheet);
            var rowNumber = 0;
            foreach (var row in table)
            {
                xml.WriteStartElement("row", sheet);
                xml.WriteAttributeString("r", (++rowNumber).ToString(System.Globalization.CultureInfo.InvariantCulture));
                for (int column = 0; column < row.Length; column++)
                {
                    if (row[column] is not { } value) continue;
                    xml.WriteStartElement("c", sheet);
                    xml.WriteAttributeString("r", ((char)('A' + column)).ToString() + rowNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("t", "inlineStr");
                    xml.WriteStartElement("is", sheet);
                    xml.WriteStartElement("t", sheet);
                    xml.WriteAttributeString("xml", "space", null, "preserve");
                    // Open XML encodes XML-illegal code units and literal escape sequences as _xHHHH_.
                    xml.WriteString(XmlCell(value));
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        return buffer.ToArray();
    }

    private static string XmlCell(string value) => System.Text.RegularExpressions.Regex.Replace(value,
        @"_(?=x[0-9a-fA-F]{4}_)|[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]", match =>
            "_x" + ((int)match.Value[0]).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + "_");
}
