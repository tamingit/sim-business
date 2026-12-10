using System.Globalization;
using System.Text;

namespace Tx.Core.Data;

/// <summary>Formats values for PostgreSQL COPY text format.</summary>
public static class CopyText
{
    public static string Line(string?[] values)
    {
        var sb = new StringBuilder(values.Length * 12);
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('\t');
            }
            var v = values[i];
            if (v == null)
            {
                sb.Append("\\N");
                continue;
            }
            foreach (var ch in v)
            {
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    default: sb.Append(ch); break;
                }
            }
        }
        sb.Append('\n');
        return sb.ToString();
    }

    public static string Dec(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);

    public static string Num(long n) => n.ToString(CultureInfo.InvariantCulture);

    public static string Bool(bool b) => b ? "t" : "f";

    public static string Date(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
