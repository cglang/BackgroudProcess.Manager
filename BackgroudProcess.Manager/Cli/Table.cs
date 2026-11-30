using System.Text;

namespace BackgroudProcess.Manager.Cli
{
    /// <summary>等宽表格渲染（中日韩全角字符按 2 列计算）。</summary>
    internal static class Table
    {
        public static void Print(IReadOnlyList<string> headers, IReadOnlyList<string[]> rows)
        {
            var widths = new int[headers.Count];
            for (var c = 0; c < headers.Count; c++)
            {
                widths[c] = DisplayWidth(headers[c]);
                foreach (var row in rows)
                    if (c < row.Length)
                        widths[c] = Math.Max(widths[c], DisplayWidth(row[c]));
            }

            Console.WriteLine(Row(headers, widths));
            Console.WriteLine(string.Join("  ", widths.Select(w => new string('-', w))));
            foreach (var row in rows)
                Console.WriteLine(Row(row, widths));
        }

        public static string Truncate(string text, int maxWidth)
        {
            if (DisplayWidth(text) <= maxWidth) return text;

            var sb = new StringBuilder();
            var width = 0;
            foreach (var ch in text)
            {
                var w = IsWide(ch) ? 2 : 1;
                if (width + w > maxWidth - 3) break;
                sb.Append(ch);
                width += w;
            }

            return sb.Append("...").ToString();
        }

        private static string Row(IReadOnlyList<string> cells, int[] widths)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < cells.Count; i++)
            {
                if (i > 0) sb.Append("  ");
                sb.Append(cells[i]);
                sb.Append(' ', Math.Max(0, widths[i] - DisplayWidth(cells[i])));
            }

            return sb.ToString().TrimEnd();
        }

        private static int DisplayWidth(string text)
        {
            var width = 0;
            foreach (var ch in text)
                width += IsWide(ch) ? 2 : 1;
            return width;
        }

        private static bool IsWide(char ch) =>
            ch is >= '\u1100' and <= '\u115F'
                or >= '\u2E80' and <= '\uA4CF'
                or >= '\uAC00' and <= '\uD7A3'
                or >= '\uF900' and <= '\uFAFF'
                or >= '\uFE30' and <= '\uFE6F'
                or >= '\uFF00' and <= '\uFF60'
                or >= '\uFFE0' and <= '\uFFE6';
    }
}
