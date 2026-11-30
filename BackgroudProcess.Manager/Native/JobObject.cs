using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BackgroudProcess.Manager.Native
{
    /// <summary>
    /// 作业对象：把子进程挂进来，句柄关闭时（守护进程异常退出）系统会一并结束它们，
    /// 避免留下孤儿进程。
    /// </summary>
    internal sealed class JobObject : IDisposable
    {
        private IntPtr handle;

        private JobObject(IntPtr handle) => this.handle = handle;

        public static JobObject? TryCreate(bool killOnClose)
        {
            var job = NativeMethods.CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return null;

            if (!killOnClose) return new JobObject(job);

            var info = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = NativeMethods.JobObjectLimitKillOnJobClose;

            var size = Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            if (!NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformation, ref info, size))
            {
                NativeMethods.CloseHandle(job);
                return null;
            }

            return new JobObject(job);
        }

        public bool Assign(Process process)
        {
            if (handle == IntPtr.Zero) return false;

            try
            {
                return NativeMethods.AssignProcessToJobObject(handle, process.Handle);
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;

            NativeMethods.CloseHandle(handle);
            handle = IntPtr.Zero;
        }
    }
}
