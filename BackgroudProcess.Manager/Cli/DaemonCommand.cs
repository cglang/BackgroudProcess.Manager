using System.Diagnostics;
using BackgroudProcess.Manager.Configuration;
using BackgroudProcess.Manager.Daemon;
using BackgroudProcess.Manager.Ipc;

namespace BackgroudProcess.Manager.Cli
{
    internal static class DaemonCommand
    {
        public static async Task<int> RunAsync(string? configPath, string[] args)
        {
            var sub = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;

            switch (sub)
            {
                case "stop":
                case "shutdown":
                case "exit":
                    return Stop();

                case "status":
                    return Status();

                case "start":
                case "detach":
                case "--detach":
                case "-d":
                    return Detach(configPath);

                case "":
                case "run":
                    return await ForegroundAsync(configPath).ConfigureAwait(false);

                default:
                    Console.WriteLine("用法: bpm daemon [--detach | start | stop | status]");
                    return 1;
            }
        }

        private static async Task<int> ForegroundAsync(string? configPath)
        {
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            return await DaemonHost.RunAsync(configPath, Program.Quiet, cts.Token).ConfigureAwait(false);
        }

        private static int Detach(string? configPath)
        {
            if (PipeClient.IsAvailable())
            {
                Console.WriteLine("守护进程已在运行");
                return 0;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                Console.WriteLine("无法定位自身可执行文件，请直接执行 bpm daemon");
                return 1;
            }

            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Directory.GetCurrentDirectory(),
            };

            startInfo.ArgumentList.Add("daemon");
            startInfo.ArgumentList.Add("--quiet");

            if (!string.IsNullOrWhiteSpace(configPath))
            {
                startInfo.ArgumentList.Add("--config");
                startInfo.ArgumentList.Add(Path.GetFullPath(configPath));
            }

            Process? process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"启动守护进程失败: {ex.Message}");
                return 1;
            }

            for (var i = 0; i < 100; i++)
            {
                if (PipeClient.IsAvailable())
                {
                    Console.WriteLine($"守护进程已启动 (pid={process?.Id})");
                    return 0;
                }

                if (process is { HasExited: true }) break;
                Thread.Sleep(100);
            }

            Console.WriteLine("守护进程启动超时，请查看 logs/daemon.log");
            return 1;
        }

        private static int Stop()
        {
            var response = PipeClient.TrySend(new IpcRequest("shutdown"), 5000);
            if (response is null)
            {
                Console.WriteLine("守护进程未运行");
                return 1;
            }

            Console.WriteLine(response.Message);
            return response.Success ? 0 : 1;
        }

        private static int Status()
        {
            var response = PipeClient.TrySend(new IpcRequest("info"), 1000);
            if (response is null || !response.Success)
            {
                Console.WriteLine("守护进程未运行");
                return 1;
            }

            foreach (var line in response.Lines)
            {
                var pair = line.Split('=', 2);
                if (pair.Length == 2) Console.WriteLine($"{pair[0],-8}: {pair[1]}");
                else Console.WriteLine(line);
            }

            return 0;
        }
    }
}
