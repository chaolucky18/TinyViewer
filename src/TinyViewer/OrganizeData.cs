using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using static TinyViewer.CompanionDataStore;
using static TinyViewer.OrganizeFiles;

namespace TinyViewer;

internal static class OrganizeData
{
    internal static void Require(bool ok, string file)
    {
        if (!ok) throw new IOException("未能保存，请检查写入权限：" + GetFilePath(file));
    }

    internal static FavoritesStoreData Favorites(Action<FavoritesStoreData> change) =>
        AppSettings.RunWithDirectoryLock(AppSettings.GetActiveDataDirectory(), () =>
        {
            var data = LoadFavorites();
            change(data);
            var seen = new HashSet<string>(Paths);
            data.Items.RemoveAll(i => !seen.Add(i.Path));
            Require(SaveFavorites(data), FavoritesFileName);
            return data;
        });

    internal static void History(Action<BrowseHistoryData> change)
    {
        AppSettings.RunWithDirectoryLock(AppSettings.GetActiveDataDirectory(), () =>
        {
            var data = LoadBrowseHistory();
            change(data);
            var seen = new HashSet<string>(Paths);
            data.RecentItems.RemoveAll(i => !seen.Add(i.Path) || seen.Count > AppSettings.Current.RecentHistoryLimit);
            Require(SaveBrowseHistory(data), HistoryFileName);
            return true;
        });
    }

    internal static void Opened(string path)
    {
        var s = AppSettings.Current;
        if (!s.EnableRecentHistory && !s.RememberLastImage) return;
        History(h =>
        {
            if (s.RememberLastImage) h.LastOpenedImagePath = path;
            if (s.EnableRecentHistory) h.RecentItems.Insert(0, new RecentImageRecord
                { Path = path, OpenedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
        });
    }

    internal static void Remap(Dictionary<string,string> changes)
    {
        if (changes.Count == 0) return;
        string Update(string p) => changes.TryGetValue(p, out string value) ? value : p;
        try
        {
            if (LoadFavorites().Items.Any(i => changes.ContainsKey(i.Path)))
                Favorites(f => { foreach (var i in f.Items) i.Path = Update(i.Path); });
        }
        finally
        {
            var s = AppSettings.Current;
            if (s.RememberLastImage || s.EnableRecentHistory)
                History(h =>
                {
                    if (s.RememberLastImage) h.LastOpenedImagePath = Update(h.LastOpenedImagePath);
                    if (s.EnableRecentHistory) foreach (var i in h.RecentItems) i.Path = Update(i.Path);
                });
        }
    }

    internal static string Conflict(ClassifyTargetsData data, ShortcutBinding[] main)
    {
        var keys = new Dictionary<ShortcutBinding,string>();
        for (int i = 0; i < main.Length; i++)
            if (!main[i].IsEmpty) keys[main[i]] = ShortcutCatalog.Labels[i];
        foreach (var s in data.Slots)
        {
            if (string.IsNullOrWhiteSpace(s.Shortcut)) continue;
            var key = ShortcutBinding.Parse(s.Shortcut);
            string name = $"槽位 {s.SlotNumber} {s.Name}";
            if (key.IsEmpty || key.Key == System.Windows.Input.Key.Escape) return name + " 快捷键无效";
            if (keys.TryGetValue(key, out var other)) return $"{key.Format()} 冲突：{name} 与 {other}";
            keys.Add(key, name);
        }
        return null;
    }
}
