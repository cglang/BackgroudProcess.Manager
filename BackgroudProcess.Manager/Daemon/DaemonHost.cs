using BackgroudProcess.Manager.Configuration;
using BackgroudProcess.Manager.Ipc;
using BackgroudProcess.Manager.Logging;
using BackgroudProcess.Manager.Native;
using BackgroudProcess.Manager.Supervision;

namespace BackgroudProcess.Manager.Daemon
{
    /// <summary>守护进程本体：单实例互斥 + 管道服务 + 对账循环。</summary>
    internal static class DaemonHost
    {
        public static async Task<int> RunAsync(string? configPath, bool quiet, CancellationToken cancellationToken)
        {
            using var mutex = new Mutex(true, IpcNames.MutexName, out var owned);
            if (!owned)
            {
                Console.WriteLine("守护进程已在运行，无需重复启动");
                return 0;
            }

            AppConfig config;
            try
            {
                config = AppConfig.Load(configPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"读取配置失败: {ex.Message}");
                return 1;
            }

            Directory.CreateDirectory(config.Daemon.LogDirectory);

            using var daemonLog = new ProcessLogger(
                Path.Combine(config.Daemon.LogDirectory, "daemon.log"),
                config.Daemon.LogMaxBytes,
                config.Daemon.LogKeep,
                timestamp: true);

            void Log(string message)
            {
                daemonLog.WriteLine(message);
                if (!quiet) Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var job = JobObject.TryCreate(config.Daemon.KillChildrenOnExit);

            var supervisor = new Supervisor(config, Log, job);
            Log($"守护进程启动 pid={Environment.ProcessId} 配置={config.FilePath}");

            using var server = new PipeServer(IpcNames.PipeName, async request =>
            {
                if (request.Verb.Equals("shutdown", StringComparison.OrdinalIgnoreCase))
                {
                    cts.Cancel();
                    return IpcResponse.Ok("守护进程正在退出");
                }

                return await supervisor.HandleAsync(request).ConfigureAwait(false);
            }, Log);

            var serverTask = Task.Run(() => server.RunAsync(cts.Token));

            try
            {
                await supervisor.RunAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 正常退出
            }
            catch (Exception ex)
            {
                Log($"守护进程异常: {ex.Message}");
            }
            finally
            {
                cts.Cancel();
                await supervisor.StopAllAsync().ConfigureAwait(false);

                try { await serverTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch { }

                server.Dispose();
                Log("守护进程已退出");
            }

            return 0;
        }
    }
}
