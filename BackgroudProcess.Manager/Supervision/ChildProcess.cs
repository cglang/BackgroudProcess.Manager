using System.Diagnostics;
using BackgroudProcess.Manager.Configuration;
using BackgroudProcess.Manager.Logging;
using BackgroudProcess.Manager.Native;

namespace BackgroudProcess.Manager.Supervision
{
    /// <summary>
    /// 单个被守护进程：负责拉起、等待退出、按策略重启、把 stdout/stderr 写入日志。
    /// 状态只在本对象内维护，对外通过 <see cref="Snapshot"/> 暴露。
    /// </summary>
    internal sealed class ChildProcess : IDisposable
    {
        private static readonly TimeSpan StableUptime = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

        private readonly Func<DaemonOptions> options;
        private readonly JobObject? job;
        private readonly Action<string> log;
        private readonly object gate = new();

        private CancellationTokenSource? cts;
        private Task? loop;
        private Process? process;
        private Task[] pumps = [];
        private ProcessLogger? logger;

        /// <summary>延时启动的计划时刻，仅用于对外展示倒计时。</summary>
        private DateTime? startsAt;

        public ChildProcess(ProcessEntry entry, Func<DaemonOptions> options, JobObject? job, Action<string> log)
        {
            Entry = entry;
            this.options = options;
            this.job = job;
            this.log = log;
        }

        public ProcessEntry Entry { get; private set; }

        public ChildState State { get; private set; } = ChildState.Stopped;

        public int Pid { get; private set; }

        public int RestartCount { get; private set; }

        public int? LastExitCode { get; private set; }

        public DateTime? StartedAt { get; private set; }

        public DateTime? LastExitAt { get; private set; }

        public string Message { get; private set; } = string.Empty;

        /// <summary>是否被拉起过（用于区分「从未启动」和「已停止」）。</summary>
        public bool HasStarted { get; private set; }

        /// <summary>用户显式 stop 过，配置重载后不要自动拉起。</summary>
        public bool ManualStop { get; set; }

        public bool IsRunning => State is ChildState.Running or ChildState.Starting;

        public bool IsActive => loop is { IsCompleted: false };

        public void ReplaceEntry(ProcessEntry entry) => Entry = entry;

        /// <summary>
        /// 启动监管循环（幂等：已在跑则忽略）。
        /// <paramref name="applyDelay"/> 为 true 时按配置的 delay 等待后再拉起；
        /// 手动 start / restart 传 false，立即启动。
        /// </summary>
        public void Start(bool applyDelay = true)
        {
            lock (gate)
            {
                if (loop is { IsCompleted: false }) return;

                cts?.Dispose();
                cts = new CancellationTokenSource();

                ManualStop = false;
                HasStarted = true;
                Message = string.Empty;
                RestartCount = 0;
                startsAt = null;
                State = ChildState.Starting;

                var token = cts.Token;
                loop = Task.Run(() => LoopAsync(applyDelay, token), CancellationToken.None);
            }
        }

        /// <summary>停止子进程并结束监管循环。</summary>
        public async Task StopAsync()
        {
            CancellationTokenSource? source;
            Task? running;
            Process? proc;

            lock (gate)
            {
                ManualStop = true;
                source = cts;
                running = loop;
                proc = process;
            }

            source?.Cancel();

            if (proc is not null)
                await TerminateAsync(proc).ConfigureAwait(false);

            if (running is not null)
            {
                try { await running.ConfigureAwait(false); }
                catch { /* 循环内部已处理 */ }
            }

            lock (gate)
            {
                cts?.Dispose();
                cts = null;
                loop = null;
                process = null;
                pumps = [];
                logger?.Dispose();
                logger = null;

                Pid = 0;
                startsAt = null;
                State = ChildState.Stopped;
            }
        }

        public async Task RestartAsync(bool applyDelay = false)
        {
            await StopAsync().ConfigureAwait(false);
            Start(applyDelay);
        }

        public ChildSnapshot Snapshot()
        {
            var uptime = State == ChildState.Running && StartedAt is { } started
                ? (int)Math.Max(0, (DateTime.UtcNow - started).TotalSeconds)
                : 0;

            var delayRemaining = 0;
            if (State == ChildState.Delayed)
            {
                DateTime? scheduled;
                lock (gate) scheduled = startsAt;
                if (scheduled is { } at)
                    delayRemaining = (int)Math.Max(0, Math.Ceiling((at - DateTime.UtcNow).TotalSeconds));
            }

            return new ChildSnapshot(Entry.Name, State, Pid, RestartCount, uptime, LastExitCode, Message, delayRemaining);
        }

        // ------------------------------------------------------------ 监管循环

        private async Task LoopAsync(bool applyDelay, CancellationToken cancellationToken)
        {
            var attempt = 0;

            try
            {
                if (applyDelay && Entry.DelaySeconds > 0)
                {
                    var scheduled = DateTime.UtcNow.AddSeconds(Entry.DelaySeconds);
                    lock (gate) startsAt = scheduled;

                    State = ChildState.Delayed;
                    Message = $"将在 {Entry.DelaySeconds} 秒后启动";
                    log($"[{Entry.Name}] 延时启动：{Entry.DelaySeconds} 秒后拉起");
                    WriteChildLog($"[bpm] 延时启动：{Entry.DelaySeconds} 秒后拉起");

                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(Entry.DelaySeconds), cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (gate) startsAt = null;
                    }
                }

                while (!cancellationToken.IsCancellationRequested)
                {
                    State = ChildState.Starting;

                    if (!TryLaunch(out var error))
                    {
                        Message = error;
                        log($"[{Entry.Name}] 启动失败: {error}");
                        WriteChildLog($"[bpm] 启动失败: {error}");

                        if (Entry.Restart == RestartPolicy.Never)
                        {
                            State = ChildState.Failed;
                            return;
                        }

                        RestartCount++;
                        var retryDelay = Backoff(attempt++);
                        State = ChildState.WaitingRestart;
                        await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    var startedTicks = StartedAt ?? DateTime.UtcNow;
                    State = ChildState.Running;

                    var exitCode = await WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    if (cancellationToken.IsCancellationRequested) return;

                    LastExitCode = exitCode;
                    LastExitAt = DateTime.UtcNow;
                    Pid = 0;

                    // 稳定运行一段时间后，退避重新从 1 秒开始
                    if (DateTime.UtcNow - startedTicks >= StableUptime) attempt = 0;

                    if (Entry.Restart == RestartPolicy.Never)
                    {
                        Message = exitCode == 0 ? "已退出" : $"异常退出 (code={exitCode})";
                        State = exitCode == 0 ? ChildState.Exited : ChildState.Failed;
                        log($"[{Entry.Name}] 已退出 (code={exitCode})，restart=never 不再重启");
                        WriteChildLog($"[bpm] 进程退出 (code={exitCode})，不再重启");
                        return;
                    }

                    RestartCount++;
                    var delay = Backoff(attempt++);
                    Message = $"进程退出 (code={exitCode})，{delay.TotalSeconds:0.#} 秒后重启";
                    State = ChildState.WaitingRestart;
                    log($"[{Entry.Name}] {Message}");
                    WriteChildLog($"[bpm] {Message}");

                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // 正常停止
            }
            catch (Exception ex)
            {
                Message = ex.Message;
                State = ChildState.Failed;
                log($"[{Entry.Name}] 监管循环异常: {ex.Message}");
            }
            finally
            {
                Process? proc;
                lock (gate) proc = process;

                if (proc is not null)
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
                    catch { }
                }
            }
        }

        private bool TryLaunch(out string error)
        {
            error = string.Empty;

            if (!Entry.HasProgram)
            {
                error = "未配置 path";
                return false;
            }

            var exe = Entry.ResolvedPath;
            if (!File.Exists(exe) && !Directory.Exists(exe))
            {
                error = $"文件不存在: {exe}";
                return false;
            }

            var encoding = TextEncoding.Resolve(Entry.Encoding);
            var (fileName, arguments) = ResolveCommandLine(exe, Entry.Arguments);

            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = Entry.ResolvedWorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = encoding,
                StandardErrorEncoding = encoding,
            };

            var proc = new Process { StartInfo = startInfo };

            try
            {
                if (!proc.Start())
                {
                    error = "Process.Start 返回 false";
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            job?.Assign(proc);

            // 服务类子进程不该去抢控制台输入，直接给 EOF
            try { proc.StandardInput.Close(); } catch { }

            var childLog = EnsureLogger();
            var outPump = PumpAsync(proc.StandardOutput, childLog);
            var errPump = PumpAsync(proc.StandardError, childLog);

            lock (gate)
            {
                process = proc;
                pumps = [outPump, errPump];
                Pid = proc.Id;
                StartedAt = DateTime.UtcNow;
            }

            log($"[{Entry.Name}] 已启动 pid={proc.Id}");
            childLog.WriteLine($"[bpm] 启动 pid={proc.Id} {Entry.Display}");
            return true;
        }

        /// <summary>
        /// .bat / .cmd 不能直接 CreateProcess，需要经 cmd.exe /d /c 转一道。
        /// 整体再包一层引号（""path" args"），路径带空格、带参数都不会解析错。
        /// </summary>
        private static (string FileName, string Arguments) ResolveCommandLine(string path, string arguments)
        {
            if (!IsBatchFile(path)) return (path, arguments);

            var command = Environment.GetEnvironmentVariable("ComSpec");
            if (string.IsNullOrWhiteSpace(command) || !File.Exists(command))
                command = Path.Combine(Environment.SystemDirectory, "cmd.exe");

            var tail = string.IsNullOrWhiteSpace(arguments) ? "\"" : " " + arguments + "\"";
            return (command, $"/d /c \"\"{path}\"{tail}");
        }

        private static bool IsBatchFile(string path) =>
            path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

        private async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        {
            Process? proc;
            Task[] current;

            lock (gate)
            {
                proc = process;
                current = pumps;
            }

            if (proc is null) return -1;

            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            // 等待输出泵把剩余内容写盘；孙进程继承句柄时可能迟迟不 EOF，最多等 2 秒
            try { await Task.WhenAll(current).WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false); }
            catch { }

            var exitCode = -1;
            try { exitCode = proc.ExitCode; } catch { }

            lock (gate)
            {
                if (ReferenceEquals(process, proc))
                {
                    process = null;
                    pumps = [];
                }
            }

            proc.Dispose();
            return exitCode;
        }

        private async Task TerminateAsync(Process proc)
        {
            try
            {
                if (proc.HasExited) return;

                var timeout = TimeSpan.FromSeconds(Math.Max(0, options().StopTimeoutSeconds));

                // 有窗口的程序先请求关闭；Console 程序通常拿不到窗口，直接进入强杀分支
                if (timeout > TimeSpan.Zero && proc.CloseMainWindow())
                {
                    using var waitCts = new CancellationTokenSource(timeout);
                    try
                    {
                        await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // 超时，继续强杀
                    }
                }

                proc.Kill(entireProcessTree: true);

                using var killCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await proc.WaitForExitAsync(killCts.Token).ConfigureAwait(false); }
                catch { }
            }
            catch (Exception ex)
            {
                log($"[{Entry.Name}] 结束进程失败: {ex.Message}");
            }
        }

        private static async Task PumpAsync(StreamReader reader, ProcessLogger writer)
        {
            try
            {
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                    writer.WriteLine(line);
            }
            catch
            {
                // 进程结束 / 流已关闭
            }
        }

        private ProcessLogger EnsureLogger()
        {
            lock (gate)
            {
                var daemon = options();
                var path = daemon.ResolveLogPath(Entry);
                logger ??= new ProcessLogger(path, daemon.LogMaxBytes, daemon.LogKeep);
                return logger;
            }
        }

        private void WriteChildLog(string text)
        {
            try { EnsureLogger().WriteLine(text); }
            catch { }
        }

        private static TimeSpan Backoff(int attempt) =>
            TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Min(attempt, 5)), MaxBackoff.TotalSeconds));

        public void Dispose()
        {
            lock (gate)
            {
                cts?.Dispose();
                cts = null;
                loop = null;
                process = null;
                startsAt = null;
                logger?.Dispose();
                logger = null;
            }
        }
    }
}
