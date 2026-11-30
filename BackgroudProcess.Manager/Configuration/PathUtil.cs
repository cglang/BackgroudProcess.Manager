using System.Text;

namespace BackgroudProcess.Manager.Configuration
{
    /// <summary>路径展开与规范化。</summary>
    internal static class PathUtil
    {
        /// <summary>展开 ~ 与 %ENV% 变量。</summary>
        public static string Expand(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;

            var text = value.Trim();
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (text == "~") text = home;
            else if (text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
                text = Path.Combine(home, text[2..]);

            try { text = Environment.ExpandEnvironmentVariables(text); }
            catch { /* 保持原样 */ }

            return text.Trim();
        }

        /// <summary>展开后按 baseDirectory 解析为绝对路径；失败时原样返回。</summary>
        public static string Resolve(string value, string baseDirectory)
        {
            var text = Expand(value);
            if (string.IsNullOrEmpty(text)) return string.Empty;

            try
            {
                var root = string.IsNullOrWhiteSpace(baseDirectory)
                    ? Directory.GetCurrentDirectory()
                    : baseDirectory;
                return Path.GetFullPath(text, root);
            }
            catch
            {
                return text;
            }
        }

        /// <summary>把任意名称变成可用的文件名。</summary>
        public static string SafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "process";

            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (var ch in name)
                sb.Append(Array.IndexOf(invalid, ch) >= 0 || ch is '\t' or '\r' or '\n' ? '_' : ch);

            var result = sb.ToString().Trim().Trim('.');
            return result.Length == 0 ? "process" : result;
        }
    }
}
