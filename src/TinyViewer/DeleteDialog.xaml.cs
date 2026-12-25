using System;
using System.Windows.Threading;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TinyViewer
{
    internal partial class DeleteDialog : Window
    {
        internal DeleteDialog(Window owner, string path, bool permanent = false, string error = null)
        {
            InitializeComponent();
            Loaded += (_, _) => Motion.AnimateScale((UIElement)Content);
            Owner = owner;
            Target.Text = Path.GetFileName(path);
            Target.ToolTip = path;
            Heading.Text = error != null ? "删除失败" : permanent ? "永久删除图片？" : "删除当前图片？";
            Title = "TinyViewer · " + Heading.Text;
            Message.Text = error ?? (permanent ? "此位置不支持回收站，将永久删除，是否继续？" : "此图片将移至回收站。");
            var warning = (Brush)FindResource("DangerBrush");
            if (permanent || error != null)
            {
                HeadingIcon.Stroke = warning;
                HeadingIcon.Data = Geometry.Parse("M11,2 L21,20 H1 Z M11,8 V13 M11,16 V17");
            }
            if (error != null)
            {
                Message.Text = "未能完成删除，请检查文件状态。";
                FailureDetails.Visibility = Visibility.Visible;
                FailureDetails.IsExpanded = AppSettings.Current.ExpandDeleteFailureDetails;
                Reason.Text = error + "\n" + path;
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
                    UnlockLine.Visibility = Visibility.Visible;
                    Motion.AnimateDouble(UnlockScale, ScaleTransform.ScaleXProperty, 1, 400, linear: true);
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        UnlockLine.Visibility = Visibility.Collapsed;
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

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            WindowChromeHelper.ApplyFramelessRoundCorner(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        }
    }
}
