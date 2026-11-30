using System.IO.Pipes;
using System.Text;

namespace BackgroudProcess.Manager.Ipc
{
    /// <summary>CLI 侧管道客户端。守护进程不在时所有方法都安静地返回 null。</summary>
    internal static class PipeClient
    {
        public static bool IsAvailable() =>
            TrySend(new IpcRequest("ping"), 300) is { Success: true };

        public static IpcResponse? TrySend(IpcRequest request, int timeoutMs = 5000)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", IpcNames.PipeName, PipeDirection.InOut, PipeOptions.None);
                pipe.Connect(timeoutMs);

                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\n"
                };
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);

                writer.Write(request.Serialize());
                writer.Flush();

                return IpcResponse.Parse(reader);
            }
            catch
            {
                return null;
            }
        }
    }
}
