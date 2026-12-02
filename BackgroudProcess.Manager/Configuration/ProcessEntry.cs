namespace BackgroudProcess.Manager.Configuration
{
    /// <summary>进程退出后的处理策略。</summary>
    public enum RestartPolicy
    {
        /// <summary>退出后一直重试（带退避）。</summary>
        Always = 0,

        /// <summary>退出后不再重启。</summary>
        Never = 1
    }

    /// <summary>一条被守护进程的配置（来自 INI 中的一个 [名称] 段）。</summary>
    public sealed class ProcessEntry
    {
        public string Name { get; init; } = string.Empty;

        /// <summary>可执行文件（或脚本）路径，支持 %ENV% 与 ~，相对路径相对于配置文件目录。</summary>
        public string Path { get; init; } = string.Empty;

        public string Arguments { get; init; } = string.Empty;

        public string WorkingDirectory { get; init; } = string.Empty;

        /// <summary>可选：日志解码编码，如 utf-8 / gbk。</summary>
        public string Encoding { get; init; } = string.Empty;

        /// <summary>可选：日志文件路径覆盖。</summary>
        public string? LogFile { get; init; }

        /// <summary>守护进程启动时是否自动拉起。</summary>
        public bool AutoStart { get; init; } = true;

        public RestartPolicy Restart { get; init; } = RestartPolicy.Always;

        /// <summary>守护进程首次拉起前等待的秒数，0 表示立即启动。</summary>
        public int DelaySeconds { get; init; }

        /// <summary>配置文件所在目录，用于解析相对路径。</summary>
        public string BaseDirectory { get; init; } = string.Empty;

        public string ResolvedPath => PathUtil.Resolve(Path, BaseDirectory);

        public string ResolvedWorkingDirectory
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(WorkingDirectory))
                    return PathUtil.Resolve(WorkingDirectory, BaseDirectory);

                try { return System.IO.Path.GetDirectoryName(ResolvedPath) ?? BaseDirectory; }
                catch { return BaseDirectory; }
            }
        }

        public bool HasProgram => !string.IsNullOrWhiteSpace(Path);

        /// <summary>启动参数签名，变化时守护进程会重启该子进程。delay 不属于启动参数。</summary>
        public string LaunchSignature => string.Join(
            '\u001f',
            Path, Arguments, WorkingDirectory, Encoding, LogFile ?? string.Empty);

        public string Display => string.IsNullOrWhiteSpace(Arguments) ? ResolvedPath : $"{ResolvedPath} {Arguments}";

        public override string ToString() => $"{Name} => {Display}";
    }
}
