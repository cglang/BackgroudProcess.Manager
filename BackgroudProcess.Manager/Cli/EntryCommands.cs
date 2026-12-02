using BackgroudProcess.Manager.Configuration;
using BackgroudProcess.Manager.Ipc;

namespace BackgroudProcess.Manager.Cli
{
    internal static class EntryCommands
    {
        /// <summary>参数先按序号（从 1 开始）解析，再按名称匹配。</summary>
        public static ProcessEntry? Resolve(AppConfig config, string nameOrIndex, out string error)
        {
            var entry = config.Find(nameOrIndex);
            error = entry is null ? $"未找到: {nameOrIndex}" : string.Empty;
            return entry;
        }

        public static int Add(string? configPath, string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("""
                    用法: bpm add <名称> <路径> [选项]

                      --args, -a <参数>        传给子进程的命令行参数
                      --cwd,  -w <目录>        工作目录（默认取可执行文件所在目录）
                      --auto / --no-auto       启动守护进程时是否自动拉起（默认 --auto）
                      --restart, -r <always|never>  退出后是否一直重试（默认 always）
                      --delay, -d <秒>         首次拉起前等待的秒数（默认 0）
                      --encoding, -e <编码>    日志解码编码，如 gbk（默认 utf-8）
                      --log <文件>             自定义日志文件路径
                    """);
                return 1;
            }

            var name = args[0];
            var path = args[1];
            string? arguments = null;
            string? cwd = null;
            string? encoding = null;
            string? logFile = null;
            var autoStart = true;
            var restart = RestartPolicy.Always;
            var delaySeconds = 0;

            for (var i = 2; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--args" or "-a" when i + 1 < args.Length:
                        arguments = args[++i];
                        break;
                    case "--cwd" or "-w" when i + 1 < args.Length:
                        cwd = args[++i];
                        break;
                    case "--encoding" or "-e" when i + 1 < args.Length:
                        encoding = args[++i];
                        break;
                    case "--log" when i + 1 < args.Length:
                        logFile = args[++i];
                        break;
                    case "--delay" or "-d" when i + 1 < args.Length:
                        if (!int.TryParse(args[++i], out delaySeconds) || delaySeconds < 0)
                        {
                            Console.WriteLine("--delay 需要非负整数（秒）");
                            return 1;
                        }
                        break;
                    case "--restart" or "-r" when i + 1 < args.Length:
                        if (!AppConfig.TryParseRestart(args[++i], out restart))
                        {
                            Console.WriteLine("--restart 只支持 always / never");
                            return 1;
                        }
                        break;
                    case "--auto":
                        autoStart = true;
                        break;
                    case "--no-auto" or "-n":
                        autoStart = false;
                        break;
                    default:
                        Console.WriteLine($"无法识别的选项: {args[i]}");
                        return 1;
                }
            }

            var config = AppConfig.Load(configPath);
            if (!config.AddEntry(name, path, arguments, cwd, autoStart, restart, encoding, logFile, delaySeconds, out var error))
            {
                Console.WriteLine(error);
                return 1;
            }

            Console.WriteLine($"已添加: {name}");
            ReloadDaemon();
            return 0;
        }

        public static int Remove(string? configPath, string[] args)
        {
            if (args.Length < 1)
            {
                Console.WriteLine("用法: bpm remove <名称|序号>");
                return 1;
            }

            var config = AppConfig.Load(configPath);
            var entry = Resolve(config, args[0], out var error);
            if (entry is null)
            {
                Console.WriteLine(error);
                return 1;
            }

            if (!config.RemoveEntry(entry.Name, out error))
            {
                Console.WriteLine(error);
                return 1;
            }

            Console.WriteLine($"已移除: {entry.Name}");
            ReloadDaemon();
            return 0;
        }

        public static int Edit(string? configPath, string[] args)
        {
            if (args.Length < 3)
            {
                Console.WriteLine("用法: bpm edit <名称|序号> <path|args|cwd|auto_start|restart|delay|encoding|log> <值>");
                return 1;
            }

            var config = AppConfig.Load(configPath);
            var entry = Resolve(config, args[0], out var error);
            if (entry is null)
            {
                Console.WriteLine(error);
                return 1;
            }

            if (!config.EditEntry(entry.Name, args[1], args[2], out error))
            {
                Console.WriteLine(error);
                return 1;
            }

            Console.WriteLine($"已更新: {entry.Name}.{args[1]} = {args[2]}");
            ReloadDaemon();
            return 0;
        }

        public static int Reload()
        {
            var response = PipeClient.TrySend(new IpcRequest("reload"));
            if (response is null)
            {
                Console.WriteLine("守护进程未运行");
                return 1;
            }

            Console.WriteLine(response.Message);
            return response.Success ? 0 : 1;
        }

        private static void ReloadDaemon()
        {
            var response = PipeClient.TrySend(new IpcRequest("reload"), 2000);
            if (response is { Success: true }) Console.WriteLine("守护进程已同步配置");
        }
    }
}
