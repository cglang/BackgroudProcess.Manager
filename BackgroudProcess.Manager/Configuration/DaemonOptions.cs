namespace BackgroudProcess.Manager.Configuration
{
    /// <summary>[daemon] 段：守护进程自身的参数。</summary>
    public sealed class DaemonOptions
    {
        /// <summary>状态检查间隔（秒）。</summary>
        public int PollSeconds { get; set; } = 5;

        /// <summary>日志目录（已解析为绝对路径）。</summary>
        public string LogDirectory { get; set; } = string.Empty;

        /// <summary>单个日志文件的大小上限（字节）。</summary>
        public long LogMaxBytes { get; set; } = 10L * 1024 * 1024;

        /// <summary>保留的轮转文件个数。</summary>
        public int LogKeep { get; set; } = 3;

        /// <summary>停止子进程时的优雅等待时间（秒），超时后强杀进程树。</summary>
        public int StopTimeoutSeconds { get; set; } = 5;

        /// <summary>守护进程退出时是否连同子进程一起结束。</summary>
        public bool KillChildrenOnExit { get; set; } = true;

        /// <summary>某个条目对应的日志文件路径。</summary>
        public string ResolveLogPath(ProcessEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.LogFile))
                return PathUtil.Resolve(entry.LogFile, entry.BaseDirectory);

            var name = PathUtil.SafeFileName(entry.Name);
            return Path.Combine(LogDirectory, name + ".log");
        }
    }
}
