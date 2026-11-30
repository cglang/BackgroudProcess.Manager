using System.IO.Pipes;
using System.Text;

namespace BackgroudProcess.Manager.Ipc
{
    /// <summary>命名管道服务端：每个连接一次请求 / 一次响应。</summary>
    internal sealed class PipeServer : IDisposable
    {
        private readonly string pipeName;
        private readonly Func<IpcRequest, Task<IpcResponse>> handler;
        private readonly Action<string> log;

        public PipeServer(string pipeName, Func<IpcRequest, Task<IpcResponse>> handler, Action<string> log)
        {
            this.pipeName = pipeName;
            this.handler = handler;
            this.log = log;
        }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;

                try
                {
                    server = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    server?.Dispose();
                    break;
                }
                catch (Exception ex)
                {
                    server?.Dispose();
                    log($"管道监听异常: {ex.Message}");
                    try { await Task.Delay(500, cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    continue;
                }

                _ = HandleAsync(server, cancellationToken);
            }
        }

        private async Task HandleAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
        {
            using (server)
            {
                try
                {
                    using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
                    using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true)
                    {
                        AutoFlush = true,
                        NewLine = "\n"
                    };

                    var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line is null) return;

                    var request = IpcRequest.Parse(line);

                    IpcResponse response;
                    try
                    {
                        response = await handler(request).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        response = IpcResponse.Error($"处理命令失败: {ex.Message}");
                    }

                    writer.Write(response.Serialize());
                    await writer.FlushAsync(cancellationToken).ConfigureAwait(false);

                    try { server.WaitForPipeDrain(); } catch { }
                }
                catch (OperationCanceledException)
                {
                    // 退出中
                }
                catch (IOException)
                {
                    // 客户端连上就断开（例如探测守护进程是否在跑），不算错误
                }
                catch (Exception ex)
                {
                    log($"管道连接处理异常: {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            // 连接级的流随连接释放；这里只用于停止时打断 WaitForConnection
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None);
                client.Connect(200);
            }
            catch { }
        }
    }
}
