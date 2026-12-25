using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TinyViewer
{
    internal sealed class FavoriteRecord
    {
        internal string Path { get; set; }
        internal long AddedUtcMs { get; set; }
    }

    internal sealed class FavoritesStoreData
    {
        internal int SchemaVersion { get; set; } = 1;
        internal bool CopyToFolder { get; set; }
        internal string CopyFolderPath { get; set; } = "";
        internal List<FavoriteRecord> Items { get; } = new();
    }

    internal sealed class RecentImageRecord
    {
        internal string Path { get; set; }
        internal long OpenedUtcMs { get; set; }
    }

    internal sealed class BrowseHistoryData
    {
        internal int SchemaVersion { get; set; } = 1;
        internal string LastOpenedImagePath { get; set; } = "";
        internal List<RecentImageRecord> RecentItems { get; } = new();
    }

    internal enum ClassifyActionMode
    {
        Copy = 0,
        Move = 1
    }

    internal sealed class ClassifyTargetSlot
    {
        internal int SlotNumber { get; set; }
        internal string Name { get; set; } = "";
        internal string TargetDirectory { get; set; } = "";
        internal ClassifyActionMode Mode { get; set; } = ClassifyActionMode.Copy;
        internal string Shortcut { get; set; } = "";
    }

    internal sealed class ClassifyTargetsData
    {
        internal int SchemaVersion { get; set; } = 1;
        internal bool AutoNumberOnConflict { get; set; } = true;
        internal bool AdvanceAfterCopy { get; set; }
        internal List<ClassifyTargetSlot> Slots { get; } = new();
    }

    /// <summary>
    /// 附属数据独立文件存储（收藏、最近打开/最后图片、快速归类目标）。
    /// 与主配置 settings.json 位于同一目录并接入双位置配置迁移，不塞入主 settings.json。
    /// </summary>
    internal static class CompanionDataStore
    {
        internal const string FavoritesFileName = "favorites.json";
        internal const string HistoryFileName = "history.json";
        internal const string ClassifyTargetsFileName = "classify-targets.json";
        private const long MaxCompanionBytes = 2L * 1024 * 1024;

        internal static readonly string[] AllCompanionFileNames =
        [
            FavoritesFileName,
            HistoryFileName,
            ClassifyTargetsFileName
        ];

        internal static string GetFilePath(string fileName, SettingsLocation? location = null)
        {
            string dir = location.HasValue
                ? AppSettings.GetDirectoryForLocation(location.Value)
                : AppSettings.GetActiveDataDirectory();
            return Path.Combine(dir, fileName);
        }

        internal static FavoritesStoreData LoadFavorites()
        {
            var data = new FavoritesStoreData();
            Dictionary<string, object> root = ReadJsonRoot(GetFilePath(FavoritesFileName));
            if (root == null) return data;

            if (TryBool(root, "CopyToFolder", out bool copyToFolder))
                data.CopyToFolder = copyToFolder;
            if (root.TryGetValue("CopyFolderPath", out object folderObj) && folderObj is string folder)
                data.CopyFolderPath = folder.Trim();

            if (root.TryGetValue("Items", out object itemsObj) && itemsObj is List<object> items)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (object raw in items)
                {
                    if (raw is not Dictionary<string, object> map) continue;
                    if (!map.TryGetValue("Path", out object pathObj) || pathObj is not string rawPath ||
                        string.IsNullOrWhiteSpace(rawPath))
                        continue;
                    string norm = NormalizeStoredPath(rawPath);
                    if (!seen.Add(norm)) continue;
                    long ms = TrySafeInt64(map, "AddedUtcMs", out long t) ? t : 0;
                    data.Items.Add(new FavoriteRecord { Path = norm, AddedUtcMs = ms });
                }
            }
            return data;
        }

        internal static bool SaveFavorites(FavoritesStoreData data)
        {
            data ??= new FavoritesStoreData();
            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"SchemaVersion\": 1,\n");
            sb.Append("  \"CopyToFolder\": ").Append(data.CopyToFolder ? "true" : "false").Append(",\n");
            sb.Append("  \"CopyFolderPath\": \"").Append(JsonUtil.EscapeJson(data.CopyFolderPath ?? "")).Append("\",\n");
            sb.Append("  \"Items\": [");
            if (data.Items.Count > 0)
            {
                sb.Append('\n');
                for (int i = 0; i < data.Items.Count; i++)
                {
                    FavoriteRecord item = data.Items[i];
                    sb.Append("    { \"Path\": \"").Append(JsonUtil.EscapeJson(item.Path ?? ""))
                      .Append("\", \"AddedUtcMs\": ").Append(item.AddedUtcMs).Append(" }");
                    sb.Append(i == data.Items.Count - 1 ? "\n" : ",\n");
                }
                sb.Append("  ]\n");
            }
            else
            {
                sb.Append("]\n");
            }
            sb.Append("}\n");
            return WriteCompanionAtomic(FavoritesFileName, sb.ToString());
        }

        internal static BrowseHistoryData LoadBrowseHistory()
        {
            var data = new BrowseHistoryData();
            Dictionary<string, object> root = ReadJsonRoot(GetFilePath(HistoryFileName));
            if (root == null) return data;

            if (root.TryGetValue("LastOpenedImagePath", out object lastObj) && lastObj is string last &&
                !string.IsNullOrWhiteSpace(last))
            {
                data.LastOpenedImagePath = NormalizeStoredPath(last);
            }

            if (root.TryGetValue("RecentItems", out object listObj) && listObj is List<object> list)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (object raw in list)
                {
                    if (raw is not Dictionary<string, object> map) continue;
                    if (!map.TryGetValue("Path", out object pathObj) || pathObj is not string rawPath ||
                        string.IsNullOrWhiteSpace(rawPath))
                        continue;
                    string norm = NormalizeStoredPath(rawPath);
                    if (!seen.Add(norm)) continue;
                    long ms = TrySafeInt64(map, "OpenedUtcMs", out long t) ? t : 0;
                    data.RecentItems.Add(new RecentImageRecord { Path = norm, OpenedUtcMs = ms });
                }
            }
            return data;
        }

        internal static bool SaveBrowseHistory(BrowseHistoryData data)
        {
            data ??= new BrowseHistoryData();
            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"SchemaVersion\": 1,\n");
            sb.Append("  \"LastOpenedImagePath\": \"").Append(JsonUtil.EscapeJson(data.LastOpenedImagePath ?? "")).Append("\",\n");
            sb.Append("  \"RecentItems\": [");
            if (data.RecentItems.Count > 0)
            {
                sb.Append('\n');
                for (int i = 0; i < data.RecentItems.Count; i++)
                {
                    RecentImageRecord item = data.RecentItems[i];
                    sb.Append("    { \"Path\": \"").Append(JsonUtil.EscapeJson(item.Path ?? ""))
                      .Append("\", \"OpenedUtcMs\": ").Append(item.OpenedUtcMs).Append(" }");
                    sb.Append(i == data.RecentItems.Count - 1 ? "\n" : ",\n");
                }
                sb.Append("  ]\n");
            }
            else
            {
                sb.Append("]\n");
            }
            sb.Append("}\n");
            return WriteCompanionAtomic(HistoryFileName, sb.ToString());
        }

        /// <summary>原子更新 S01 的上次打开图片路径，保留最近列表与收藏。</summary>
        internal static bool SetLastOpenedImage(string path)
        {
            string normalized = string.IsNullOrWhiteSpace(path) ? "" : NormalizeStoredPath(path);
            string targetPath = GetFilePath(HistoryFileName);
            return AppSettings.RunWithDirectoryLock(Path.GetDirectoryName(targetPath), () =>
            {
                BrowseHistoryData data = LoadBrowseHistory();
                if (string.Equals(data.LastOpenedImagePath, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                data.LastOpenedImagePath = normalized;
                return SaveBrowseHistoryUnlocked(data);
            });
        }

        /// <summary>仅清空 S01 的上次打开图片路径，保留最近列表与收藏。</summary>
        internal static bool ClearLastOpenedImage()
        {
            string targetPath = GetFilePath(HistoryFileName);
            return AppSettings.RunWithDirectoryLock(Path.GetDirectoryName(targetPath), () =>
            {
                BrowseHistoryData data = LoadBrowseHistory();
                if (string.IsNullOrEmpty(data.LastOpenedImagePath))
                {
                    return true;
                }
                data.LastOpenedImagePath = "";
                return SaveBrowseHistoryUnlocked(data);
            });
        }

        /// <summary>仅清空 S06 的最近打开列表，保留上次打开图片与收藏。</summary>
        internal static bool ClearRecentHistory()
        {
            string targetPath = GetFilePath(HistoryFileName);
            return AppSettings.RunWithDirectoryLock(Path.GetDirectoryName(targetPath), () =>
            {
                BrowseHistoryData data = LoadBrowseHistory();
                if (data.RecentItems.Count == 0)
                {
                    return true;
                }
                data.RecentItems.Clear();
                return SaveBrowseHistoryUnlocked(data);
            });
        }

        /// <summary>一键清空浏览记录：同时清空 S01 上次图片与 S06 最近列表，严格保留收藏与归类目标。</summary>
        internal static bool ClearAllBrowseHistory()
        {
            var empty = new BrowseHistoryData();
            return SaveBrowseHistory(empty);
        }

        private static bool SaveBrowseHistoryUnlocked(BrowseHistoryData data)
        {
            data ??= new BrowseHistoryData();
            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"SchemaVersion\": 1,\n");
            sb.Append("  \"LastOpenedImagePath\": \"").Append(JsonUtil.EscapeJson(data.LastOpenedImagePath ?? "")).Append("\",\n");
            sb.Append("  \"RecentItems\": [");
            if (data.RecentItems.Count > 0)
            {
                sb.Append('\n');
                for (int i = 0; i < data.RecentItems.Count; i++)
                {
                    RecentImageRecord item = data.RecentItems[i];
                    sb.Append("    { \"Path\": \"").Append(JsonUtil.EscapeJson(item.Path ?? ""))
                      .Append("\", \"OpenedUtcMs\": ").Append(item.OpenedUtcMs).Append(" }");
                    sb.Append(i == data.RecentItems.Count - 1 ? "\n" : ",\n");
                }
                sb.Append("  ]\n");
            }
            else
            {
                sb.Append("]\n");
            }
            sb.Append("}\n");
            return WriteCompanionAtomicUnlocked(HistoryFileName, sb.ToString());
        }

        internal static ClassifyTargetsData LoadClassifyTargets()
        {
            var data = new ClassifyTargetsData();
            Dictionary<string, object> root = ReadJsonRoot(GetFilePath(ClassifyTargetsFileName));
            if (root == null) return data;

            if (TryBool(root, "AutoNumberOnConflict", out bool autoNum))
                data.AutoNumberOnConflict = autoNum;
            if (TryBool(root, "AdvanceAfterCopy", out bool advance))
                data.AdvanceAfterCopy = advance;

            if (root.TryGetValue("Slots", out object slotsObj) && slotsObj is List<object> slots)
            {
                var seenSlots = new HashSet<int>();
                foreach (object raw in slots)
                {
                    if (raw is not Dictionary<string, object> map) continue;
                    if (!TrySafeInt64(map, "SlotNumber", out long slotLong) || slotLong < 1 || slotLong > 9)
                        continue;
                    int slotNum = (int)slotLong;
                    if (!seenSlots.Add(slotNum)) continue;

                    string name = map.TryGetValue("Name", out object n) && n is string ns ? ns.Trim() : "";
                    string dir = map.TryGetValue("TargetDirectory", out object d) && d is string ds ? ds.Trim() : "";
                    string shortcut = map.TryGetValue("Shortcut", out object s) && s is string ss ? ss.Trim() : "";
                    ClassifyActionMode mode = ClassifyActionMode.Copy;
                    if (map.TryGetValue("Mode", out object m) && m is string ms &&
                        Enum.TryParse(ms, ignoreCase: true, out ClassifyActionMode parsed))
                    {
                        mode = parsed;
                    }

                    data.Slots.Add(new ClassifyTargetSlot
                    {
                        SlotNumber = slotNum,
                        Name = name,
                        TargetDirectory = dir,
                        Mode = mode,
                        Shortcut = shortcut
                    });
                }
                data.Slots.Sort((a, b) => a.SlotNumber.CompareTo(b.SlotNumber));
            }
            return data;
        }

        internal static bool SaveClassifyTargets(ClassifyTargetsData data)
        {
            data ??= new ClassifyTargetsData();
            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"SchemaVersion\": 1,\n");
            sb.Append("  \"AutoNumberOnConflict\": ").Append(data.AutoNumberOnConflict ? "true" : "false").Append(",\n");
            sb.Append("  \"AdvanceAfterCopy\": ").Append(data.AdvanceAfterCopy ? "true" : "false").Append(",\n");
            sb.Append("  \"Slots\": [");
            if (data.Slots.Count > 0)
            {
                sb.Append('\n');
                for (int i = 0; i < data.Slots.Count; i++)
                {
                    ClassifyTargetSlot slot = data.Slots[i];
                    sb.Append("    { \"SlotNumber\": ").Append(slot.SlotNumber)
                      .Append(", \"Name\": \"").Append(JsonUtil.EscapeJson(slot.Name ?? ""))
                      .Append("\", \"TargetDirectory\": \"").Append(JsonUtil.EscapeJson(slot.TargetDirectory ?? ""))
                      .Append("\", \"Mode\": \"").Append(slot.Mode)
                      .Append("\", \"Shortcut\": \"").Append(JsonUtil.EscapeJson(slot.Shortcut ?? ""))
                      .Append("\" }");
                    sb.Append(i == data.Slots.Count - 1 ? "\n" : ",\n");
                }
                sb.Append("  ]\n");
            }
            else
            {
                sb.Append("]\n");
            }
            sb.Append("}\n");
            return WriteCompanionAtomic(ClassifyTargetsFileName, sb.ToString());
        }

        private static bool WriteCompanionAtomic(string fileName, string json)
        {
            string targetPath = GetFilePath(fileName);
            return AppSettings.RunWithDirectoryLock(Path.GetDirectoryName(targetPath), () =>
                WriteCompanionAtomicUnlocked(fileName, json));
        }

        private static bool WriteCompanionAtomicUnlocked(string fileName, string json)
        {
            string targetPath = GetFilePath(fileName);
            bool createDirectory = AppSettings.ActiveLocation == SettingsLocation.UserProfile;
            try
            {
                byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
                if (bytes.Length > MaxCompanionBytes) return false;
                SafeFileWriter.WriteAtomic(
                    targetPath,
                    stream => stream.Write(bytes, 0, bytes.Length),
                    validator: null,
                    protectedSourcePaths: null,
                    allowOverwriteExisting: true,
                    createDirectory: createDirectory);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static Dictionary<string, object> ReadJsonRoot(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return null;
                string access = ImageFiles.Access(path);
                if (!File.Exists(access)) return null;
                var info = new FileInfo(access);
                if (info.Length == 0 || info.Length > MaxCompanionBytes) return null;
                string text = File.ReadAllText(access, Encoding.UTF8);
                return JsonUtil.Parse(text) as Dictionary<string, object>;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string NormalizeStoredPath(string path)
        {
            string trimmed = path.Trim();
            try
            {
                return ImageFiles.Display(Path.GetFullPath(trimmed));
            }
            catch (Exception)
            {
                return ImageFiles.Display(trimmed);
            }
        }

        private static bool TryBool(Dictionary<string, object> map, string key, out bool value)
        {
            value = false;
            if (!map.TryGetValue(key, out object obj) || obj is not bool b) return false;
            value = b;
            return true;
        }

        private static bool TrySafeInt64(Dictionary<string, object> map, string key, out long value)
        {
            const double MaxSafeInteger = 9007199254740991d;
            value = 0;
            if (!map.TryGetValue(key, out object obj) || obj is not double d || double.IsNaN(d) || double.IsInfinity(d))
                return false;
            if (d < -MaxSafeInteger || d > MaxSafeInteger) return false;
            value = (long)Math.Round(d);
            return true;
        }
    }
}
