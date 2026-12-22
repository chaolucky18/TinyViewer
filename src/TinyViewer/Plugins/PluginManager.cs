using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace TinyViewer.Plugins
{
    internal sealed class PluginEntry
    {
        internal readonly object LoadLock = new();

        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Description { get; set; }
        public string Author { get; set; }
        public PluginKind Kind { get; set; }
        public string Mode { get; set; }
        public string PluginDirectory { get; set; }
        public bool IsFromConfigDirectory { get; set; }
        public bool DefaultEnabled { get; set; } = true;
        public bool Enabled { get; set; }
        public PluginStatus Status { get; set; }
        public string ErrorMessage { get; set; }
        public PluginManifest Manifest { get; set; }
        public ITinyViewerPlugin Instance { get; set; }

        internal PluginDescriptor ToDescriptor() => new()
        {
            Id = Id,
            Name = Name,
            Version = Version,
            Description = Description,
            Author = Author,
            Kind = Kind,
            Mode = Mode,
            PluginDirectory = PluginDirectory,
            IsFromConfigDirectory = IsFromConfigDirectory,
            DefaultEnabled = DefaultEnabled,
            Enabled = Enabled,
            Status = Status,
            ErrorMessage = ErrorMessage
        };
    }

    internal sealed class PluginManager : IPluginSettingsHost, IDisposable
    {
        internal static readonly Version HostVersion = new(2, 0, 0);

        internal static readonly HashSet<string> KnownHeavyExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".heic", ".heif", ".avif", ".svg",
            ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw"
        };

        private static readonly object StaticGate = new();
        private static PluginManager current;

        private readonly object gate = new();
        private readonly Func<string> appDirectoryProvider;
        private readonly Func<string> configDirectoryProvider;
        private readonly Dictionary<string, bool> savedStates;
        private readonly List<PluginEntry> entries = new();
        private Action<string, int> noticeCallback;
        private bool catalogScanned;
        private bool disposed;

        internal event Action CatalogChanged;

        internal static PluginManager Current
        {
            get
            {
                lock (StaticGate)
                {
                    return current ??= new PluginManager(
                        configDirectoryProvider: () => AppSettings.GetDirectoryForLocation(AppSettings.ActiveLocation),
                        initialStates: AppSettings.Current.PluginStates);
                }
            }
            set
            {
                lock (StaticGate)
                {
                    current = value;
                }
            }
        }

        internal PluginManager(
            Func<string> appDirectoryProvider = null,
            Func<string> configDirectoryProvider = null,
            IDictionary<string, bool> initialStates = null,
            Action<string, int> noticeCallback = null)
        {
            this.appDirectoryProvider = appDirectoryProvider ?? (() => AppDomain.CurrentDomain.BaseDirectory);
            this.configDirectoryProvider = configDirectoryProvider ?? (() => Path.GetDirectoryName(AppSettings.FilePath));
            savedStates = initialStates != null
                ? new Dictionary<string, bool>(initialStates, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            this.noticeCallback = noticeCallback;
        }

        internal bool IsCatalogScanned
        {
            get { lock (gate) { return catalogScanned; } }
        }

        internal void SetNoticeCallback(Action<string, int> callback)
        {
            lock (gate)
            {
                noticeCallback = callback;
            }
        }

        internal static bool IsKnownHeavyExtension(string pathOrExtension)
        {
            if (string.IsNullOrEmpty(pathOrExtension))
            {
                return false;
            }
            string ext = pathOrExtension.StartsWith(".", StringComparison.Ordinal) &&
                         pathOrExtension.IndexOfAny(new[] { '\\', '/' }) < 0
                ? pathOrExtension
                : Path.GetExtension(pathOrExtension);
            return !string.IsNullOrEmpty(ext) && KnownHeavyExtensions.Contains(ext);
        }

        /// <summary>
        /// Scans plugin.json manifests from app and config plugins directories (single level only).
        /// Never calls Assembly.LoadFrom.
        /// </summary>
        internal void EnsureCatalogScanned()
        {
            lock (gate)
            {
                if (catalogScanned || disposed)
                {
                    return;
                }
                ScanCatalogLocked(disposeExisting: false);
                catalogScanned = true;
            }
            SyncImageFileExtensions();
        }

        public void RefreshCatalog()
        {
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }
                ScanCatalogLocked(disposeExisting: true);
                catalogScanned = true;
            }
            SyncImageFileExtensions();
            CatalogChanged?.Invoke();
        }

        public IReadOnlyList<PluginDescriptor> GetAllPlugins()
        {
            EnsureCatalogScanned();
            lock (gate)
            {
                return entries.Select(e => e.ToDescriptor()).ToArray();
            }
        }

        public void ApplyPluginStates(IDictionary<string, bool> states)
        {
            EnsureCatalogScanned();
            var toDispose = new List<ITinyViewerPlugin>();
            lock (gate)
            {
                if (states != null)
                {
                    foreach (var pair in states)
                    {
                        if (!string.IsNullOrWhiteSpace(pair.Key))
                        {
                            savedStates[pair.Key.Trim()] = pair.Value;
                        }
                    }
                }

                foreach (PluginEntry entry in entries)
                {
                    if (entry.Manifest == null || entry.Status == PluginStatus.Faulted)
                    {
                        continue;
                    }
                    bool enabled = ResolveEnabledLocked(entry.Id, entry.DefaultEnabled);
                    entry.Enabled = enabled;
                    if (!enabled)
                    {
                        entry.Status = PluginStatus.Disabled;
                        if (entry.Instance != null)
                        {
                            toDispose.Add(entry.Instance);
                            entry.Instance = null;
                        }
                    }
                    else
                    {
                        entry.Status = entry.Instance != null ? PluginStatus.Loaded : PluginStatus.Discovered;
                    }
                }
            }

            foreach (ITinyViewerPlugin plugin in toDispose)
            {
                DisposeSafe(plugin);
            }

            SyncImageFileExtensions();
            CatalogChanged?.Invoke();
        }

        internal IReadOnlyList<string> GetEnabledDecoderExtensions()
        {
            lock (gate)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (PluginEntry entry in entries)
                {
                    if (entry.Kind == PluginKind.Decoder &&
                        entry.Enabled &&
                        entry.Status != PluginStatus.Faulted &&
                        entry.Status != PluginStatus.Disabled &&
                        entry.Manifest?.EffectiveExtensions != null)
                    {
                        foreach (string ext in entry.Manifest.EffectiveExtensions)
                        {
                            set.Add(ext);
                        }
                    }
                }
                return set.OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        internal void SyncImageFileExtensions()
        {
            if (ReferenceEquals(this, Current))
            {
                ImageFiles.SetPluginExtensions(GetEnabledDecoderExtensions());
            }
        }

        internal IReadOnlyList<PluginEntry> GetEnabledEntries(PluginKind kind)
        {
            EnsureCatalogScanned();
            lock (gate)
            {
                return entries.Where(e =>
                    e.Kind == kind &&
                    e.Enabled &&
                    e.Status != PluginStatus.Faulted &&
                    e.Status != PluginStatus.Disabled &&
                    e.Manifest != null).ToArray();
            }
        }

        internal bool TryGetOrLoadPlugin<TPlugin>(PluginEntry entry, out TPlugin plugin)
            where TPlugin : class, ITinyViewerPlugin
        {
            plugin = null;
            if (entry == null)
            {
                return false;
            }

            lock (entry.LoadLock)
            {
                lock (gate)
                {
                    if (disposed || !entry.Enabled || entry.Status == PluginStatus.Faulted ||
                        entry.Status == PluginStatus.Disabled || entry.Manifest == null)
                    {
                        return false;
                    }
                    if (entry.Instance is TPlugin existing)
                    {
                        plugin = existing;
                        return true;
                    }
                }

                IPluginHostContext context = CreateHostContext(entry);
                if (!PluginLoader.TryLoadPlugin(entry.Manifest, entry.PluginDirectory, context,
                        out ITinyViewerPlugin loaded, out string error))
                {
                    MarkFaulted(entry, error);
                    return false;
                }

                if (loaded is not TPlugin typed)
                {
                    DisposeSafe(loaded);
                    MarkFaulted(entry, $"插件未实现预期的接口 {typeof(TPlugin).Name}。");
                    return false;
                }

                lock (gate)
                {
                    if (disposed || !entry.Enabled || entry.Status == PluginStatus.Faulted)
                    {
                        DisposeSafe(loaded);
                        return false;
                    }
                    entry.Instance = loaded;
                    entry.Status = PluginStatus.Loaded;
                    entry.ErrorMessage = null;
                }

                plugin = typed;
                return true;
            }
        }

        internal bool TryFindDecoder(
            string extension,
            out PluginEntry enabledEntry,
            out bool existsButDisabled,
            out bool existsButFaulted)
        {
            enabledEntry = null;
            existsButDisabled = false;
            existsButFaulted = false;

            if (string.IsNullOrEmpty(extension) || ImageFiles.IsCoreExtension(extension))
            {
                return false;
            }

            EnsureCatalogScanned();
            string normExt = extension.StartsWith(".", StringComparison.Ordinal)
                ? extension.ToLowerInvariant()
                : "." + extension.ToLowerInvariant();

            lock (gate)
            {
                foreach (PluginEntry entry in entries)
                {
                    if (entry.Kind != PluginKind.Decoder || entry.Manifest?.EffectiveExtensions == null)
                    {
                        continue;
                    }
                    if (!entry.Manifest.EffectiveExtensions.Contains(normExt, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (entry.Status == PluginStatus.Faulted)
                    {
                        existsButFaulted = true;
                        continue;
                    }
                    if (!entry.Enabled || entry.Status == PluginStatus.Disabled)
                    {
                        existsButDisabled = true;
                        continue;
                    }
                    enabledEntry = entry;
                    return true;
                }
            }
            return false;
        }

        internal bool TryBuildMissingDecoderException(string path, out MissingDecoderPluginException exception)
        {
            exception = null;
            string ext = Path.GetExtension(path)?.ToLowerInvariant();
            if (string.IsNullOrEmpty(ext) || ImageFiles.IsCoreExtension(ext))
            {
                return false;
            }
            if (TryFindDecoder(ext, out _, out bool disabled, out _))
            {
                return false;
            }
            if (disabled || IsKnownHeavyExtension(ext))
            {
                exception = new MissingDecoderPluginException(ext, disabled);
                return true;
            }
            return false;
        }

        internal bool TryDecode(
            string path,
            string extension,
            int targetMaxWidth,
            int targetMaxHeight,
            long memoryBudgetBytes,
            CancellationToken cancellationToken,
            out DecodedImageResult decoded,
            out bool pluginDisabled,
            out bool pluginFaulted)
        {
            decoded = null;
            pluginDisabled = false;
            pluginFaulted = false;

            if (!TryFindDecoder(extension, out PluginEntry entry, out pluginDisabled, out pluginFaulted))
            {
                return false;
            }

            var request = new ImageDecodeRequest
            {
                FilePath = path,
                Extension = extension.ToLowerInvariant(),
                TargetMaxWidth = Math.Max(1, targetMaxWidth),
                TargetMaxHeight = Math.Max(1, targetMaxHeight),
                MemoryBudgetBytes = Math.Max(1, memoryBudgetBytes),
                CancellationToken = cancellationToken
            };

            if (entry.Mode == "cli")
            {
                try
                {
                    decoded = CliPluginRunner.DecodeViaCli(entry.PluginDirectory, entry.Manifest.CliDecoder, request);
                    return decoded != null && decoded.Bitmap != null;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning("CLI decoder '{0}' failed: {1}", entry.Id, ex.Message);
                    MarkFaulted(entry, $"CLI 解码插件运行异常：{ex.Message}");
                    pluginFaulted = true;
                    return false;
                }
            }

            if (!TryGetOrLoadPlugin(entry, out IImageDecoderPlugin decoder))
            {
                pluginFaulted = true;
                return false;
            }

            try
            {
                decoded = decoder.Decode(request);
                return decoded != null && decoded.Bitmap != null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning("Decoder plugin '{0}' threw during Decode: {1}", entry.Id, ex);
                MarkFaulted(entry, $"解码插件运行异常：{ex.Message}");
                pluginFaulted = true;
                return false;
            }
        }

        internal void MarkFaulted(PluginEntry entry, string errorMessage)
        {
            if (entry == null)
            {
                return;
            }
            ITinyViewerPlugin toDispose = null;
            bool changed = false;
            lock (gate)
            {
                if (entry.Status != PluginStatus.Faulted || entry.ErrorMessage != errorMessage)
                {
                    entry.Status = PluginStatus.Faulted;
                    entry.ErrorMessage = string.IsNullOrWhiteSpace(errorMessage) ? "插件运行异常，已隔离。" : errorMessage;
                    toDispose = entry.Instance;
                    entry.Instance = null;
                    changed = true;
                }
            }
            if (toDispose != null)
            {
                DisposeSafe(toDispose);
            }
            if (changed)
            {
                SyncImageFileExtensions();
                CatalogChanged?.Invoke();
            }
        }

        internal void ShowHostNotice(string message, int durationMs = 2500)
        {
            Action<string, int> callback;
            lock (gate)
            {
                callback = noticeCallback;
            }
            if (callback != null && !string.IsNullOrEmpty(message))
            {
                try { callback(message, durationMs); }
                catch (Exception) { }
            }
        }

        public void Dispose()
        {
            List<ITinyViewerPlugin> instances;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                instances = entries.Where(e => e.Instance != null).Select(e => e.Instance).ToList();
                foreach (PluginEntry e in entries)
                {
                    e.Instance = null;
                }
            }
            foreach (ITinyViewerPlugin plugin in instances)
            {
                DisposeSafe(plugin);
            }
        }

        private void ScanCatalogLocked(bool disposeExisting)
        {
            if (disposeExisting)
            {
                foreach (PluginEntry old in entries)
                {
                    if (old.Instance != null)
                    {
                        DisposeSafe(old.Instance);
                        old.Instance = null;
                    }
                }
                entries.Clear();
            }

            string appBase = SafeNormalizeDir(appDirectoryProvider?.Invoke());
            string configBase = SafeNormalizeDir(configDirectoryProvider?.Invoke());

            string appPluginsDir = string.IsNullOrEmpty(appBase) ? null : Path.Combine(appBase, "plugins");
            string configPluginsDir = string.IsNullOrEmpty(configBase) ? null : Path.Combine(configBase, "plugins");

            bool sameDir = !string.IsNullOrEmpty(appPluginsDir) && !string.IsNullOrEmpty(configPluginsDir) &&
                           string.Equals(SafeNormalizeDir(appPluginsDir), SafeNormalizeDir(configPluginsDir),
                               StringComparison.OrdinalIgnoreCase);

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Directory A (app directory) always takes priority.
            if (!string.IsNullOrEmpty(appPluginsDir))
            {
                ScanSinglePluginsRootLocked(appPluginsDir, isFromConfigDir: false, seenIds);
            }

            // Directory B (config directory), skipped if identical to Directory A.
            if (!sameDir && !string.IsNullOrEmpty(configPluginsDir))
            {
                ScanSinglePluginsRootLocked(configPluginsDir, isFromConfigDir: true, seenIds);
            }
        }

        private void ScanSinglePluginsRootLocked(string pluginsRoot, bool isFromConfigDir, HashSet<string> seenIds)
        {
            string accessRoot = ImageFiles.Access(pluginsRoot);
            if (!Directory.Exists(accessRoot))
            {
                return;
            }

            string[] subdirs;
            try
            {
                // Single-level direct subdirectories only.
                subdirs = Directory.GetDirectories(accessRoot);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning("Failed to enumerate plugins directory '{0}': {1}", pluginsRoot, ex.Message);
                return;
            }

            Array.Sort(subdirs, StringComparer.OrdinalIgnoreCase);

            foreach (string rawSubdir in subdirs)
            {
                string subdir = ImageFiles.Display(rawSubdir);
                string manifestPath = Path.Combine(subdir, "plugin.json");
                if (!File.Exists(ImageFiles.Access(manifestPath)))
                {
                    continue;
                }

                PluginManifestParseResult parsed = PluginManifestValidator.LoadAndValidate(
                    manifestPath, subdir, HostVersion);

                if (!parsed.IsValid)
                {
                    string fallbackId = parsed.FallbackId;
                    if (!seenIds.Add(fallbackId))
                    {
                        Trace.TraceInformation("Duplicate plugin id '{0}' in '{1}' skipped.", fallbackId, subdir);
                        continue;
                    }
                    entries.Add(new PluginEntry
                    {
                        Id = fallbackId,
                        Name = parsed.FallbackName,
                        Version = parsed.FallbackVersion,
                        Description = parsed.FallbackDescription,
                        Author = parsed.FallbackAuthor,
                        Kind = parsed.FallbackKind,
                        Mode = parsed.FallbackMode,
                        PluginDirectory = subdir,
                        IsFromConfigDirectory = isFromConfigDir,
                        DefaultEnabled = false,
                        Enabled = false,
                        Status = PluginStatus.Faulted,
                        ErrorMessage = parsed.ErrorMessage
                    });
                    continue;
                }

                PluginManifest manifest = parsed.Manifest;
                if (!seenIds.Add(manifest.Id))
                {
                    Trace.TraceInformation("Duplicate plugin id '{0}' in '{1}' ignored; higher-priority directory wins.",
                        manifest.Id, subdir);
                    continue;
                }

                if (manifest.IgnoredCoreExtensions.Length > 0)
                {
                    Trace.TraceInformation("Plugin '{0}' declared core extensions ({1}) which were ignored.",
                        manifest.Id, string.Join(", ", manifest.IgnoredCoreExtensions));
                }

                bool enabled = ResolveEnabledLocked(manifest.Id, manifest.DefaultEnabled);
                entries.Add(new PluginEntry
                {
                    Id = manifest.Id,
                    Name = manifest.Name,
                    Version = manifest.Version,
                    Description = manifest.Description,
                    Author = manifest.Author,
                    Kind = manifest.Kind,
                    Mode = manifest.Mode,
                    PluginDirectory = subdir,
                    IsFromConfigDirectory = isFromConfigDir,
                    DefaultEnabled = manifest.DefaultEnabled,
                    Enabled = enabled,
                    Status = enabled ? PluginStatus.Discovered : PluginStatus.Disabled,
                    Manifest = manifest
                });
            }
        }

        private bool ResolveEnabledLocked(string id, bool defaultEnabled) =>
            savedStates.TryGetValue(id, out bool state) ? state : defaultEnabled;

        private IPluginHostContext CreateHostContext(PluginEntry entry)
        {
            string configDir = SafeNormalizeDir(configDirectoryProvider?.Invoke()) ?? AppDomain.CurrentDomain.BaseDirectory;
            return new HostContextImpl(this, entry.Id, entry.PluginDirectory, configDir);
        }

        private static string SafeNormalizeDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            try
            {
                return Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception)
            {
                return dir;
            }
        }

        private static void DisposeSafe(ITinyViewerPlugin plugin)
        {
            try
            {
                plugin?.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Plugin Dispose threw: {0}", ex.Message);
            }
        }

        private sealed class HostContextImpl(
            PluginManager owner,
            string pluginId,
            string pluginDirectory,
            string configDirectory) : IPluginHostContext
        {
            public Version HostVersion => PluginManager.HostVersion;
            public string PluginDirectory => pluginDirectory;
            public string ConfigDirectory => configDirectory;

            public void ShowNotice(string message, int durationMs = 2500) =>
                owner.ShowHostNotice(message, durationMs);

            public void TraceInfo(string message) =>
                Trace.TraceInformation("[Plugin:{0}] {1}", pluginId, message);

            public void TraceWarning(string message) =>
                Trace.TraceWarning("[Plugin:{0}] {1}", pluginId, message);
        }
    }
}
