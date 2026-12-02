using System.Globalization;

namespace BackgroudProcess.Manager.Configuration
{
    /// <summary>INI 配置的加载 / 查询 / 编辑（守护进程只读，CLI 负责写）。</summary>
    public sealed class AppConfig
    {
        public const string DaemonSection = "daemon";
        public const string DefaultsSection = "defaults";

        private readonly List<ProcessEntry> entries = new();
        private readonly IniFile ini;

        private AppConfig(string filePath, IniFile ini)
        {
            FilePath = filePath;
            this.ini = ini;
            BaseDirectory = Path.GetDirectoryName(filePath) ?? Program.BasePath;
            Daemon = new DaemonOptions { LogDirectory = Path.Combine(BaseDirectory, "logs") };
            Parse();
        }

        public string FilePath { get; }

        public string BaseDirectory { get; }

        public DaemonOptions Daemon { get; }

        public IReadOnlyList<ProcessEntry> Entries => entries;

        public static string DefaultPath() => Path.Combine(Program.BasePath, "bpm.ini");

        public static AppConfig Load(string? filePath = null)
        {
            var path = Path.GetFullPath(string.IsNullOrWhiteSpace(filePath) ? DefaultPath() : filePath);

            if (!File.Exists(path))
            {
                // 首次运行：写一份带注释的示例配置
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(path, Template, new System.Text.UTF8Encoding(false));
            }

            return new AppConfig(path, IniFile.Load(path));
        }

        public ProcessEntry? Find(string nameOrIndex)
        {
            if (int.TryParse(nameOrIndex, out var index))
                return index >= 1 && index <= entries.Count ? entries[index - 1] : null;

            return entries.FirstOrDefault(e => e.Name.Equals(nameOrIndex, StringComparison.OrdinalIgnoreCase));
        }

        // ---------------------------------------------------------------- 编辑

        public bool AddEntry(string name, string path, string? args, string? cwd, bool autoStart,
                            RestartPolicy restart, string? encoding, string? logFile, int delaySeconds, out string error)
        {
            error = string.Empty;

            if (!IsValidName(name, out error)) return false;
            if (Find(name) is not null) { error = $"已存在同名项: {name}"; return false; }
            if (string.IsNullOrWhiteSpace(path)) { error = "path 不能为空"; return false; }

            Apply(name, path, args, cwd, autoStart, restart, encoding, logFile, delaySeconds);
            return true;
        }

        /// <summary>修改单个键；key 支持别名，见 <see cref="NormalizeKey"/>。</summary>
        public bool EditEntry(string name, string key, string value, out string error)
        {
            error = string.Empty;

            if (!ini.HasSection(name)) { error = $"未找到: {name}"; return false; }

            switch (NormalizeKey(key))
            {
                case "path":
                case "args":
                case "cwd":
                case "encoding":
                case "log":
                    if (string.IsNullOrWhiteSpace(value)) ini.Remove(name, key);
                    else ini.Set(name, key, value);
                    break;

                case "auto_start":
                    if (!TryParseBool(value, out var autoStart)) { error = "auto_start 需要 true / false"; return false; }
                    ini.Set(name, "auto_start", autoStart ? "true" : "false");
                    break;

                case "restart":
                    if (TryParseRestart(value, out var policy)) ini.Set(name, "restart", policy == RestartPolicy.Always ? "always" : "never");
                    else if (TryParseBool(value, out var restart)) ini.Set(name, "restart", restart ? "always" : "never");
                    else { error = "restart 需要 always / never"; return false; }
                    break;

                case "delay":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var delay) || delay < 0)
                    { error = "delay 需要非负整数（秒）"; return false; }
                    if (delay == 0) ini.Remove(name, "delay");
                    else ini.Set(name, "delay", Math.Min(delay, 86400).ToString(CultureInfo.InvariantCulture));
                    break;

                default:
                    error = $"只支持编辑: path, args, cwd, auto_start, restart, encoding, log, delay（收到 {key}）";
                    return false;
            }

            ini.Save(FilePath);
            return true;
        }

        public bool RemoveEntry(string name, out string error)
        {
            error = string.Empty;
            if (!ini.HasSection(name)) { error = $"未找到: {name}"; return false; }

            ini.RemoveSection(name);
            ini.Save(FilePath);
            return true;
        }

        public static bool IsValidName(string name, out string error)
        {
            error = string.Empty;
            var trimmed = name?.Trim() ?? string.Empty;

            if (trimmed.Length == 0) { error = "名称不能为空"; return false; }
            if (trimmed.IndexOfAny(['[', ']', '\t', '\r', '\n']) >= 0) { error = "名称不能包含 [ ] 或换行制表符"; return false; }

            if (trimmed.Equals(DaemonSection, StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals(DefaultsSection, StringComparison.OrdinalIgnoreCase))
            {
                error = $"{trimmed} 是保留段名";
                return false;
            }

            return true;
        }

        // ---------------------------------------------------------------- 解析

        private void Apply(string name, string path, string? args, string? cwd, bool autoStart,
                           RestartPolicy restart, string? encoding, string? logFile, int delaySeconds)
        {
            ini.Set(name, "path", path);

            SetOrRemove(name, "args", args);
            SetOrRemove(name, "cwd", cwd);
            SetOrRemove(name, "encoding", encoding);
            SetOrRemove(name, "log", logFile);

            ini.Set(name, "auto_start", autoStart ? "true" : "false");
            ini.Set(name, "restart", restart == RestartPolicy.Always ? "always" : "never");
            SetOrRemove(name, "delay", delaySeconds > 0
                ? Math.Clamp(delaySeconds, 1, 86400).ToString(CultureInfo.InvariantCulture)
                : null);

            ini.Save(FilePath);
        }

        private void SetOrRemove(string section, string key, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) ini.Remove(section, key);
            else ini.Set(section, key, value);
        }

        private void Parse()
        {
            entries.Clear();

            // [daemon] 只认自己段里的键，不受 [defaults] 影响
            var poll = GetInt(DaemonSection, "poll", 5, inherit: false);
            var logDir = ini.Get(DaemonSection, "log_dir");
            var maxMb = GetDouble(DaemonSection, "log_max_mb", 10);
            var keep = GetInt(DaemonSection, "log_keep", 3);
            var stopTimeout = GetInt(DaemonSection, "stop_timeout", 5);
            var killOnExit = GetBool(DaemonSection, "kill_children_on_exit", true, inherit: false);

            Daemon.PollSeconds = Math.Clamp(poll, 1, 3600);
            Daemon.LogMaxBytes = (long)(Math.Clamp(maxMb, 0.1, 4096) * 1024 * 1024);
            Daemon.LogKeep = Math.Clamp(keep, 1, 100);
            Daemon.StopTimeoutSeconds = Math.Clamp(stopTimeout, 0, 600);
            Daemon.KillChildrenOnExit = killOnExit;
            Daemon.LogDirectory = string.IsNullOrWhiteSpace(logDir)
                ? Path.Combine(BaseDirectory, "logs")
                : PathUtil.Resolve(logDir, BaseDirectory);

            foreach (var section in ini.Sections)
            {
                if (section.Equals(DaemonSection, StringComparison.OrdinalIgnoreCase)) continue;
                if (section.Equals(DefaultsSection, StringComparison.OrdinalIgnoreCase)) continue;

                entries.Add(ParseEntry(section));
            }
        }

        private ProcessEntry ParseEntry(string name) => new()
        {
            Name = name,
            BaseDirectory = BaseDirectory,
            Path = GetValue(name, "path") ?? string.Empty,
            Arguments = GetValue(name, "args") ?? string.Empty,
            WorkingDirectory = GetValue(name, "cwd") ?? string.Empty,
            Encoding = GetValue(name, "encoding") ?? GetValue(name, "log_encoding") ?? string.Empty,
            LogFile = GetValue(name, "log"),
            AutoStart = GetBool(name, "auto_start", true),
            Restart = GetRestart(name, RestartPolicy.Always),
            DelaySeconds = Math.Clamp(GetInt(name, "delay", 0), 0, 86400),
        };

        /// <summary>先取当前段，再回落到 [defaults] 段。</summary>
        private string? GetValue(string section, string key, bool inherit = true) =>
            ini.Get(section, key) ?? (inherit ? ini.Get(DefaultsSection, key) : null);

        private bool GetBool(string section, string key, bool fallback, bool inherit = true) =>
            TryParseBool(GetValue(section, key, inherit), out var value) ? value : fallback;

        private int GetInt(string section, string key, int fallback, bool inherit = true) =>
            int.TryParse(GetValue(section, key, inherit), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

        private double GetDouble(string section, string key, double fallback, bool inherit = true) =>
            double.TryParse(GetValue(section, key, inherit), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

        private RestartPolicy GetRestart(string section, RestartPolicy fallback)
        {
            var raw = GetValue(section, "restart");
            if (TryParseRestart(raw, out var policy)) return policy;
            if (TryParseBool(raw, out var restart)) return restart ? RestartPolicy.Always : RestartPolicy.Never;
            return fallback;
        }

        public static bool TryParseBool(string? text, out bool value)
        {
            value = false;
            if (string.IsNullOrWhiteSpace(text)) return false;

            switch (text.Trim().ToLowerInvariant())
            {
                case "1": case "true": case "yes": case "y": case "on": case "是":
                    value = true; return true;
                case "0": case "false": case "no": case "n": case "off": case "否":
                    value = false; return true;
                default:
                    return false;
            }
        }

        public static bool TryParseRestart(string? text, out RestartPolicy policy)
        {
            policy = RestartPolicy.Always;
            if (string.IsNullOrWhiteSpace(text)) return false;

            switch (text.Trim().ToLowerInvariant())
            {
                case "always": case "auto": case "restart": case "重试": case "重启":
                    policy = RestartPolicy.Always; return true;
                case "never": case "no": case "none": case "不重启": case "停止":
                    policy = RestartPolicy.Never; return true;
                default:
                    return false;
            }
        }

        public static string NormalizeKey(string key) => key.Trim().ToLowerInvariant() switch
        {
            "path" or "bin" or "binpath" or "exe" or "program" => "path",
            "args" or "arguments" or "command" => "args",
            "cwd" or "workdir" or "workingdirectory" or "dir" => "cwd",
            "auto_start" or "autostart" or "auto" => "auto_start",
            "restart" or "restart_policy" or "policy" => "restart",
            "encoding" or "enc" or "log_encoding" => "encoding",
            "log" or "logfile" or "log_file" => "log",
            "delay" or "start_delay" or "wait" => "delay",
            _ => key.Trim().ToLowerInvariant()
        };

        private const string Template = """
            ; bpm 配置文件（INI 格式）
            ; 每个 [名称] 段描述一个被守护的进程。
            ; 注释必须独占一行，不要写在值后面。
            ;
            ; [web]
            ; path = C:\apps\web\web.exe
            ; args = --port 8080
            ; cwd = C:\apps\web
            ; auto_start = true
            ; restart = always
            ; encoding = utf-8
            ;
            ; auto_start  守护进程启动时是否自动拉起
            ; restart     always = 退出后一直重试；never = 退出后不再重启
            ; encoding    日志解码编码，中文控制台程序可写 gbk
            ; delay       首次拉起前等待的秒数（默认 0，不等待）
            ;
            ; [daemon]
            ; poll = 5
            ; log_dir = logs
            ; log_max_mb = 10
            ; log_keep = 3
            ; stop_timeout = 5
            ; kill_children_on_exit = true

            """;
    }
}
