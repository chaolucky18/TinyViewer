using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace TinyViewer
{
    internal static class FileDeletion
    {
        private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";
        private const string Policy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

        [StructLayout(LayoutKind.Sequential)]
        private struct BinInfo
        {
            internal int Size;
            internal long Bytes, Items;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string root, ref BinInfo info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetVolumePathName(string path, StringBuilder root, int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder volume, int size);

        internal static bool CanRecycle(string path)
        {
            path = ImageFiles.Display(path);
            if (path.Length >= 260 || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(path));
                if (drive.DriveType != DriveType.Fixed) return false;
                string root = drive.Name;
                var mount = new StringBuilder(32768);
                var volume = new StringBuilder(64);
                if (!GetVolumePathName(ImageFiles.Access(path), mount, mount.Capacity) ||
                    !string.Equals(ImageFiles.Display(mount.ToString()), root, StringComparison.OrdinalIgnoreCase) ||
                    !GetVolumeNameForVolumeMountPoint(root, volume, volume.Capacity)) return false;

                using var user = Registry.CurrentUser.OpenSubKey(Policy);
                using var machine = Registry.LocalMachine.OpenSubKey(Policy);
                using var settings = Registry.CurrentUser.OpenSubKey(Explorer);
                const string prefix = @"\\?\Volume";
                string volumeName = volume.ToString();
                if (!volumeName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
                using var bin = settings?.OpenSubKey(@"Volume\" + volumeName.Substring(prefix.Length).TrimEnd('\\'));
                if (user?.GetValue("NoRecycleFiles") is not (null or 0) ||
                    machine?.GetValue("NoRecycleFiles") is not (null or 0) ||
                    settings?.GetValue("NukeOnDelete") is not (null or 0) ||
                    bin?.GetValue("NukeOnDelete") is not 0 ||
                    bin.GetValue("MaxCapacity") is not int mb || mb <= 0 ||
                    new FileInfo(ImageFiles.Access(path)).Length > mb * 1048576L) return false;

                var info = new BinInfo { Size = Marshal.SizeOf<BinInfo>() };
                return SHQueryRecycleBin(root, ref info) == 0;
            }
            catch (Exception)
            {
                // Unknown volume, policy or quota: never promise that it can be recycled.
                return false;
            }
        }

        internal static void Permanent(string path) => File.Delete(ImageFiles.Access(path));

        // false means a new, explicit permanent-delete decision is required.
        internal static void RecycleOnly(string path, Func<string, bool> eligible, Func<string, bool> recycle)
        {
            if (!(eligible(path) && recycle(path)) && !ImageFiles.Missing(path))
                throw new InvalidOperationException("回收站不可用或资格已改变，已停止操作。");
        }

        internal static bool Recycle(string path, IntPtr owner)
        {
            var sink = new RecycleSink(path);
            IFileOperation operation = null;
            IShellItem item = null;
            try
            {
                var iid = typeof(IShellItem).GUID;
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
                if (!string.Equals(item.GetDisplayName(0x80058000), path, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("系统返回的路径与目标文件不一致，已停止删除。");
                operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(
                    new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
                operation.SetOwnerWindow(owner);
                const uint recycleOnDelete = 0x80000, earlyFailure = 0x100000, wantNukeWarning = 0x4000,
                    silent = 4, noConfirmation = 0x10, noErrorUI = 0x400;
                operation.SetOperationFlags(recycleOnDelete | earlyFailure | wantNukeWarning |
                    silent | noConfirmation | noErrorUI);
                operation.DeleteItem(item, sink);
                int hr = operation.PerformOperations();
                operation.GetAnyOperationsAborted(out bool aborted);
                System.Diagnostics.Trace.WriteLine($"Recycle: pre={sink.PreFlags:X8} post={sink.PostFlags:X8} hr={sink.Result:X8} perform={hr:X8} aborted={aborted} recycled={sink.Recycled}");
                if (sink.Refused) return false;
                if (sink.Result < 0) Marshal.ThrowExceptionForHR(sink.Result);
                Marshal.ThrowExceptionForHR(hr);
                if (aborted || !sink.Recycled || !ImageFiles.Missing(path))
                    throw new IOException("系统未确认文件已移至回收站，请检查原文件和回收站。");
                return true;
            }
            catch (Exception e) when ((uint)e.HResult is 0x80270035 or 0x80270036 or 0x80270037 or 0x80270038 or 0x8027003A)
            {
                // COPYENGINE_E_RECYCLE_UNKNOWN_ERROR / FORCE_NUKE / SIZE_TOO_BIG / PATH_TOO_LONG / BIN_NOT_FOUND
                return false;
            }
            finally
            {
                if (operation != null) Marshal.ReleaseComObject(operation);
                if (item != null) Marshal.ReleaseComObject(item);
            }
        }

        internal static string Failure(Exception e, string path) => (uint)e.HResult switch
        {
            _ when e is InvalidOperationException => e.Message + "\n请检查回收站设置并重试。",
            0x80070020 or 0x80070021 or 0x80270027 or 0x80270028 =>
                "文件正被其他程序占用。\n请关闭占用该文件的程序后重试。",
            0x80070005 or 0x80270021 or 0x80270022 =>
                new FileInfo(ImageFiles.Access(path)) is { Exists: true, IsReadOnly: true }
                    ? "文件为只读，系统拒绝删除。请检查文件属性和权限。"
                    : "没有权限删除此文件，请检查文件或文件夹的权限。",
            0x800700CE or 0x8027001D or 0x8027001E or 0x80270038 or 0x8027003B =>
                "路径过长，系统回收站无法处理此路径。请缩短路径后重试。",
            _ when path.Length >= 260 => $"系统无法处理此超长路径，请缩短路径后重试（0x{e.HResult:X8}）。",
            _ => $"系统未能完成删除，请检查文件和回收站。\n{e.Message}（0x{e.HResult:X8}）"
        };

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent);
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint format);
        }

        // Unused slots preserve the native vtable order.
        [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOperation
        {
            void Advise(); void Unadvise();
            void SetOperationFlags(uint flags);
            void SetProgressMessage(); void SetProgressDialog(); void SetProperties();
            void SetOwnerWindow(IntPtr owner);
            void ApplyPropertiesToItem(); void ApplyPropertiesToItems();
            void RenameItem(); void RenameItems(); void MoveItem(); void MoveItems(); void CopyItem(); void CopyItems();
            void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
            void DeleteItems(); void NewItem();
            [PreserveSig] int PerformOperations();
            void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }

        [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileOperationProgressSink
        {
            void StartOperations();
            void FinishOperations(int result);
            void PreRenameItem(uint flags, IntPtr item, IntPtr name);
            void PostRenameItem(uint flags, IntPtr item, IntPtr name, int hr, IntPtr created);
            void PreMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name);
            void PostMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int hr, IntPtr created);
            void PreCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name);
            void PostCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int hr, IntPtr created);
            [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
            void PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr created);
            void PreNewItem(uint flags, IntPtr dest, IntPtr name);
            void PostNewItem(uint flags, IntPtr dest, IntPtr name, IntPtr template, uint attributes, int hr, IntPtr created);
            void UpdateProgress(uint total, uint done);
            void ResetTimer();
            void PauseTimer();
            void ResumeTimer();
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        private sealed class RecycleSink(string path) : IFileOperationProgressSink
        {
            internal bool Refused, Recycled;
            internal uint PreFlags, PostFlags;
            internal int Result;
            private const uint RecycleIfPossible = 0x80;
            public int PreDeleteItem(uint flags, IntPtr item)
            {
                PreFlags = flags;
                if (ImageFiles.Missing(path)) return unchecked((int)0x80070002);
                Refused = (flags & RecycleIfPossible) == 0;
                return Refused ? unchecked((int)0x80004004) : 0;
            }
            public void PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr created)
            {
                PostFlags = flags;
                Result = hr;
                Recycled = hr >= 0 && (flags & RecycleIfPossible) != 0 && created != IntPtr.Zero;
            }
            public void StartOperations() { }
            public void FinishOperations(int result) { }
            public void PreRenameItem(uint f, IntPtr i, IntPtr n) { }
            public void PostRenameItem(uint f, IntPtr i, IntPtr n, int hr, IntPtr c) { }
            public void PreMoveItem(uint f, IntPtr i, IntPtr d, IntPtr n) { }
            public void PostMoveItem(uint f, IntPtr i, IntPtr d, IntPtr n, int hr, IntPtr c) { }
            public void PreCopyItem(uint f, IntPtr i, IntPtr d, IntPtr n) { }
            public void PostCopyItem(uint f, IntPtr i, IntPtr d, IntPtr n, int hr, IntPtr c) { }
            public void PreNewItem(uint f, IntPtr d, IntPtr n) { }
            public void PostNewItem(uint f, IntPtr d, IntPtr n, IntPtr t, uint a, int hr, IntPtr c) { }
            public void UpdateProgress(uint total, uint done) { }
            public void ResetTimer() { }
            public void PauseTimer() { }
            public void ResumeTimer() { }
        }
    }
}

