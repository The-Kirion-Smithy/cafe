using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
namespace Cafe.Api.Modules.Erp;

public sealed record ReportCell(object? Value,bool IsMoney=false);

public static class DigitalReportRenderer
{
    public const string NonFiscalBanner="INTERNAL NON-FISCAL REPORT - NOT A STATUTORY TAX FILING";

    public static string SanitizeSpreadsheetText(string value)
    {
        var clean=new StringBuilder(value.Length);
        for(var i=0;i<value.Length;i++)
        {
            var ch=value[i];
            if(ch is '\uFFFE' or '\uFFFF')continue;
            if(char.IsHighSurrogate(ch))
            {
                if(i+1<value.Length&&char.IsLowSurrogate(value[i+1]))
                {
                    clean.Append(ch);clean.Append(value[++i]);
                }
                continue;
            }
            if(char.IsLowSurrogate(ch))continue;
            if(ch>=0x20||ch is '\t' or '\n' or '\r')clean.Append(ch);
        }
        var s=clean.ToString();
        var trimmed=s.TrimStart();
        if((s.Length>0&&s[0] is '\t' or '\r')||(trimmed.Length>0&&"=+-@".Contains(trimmed[0])))return "'"+s;
        return s;
    }

    public static byte[] RenderXlsx(string sheetTitle,IReadOnlyList<string> metadataLines,IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<ReportCell>> rows,string limitation)
    {
        var safeSheet=new string(sheetTitle.Where(c=>c>=0x20&&!":\\/?*[]".Contains(c)).Take(31).ToArray()).Trim().Trim('\'');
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
            AppendTextRow([sheetTitle],1);
            AppendTextRow([NonFiscalBanner],1);
            foreach(var meta in metadataLines)AppendTextRow([meta],0);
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
                if(ch=='₱'){sb.Append("PHP ");continue;}
                var c=ch=='—'||ch=='–'?'-':ch=='·'?'|':ch;
                if(c<32||c>126)c=' ';
                if(c is '\\' or '(' or ')')sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }
        static string FormatCell(ReportCell cell)
        {
            if(cell.Value is null)return "-";
            if(cell.IsMoney&&cell.Value is decimal dm)return (dm/100m).ToString("#,##0.00",CultureInfo.InvariantCulture);
            if(cell.IsMoney&&cell.Value is long lm)return (lm/100m).ToString("#,##0.00",CultureInfo.InvariantCulture);
            if(cell.Value is bool b)return b?"Yes":"No";
            return Convert.ToString(cell.Value,CultureInfo.InvariantCulture)??"-";
        }
        static IEnumerable<string> WrapLine(string text,int maxChars)
        {
            var rem=text;
            while(rem.Length>maxChars)
            {
                var split=rem.LastIndexOf(' ',maxChars);
                if(split<maxChars/2)split=maxChars;
                yield return rem[..split].TrimEnd();
                rem=rem[split..].TrimStart();
            }
            yield return rem;
        }

        var landscape=headers.Count>5;
        // Landscape A4 [0 0 842 595] with 28pt margins = 786pt printable width.
        // Courier 6.5pt = 3.9pt/char -> 196 chars/line; Portrait 7.5pt = 4.5pt/char -> 116 chars/line.
        var maxLineChars=landscape?196:116;
        var fontSize=landscape?"6.5":"7.5";
        var lineLeading=landscape?10:12;
        var linesPerPage=landscape?48:58;
        var mediaBox=landscape?"[0 0 842 595]":"[0 0 595 842]";
        var startY=landscape?562:808;

        var colCount=Math.Max(1,headers.Count);
        var formattedRows=rows.Select(r=>r.Select(FormatCell).ToArray()).ToList();
        var isNumericCol=new bool[colCount];
        var widths=new int[colCount];
        for(var c=0;c<colCount;c++)
        {
            widths[c]=headers[c].Length;
            foreach(var r in rows)
                if(c<r.Count&&(r[c].IsMoney||r[c].Value is decimal or long or int))
                    isNumericCol[c]=true;
            foreach(var fr in formattedRows)
                if(c<fr.Length&&fr[c].Length>widths[c])
                    widths[c]=fr[c].Length;
        }
        // Preserve full width on ALL numeric/money columns (never truncate financial amounts).
        // If total width exceeds maxLineChars, shrink only non-numeric text columns proportionally.
        var spacing=(colCount-1)*2;
        var totalWidth=widths.Sum()+spacing;
        if(totalWidth>maxLineChars)
        {
            var numericBudget=widths.Where((_,i)=>isNumericCol[i]).Sum()+spacing;
            var textCols=Enumerable.Range(0,colCount).Where(i=>!isNumericCol[i]).ToArray();
            var availableForText=Math.Max(textCols.Length*8,maxLineChars-numericBudget);
            var textSum=Math.Max(1,textCols.Sum(i=>widths[i]));
            foreach(var i in textCols)
                widths[i]=Math.Max(8,widths[i]*availableForText/textSum);
        }

        string FormatRow(IReadOnlyList<string> cells,bool isHeader)
        {
            var sb=new StringBuilder();
            for(var i=0;i<colCount;i++)
            {
                if(i>0)sb.Append("  ");
                var s=i<cells.Count?cells[i]:"";
                var w=widths[i];
                if(!isNumericCol[i]&&s.Length>w)s=s[..Math.Max(1,w-1)]+"~";
                sb.Append(!isHeader&&isNumericCol[i]?s.PadLeft(w):s.PadRight(w));
            }
            return sb.ToString().TrimEnd();
        }

        var headerLine=FormatRow(headers,true);
        var sepLine=new string('-',Math.Min(maxLineChars,Math.Max(headerLine.Length,60)));
        var dataLines=formattedRows.Select(r=>FormatRow(r,false)).ToList();
        var wrappedMeta=metadataLines.SelectMany(m=>WrapLine(m,maxLineChars)).ToList();
        var wrappedLimitation=WrapLine("Limitation: "+limitation,maxLineChars).ToList();

        var pages=new List<List<string>>();
        var idx=0;
        do
        {
            var page=new List<string>{title,NonFiscalBanner};
            page.AddRange(wrappedMeta);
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
            stream.Append($"BT\n/F2 10 Tf\n28 {startY} Td\n");
            var lines=pages[p];
            for(var i=0;i<lines.Count;i++)
            {
                if(i==1)stream.Append($"/F1 {fontSize} Tf\n");
                stream.Append('(').Append(PdfEscape(lines[i])).Append($") Tj\n0 -{lineLeading} Td\n");
            }
            stream.Append($"(Page {p+1} of {pages.Count}) Tj\nET");
            var streamText=stream.ToString();
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox {mediaBox} /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentNum} 0 R >>");
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(streamText)} >>\nstream\n{streamText}\nendstream");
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
