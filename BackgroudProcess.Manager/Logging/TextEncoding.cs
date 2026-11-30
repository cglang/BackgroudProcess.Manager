using System.Text;

namespace BackgroudProcess.Manager.Logging
{
    internal static class TextEncoding
    {
        public static readonly UTF8Encoding Utf8 = new(false);

        private static int registered;

        /// <summary>按名称解析日志编码（支持 gbk 等代码页），失败时回落到 UTF-8。</summary>
        public static Encoding Resolve(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return Utf8;

            try
            {
                if (Interlocked.Exchange(ref registered, 1) == 0)
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

                return Encoding.GetEncoding(name.Trim());
            }
            catch
            {
                return Utf8;
            }
        }
    }
}
