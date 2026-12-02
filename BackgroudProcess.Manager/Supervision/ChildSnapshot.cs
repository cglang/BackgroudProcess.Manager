using System.Globalization;

namespace BackgroudProcess.Manager.Supervision
{
    public enum ChildState
    {
        /// <summary>未启动 / 已正常停止。</summary>
        Stopped = 0,

        Starting = 1,

        Running = 2,

        /// <summary>退避等待中，稍后会重启。</summary>
        WaitingRestart = 3,

        /// <summary>启动失败或异常退出且不再重启。</summary>
        Failed = 4,

        /// <summary>restart=never 时正常退出。</summary>
        Exited = 5,

        /// <summary>延时等待中，尚未拉起。</summary>
        Delayed = 6
    }

    /// <summary>守护进程对外暴露的子进程状态快照。</summary>
    public readonly record struct ChildSnapshot(
        string Name,
        ChildState State,
        int Pid,
        int Restarts,
        int UptimeSeconds,
        int? LastExitCode,
        string Message,
        int DelayRemainingSeconds = 0)
    {
        public string StateText => State switch
        {
            ChildState.Running => "运行中",
            ChildState.Starting => "启动中",
            ChildState.WaitingRestart => "等待重启",
            ChildState.Failed => "已失败",
            ChildState.Exited => "已退出",
            ChildState.Delayed => "等待启动",
            _ => "已停止"
        };

        public string UptimeText
        {
            get
            {
                if (State != ChildState.Running || UptimeSeconds <= 0) return "-";

                var span = TimeSpan.FromSeconds(UptimeSeconds);
                return span.TotalDays >= 1
                    ? $"{(int)span.TotalDays}天{span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}"
                    : span.ToString(@"hh\:mm\:ss");
            }
        }

        /// <summary>管道协议行：字段之间用 TAB 分隔。</summary>
        public string ToProtocolLine() => string.Join(
            '\t',
            Clean(Name),
            ((int)State).ToString(CultureInfo.InvariantCulture),
            Pid.ToString(CultureInfo.InvariantCulture),
            Restarts.ToString(CultureInfo.InvariantCulture),
            UptimeSeconds.ToString(CultureInfo.InvariantCulture),
            LastExitCode?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Clean(Message),
            DelayRemainingSeconds.ToString(CultureInfo.InvariantCulture));

        public static ChildSnapshot? Parse(string line)
        {
            var parts = line.Split('\t');
            if (parts.Length < 7) return null;

            return new ChildSnapshot(
                parts[0],
                (ChildState)(int.TryParse(parts[1], out var state) ? state : 0),
                int.TryParse(parts[2], out var pid) ? pid : 0,
                int.TryParse(parts[3], out var restarts) ? restarts : 0,
                int.TryParse(parts[4], out var uptime) ? uptime : 0,
                int.TryParse(parts[5], out var exit) ? exit : null,
                parts[6],
                parts.Length > 7 && int.TryParse(parts[7], out var delayRemaining) ? delayRemaining : 0);
        }

        private static string Clean(string text) =>
            text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }
}
