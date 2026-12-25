using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TinyViewer.Plugins;

namespace TinyViewer
{
    public partial class MainWindow
    {
        private const string StitchIconPath = "M3 4h8v7H3ZM13 4h8v7h-8ZM3 13h8v7H3ZM13 13h8v7h-8Z";

        private void RegisterStitchActions()
        {
            RegisterHostMenuActions("host.stitch", new[]
            {
                new HostMenuAction
                {
                    Group = ContextMenuGroup.SaveAndExport,
                    ActionId = "ImageStitch",
                    Order = 260,
                    Label = "图片拼接…",
                    ToolTip = "将多张图片按横向、纵向或网格拼接为一张新图片（空窗口同样可用）",
                    IconPathData = StitchIconPath,
                    RequiresImage = false,
                    Execute = OpenStitchDialog
                }
            });
        }

        internal async void OpenStitchDialog()
        {
            if (outputJob != null)
            {
                outputJob.Activate();
                return;
            }
            if (closing || dialogOpen)
            {
                return;
            }

            string initialPath = currentImage != null && !string.IsNullOrEmpty(currentPath) ? currentPath : null;
            var dialog = new StitchDialog(initialPath) { Owner = this };

            dialogOpen = true;
            bool? accepted;
            try
            {
                accepted = ShowModal(dialog);
            }
            finally
            {
                EndDialog();
            }

            if (accepted != true || closing || dialog.ResultOptions == null)
            {
                return;
            }

            StitchInputItem[] inputList = dialog.Inputs.ToArray();
            StitchOptions options = dialog.ResultOptions;

            using var cancel = new CancellationTokenSource();
            outputJob = new OutputProgress(cancel, inputList.Length + 2)
            {
                Owner = this,
                Title = "正在拼接图片"
            };

            try
            {
                outputJob.Show();
                IProgress<int> progress = outputJob.Progress;
                StitchLayoutPlan finalPlan = await Task.Run(
                    () => StitchEngine.Execute(inputList, options, cancel.Token, progress),
                    cancel.Token);
                if (!closing && finalPlan != null)
                {
                    ShowTransientNotice($"已拼接保存 {Path.GetFileName(options.OutputPath)}（{finalPlan.OutputWidth} × {finalPlan.OutputHeight}）");
                }
            }
            catch (OperationCanceledException)
            {
                if (!closing)
                {
                    ShowTransientNotice("已取消图片拼接");
                }
            }
            catch (Exception ex)
            {
                if (!closing)
                {
                    MessageBox.Show(this, ex.Message, "图片拼接失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                outputJob.Finish();
                outputJob = null;
            }
        }
    }
}
