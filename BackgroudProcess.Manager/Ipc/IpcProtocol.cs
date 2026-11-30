using System.Text;

namespace BackgroudProcess.Manager.Ipc
{
    /// <summary>管道名 / 互斥体名：按「用户 + 会话」隔离，避免多用户互相干扰。</summary>
    internal static class IpcNames
    {
        public static string Instance { get; } = Sanitize(
            $"{Environment.UserName}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}");

        public static string PipeName => $"bpm-{Instance}";

        public static string MutexName => $@"Local\bpm-daemon-{Instance}";

        private static string Sanitize(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (var ch in text)
                sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
            return sb.ToString();
        }
    }

    /// <summary>请求：单行，字段用 TAB 分隔。</summary>
    internal readonly record struct IpcRequest(string Verb, string[] Args)
    {
        public IpcRequest(string verb) : this(verb, []) { }

        public string Arg(int index) => index >= 0 && index < Args.Length ? Args[index] : string.Empty;

        public string Serialize() =>
            string.Join('\t', new[] { Verb }.Concat(Args)) + "\n";

        public static IpcRequest Parse(string line)
        {
            var parts = line.TrimEnd('\r', '\n').Split('\t');
            if (parts.Length == 0 || parts[0].Length == 0) return new IpcRequest("ping");
            return new IpcRequest(parts[0], parts.Length > 1 ? parts[1..] : []);
        }
    }

    /// <summary>响应：首行 OK/ERR + 行数，随后是数据行。</summary>
    internal sealed class IpcResponse
    {
        private IpcResponse(bool ok, IReadOnlyList<string> lines) => (Success, Lines) = (ok, lines);

        public bool Success { get; }

        public IReadOnlyList<string> Lines { get; }

        public string Message => string.Join(Environment.NewLine, Lines);

        public static IpcResponse Ok(params string[] lines) => new(true, lines);

        public static IpcResponse OkLines(IReadOnlyList<string> lines) => new(true, lines);

        public static IpcResponse Error(string message) => new(false, [message]);

        public string Serialize()
        {
            var sb = new StringBuilder();
            sb.Append(Success ? "OK" : "ERR").Append('\t').Append(Lines.Count).Append('\n');
            foreach (var line in Lines) sb.Append(line).Append('\n');
            return sb.ToString();
        }

        public static IpcResponse Parse(TextReader reader)
        {
            var header = reader.ReadLine();
            if (header is null) throw new IOException("管道返回空响应");

            var parts = header.Split('\t');
            var ok = parts[0].Equals("OK", StringComparison.OrdinalIgnoreCase);
            var count = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;

            var lines = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                var line = reader.ReadLine();
                if (line is null) break;
                lines.Add(line);
            }

            return new IpcResponse(ok, lines);
        }
    }
}
