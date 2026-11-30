using BackgroudProcess.Manager.Cli;
using BackgroudProcess.Manager.Configuration;
using BackgroudProcess.Manager.Ipc;

namespace BackgroudProcess.Manager
{
    internal static class Program
    {
#if DEBUG
        public static string BasePath => AppDomain.CurrentDomain.BaseDirectory;
#else
        public static string BasePath
        {
            get
            {
                var userPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(userPath, ".config", "bpm");
            }
        }
#endif

        /// <summary>--quiet：后台模式下不往控制台输出（只写 daemon.log）。</summary>
        public static bool Quiet { get; private set; }

        private static async Task<int> Main(string[] args)
        {
            if (Console.IsOutputRedirected)
            {
                // 管道/文件重定向时统一用 UTF-8，避免中文输出变成 OEM 代码页
                try { Console.OutputEncoding = new System.Text.UTF8Encoding(false); } catch { }
            }

            try
            {
                return await RunAsync(args).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[error] {ex.Message}");
                return 1;
            }
        }

        private static async Task<int> RunAsync(string[] args)
        {
            args = ExtractOptions(args, out var configPath);

            if (args.Length == 0) return ListCommand.Run(configPath);

            var command = args[0].ToLowerInvariant();
            var rest = args.Length > 1 ? args[1..] : [];

            switch (command)
            {
                case "list":
                case "ls":
                case "status":
                    return ListCommand.Run(configPath);

                case "daemon":
                case "daemonize":
                    return await DaemonCommand.RunAsync(configPath, rest).ConfigureAwait(false);

                case "start":
                case "run":
                    return SendCommand(configPath, "start", rest, "<名称|序号>");

                case "stop":
                    return SendCommand(configPath, "stop", rest, "<名称|序号>");

                case "restart":
                case "rs":
                    return SendCommand(configPath, "restart", rest, "<名称|序号>");

                case "add":
                case "new":
                    return EntryCommands.Add(configPath, rest);

                case "remove":
                case "rm":
                case "delete":
                    return EntryCommands.Remove(configPath, rest);

                case "edit":
                    return EntryCommands.Edit(configPath, rest);

                case "logs":
                case "log":
                    return LogsCommand.Run(configPath, rest);

                case "reload":
                    return EntryCommands.Reload();

                case "config":
                    return ShowConfig(configPath);

                case "version":
                case "-v":
                case "--version":
                    Console.WriteLine(AppInfo.Display);
                    return 0;

                case "help":
                case "-h":
                case "--help":
                case "-?":
                    ShowHelp();
                    return 0;

                default:
                    Console.WriteLine($"未知命令: {command}");
                    ShowHelp();
                    return 1;
            }
        }

        private static int SendCommand(string? configPath, string verb, string[] rest, string usage)
        {
            if (rest.Length == 0)
            {
                Console.WriteLine($"用法: bpm {verb} {usage}");
                return 1;
            }

            var name = rest[0];

            // 序号 / 大小写统一成配置里的真实名称
            try
            {
                var entry = AppConfig.Load(configPath).Find(name);
                if (entry is not null) name = entry.Name;
            }
            catch { /* 配置读不了就让守护进程自己报错 */ }

            var response = PipeClient.TrySend(new IpcRequest(verb, [name]));
            if (response is null)
            {
                Console.WriteLine("守护进程未运行，请先执行: bpm daemon --detach");
                return 1;
            }

            Console.WriteLine(response.Message);
            return response.Success ? 0 : 1;
        }

        private static int ShowConfig(string? configPath)
        {
            var config = AppConfig.Load(configPath);

            Console.WriteLine($"配置文件: {config.FilePath}");
            Console.WriteLine($"日志目录: {config.Daemon.LogDirectory}");
            Console.WriteLine($"检查间隔: {config.Daemon.PollSeconds}s");
            Console.WriteLine($"条目数量: {config.Entries.Count}");
            Console.WriteLine($"守护进程: {(PipeClient.IsAvailable() ? "运行中" : "未运行")}");

            return 0;
        }

        /// <summary>剥离全局选项：--config/-c、--quiet/-q。</summary>
        private static string[] ExtractOptions(string[] args, out string? configPath)
        {
            configPath = Environment.GetEnvironmentVariable("BPM_CONFIG");
            var list = new List<string>(args.Length);

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];

                if (arg is "--config" or "-c")
                {
                    if (i + 1 < args.Length) configPath = args[++i];
                    continue;
                }

                if (arg.StartsWith("--config=", StringComparison.Ordinal))
                {
                    configPath = arg["--config=".Length..];
                    continue;
                }

                if (arg is "--quiet" or "-q")
                {
                    Quiet = true;
                    continue;
                }

                list.Add(arg);
            }

            return list.ToArray();
        }

        private static void ShowHelp()
        {
            Console.WriteLine();
            Console.WriteLine("""
                用法: bpm [命令] [参数]

                  bpm / bpm list                列出配置与运行状态
                  bpm daemon                    前台运行守护进程
                  bpm daemon --detach          后台启动守护进程（推荐）
                  bpm daemon stop              停止守护进程
                  bpm daemon status            查看守护进程信息

                  bpm start|run   <名称|序号>   启动子进程
                  bpm stop        <名称|序号>   停止子进程（之后不会再自动拉起）
                  bpm restart|rs  <名称|序号>   重启子进程

                  bpm logs [名称|序号] [-n 100] [-f]
                                                查看子进程日志，-f 跟随输出
                  bpm add    <名称> <路径> [选项]  新增条目（bpm add -h 查看选项）
                  bpm remove <名称|序号>        删除条目
                  bpm edit   <名称|序号> <键> <值>
                                                修改 path/args/cwd/auto_start/restart
                  bpm reload                    让守护进程重新读取配置
                  bpm config                    显示配置与日志路径
                  bpm version                   查看版本号

                全局选项:
                  --config, -c <文件>           指定配置文件（默认 ~/.config/bpm.ini）
                  --quiet,  -q                  后台模式静默（只写日志）

                条目（子进程）的三种维护方式，在 [名称] 段里配置:
                  auto_start=true  restart=always   自启动，失败后一直重试
                  auto_start=true  restart=never    自启动，退出后不再重启
                  auto_start=false                  不自动启动，手动 bpm start
                """);
        }
    }
}
