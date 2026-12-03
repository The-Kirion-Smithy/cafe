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
            WriteText(r.PadLeft(Columns));
            Write(0x0A);
        }
        return this;
    }

    public EscPosBuilder Rule(char ch = '-')
    {
        WriteText(new string(ch, Columns));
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
            : Encoding.ASCII.GetBytes(ToPrintableAscii(text));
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
            if (ch >= 0x20) sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string ToPrintableAscii(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
            sb.Append(ch is >= (char)0x20 and <= (char)0x7E ? ch : '?');
        return sb.ToString();
    }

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
