using BackgroudProcess.Manager.Configuration;
using BackgroudProcess.Manager.Logging;

namespace BackgroudProcess.Manager.Cli
{
    internal static class LogsCommand
    {
        public static int Run(string? configPath, string[] args)
        {
            AppConfig config;
            try { config = AppConfig.Load(configPath); }
            catch (Exception ex) { Console.WriteLine($"读取配置失败: {ex.Message}"); return 1; }

            var lines = 40;
            var follow = false;
            var target = string.Empty;

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "-n" or "--lines" when i + 1 < args.Length:
                        if (!int.TryParse(args[++i], out lines)) lines = 40;
                        break;
                    case "-f" or "--follow":
                        follow = true;
                        break;
                    default:
                        if (target.Length == 0) target = args[i];
                        break;
                }
            }

            if (target.Length == 0)
            {
                ShowAvailableLogs(config);
                return 0;
            }

            var entry = EntryCommands.Resolve(config, target, out var error);
            if (entry is null)
            {
                Console.WriteLine(error);
                return 1;
            }

            var path = config.Daemon.ResolveLogPath(entry);
            if (!File.Exists(path))
            {
                Console.WriteLine($"暂无日志: {path}");
                return 1;
            }

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            return LogTail.Print(path, lines, follow, cts.Token);
        }

        private static void ShowAvailableLogs(AppConfig config)
        {
            var directory = config.Daemon.LogDirectory;
            Console.WriteLine($"日志目录: {directory}");

            if (!Directory.Exists(directory))
            {
                Console.WriteLine("（还没有日志）");
                return;
            }

            var files = new DirectoryInfo(directory)
                .GetFiles("*.log")
                .Where(f => !Path.GetFileNameWithoutExtension(f.Name).Contains('.'))
                .OrderBy(f => f.Name)
                .ToList();

            if (files.Count == 0)
            {
                Console.WriteLine("（还没有日志）");
                return;
            }

            foreach (var file in files)
                Console.WriteLine($"  {Path.GetFileNameWithoutExtension(file.Name),-20} {file.Length,10:N0} B  {file.LastWriteTime:yyyy-MM-dd HH:mm:ss}");

            Console.WriteLine();
            Console.WriteLine("查看: bpm logs <名称> [-n 100] [-f]");
        }
    }
}
