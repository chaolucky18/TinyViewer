using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static TinyViewer.OrganizeFiles;
using static TinyViewer.OrganizeData;
using static TinyViewer.CompanionDataStore;

namespace TinyViewer;

internal partial class OrganizerDialog : Window
{
    internal string Selected;
    internal bool Remember;
    internal List<Row> Plan;
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(117,202,255));

    internal OrganizerDialog(Window owner, string title)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        MaxHeight = SystemParameters.WorkArea.Height * .92;
        MaxWidth = SystemParameters.WorkArea.Width;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private T Add<T>(T child, Panel parent = null) where T : UIElement
    {
        (parent ?? Body).Children.Add(child);
        return child;
    }

    private TextBlock Label(string text, Panel parent = null, int width = 0)
    {
        var label = Add(new TextBlock { Text = text, Foreground = Accent, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,4) }, parent);
        if (width > 0) label.Width = width;
        return label;
    }

    private Button Command(string caption, Action run, Panel parent = null, bool primary = false)
    {
        var button = Add(new Button { Content = caption }, parent ?? Actions);
        if (primary) { button.Background = Accent; button.Foreground = Brushes.Black; }
        button.Click += (_, _) =>
        {
            Warning.Text = "";
            try { run?.Invoke(); } catch (Exception ex) { Warning.Text = ex.Message; }
        };
        return button;
    }

    private TextBox Field(Panel parent, string value, int width) =>
        Add(new TextBox { Text = value, Width = width, VerticalContentAlignment = VerticalAlignment.Center }, parent);
    private CheckBox Check(string text, bool value = false, Panel parent = null) =>
        Add(new CheckBox { Content = text, IsChecked = value }, parent);

    internal OrganizerDialog Confirm(string message, bool session = false, bool report = false)
    {
        Add(new TextBox { Text = message, TextWrapping = TextWrapping.Wrap, Width = 680, MaxHeight = 340,
            IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var skip = session ? Check("本次会话移动时免重复询问") : null;
        Command(report ? "关闭" : "取消", Close);
        if (!report) Command("确认", () => { Remember = skip?.IsChecked == true; DialogResult = true; }, primary:true);
        return this;
    }

    internal OrganizerDialog Records(bool favorite)
    {
        var data = LoadFavorites();
        Label(favorite ? "移除记录不会删除原图或已复制的文件" : "仅记录成功打开的图片，按最近打开时间排序");
        var list = Add(new ListBox { Height = 260, Width = 680 });
        void Refresh()
        {
            list.ItemsSource = favorite ? LoadFavorites().Items.Select(i => i.Path).ToArray()
                : LoadBrowseHistory().RecentItems.Select(i => i.Path).ToArray();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        Refresh();
        string Pick() => list.SelectedItem as string ?? throw new IOException("请先选择一条记录");
        var bar = Add(new WrapPanel());
        var open = Command("打开图片", () => { Selected = Pick(); DialogResult = true; }, bar, true);
        list.MouseDoubleClick += (_, _) => open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (favorite) Command("定位", () => Process.Start("explorer.exe", "/select,\"" + Pick() + "\""), bar);
        Command("移除记录", () =>
        {
            string path = Pick();
            if (favorite) Favorites(f => f.Items.RemoveAll(i => Paths.Equals(i.Path,path)));
            else History(h => h.RecentItems.RemoveAll(i => Paths.Equals(i.Path,path)));
            Refresh();
        }, bar);
        if (favorite)
        {
            Command("清理失效记录", () =>
            {
                var missing = LoadFavorites().Items.Select(i => i.Path).Where(Gone).ToList();
                if (missing.Count == 0) { Warning.Text = "没有可确认失效的记录"; return; }
                if (new OrganizerDialog(this,"确认移除以下失效记录？").Confirm(string.Join("\n", missing)).ShowDialog() == true)
                    Favorites(f => f.Items.RemoveAll(i => missing.Contains(i.Path) && Gone(i.Path)));
                Refresh();
            }, bar);
            var copy = Check("收藏时同时复制到指定收藏目录", data.CopyToFolder);
            var line = Add(new WrapPanel());
            var folder = Field(line, data.CopyFolderPath, 535);
            Command("保存复制设置", () =>
            {
                if (copy.IsChecked == true && !IsFolder(folder.Text.Trim())) throw new IOException("请填写现有目录的完整路径");
                Favorites(f => { f.CopyToFolder = copy.IsChecked == true; f.CopyFolderPath = folder.Text.Trim(); });
                Warning.Text = "复制设置已保存";
            }, line);
        }
        else Command("清空最近打开", () => { Require(ClearRecentHistory(), HistoryFileName); Refresh(); }, bar);
        Command("关闭", Close);
        return this;
    }

    internal OrganizerDialog Slots(ClassifyTargetsData data)
    {
        Width = 824;
        Label("留空整行可移除槽位。点击快捷键栏后按键，按 Backspace 清除。");
        var header = Add(new WrapPanel());
        Label("编号",header,48); Label("名称",header,140); Label("目标目录（完整路径）",header,342);
        Label("移动",header,64); Label("快捷键",header);
        var readers = new List<Func<ClassifyTargetSlot>>();
        for (int n = 1; n <= 9; n++)
        {
            int number = n;
            var s = data.Slots.Find(x => x.SlotNumber == number) ?? new ClassifyTargetSlot();
            var line = Add(new StackPanel { Orientation = Orientation.Horizontal });
            Label(n.ToString("00"), line, 48);
            var name = Field(line,s.Name,132);
            var dir = Field(line,s.TargetDirectory,334);
            var move = Check("",s.Mode == ClassifyActionMode.Move,line);
            move.Width = 46;
            var key = Field(line,s.Shortcut,144);
            key.IsReadOnly = true;
            key.PreviewKeyDown += (_,e) =>
            {
                if (e.Key is Key.Tab or Key.Escape) return;
                e.Handled = true;
                if (e.Key == Key.Back) key.Clear();
                else if (ShortcutBinding.TryCapture(e,out var binding,out string reason)) key.Text = binding.Serialize();
                else Warning.Text = reason;
            };
            readers.Add(() => new ClassifyTargetSlot { SlotNumber = number, Name = name.Text.Trim(),
                TargetDirectory = dir.Text.Trim(), Shortcut = key.Text, Mode = move.IsChecked == true ? ClassifyActionMode.Move : ClassifyActionMode.Copy });
        }
        var options = Add(new WrapPanel());
        var auto = Check("重名自动编号（关闭则询问）", data.AutoNumberOnConflict,options);
        var next = Check("复制后自动前进",data.AdvanceAfterCopy,options);
        Command("取消",Close);
        Command("保存槽位", () =>
        {
            var result = new ClassifyTargetsData { AutoNumberOnConflict = auto.IsChecked == true, AdvanceAfterCopy = next.IsChecked == true };
            foreach (var read in readers)
            {
                var s = read();
                if (s.Name + s.TargetDirectory + s.Shortcut == "") continue;
                if (s.Name == "" || !IsFolder(s.TargetDirectory))
                    throw new IOException($"槽位 {s.SlotNumber} 请填写名称和可访问的完整目录");
                result.Slots.Add(s);
            }
            string conflict = Conflict(result, AppSettings.Current.CloneShortcuts());
            if (conflict != null) throw new IOException(conflict);
            Require(SaveClassifyTargets(result),ClassifyTargetsFileName);
            DialogResult = true;
        },primary:true);
        return this;
    }

    internal OrganizerDialog RenameFiles(string path, IEnumerable<string> paths)
    {
        Label("同目录图片   ·   Ctrl 或 Shift 多选，按列表顺序编号");
        var list = Add(new ListBox { SelectionMode = SelectionMode.Extended, Height = 116, Width = 680 });
        foreach (string p in paths)
        {
            var item = new ListBoxItem { Content = Path.GetFileName(p), Tag = p };
            list.Items.Add(item);
            if (Paths.Equals(p,path)) list.SelectedItem = item;
        }
        list.Loaded += (_,_) => list.ScrollIntoView(list.SelectedItem);
        Label("模板   ·   {name} 原名    {date} 日期    {width} 宽    {height} 高    {seq} 序号");
        var line = Add(new WrapPanel());
        var template = Field(line,"{date}_{width}x{height}_{seq}",362);
        Label("起点  ",line); var start = Field(line,"1",86);
        Label("补零位数  ",line); var digits = Field(line,"3",62);
        var dates = new[] { "拍摄日期（缺失用修改时间）", "修改时间", "创建时间" };
        int mode = 0, version = 0;
        var date = Command("切换日期来源  ·  " + dates[0], null, Body);
        Label("预览   ·   原文件名   →   新文件名");
        var preview = Add(new ListBox { Height = 146, Width = 680 });
        Command("取消",Close);
        var refresh = Command("生成预览", null);
        var commit = Command("执行重命名", () => DialogResult = true, primary:true);
        void Reset()
        {
            version++;
            Plan = null;
            commit.IsEnabled = false;
            preview.Items.Clear();
            Warning.Text = "修改后请先生成预览";
        }
        Reset();
        Closed += (_,_) => version++;
        list.SelectionChanged += (_,_) => Reset();
        foreach (var field in new[] { template,start,digits }) field.TextChanged += (_,_) => Reset();
        date.Click += (_,_) => { mode = (mode+1)%3; date.Content = "切换日期来源  ·  " + dates[mode]; Reset(); };
        date.ToolTip = "点击切换日期来源";
        refresh.Click += async (_,_) =>
        {
            Reset();
            if (!int.TryParse(start.Text,out int first) || first < 0 || !int.TryParse(digits.Text,out int pad) || pad < 0 || pad > 12)
            { Warning.Text = "请输入非负起点和 0–12 位补零"; return; }
            var files = list.Items.Cast<ListBoxItem>().Where(i => i.IsSelected).Select(i => (string)i.Tag).ToList();
            int ticket = version, source = mode;
            string pattern = template.Text;
            Warning.Text = "生成预览中…";
            var rows = await Task.Run(() =>
            {
                var result = new List<Row>();
                foreach (string file in files)
                {
                    if (System.Threading.Volatile.Read(ref version) != ticket) break;
                    result.Add(Preview(file,pattern,source,(long)first+result.Count,pad));
                }
                return result;
            });
            if (version != ticket) return;
            bool valid = Validate(rows);
            foreach (var row in rows)
                preview.Items.Add(new ListBoxItem { Content = row.ToString(), Foreground = row.Error == null ? Brushes.White : Brushes.LightSalmon });
            Plan = rows;
            commit.IsEnabled = valid && rows.Any(r => !r.Skip);
            Warning.Text = valid ? $"共 {rows.Count} 项，跳过 {rows.Count(r => r.Skip)} 项" : "请选择图片并修正标记的问题";
        };
        return this;
    }
}
