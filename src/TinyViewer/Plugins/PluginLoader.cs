using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace TinyViewer.Plugins
{
    internal static class PluginLoader
    {
        private const uint LoadLibrarySearchDefaultDirs = 0x00001000;
        private const uint LoadLibrarySearchDllLoadDir = 0x00000100;

        private static readonly object Gate = new();
        private static readonly HashSet<string> RegisteredPluginDirs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> RegisteredNativeDirs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<IntPtr> NativeDirCookies = new();
        private static bool resolverHooked;
        private static bool defaultDllDirsConfigured;
        private static long assemblyLoadCount;

        internal static long AssemblyLoadCount => Interlocked.Read(ref assemblyLoadCount);

        internal static void ResetCountersForTests() => Interlocked.Exchange(ref assemblyLoadCount, 0);

        internal static bool TryLoadPlugin(
            PluginManifest manifest,
            string pluginDirectory,
            IPluginHostContext hostContext,
            out ITinyViewerPlugin plugin,
            out string errorMessage)
        {
            plugin = null;
            errorMessage = null;

            if (manifest == null || manifest.Mode != "dll")
            {
                errorMessage = "当前插件不是 DLL 模式。";
                return false;
            }

            string normalizedDir = NormalizeDir(pluginDirectory);
            EnsureResolverHooked(normalizedDir);
            ConfigureNativeDirectories(manifest, normalizedDir);

            ITinyViewerPlugin instance = null;
            try
            {
                string dllPath = manifest.EntryAssemblyFullPath;
                if (string.IsNullOrEmpty(dllPath) || !File.Exists(ImageFiles.Access(dllPath)))
                {
                    errorMessage = $"缺少插件程序集：{manifest.EntryAssembly}。";
                    return false;
                }

                Interlocked.Increment(ref assemblyLoadCount);
                Assembly assembly = Assembly.LoadFrom(dllPath);
                Type entryType = assembly.GetType(manifest.EntryType, throwOnError: false, ignoreCase: false);
                if (entryType == null)
                {
                    errorMessage = $"未在程序集中找到入口类型：{manifest.EntryType}。";
                    return false;
                }
                if (entryType.IsAbstract || !typeof(ITinyViewerPlugin).IsAssignableFrom(entryType))
                {
                    errorMessage = $"入口类型 {manifest.EntryType} 未实现 ITinyViewerPlugin。";
                    return false;
                }
                if (!MatchesPluginKind(manifest.Kind, entryType))
                {
                    errorMessage = $"入口类型 {manifest.EntryType} 未实现与 {manifest.Kind} 对应的插件接口。";
                    return false;
                }

                ConstructorInfo ctor = entryType.GetConstructor(Type.EmptyTypes);
                if (ctor == null || !ctor.IsPublic)
                {
                    errorMessage = $"入口类型 {manifest.EntryType} 缺少公开无参构造函数。";
                    return false;
                }

                instance = (ITinyViewerPlugin)Activator.CreateInstance(entryType);
                if (!string.IsNullOrEmpty(instance.Id) &&
                    !string.Equals(instance.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))
                {
                    Trace.TraceWarning("Plugin '{0}' instance Id '{1}' differs from manifest.", manifest.Id, instance.Id);
                }

                instance.Initialize(hostContext);
                plugin = instance;
                instance = null;
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Exception root = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                Trace.TraceWarning("Failed to load plugin '{0}': {1}", manifest.Id, root);
                errorMessage = $"插件加载或初始化失败：{root.Message}";
                return false;
            }
            finally
            {
                if (instance != null)
                {
                    try { instance.Dispose(); }
                    catch (Exception ex) { Trace.TraceWarning("Plugin dispose after failed init threw: {0}", ex.Message); }
                }
            }
        }

        private static bool MatchesPluginKind(PluginKind kind, Type entryType) => kind switch
        {
            PluginKind.Decoder => typeof(IImageDecoderPlugin).IsAssignableFrom(entryType),
            PluginKind.DetailPanel => typeof(IDetailPanelPlugin).IsAssignableFrom(entryType),
            PluginKind.CanvasTool => typeof(ICanvasToolPlugin).IsAssignableFrom(entryType),
            _ => false
        };

        private static void EnsureResolverHooked(string pluginDirectory)
        {
            lock (Gate)
            {
                RegisteredPluginDirs.Add(pluginDirectory);
                if (!resolverHooked)
                {
                    AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
                    resolverHooked = true;
                }
            }
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            string requestedSimpleName;
            try
            {
                requestedSimpleName = new AssemblyName(args.Name).Name;
            }
            catch (Exception)
            {
                return null;
            }

            if (string.IsNullOrEmpty(requestedSimpleName))
            {
                return null;
            }

            // Guarantee shared contract assembly identity within the host process.
            Assembly contractAssembly = typeof(ITinyViewerPlugin).Assembly;
            if (string.Equals(requestedSimpleName, contractAssembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
            {
                return contractAssembly;
            }

            string fileName = requestedSimpleName + ".dll";

            // First probe the requesting plugin's own directory.
            string requestingDir = null;
            try
            {
                string loc = args.RequestingAssembly?.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    requestingDir = Path.GetDirectoryName(loc);
                }
            }
            catch (Exception)
            {
                requestingDir = null;
            }

            if (!string.IsNullOrEmpty(requestingDir))
            {
                string candidate = Path.Combine(requestingDir, fileName);
                if (File.Exists(ImageFiles.Access(candidate)))
                {
                    try
                    {
                        return Assembly.LoadFrom(candidate);
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("AssemblyResolve failed for '{0}': {1}", candidate, ex.Message);
                    }
                }
            }

            // Fallback: probe registered plugin directories.
            string[] dirs;
            lock (Gate)
            {
                dirs = new string[RegisteredPluginDirs.Count];
                RegisteredPluginDirs.CopyTo(dirs);
            }
            foreach (string dir in dirs)
            {
                if (string.Equals(dir, requestingDir, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string candidate = Path.Combine(dir, fileName);
                if (File.Exists(ImageFiles.Access(candidate)))
                {
                    try
                    {
                        return Assembly.LoadFrom(candidate);
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("AssemblyResolve fallback failed for '{0}': {1}", candidate, ex.Message);
                    }
                }
            }
            return null;
        }

        private static void ConfigureNativeDirectories(PluginManifest manifest, string pluginDirectory)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(manifest.NativeSubdirFullPath) &&
                Directory.Exists(ImageFiles.Access(manifest.NativeSubdirFullPath)))
            {
                candidates.Add(NormalizeDir(manifest.NativeSubdirFullPath));
            }
            else
            {
                string defaultNative = Path.Combine(pluginDirectory, "native");
                if (Directory.Exists(ImageFiles.Access(defaultNative)))
                {
                    candidates.Add(NormalizeDir(defaultNative));
                }
            }

            // Also include plugin root when it contains DLLs (for native x64 DLLs placed alongside managed assembly).
            candidates.Add(pluginDirectory);

            lock (Gate)
            {
                if (!defaultDllDirsConfigured)
                {
                    try
                    {
                        SetDefaultDllDirectories(LoadLibrarySearchDefaultDirs);
                    }
                    catch (EntryPointNotFoundException)
                    {
                        // Older OS without KB2533623: fall back to SetDllDirectoryW below.
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("SetDefaultDllDirectories failed: {0}", ex.Message);
                    }
                    defaultDllDirsConfigured = true;
                }

                foreach (string dir in candidates)
                {
                    if (!RegisteredNativeDirs.Add(dir))
                    {
                        continue;
                    }
                    try
                    {
                        IntPtr cookie = AddDllDirectory(dir);
                        if (cookie != IntPtr.Zero)
                        {
                            NativeDirCookies.Add(cookie);
                        }
                        else
                        {
                            SetDllDirectory(dir);
                        }
                    }
                    catch (EntryPointNotFoundException)
                    {
                        try { SetDllDirectory(dir); }
                        catch (Exception) { }
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("AddDllDirectory failed for '{0}': {1}", dir, ex.Message);
                    }
                }
            }
        }

        internal static bool TryPreloadNativeLibrary(string nativeDllPath)
        {
            if (string.IsNullOrWhiteSpace(nativeDllPath) || !File.Exists(ImageFiles.Access(nativeDllPath)))
            {
                return false;
            }
            try
            {
                IntPtr handle = LoadLibraryEx(nativeDllPath, IntPtr.Zero, LoadLibrarySearchDefaultDirs | LoadLibrarySearchDllLoadDir);
                return handle != IntPtr.Zero;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string NormalizeDir(string dir) =>
            Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetDefaultDllDirectories(uint directoryFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr AddDllDirectory(string newDirectory);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string pathName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);
    }
}
