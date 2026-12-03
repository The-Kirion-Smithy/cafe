using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
namespace Cafe.Api.Modules.Erp;

internal sealed record ReportCell(object? Value,bool IsMoney=false);

internal static class DigitalReportRenderer
{
    public static string SanitizeSpreadsheetText(string value)
    {
        var clean=new StringBuilder(value.Length);
        foreach(var ch in value)
            if(ch>=0x20||ch is '\t' or '\n' or '\r')clean.Append(ch);
        var s=clean.ToString();
        var trimmed=s.TrimStart();
        if(trimmed.Length>0&&"=+-@\t\r".Contains(trimmed[0]))return "'"+s;
        return s;
    }

    public static byte[] RenderXlsx(string sheetTitle,IReadOnlyList<string> metadataLines,IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<ReportCell>> rows,string limitation)
    {
        var safeSheet=new string(sheetTitle.Where(c=>!":\\/?*[]".Contains(c)).Take(31).ToArray()).Trim();
        if(string.IsNullOrEmpty(safeSheet))safeSheet="Report";
        using var ms=new MemoryStream();
        using(var zip=new ZipArchive(ms,ZipArchiveMode.Create,true))
        {
            static void WriteEntry(ZipArchive z,string path,string xml)
            {
                var entry=z.CreateEntry(path,CompressionLevel.Optimal);
                using var w=new StreamWriter(entry.Open(),new UTF8Encoding(false));
                w.Write(xml);
            }
            WriteEntry(zip,"[Content_Types].xml","""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                </Types>
                """);
            WriteEntry(zip,"_rels/.rels","""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            WriteEntry(zip,"xl/_rels/workbook.xml.rels","""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                </Relationships>
                """);
            WriteEntry(zip,"xl/workbook.xml",$"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="{SecurityElement.Escape(safeSheet)}" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            // Style 0: default text, Style 1: bold header, Style 2: PHP money #,##0.00
            WriteEntry(zip,"xl/styles.xml","""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <numFmts count="1"><numFmt numFmtId="164" formatCode="#,##0.00"/></numFmts>
                  <fonts count="2">
                    <font><sz val="10"/><name val="Calibri"/></font>
                    <font><b/><sz val="10"/><name val="Calibri"/></font>
                  </fonts>
                  <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
                  <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
                  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                  <cellXfs count="3">
                    <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                    <xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/>
                    <xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
                  </cellXfs>
                </styleSheet>
                """);

            static string ColRef(int idx)
            {
                var s="";var n=idx+1;
                while(n>0){var r=(n-1)%26;s=(char)('A'+r)+s;n=(n-1)/26;}
                return s;
            }
            var sheet=new StringBuilder();
            sheet.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
            int rowNum=1;
            void AppendTextCell(string addr,string raw,int style)
            {
                var safe=SanitizeSpreadsheetText(raw);
                var text=SecurityElement.Escape(safe);
                sheet.Append("<c r=\"").Append(addr).Append("\" t=\"inlineStr\"");
                if(style>0)sheet.Append(" s=\"").Append(style).Append('"');
                sheet.Append("><is><t");
                if(safe.Length>0&&(char.IsWhiteSpace(safe[0])||char.IsWhiteSpace(safe[^1])))
                    sheet.Append(" xml:space=\"preserve\"");
                sheet.Append('>').Append(text).Append("</t></is></c>");
            }
            void AppendTextRow(IReadOnlyList<string> vals,int style=0)
            {
                sheet.Append("<row r=\"").Append(rowNum).Append("\">");
                for(var i=0;i<vals.Count;i++)AppendTextCell(ColRef(i)+rowNum,vals[i],style);
                sheet.Append("</row>");rowNum++;
            }
            foreach(var meta in metadataLines)AppendTextRow([meta],rowNum==1?1:0);
            AppendTextRow(headers,1);
            foreach(var row in rows)
            {
                sheet.Append("<row r=\"").Append(rowNum).Append("\">");
                for(var i=0;i<row.Count;i++)
                {
                    var cell=row[i];
                    if(cell.Value is null)continue;
                    var addr=ColRef(i)+rowNum;
                    if(cell.IsMoney&&cell.Value is decimal decM)
                        sheet.Append("<c r=\"").Append(addr).Append("\" t=\"n\" s=\"2\"><v>").Append((decM/100m).ToString("0.00",CultureInfo.InvariantCulture)).Append("</v></c>");
                    else if(cell.IsMoney&&cell.Value is long longM)
                        sheet.Append("<c r=\"").Append(addr).Append("\" t=\"n\" s=\"2\"><v>").Append((longM/100m).ToString("0.00",CultureInfo.InvariantCulture)).Append("</v></c>");
                    else if(cell.Value is decimal d)
                        sheet.Append("<c r=\"").Append(addr).Append("\" t=\"n\"><v>").Append(d.ToString("0.############################",CultureInfo.InvariantCulture)).Append("</v></c>");
                    else if(cell.Value is long l)
                        sheet.Append("<c r=\"").Append(addr).Append("\" t=\"n\"><v>").Append(l.ToString(CultureInfo.InvariantCulture)).Append("</v></c>");
                    else if(cell.Value is int n)
                        sheet.Append("<c r=\"").Append(addr).Append("\" t=\"n\"><v>").Append(n.ToString(CultureInfo.InvariantCulture)).Append("</v></c>");
                    else
                        AppendTextCell(addr,Convert.ToString(cell.Value,CultureInfo.InvariantCulture)??"",0);
                }
                sheet.Append("</row>");rowNum++;
            }
            AppendTextRow(["Limitation: "+limitation],0);
            sheet.Append("</sheetData></worksheet>");
            WriteEntry(zip,"xl/worksheets/sheet1.xml",sheet.ToString());
        }
        return ms.ToArray();
    }

    public static byte[] RenderPdf(string title,IReadOnlyList<string> metadataLines,IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<ReportCell>> rows,string limitation)
    {
        static string PdfEscape(string raw)
        {
            var sb=new StringBuilder(raw.Length+8);
            foreach(var ch in raw)
            {
                var c=ch=='—'||ch=='–'?'-':ch=='·'?'|':ch=='₱'?'P':ch;
                if(c<32||c>126)c=' ';
                if(c is '\\' or '(' or ')')sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }
        static string FormatCell(ReportCell cell)
        {
            if(cell.Value is null)return "-";
            if(cell.IsMoney&&cell.Value is decimal dm)return "PHP "+(dm/100m).ToString("#,##0.00",CultureInfo.InvariantCulture);
            if(cell.IsMoney&&cell.Value is long lm)return "PHP "+(lm/100m).ToString("#,##0.00",CultureInfo.InvariantCulture);
            if(cell.Value is bool b)return b?"Yes":"No";
            return Convert.ToString(cell.Value,CultureInfo.InvariantCulture)??"-";
        }
        var landscape=headers.Count>6;
        var maxLineChars=landscape?144:96;
        var fontSize=landscape?7:8;
        var lineLeading=landscape?11:13;
        var linesPerPage=landscape?44:54;
        var mediaBox=landscape?"[0 0 842 595]":"[0 0 595 842]";
        var startY=landscape?560:806;

        var colCount=Math.Max(1,headers.Count);
        var colWidth=Math.Max(9,maxLineChars/colCount);
        string FormatRow(IReadOnlyList<string> cells)
        {
            var sb=new StringBuilder();
            for(var i=0;i<cells.Count;i++)
            {
                var s=cells[i];
                if(s.Length>colWidth-1)s=s[..(colWidth-2)]+"~";
                sb.Append(s.PadRight(colWidth));
            }
            return sb.ToString().TrimEnd();
        }
        var headerLine=FormatRow(headers);
        var sepLine=new string('-',Math.Min(maxLineChars,Math.Max(headerLine.Length,60)));
        var dataLines=rows.Select(r=>FormatRow(r.Select(FormatCell).ToArray())).ToList();
        var wrappedLimitation=new List<string>();
        var rem="Limitation: "+limitation;
        while(rem.Length>maxLineChars){wrappedLimitation.Add(rem[..maxLineChars]);rem=rem[maxLineChars..];}
        if(rem.Length>0)wrappedLimitation.Add(rem);

        var pages=new List<List<string>>();
        var idx=0;
        do
        {
            var page=new List<string>{title,"INTERNAL NON-FISCAL REPORT - NOT A STATUTORY TAX FILING"};
            page.AddRange(metadataLines);
            page.Add(sepLine);page.Add(headerLine);page.Add(sepLine);
            var bodyLimit=Math.Max(page.Count+1,linesPerPage-wrappedLimitation.Count-2);
            while(idx<dataLines.Count&&page.Count<bodyLimit)page.Add(dataLines[idx++]);
            if(dataLines.Count==0)page.Add("(No rows in selected scope)");
            if(idx>=dataLines.Count)
            {
                page.Add(sepLine);
                page.AddRange(wrappedLimitation);
            }
            pages.Add(page);
        }while(idx<dataLines.Count);

        var objects=new List<string>{"<< /Type /Catalog /Pages 2 0 R >>"};
        var pageObjNums=new List<int>();
        var nextObj=5;
        for(var p=0;p<pages.Count;p++){pageObjNums.Add(nextObj);nextObj+=2;}
        objects.Add("<< /Type /Pages /Kids ["+string.Join(' ',pageObjNums.Select(n=>$"{n} 0 R"))+"] /Count "+pages.Count+" >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Courier-Bold >>");

        for(var p=0;p<pages.Count;p++)
        {
            var contentNum=pageObjNums[p]+1;
            var stream=new StringBuilder();
            stream.Append($"BT\n/F2 10 Tf\n36 {startY} Td\n");
            var lines=pages[p];
            for(var i=0;i<lines.Count;i++)
            {
                if(i==1)stream.Append($"/F1 {fontSize} Tf\n");
                stream.Append('(').Append(PdfEscape(lines[i])).Append($") Tj\n0 -{lineLeading} Td\n");
            }
            stream.Append($"(Page {p+1} of {pages.Count}) Tj\nET\n");
            var streamText=stream.ToString();
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox {mediaBox} /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentNum} 0 R >>");
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(streamText)} >>\nstream\n{streamText}endstream");
        }

        using var ms=new MemoryStream();
        void WriteAscii(string s){var b=Encoding.ASCII.GetBytes(s);ms.Write(b,0,b.Length);}
        WriteAscii("%PDF-1.4\n");
        var offsets=new List<long>{0};
        for(var i=0;i<objects.Count;i++)
        {
            offsets.Add(ms.Position);
            WriteAscii($"{i+1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xrefPos=ms.Position;
        WriteAscii($"xref\n0 {objects.Count+1}\n0000000000 65535 f \n");
        for(var i=1;i<=objects.Count;i++)
            WriteAscii($"{offsets[i]:D10} 00000 n \n");
        WriteAscii($"trailer\n<< /Size {objects.Count+1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }
}
