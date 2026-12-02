using BackgroudProcess.Manager.Configuration;
using BackgroudProcess.Manager.Ipc;
using BackgroudProcess.Manager.Supervision;

namespace BackgroudProcess.Manager.Cli
{
    internal static class ListCommand
    {
        private const int MaxPathWidth = 70;

        public static int Run(string? configPath)
        {
            AppConfig config;
            try { config = AppConfig.Load(configPath); }
            catch (Exception ex) { Console.WriteLine($"读取配置失败: {ex.Message}"); return 1; }

            var response = PipeClient.TrySend(new IpcRequest("list"), 2000);
            var daemonRunning = response is { Success: true };
            var snapshots = daemonRunning
                ? response!.Lines.Select(ChildSnapshot.Parse).Where(s => s.HasValue).Select(s => s!.Value)
                    .ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ChildSnapshot>(StringComparer.OrdinalIgnoreCase);

            var headers = new[] { "序号", "名称", "状态", "PID", "重启", "运行时长", "自启", "策略", "路径" };
            var rows = new List<string[]>();

            for (var i = 0; i < config.Entries.Count; i++)
            {
                var entry = config.Entries[i];
                snapshots.TryGetValue(entry.Name, out var snapshot);

                var state = !daemonRunning
                    ? "未守护"
                    : snapshot.Name is null ? "未登记" : snapshot.StateText;

                rows.Add(new[]
                {
                    (i + 1).ToString(),
                    entry.Name,
                    state,
                    snapshot.Pid > 0 ? snapshot.Pid.ToString() : "-",
                    daemonRunning && snapshot.Restarts > 0 ? snapshot.Restarts.ToString() : "-",
                    daemonRunning ? snapshot.UptimeText : "-",
                    entry.AutoStart ? "是" : "否",
                    entry.Restart == RestartPolicy.Always ? "重启" : "不重启",
                    Table.Truncate(string.IsNullOrWhiteSpace(entry.Path) ? "-" : entry.Display, MaxPathWidth)
                });
            }

            if (rows.Count == 0)
            {
                Console.WriteLine("暂无配置。");
                Console.WriteLine($"配置文件: {config.FilePath}");
                Console.WriteLine("添加一个: bpm add <名称> <路径> [--args \"...\"]");
                return 0;
            }

            Table.Print(headers, rows);

            // 失败/等待重启的原因单独列出来，避免把表格撑宽
            var notes = snapshots.Values
                .Where(s => s.Message.Length > 0 && s.State is ChildState.Failed or ChildState.WaitingRestart or ChildState.Delayed)
                .ToList();

            if (notes.Count > 0)
            {
                Console.WriteLine();
                foreach (var note in notes)
                {
                    var detail = note.State == ChildState.Delayed && note.DelayRemainingSeconds > 0
                        ? $"还需 {note.DelayRemainingSeconds} 秒启动"
                        : note.Message;
                    Console.WriteLine($"  {note.Name}: {detail}");
                }
            }

            Console.WriteLine();
            if (daemonRunning)
                PrintDaemonInfo();
            else
                Console.WriteLine("守护进程未运行，执行 bpm daemon --detach 开始守护。");

            return 0;
        }

        private static void PrintDaemonInfo()
        {
            var info = PipeClient.TrySend(new IpcRequest("info"), 1000);
            if (info is not { Success: true } || info.Lines.Count == 0)
            {
                Console.WriteLine("守护进程: 运行中");
                return;
            }

            var values = info.Lines
                .Select(line => line.Split('=', 2))
                .Where(pair => pair.Length == 2)
                .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase);

            var pid = values.GetValueOrDefault("pid", "?");
            var version = values.GetValueOrDefault("version", "?");
            var poll = values.GetValueOrDefault("poll", "?");
            var startedAt = long.TryParse(values.GetValueOrDefault("started"), out var unix)
                ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime
                : DateTime.Now;

            var uptime = DateTime.Now - startedAt;

            Console.WriteLine(
                $"守护进程: 运行中  pid={pid}  v{version}  " +
                $"已运行 {(int)uptime.TotalHours:00}:{uptime.Minutes:00}:{uptime.Seconds:00}  检查间隔 {poll}s");
        }
    }
}
