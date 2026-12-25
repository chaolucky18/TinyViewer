using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace TinyViewer
{
    internal static class Program
    {
        private const int CopyData = 0x004A;
        private const int Tag = 0x54565732;
        private const uint MbOk = 0x00000000;
        private const uint MbIconError = 0x00000010;
        private static readonly string Instance = "TinyViewer." + WindowsIdentity.GetCurrent().User.Value;
        internal static string InitialPath { get; private set; }
        internal static bool SingleInstanceActive { get; private set; } = true;

        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                if (args.Length != 0 && args[0].Length > 0)
                {
                    InitialPath = ImageFiles.Canonical(Path.GetFullPath(args[0]));
                }
            }
            catch (Exception)
            {
                InitialPath = null;
            }

            bool singleInstance = true;
            try
            {
                singleInstance = AppSettings.Current.SingleInstance;
            }
            catch (Exception)
            {
                singleInstance = true;
            }
            SingleInstanceActive = singleInstance;

            Mutex mutex = null;
            if (singleInstance && !TryAcquireSingleInstance(out mutex))
            {
                return;
            }

            Exception startupError = null;
            using (mutex)
            {
                try
                {
                    Run();
                }
                catch (Exception exception)
                {
                    startupError = exception;
                }
                finally
                {
                    if (mutex != null)
                    {
                        try { mutex.ReleaseMutex(); } catch (Exception) { }
                    }
                }
            }

            if (startupError != null)
            {
                Trace.TraceError("Startup failed: {0}", startupError);
                Environment.ExitCode = 1;
                ReportStartupFailure(startupError);
            }
        }

        private static bool TryAcquireSingleInstance(out Mutex ownedMutex)
        {
            ownedMutex = null;
            Mutex mutex = null;
            try
            {
                mutex = new Mutex(true, @"Local\" + Instance, out bool ownsMutex);
                if (!ownsMutex && Forward(InitialPath ?? ""))
                {
                    mutex.Dispose();
                    return false;
                }
                if (!ownsMutex)
                {
                    // The old window may already have disappeared while its process exits.
                    try
                    {
                        ownsMutex = mutex.WaitOne(3000);
                    }
                    catch (AbandonedMutexException)
                    {
                        ownsMutex = true;
                    }
                }
                if (!ownsMutex)
                {
                    Forward(InitialPath ?? "");
                    mutex.Dispose();
                    return false;
                }
                ownedMutex = mutex;
                mutex = null;
                return true;
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException
                or WaitHandleCannotBeOpenedException)
            {
                Trace.TraceWarning("Instance unavailable: {0}.", exception.GetType().Name);
                mutex?.Dispose();
                return false;
            }
            catch
            {
                mutex?.Dispose();
                throw;
            }
        }

        private static void ReportStartupFailure(Exception exception)
        {
            if (!Environment.UserInteractive)
            {
                return;
            }
            try
            {
                string detail = string.IsNullOrWhiteSpace(exception.Message) ? "未知错误" : exception.Message;
                string text = exception is FileNotFoundException or FileLoadException or BadImageFormatException
                    ? $"程序启动失败：缺少或无法加载必需组件。\n\n{detail}\n\n请确认程序目录中的 TinyViewer.Plugins.dll 等文件完整后再重试。"
                    : $"程序启动失败：{detail}";
                MessageBoxW(IntPtr.Zero, text, "TinyViewer", MbOk | MbIconError);
            }
            catch (Exception)
            {
                // Best effort error reporting.
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run()
        {
            var app = new App();
            app.InitializeComponent();
            app.Run(new MainWindow());
        }

        internal static void Register(IntPtr window)
        {
            if (SingleInstanceActive && window != IntPtr.Zero)
            {
                SetProp(window, Instance, new IntPtr(Tag));
            }
        }

        private static bool Forward(string path)
        {
            if (path.Length > 32767)
            {
                return false;
            }
            var timer = Stopwatch.StartNew();
            IntPtr target = IntPtr.Zero;
            while (timer.ElapsedMilliseconds < 2500)
            {
                EnumWindows((hwnd, _) =>
                {
                    if (GetProp(hwnd, Instance) != new IntPtr(Tag))
                    {
                        return true;
                    }
                    target = hwnd;
                    return false;
                }, IntPtr.Zero);
                if (target != IntPtr.Zero)
                {
                    break;
                }
                Thread.Sleep(30);
            }
            if (target == IntPtr.Zero)
            {
                return false;
            }

            GetWindowThreadProcessId(target, out uint pid);
            AllowSetForegroundWindow(pid);
            var message = new Payload
            {
                Id = new IntPtr(Tag),
                Size = (path.Length + 1) * 2,
                Data = Marshal.StringToHGlobalUni(path)
            };
            try
            {
                IntPtr sent = SendMessageTimeout(target, CopyData, IntPtr.Zero, ref message, 0x22, 1500, out IntPtr accepted);
                return sent != IntPtr.Zero && accepted == new IntPtr(1);
            }
            finally
            {
                Marshal.FreeHGlobal(message.Data);
            }
        }

        internal static bool TryRead(int message, IntPtr data, out string path)
        {
            path = "";
            if (message != CopyData || data == IntPtr.Zero)
            {
                return false;
            }
            var payload = Marshal.PtrToStructure<Payload>(data);
            if (payload.Id != new IntPtr(Tag) || payload.Size is < 2 or > 65536 ||
                payload.Size % 2 != 0 || payload.Data == IntPtr.Zero ||
                Marshal.ReadInt16(payload.Data, payload.Size - 2) != 0)
            {
                return false;
            }
            path = Marshal.PtrToStringUni(payload.Data, payload.Size / 2 - 1);
            return path.Length == 0 || (path.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
                ((path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\') ||
                (path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal)
                    && !path.StartsWith(@"\\?\", StringComparison.Ordinal))));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Payload
        {
            public IntPtr Id;
            public int Size;
            public IntPtr Data;
        }

        private delegate bool Callback(IntPtr window, IntPtr param);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr window, string key, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetProp(IntPtr window, string key);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr sender,
            ref Payload data, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    }
}
