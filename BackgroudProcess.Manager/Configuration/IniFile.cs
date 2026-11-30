namespace BackgroudProcess.Manager.Configuration
{
    /// <summary>
    /// 最小 INI 实现：保留注释与原有排版，只改动被编辑的那一行。
    /// 规则：注释必须以 ; 或 # 独占一行（不支持行尾注释，因为 args 里可能有分号）。
    /// </summary>
    internal sealed class IniFile
    {
        private readonly List<string> lines = new();

        public static IniFile Load(string path)
        {
            var ini = new IniFile();
            if (File.Exists(path))
                ini.lines.AddRange(File.ReadAllLines(path));
            return ini;
        }

        public IReadOnlyList<string> Lines => lines;

        public IEnumerable<string> Sections
        {
            get
            {
                foreach (var line in lines)
                    if (TryParseHeader(line, out var name))
                        yield return name;
            }
        }

        public bool HasSection(string section) => TryFindSection(section, out _, out _);

        /// <summary>取某个键的值（同键多次出现时以最后一次为准）。</summary>
        public string? Get(string section, string key)
        {
            if (!TryFindSection(section, out var start, out var end)) return null;

            string? found = null;
            for (var i = start + 1; i < end; i++)
                if (TryParseEntry(lines[i], out var k, out var v) && k.Equals(key, StringComparison.OrdinalIgnoreCase))
                    found = v;

            return found;
        }

        public void Set(string section, string key, string value)
        {
            if (!TryFindSection(section, out var start, out var end))
            {
                if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
                    lines.Add(string.Empty);

                lines.Add($"[{section}]");
                lines.Add($"{key} = {value}");
                return;
            }

            for (var i = start + 1; i < end; i++)
            {
                if (!TryParseEntry(lines[i], out var k, out _)) continue;
                if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;

                var eq = lines[i].IndexOf('=');
                var prefix = eq >= 0 ? lines[i][..(eq + 1)] : $"{key} =";
                lines[i] = $"{prefix} {value}".TrimEnd();
                return;
            }

            // 插到该段最后一行有效内容之后
            var insertAt = end;
            for (var i = end - 1; i > start; i--)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                insertAt = i + 1;
                break;
            }

            lines.Insert(insertAt, $"{key} = {value}");
        }

        public bool Remove(string section, string key)
        {
            if (!TryFindSection(section, out var start, out var end)) return false;

            for (var i = start + 1; i < end; i++)
            {
                if (!TryParseEntry(lines[i], out var k, out _)) continue;
                if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;

                lines.RemoveAt(i);
                return true;
            }

            return false;
        }

        public bool RemoveSection(string section)
        {
            if (!TryFindSection(section, out var start, out var end)) return false;

            lines.RemoveRange(start, end - start);
            if (start > 0 && start - 1 < lines.Count && string.IsNullOrWhiteSpace(lines[start - 1]))
                lines.RemoveAt(start - 1);

            return true;
        }

        public string ToText() => lines.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, lines) + Environment.NewLine;

        /// <summary>原子写入：先写临时文件再替换，避免读到半截配置。</summary>
        public void Save(string path)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var temp = path + ".tmp";
            File.WriteAllText(temp, ToText(), new System.Text.UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }

        private bool TryFindSection(string section, out int start, out int end)
        {
            start = -1;
            end = lines.Count;

            for (var i = 0; i < lines.Count; i++)
            {
                if (!TryParseHeader(lines[i], out var name)) continue;

                if (start < 0)
                {
                    if (name.Equals(section, StringComparison.OrdinalIgnoreCase)) start = i;
                }
                else
                {
                    end = i;
                    return true;
                }
            }

            return start >= 0;
        }

        private static bool TryParseHeader(string line, out string name)
        {
            name = string.Empty;
            var text = line.Trim();
            if (text.Length < 3 || text[0] != '[' || text[^1] != ']') return false;

            name = text[1..^1].Trim();
            return name.Length > 0;
        }

        private static bool TryParseEntry(string line, out string key, out string value)
        {
            key = string.Empty;
            value = string.Empty;

            var text = line.Trim();
            if (text.Length == 0 || text[0] is ';' or '#') return false;

            var eq = text.IndexOf('=');
            if (eq <= 0) return false;

            key = text[..eq].Trim();
            value = text[(eq + 1)..].Trim();
            return key.Length > 0;
        }
    }
}
