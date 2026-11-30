using System.Text;

namespace BackgroudProcess.Manager.Logging
{
    /// <summary>
    /// 线程安全的追加日志，按大小轮转：
    /// name.log → name.1.log → name.2.log ...
    /// </summary>
    internal sealed class ProcessLogger : IDisposable
    {
        private readonly string path;
        private readonly long maxBytes;
        private readonly int keep;
        private readonly bool timestamp;
        private readonly object gate = new();

        private StreamWriter? writer;
        private long size;
        private bool broken;
        private bool disposed;

        public ProcessLogger(string path, long maxBytes, int keep, bool timestamp = false)
        {
            this.path = path;
            this.maxBytes = maxBytes <= 0 ? 10L * 1024 * 1024 : maxBytes;
            this.keep = Math.Max(1, keep);
            this.timestamp = timestamp;
        }

        public string Path => path;

        public void WriteLine(string? line)
        {
            var text = line ?? string.Empty;

            lock (gate)
            {
                if (disposed) return;

                try
                {
                    var w = EnsureWriter();
                    if (w is null) return;

                    if (timestamp)
                        w.Write(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss "));

                    w.WriteLine(text);
                    w.Flush();

                    size = w.BaseStream.Length;
                    if (size >= maxBytes) Rotate();
                }
                catch
                {
                    broken = true;
                    try { writer?.Dispose(); } catch { }
                    writer = null;
                }
            }
        }

        private StreamWriter? EnsureWriter()
        {
            if (broken) return null;
            if (writer is not null) return writer;

            var directory = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            size = stream.Length;
            writer = new StreamWriter(stream, new UTF8Encoding(false));

            if (size >= maxBytes) Rotate();
            return writer;
        }

        private void Rotate()
        {
            try
            {
                writer?.Flush();
                writer?.Dispose();
            }
            catch { }
            finally
            {
                writer = null;
            }

            try
            {
                for (var i = keep - 1; i >= 1; i--)
                {
                    var from = IndexedPath(i);
                    var to = IndexedPath(i + 1);
                    if (File.Exists(to)) File.Delete(to);
                    if (File.Exists(from)) File.Move(from, to);
                }

                var first = IndexedPath(1);
                if (File.Exists(first)) File.Delete(first);
                if (File.Exists(path)) File.Move(path, first);
            }
            catch
            {
                // 轮转失败不影响继续写日志
            }

            size = 0;
        }

        private string IndexedPath(int index)
        {
            var directory = System.IO.Path.GetDirectoryName(path) ?? ".";
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            var extension = System.IO.Path.GetExtension(path);
            return System.IO.Path.Combine(directory, $"{name}.{index}{extension}");
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                try { writer?.Flush(); writer?.Dispose(); } catch { }
                writer = null;
            }
        }
    }
}
