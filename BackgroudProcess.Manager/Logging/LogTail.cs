using System.Text;

namespace BackgroudProcess.Manager.Logging
{
    /// <summary>日志查看：打印末尾 N 行，可选跟随（tail -f）。</summary>
    internal static class LogTail
    {
        public static int Print(string path, int lineCount, bool follow, CancellationToken cancellationToken)
        {
            if (!File.Exists(path))
            {
                Console.WriteLine($"日志文件不存在: {path}");
                return 1;
            }

            lineCount = Math.Clamp(lineCount, 1, 100_000);

            var buffer = new Queue<string>(lineCount);
            long offset = 0;

            try
            {
                using var stream = Open(path);
                using var reader = new StreamReader(stream, TextEncoding.Utf8, detectEncodingFromByteOrderMarks: true);

                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    buffer.Enqueue(line);
                    if (buffer.Count > lineCount) buffer.Dequeue();
                }

                offset = stream.Length;
                foreach (var item in buffer) Console.WriteLine(item);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"读取日志失败: {ex.Message}");
                return 1;
            }

            if (!follow) return 0;

            Console.WriteLine($"--- 跟随中: {path}（Ctrl+C 退出）---");

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        using var stream = Open(path);
                        if (stream.Length < offset) offset = 0; // 被截断 / 轮转

                        if (stream.Length > offset)
                        {
                            stream.Seek(offset, SeekOrigin.Begin);
                            using var reader = new StreamReader(stream, TextEncoding.Utf8, detectEncodingFromByteOrderMarks: true);

                            string? line;
                            while ((line = reader.ReadLine()) is not null) Console.WriteLine(line);
                            offset = stream.Length;
                        }
                    }

                    Task.Delay(200, cancellationToken).Wait(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { Task.Delay(500, cancellationToken).Wait(cancellationToken); } catch { break; }
                }
            }

            return 0;
        }

        private static FileStream Open(string path) =>
            new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }
}
