using System.Collections.Concurrent;
using BackgroudProcess.Manager.Configuration;
using BackgroudProcess.Manager.Ipc;
using BackgroudProcess.Manager.Native;

namespace BackgroudProcess.Manager.Supervision
{
    /// <summary>
    /// 守护进程的核心：维护「配置 → 子进程」的映射，按策略对账、重启、汇报状态。
    /// 所有会改动子进程的操作都经过 <see cref="gate"/> 串行化。
    /// </summary>
    internal sealed class Supervisor
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private readonly ConcurrentDictionary<string, ChildProcess> children = new(StringComparer.OrdinalIgnoreCase);
        private readonly Action<string> log;
        private readonly JobObject? job;

        private AppConfig config;
        private (long Ticks, long Length) configStamp;

        public Supervisor(AppConfig config, Action<string> log, JobObject? job)
        {
            this.config = config;
            this.log = log;
            this.job = job;
            configStamp = Stamp(config.FilePath);
        }

        public DateTime StartedAt { get; } = DateTime.UtcNow;

        public int EntryCount => config.Entries.Count;

        public string ConfigPath => config.FilePath;

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            await SyncAsync().ConfigureAwait(false);

            var poll = TimeSpan.FromSeconds(config.Daemon.PollSeconds);

            while (!cancellationToken.IsCancellationRequested)
            {
                try { await Task.Delay(poll, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }

                if (Stamp(config.FilePath) != configStamp)
                {
                    log("检测到配置变化，重新加载");
                    try { await ReloadAsync().ConfigureAwait(false); }
                    catch (Exception ex) { log($"重新加载配置失败: {ex.Message}"); }
                }
            }
        }

        // ------------------------------------------------------------ 对账

        private async Task SyncAsync()
        {
            var toStart = new List<ChildProcess>();
            var toRestart = new List<ChildProcess>();
            var toStop = new List<ChildProcess>();

            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var alive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in config.Entries)
                {
                    alive.Add(entry.Name);

                    if (!children.TryGetValue(entry.Name, out var child))
                    {
                        child = new ChildProcess(entry, () => config.Daemon, job, log);
                        children[entry.Name] = child;

                        if (entry.AutoStart) toStart.Add(child);
                        continue;
                    }

                    var definitionChanged = child.Entry.LaunchSignature != entry.LaunchSignature;
                    child.ReplaceEntry(entry);

                    if (child.IsActive)
                    {
                        // 正在跑（或退避中）且启动参数变了 → 重启生效
                        if (definitionChanged) toRestart.Add(child);
                        continue;
                    }

                    if (child.ManualStop || !entry.AutoStart) continue;

                    // 从未启动过 → 拉起；或配置变了（例如修好了 path）→ 重新拉起
                    if (child.State == ChildState.Stopped || definitionChanged)
                        toStart.Add(child);
                }

                foreach (var pair in children)
                    if (!alive.Contains(pair.Key))
                        toStop.Add(pair.Value);
            }
            finally
            {
                gate.Release();
            }

            foreach (var child in toStop)
            {
                children.TryRemove(child.Entry.Name, out _);
                log($"[{child.Entry.Name}] 配置已移除，停止并清理");
                await child.StopAsync().ConfigureAwait(false);
                child.Dispose();
            }

            foreach (var child in toStart)
                child.Start();

            foreach (var child in toRestart)
            {
                log($"[{child.Entry.Name}] 启动参数变化，重启");
                await child.RestartAsync().ConfigureAwait(false);
            }
        }

        public async Task<string> ReloadAsync()
        {
            AppConfig fresh;
            try
            {
                fresh = AppConfig.Load(config.FilePath);
            }
            catch (Exception ex)
            {
                return $"读取配置失败: {ex.Message}";
            }

            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                config = fresh;
                configStamp = Stamp(config.FilePath);
            }
            finally
            {
                gate.Release();
            }

            await SyncAsync().ConfigureAwait(false);
            return "配置已重新加载";
        }

        // ------------------------------------------------------------ 命令

        public async Task<IpcResponse> HandleAsync(IpcRequest request)
        {
            try
            {
                switch (request.Verb.ToLowerInvariant())
                {
                    case "ping":
                        return IpcResponse.Ok(Environment.ProcessId.ToString());

                    case "info":
                        return IpcResponse.Ok(
                            $"pid={Environment.ProcessId}",
                            $"version={AppInfo.Version}",
                            $"started={new DateTimeOffset(StartedAt.ToUniversalTime()).ToUnixTimeSeconds()}",
                            $"config={ConfigPath}",
                            $"entries={EntryCount}",
                            $"poll={config.Daemon.PollSeconds}");

                    case "list":
                        return IpcResponse.OkLines(await ListAsync().ConfigureAwait(false));

                    case "start":
                        return await StartAsync(request.Arg(0)).ConfigureAwait(false);

                    case "stop":
                        return await StopAsync(request.Arg(0)).ConfigureAwait(false);

                    case "restart":
                        return await RestartAsync(request.Arg(0)).ConfigureAwait(false);

                    case "reload":
                        return IpcResponse.Ok(await ReloadAsync().ConfigureAwait(false));

                    default:
                        return IpcResponse.Error($"未知命令: {request.Verb}");
                }
            }
            catch (Exception ex)
            {
                return IpcResponse.Error(ex.Message);
            }
        }

        private Task<IReadOnlyList<string>> ListAsync()
        {
            var lines = new List<string>();

            foreach (var entry in config.Entries)
                if (children.TryGetValue(entry.Name, out var child))
                    lines.Add(child.Snapshot().ToProtocolLine());

            foreach (var pair in children)
                if (!config.Entries.Any(e => e.Name.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)))
                    lines.Add(pair.Value.Snapshot().ToProtocolLine());

            return Task.FromResult<IReadOnlyList<string>>(lines);
        }

        private async Task<IpcResponse> StartAsync(string name)
        {
            ChildProcess? child;

            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!children.TryGetValue(name, out child))
                    return IpcResponse.Error($"未找到: {name}");

                if (child.IsActive)
                {
                    return IpcResponse.Ok(child.IsRunning
                        ? $"已在运行: {name} (pid={child.Pid})"
                        : $"已在监管中: {name}（{child.Snapshot().StateText}）");
                }

                child.Start(applyDelay: false);
                return IpcResponse.Ok($"已启动: {name}");
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task<IpcResponse> StopAsync(string name)
        {
            ChildProcess? child;

            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!children.TryGetValue(name, out child))
                    return IpcResponse.Error($"未找到: {name}");
                child.ManualStop = true;
            }
            finally
            {
                gate.Release();
            }

            var wasActive = child.IsRunning || child.State == ChildState.Delayed;
            await child.StopAsync().ConfigureAwait(false);

            return IpcResponse.Ok(wasActive ? $"已停止: {name}" : $"未在运行: {name}");
        }

        private async Task<IpcResponse> RestartAsync(string name)
        {
            ChildProcess? child;

            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!children.TryGetValue(name, out child))
                    return IpcResponse.Error($"未找到: {name}");
            }
            finally
            {
                gate.Release();
            }

            log($"[{name}] 手动重启");
            await child.RestartAsync().ConfigureAwait(false);
            return IpcResponse.Ok($"已重启: {name}");
        }

        /// <summary>守护进程退出：停掉全部子进程。</summary>
        public async Task StopAllAsync()
        {
            var all = children.Values.ToList();
            children.Clear();

            await Task.WhenAll(all.Select(async child =>
            {
                try
                {
                    await child.StopAsync().ConfigureAwait(false);
                }
                finally
                {
                    child.Dispose();
                }
            })).ConfigureAwait(false);


        }

        private static (long Ticks, long Length) Stamp(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : (0, 0);
            }
            catch
            {
                return (0, 0);
            }
        }
    }
}
