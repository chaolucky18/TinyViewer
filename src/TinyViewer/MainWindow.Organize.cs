using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using TinyViewer.Plugins;
using static TinyViewer.OrganizeFiles;
using static TinyViewer.OrganizeData;
using static TinyViewer.CompanionDataStore;

namespace TinyViewer;

public partial class MainWindow
{
    private ClassifyTargetsData targets;
    private Transfer undoTransfer;
    private bool skipMovePrompt, organizing;
    private HostMenuAction starAction;
    private HashSet<string> favorites;

    private void RegisterOrganize()
    {
        targets = LoadClassifyTargets();
        var actions = new List<HostMenuAction>();
        HostMenuAction Add(string label, Action run, bool image = false)
        {
            var item = new HostMenuAction { Group = ContextMenuGroup.FileOrganize, ActionId = "organize" + actions.Count,
                Label = label, Order = actions.Count, RequiresImage = image, Execute = run };
            actions.Add(item);
            return item;
        }
        starAction = Add("收藏", ToggleFavorite, true);
        Add("收藏列表…", () => Records(true));
        Add("最近打开…", () => Records(false));
        Add("图片重命名…", RenameSelected, true);
        foreach (var s in targets.Slots)
        {
            string mode = s.Mode == ClassifyActionMode.Move ? "移动" : "复制";
            string directory = s.TargetDirectory.Length <= 36 ? s.TargetDirectory :
                s.TargetDirectory.Substring(0, 12) + "…" + s.TargetDirectory.Substring(s.TargetDirectory.Length - 22);
            string name = s.Name.Length <= 16 ? s.Name : s.Name.Substring(0, 15) + "…";
            var action = Add($"{s.SlotNumber}  {name} · {mode}到 {directory}", () => Classify(s), true);
            action.InputGestureText = ShortcutBinding.Parse(s.Shortcut).Format();
            action.ToolTip = $"{s.Name} · {mode}到 {s.TargetDirectory}";
        }
        Add(targets.Slots.Count == 0 ? "尚未配置 · 管理归类槽位…" : "管理归类槽位…", () =>
        {
            if (Modal(new OrganizerDialog(this,"快速归类  ·  默认复制").Slots(targets))) RegisterOrganize();
        });
        Add("撤销上次归类", UndoLast).IsEnabledPredicate = _ => undoTransfer != null;
        RefreshStar(true);
        RegisterHostMenuActions("host.organize",actions);
    }

    private bool Modal(Window window)
    {
        dialogOpen = true;
        try { return ShowModal(window) == true; }
        finally { EndDialog(); }
    }

    private void RefreshStar(bool reload = false)
    {
        if (starAction == null) return;
        if (reload) favorites = new HashSet<string>(LoadFavorites().Items.Select(i => i.Path), Paths);
        bool marked = currentPath != null && favorites.Contains(currentPath);
        StarButton.IsEnabled = currentImage != null;
        StarButton.Content = marked ? "★" : "☆";
        StarButton.ToolTip = starAction.Label = marked ? "取消收藏" : "收藏";
    }

    private void Records(bool favorite)
    {
        var dialog = new OrganizerDialog(this,favorite ? "收藏列表" : "最近打开").Records(favorite);
        if (Modal(dialog)) OpenImage(dialog.Selected);
        RefreshStar(true);
    }

    private void StarClicked(object sender, RoutedEventArgs e) => ToggleFavorite();
    private async void ToggleFavorite()
    {
        if (currentImage == null || dialogOpen) return;
        string p = currentPath;
        if (p.StartsWith(@"\", StringComparison.Ordinal) && !favorites.Contains(p))
        {
            ShowTransientNotice("仅支持收藏本地路径");
            return;
        }
        bool add = !favorites.Contains(p);
        try
        {
            p = ImageFiles.Display(Path.GetFullPath(ImageFiles.Access(p)));
            var data = Favorites(f =>
            {
                f.Items.RemoveAll(i => Paths.Equals(i.Path,p));
                if (add) f.Items.Insert(0,new FavoriteRecord { Path = p, AddedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            });
            RefreshStar(true);
            ShowTransientNotice(add ? "已收藏" : "已取消收藏，文件未删除");
            if (add && data.CopyToFolder)
            {
                await Organize(async () =>
                {
                    if (!IsFolder(data.CopyFolderPath)) throw new IOException("收藏目录不可用：" + data.CopyFolderPath);
                    string dest = SafeFileWriter.GenerateUniquePath(Path.Combine(data.CopyFolderPath,Path.GetFileName(p)));
                    await Task.Run(() => Send(p,dest,false));
                    ShowTransientNotice("已收藏并复制到 " + dest);
                }, "已收藏，复制失败");
            }
        }
        catch (Exception e) { ShowTransientNotice(e.Message); }
    }

    private bool MatchSlot(Key key, ModifierKeys mods, bool repeat)
    {
        var slot = targets.Slots.Find(s => !string.IsNullOrEmpty(s.Shortcut) && ShortcutBinding.Parse(s.Shortcut) == new ShortcutBinding(key,mods));
        if (slot == null) return false;
        if (!repeat) Classify(slot);
        return true;
    }

    private async Task Organize(Func<Task> work, string title = "文件整理提示")
    {
        if (dialogOpen || organizing || outputJob != null || copying) { ShowTransientNotice("请等待当前操作完成"); return; }
        dialogOpen = organizing = true;
        pendingSteps = 0;
        IsEnabled = false;
        try { await work(); }
        catch (Exception e)
        {
            IsEnabled = true;
            ShowModal(new OrganizerDialog(this,title).Confirm(e.Message, report:true));
        }
        finally
        {
            IsEnabled = true;
            organizing = false;
            RefreshStar(true);
            EndDialog();
        }
    }

    private async Task Released(Func<Task> run)
    {
        string path = currentPath;
        await scanTask;
        if (path != currentPath) throw new IOException("图片已切换，请重试");
        if (path != null) await ReleaseForDeletionAsync(path);
        try { await run(); }
        finally
        {
            if (path != null && path == currentPath && deferredPath == null) RestoreAfterFailure();
        }
    }

    private async void Classify(ClassifyTargetSlot s)
    {
        if (currentImage == null || dialogOpen) { ShowTransientNotice("请先打开图片"); return; }
        string path = currentPath;
        try
        {
            string conflict = Conflict(targets,AppSettings.Current.CloneShortcuts());
            if (conflict != null) throw new IOException(conflict);
            if (!IsFolder(s.TargetDirectory))
                throw new IOException("槽位未配置或目录不可用：" + s.TargetDirectory);
            string dest = Path.Combine(s.TargetDirectory,Path.GetFileName(path));
            bool move = s.Mode == ClassifyActionMode.Move;
            if (move && Paths.Equals(path,dest)) throw new IOException("目标目录与原目录相同");
            string sourceIdentity = Stamp(path);
            if (Occupied(dest))
            {
                dest = SafeFileWriter.GenerateUniquePath(dest);
                if (!targets.AutoNumberOnConflict && !Modal(new OrganizerDialog(this,"已有同名文件，改用以下名称？").Confirm(dest))) return;
            }
            if (move && !skipMovePrompt)
            {
                var prompt = new OrganizerDialog(this,"确认移动图片？").Confirm(path + "\n→ " + dest,true);
                if (!Modal(prompt)) return;
                skipMovePrompt = prompt.Remember;
            }
            if (currentPath != path) return;
            bool advance = false;
            await Organize(async () =>
            {
                await scanTask;
                if (move)
                    await Released(async () =>
                    {
                        undoTransfer = await Task.Run(() => Send(path,dest,true,sourceIdentity));
                        await SelectSuccessorAsync(false);
                        Remap(new Dictionary<string,string>(Paths) { [path] = dest });
                    });
                else
                {
                    undoTransfer = await Task.Run(() => Send(path,dest,false,sourceIdentity));
                    advance = targets.AdvanceAfterCopy;
                }
                ShowTransientNotice("归类完成：" + dest);
            });
            if (advance && currentPath == path) Navigate(1);
        }
        catch (Exception e) { ShowTransientNotice(e.Message); }
    }

    private async void UndoLast()
    {
        var item = undoTransfer;
        if (item == null || !Modal(new OrganizerDialog(this,item.Move ? "确认移回原路径？" : "确认删除本次生成的副本？")
            .Confirm(item.Target + (item.Move ? "\n→ " + item.Source : "")))) return;
        await Organize(() => Released(async () =>
        {
            await Task.Run(item.Undo);
            undoTransfer = null;
            if (Paths.Equals(currentPath,item.Target)) deferredPath = item.Source;
            else RescanCurrentDirectory();
            if (item.Move) Remap(new Dictionary<string,string>(Paths) { [item.Target] = item.Source });
            ShowTransientNotice("归类已撤销");
        }));
    }

    private async void RenameSelected()
    {
        string path = currentPath;
        await scanTask;
        if (currentImage == null || path != currentPath || dialogOpen) return;
        var dialog = new OrganizerDialog(this,"图片重命名").RenameFiles(path,paths);
        if (!Modal(dialog) || path != currentPath) return;
        await Organize(() => Released(async () =>
        {
            var rows = dialog.Plan;
            string report = await Task.Run(() => Rename(rows));
            var changed = rows.Where(r => r.Source != r.Current).ToDictionary(r => r.Source,r => r.Current,Paths);
            if (changed.TryGetValue(path,out string next)) deferredPath = next;
            else RescanCurrentDirectory();
            try { Remap(changed); }
            catch (Exception e) { report += "\n" + e.Message; }
            if (report != null) throw new IOException(report);
            ShowTransientNotice($"已重命名 {changed.Count} 项，跳过 {rows.Count - changed.Count} 项");
        }));
    }
}
