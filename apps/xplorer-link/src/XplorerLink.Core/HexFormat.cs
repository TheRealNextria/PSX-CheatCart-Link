using System.Text;

namespace XplorerLink;

public static class HexFormat
{
    /// <summary>Classic hex dump, 16 bytes per line, at most maxBytes.</summary>
    public static string Format(ReadOnlySpan<byte> data, uint baseAddress, int maxBytes = int.MaxValue)
    {
        int n = Math.Min(data.Length, maxBytes);
        var sb = new StringBuilder(n * 5);
        for (int i = 0; i < n; i += 16)
        {
            sb.Append((baseAddress + (uint)i).ToString("X8")).Append("  ");
            for (int k = 0; k < 16; k++)
            {
                if (i + k < n) sb.Append(data[i + k].ToString("X2")).Append(' ');
                else sb.Append("   ");
                if (k == 7) sb.Append(' ');
            }
            sb.Append(' ');
            for (int k = 0; k < 16 && i + k < n; k++)
            {
                byte b = data[i + k];
                sb.Append(b >= 32 && b < 127 ? (char)b : '.');
            }
            sb.AppendLine();
        }
        if (n < data.Length) sb.AppendLine($"... ({data.Length - n} more bytes)");
        return sb.ToString();
    }
}
