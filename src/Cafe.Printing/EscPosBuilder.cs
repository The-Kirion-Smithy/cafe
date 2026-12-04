using System.Text;

namespace Cafe.Printing;

public enum ThermalPaperWidth
{
    Width80mm = 80,
    Width58mm = 58
}

public enum ThermalCodePage
{
    Cp437 = 0,
    Cp858 = 19,
    Utf8 = 255
}

public enum ThermalAlign : byte
{
    Left = 0,
    Center = 1,
    Right = 2
}

/// <summary>
/// Brand-independent ESC/POS command builder targeting standard 80mm (576-dot / 48-col)
/// and 58mm (384-dot / 32-col) thermal receipt printers.
/// </summary>
public sealed class EscPosBuilder
{
    private readonly MemoryStream _buffer = new();
    private readonly ThermalCodePage _codePage;

    public int Columns { get; }

    public EscPosBuilder(ThermalPaperWidth width = ThermalPaperWidth.Width80mm, ThermalCodePage codePage = ThermalCodePage.Cp437, int? columnsOverride = null)
    {
        _codePage = codePage;
        var defaultCols = width == ThermalPaperWidth.Width58mm ? 32 : 48;
        Columns = columnsOverride is >= 24 and <= 64 ? columnsOverride.Value : defaultCols;
    }

    public EscPosBuilder Initialize()
    {
        Write(0x1B, 0x40); // ESC @
        if (_codePage != ThermalCodePage.Utf8)
            Write(0x1B, 0x74, (byte)_codePage); // ESC t n
        return this;
    }

    public EscPosBuilder Align(ThermalAlign align)
    {
        Write(0x1B, 0x61, (byte)align); // ESC a n
        return this;
    }

    public EscPosBuilder Bold(bool enabled)
    {
        Write(0x1B, 0x45, enabled ? (byte)1 : (byte)0); // ESC E n
        return this;
    }

    public EscPosBuilder DoubleSize(bool doubleWidth, bool doubleHeight)
    {
        byte mode = 0;
        if (doubleWidth) mode |= 0x10;
        if (doubleHeight) mode |= 0x01;
        Write(0x1D, 0x21, mode); // GS ! n
        return this;
    }

    public EscPosBuilder Line(string text)
    {
        var sanitized = SanitizeText(text);
        foreach (var wrapped in Wrap(sanitized, Columns))
        {
            WriteText(wrapped);
            Write(0x0A);
        }
        return this;
    }

    public EscPosBuilder Pair(string left, string right)
    {
        var l = SanitizeText(left);
        var r = SanitizeText(right);
        if (l.Length + 1 + r.Length <= Columns)
        {
            WriteText(l + new string(' ', Columns - l.Length - r.Length) + r);
            Write(0x0A);
            return this;
        }
        // Wrap left label cleanly while preserving exact right-aligned amount on the final line.
        var maxLeft = Math.Max(8, Columns - r.Length - 1);
        var lines = Wrap(l, maxLeft);
        for (var i = 0; i < lines.Count - 1; i++)
        {
            WriteText(lines[i]);
            Write(0x0A);
        }
        var last = lines[^1];
        if (last.Length + 1 + r.Length <= Columns)
        {
            WriteText(last + new string(' ', Columns - last.Length - r.Length) + r);
            Write(0x0A);
        }
        else
        {
            WriteText(last);
            Write(0x0A);
            foreach (var rLine in Wrap(r, Columns))
            {
                WriteText(rLine.PadLeft(Columns));
                Write(0x0A);
            }
        }
        return this;
    }

    public EscPosBuilder Rule(char ch = '-')
    {
        var safe = ch is >= (char)0x20 and <= (char)0x7E ? ch : '-';
        WriteText(new string(safe, Columns));
        Write(0x0A);
        return this;
    }

    public EscPosBuilder Feed(byte lines = 3)
    {
        Write(0x1B, 0x64, lines); // ESC d n
        return this;
    }

    public EscPosBuilder Cut(bool full = false)
    {
        Write(0x1D, 0x56, full ? (byte)65 : (byte)66, 0x00); // GS V m n
        return this;
    }

    public EscPosBuilder CashDrawerKick(bool allowedByConfig)
    {
        if (!allowedByConfig)
            throw new InvalidOperationException("Cash drawer kick is disabled by printer configuration.");
        Write(0x1B, 0x70, 0x00, 0x19, 0xFA); // ESC p m t1 t2
        return this;
    }

    public byte[] ToBytes() => _buffer.ToArray();

    private void Write(params byte[] bytes) => _buffer.Write(bytes, 0, bytes.Length);

    private void WriteText(string text)
    {
        byte[] encoded = _codePage == ThermalCodePage.Utf8
            ? Encoding.UTF8.GetBytes(text)
            : EncodeCodePage(text, _codePage);
        _buffer.Write(encoded, 0, encoded.Length);
    }

    private static string SanitizeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch == '₱') { sb.Append("PHP "); continue; }
            if (ch == '—' || ch == '–') { sb.Append('-'); continue; }
            if (ch == '\r' || ch == '\n' || ch == '\t') { sb.Append(' '); continue; }
            if (ch < 0x20 || ch == 0x7F || (ch >= 0x80 && ch <= 0x9F)) continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static byte[] EncodeCodePage(string text, ThermalCodePage codePage)
    {
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is >= (char)0x20 and <= (char)0x7E)
            {
                bytes[i] = (byte)ch;
                continue;
            }
            bytes[i] = MapExtendedCodePage(ch, codePage);
        }
        return bytes;
    }

    private static byte MapExtendedCodePage(char ch, ThermalCodePage codePage) =>
        (codePage, ch) switch
        {
            // Common CP437 / CP858 Latin characters used in Philippine/Spanish/European cafe menus
            (_, 'Ç') => 0x80, (_, 'ü') => 0x81, (_, 'é') => 0x82, (_, 'â') => 0x83,
            (_, 'ä') => 0x84, (_, 'à') => 0x85, (_, 'å') => 0x86, (_, 'ç') => 0x87,
            (_, 'ê') => 0x88, (_, 'ë') => 0x89, (_, 'è') => 0x8A, (_, 'ï') => 0x8B,
            (_, 'î') => 0x8C, (_, 'ì') => 0x8D, (_, 'Ä') => 0x8E, (_, 'Å') => 0x8F,
            (_, 'É') => 0x90, (_, 'æ') => 0x91, (_, 'Æ') => 0x92, (_, 'ô') => 0x93,
            (_, 'ö') => 0x94, (_, 'ò') => 0x95, (_, 'û') => 0x96, (_, 'ù') => 0x97,
            (_, 'ÿ') => 0x98, (_, 'Ö') => 0x99, (_, 'Ü') => 0x9A, (_, '£') => 0x9C,
            (_, 'á') => 0xA0, (_, 'í') => 0xA1, (_, 'ó') => 0xA2, (_, 'ú') => 0xA3,
            (_, 'ñ') => 0xA4, (_, 'Ñ') => 0xA5, (_, 'ª') => 0xA6, (_, 'º') => 0xA7,
            (_, '¿') => 0xA8, (_, '½') => 0xAB, (_, '¼') => 0xAC, (_, '¡') => 0xAD,
            (_, '«') => 0xAE, (_, '»') => 0xAF, (_, '±') => 0xF1, (_, '°') => 0xF8,
            // Codepage-specific glyphs
            (ThermalCodePage.Cp437, '¢') => 0x9B, (ThermalCodePage.Cp437, '¥') => 0x9D,
            (ThermalCodePage.Cp858, 'ø') => 0x9B, (ThermalCodePage.Cp858, 'Ø') => 0x9D,
            (ThermalCodePage.Cp858, '€') => 0xD5, (ThermalCodePage.Cp858, '¢') => 0xBD,
            (ThermalCodePage.Cp858, '¥') => 0xBE, (ThermalCodePage.Cp858, 'Á') => 0xB5,
            (ThermalCodePage.Cp858, 'Í') => 0xD6, (ThermalCodePage.Cp858, 'Ó') => 0xE0,
            (ThermalCodePage.Cp858, 'Ú') => 0xE9,
            _ => (byte)'?'
        };

    public static IReadOnlyList<string> Wrap(string text, int width)
    {
        if (string.IsNullOrEmpty(text)) return [""];
        var result = new List<string>();
        var remaining = text.Trim();
        while (remaining.Length > width)
        {
            var split = remaining.LastIndexOf(' ', width);
            if (split <= 0) split = width;
            result.Add(remaining[..split].TrimEnd());
            remaining = remaining[split..].TrimStart();
        }
        if (remaining.Length > 0 || result.Count == 0) result.Add(remaining);
        return result;
    }
}
