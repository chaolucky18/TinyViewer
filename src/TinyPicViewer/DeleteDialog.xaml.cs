using System;
using System.Windows.Threading;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TinyPicViewer
{
    internal partial class DeleteDialog : Window
    {
        internal DeleteDialog(Window owner, string path, bool permanent = false, string error = null)
        {
            InitializeComponent();
            Owner = owner;
            Target.Text = Path.GetFileName(path);
            Target.ToolTip = path;
            Heading.Text = error != null ? "删除失败" : permanent ? "永久删除图片？" : "删除当前图片？";
            Title = "TinyViewer · " + Heading.Text;
            Message.Text = error ?? (permanent ? "此位置不支持回收站，将永久删除，是否继续？" : "此图片将移至回收站。");
            var warning = new SolidColorBrush(Color.FromRgb(255, 171, 163));
            if (error != null)
            {
                Heading.Foreground = warning;
                Cancel.Visibility = Visibility.Collapsed;
                Confirm.Content = "知道了";
                Dismiss.IsCancel = true;
            }
            else if (permanent)
            {
                Confirm.IsEnabled = false;
                Message.Foreground = Confirm.Background = warning;
                Confirm.Content = "永久删除   Enter";
            }
            Loaded += (_, _) =>
            {
                if (!Confirm.IsEnabled)
                {
                    Focus();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        Confirm.IsEnabled = true;
                        Confirm.Focus();
                    };
                    Closed += (_, _) => timer.Stop();
                    timer.Start();
                    return;
                }
                Confirm.Focus();
            };
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key is Key.Left or Key.Right)
            {
                e.Handled = true;
            }
            else if ((e.Key is Key.Enter or Key.Space) && (!Confirm.IsEnabled || e.IsRepeat))
            {
                e.Handled = true;
            }
            base.OnPreviewKeyDown(e);
        }

        private void CancelClicked(object sender, RoutedEventArgs e) => DialogResult = false;
        private void ConfirmClicked(object sender, RoutedEventArgs e)
        {
            if (Confirm.IsEnabled) DialogResult = true;
        }
    }
}
