using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace TinyPicViewer
{
    public partial class MainWindow
    {
        private async void DeleteClicked(object sender, RoutedEventArgs e)
        {
            if (currentPath == null || dialogOpen) return;
            await DeleteCurrentAsync(FileDeletion.CanRecycle);
        }

        private async Task DeleteCurrentAsync(Func<string, bool> canRecycle)
        {
            string target = currentPath;
            dialogOpen = true;
            pendingSteps = 0;
            bool released = false;
            bool removed = false;
            try
            {
                bool missing = ImageFiles.Missing(target);
                bool permanent = !missing && !canRecycle(target);
                if (!missing && new DeleteDialog(this, target, permanent).ShowDialog() != true) return;

                IsEnabled = false;
                released = true;
                await ReleaseForDeletionAsync(target);
                await scanTask;
                if (closing || currentPath != target) return;

                if (missing || ImageFiles.Missing(target))
                {
                    removed = true;
                    return;
                }
                if (!permanent)
                {
                    // Quota and policy may have changed while the confirmation was open.
                    if (canRecycle(target) && FileDeletion.Recycle(target, new WindowInteropHelper(this).Handle))
                    {
                        removed = true;
                        return;
                    }
                    if (ImageFiles.Missing(target))
                    {
                        removed = true;
                        return;
                    }
                    if (new DeleteDialog(this, target, permanent: true).ShowDialog() != true) return;
                }
                FileDeletion.Permanent(target);
                removed = true;
            }
            catch (Exception error)
            {
                removed = ImageFiles.Missing(target);
                if (!closing && (!removed || error is not (System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException)))
                    new DeleteDialog(this, target, error: FileDeletion.Failure(error, target)).ShowDialog();
            }
            finally
            {
                IsEnabled = true;
                if (!closing && currentPath == target)
                {
                    if (removed) ShowSuccessor();
                    else if (released) RestoreAfterFailure();
                }
                EndDialog();
            }
        }

        private async Task ReleaseForDeletionAsync(string target)
        {
            StopAnimation();
            Cancel(ref detailsRequest);
            Cancel(ref imageRequest);
            Cancel(ref prefetchRequest);
            Task animation = currentImage?.Animation?.CloseAsync() ?? Task.CompletedTask;
            Task cached = Task.CompletedTask;
            if (previews.TryGetValue(target, out var duplicate))
            {
                previews.Remove(target);
                cached = duplicate.Image.Animation?.CloseAsync() ?? Task.CompletedTask;
            }
            // Waiting for an in-flight WIC read must not block the dispatcher.
            await Task.WhenAll(animation, cached, detailsTask, displayTask);
        }

        private void ShowSuccessor()
        {
            paths.RemoveAt(index);
            while (paths.Count > 0)
            {
                if (index >= paths.Count) index = 0;
                if (!ImageFiles.Missing(paths[index]))
                {
                    Display(paths[index], direction: +1);
                    return;
                }
                paths.RemoveAt(index);
            }
            index = 0;
            Display(null);
        }

        private void RestoreAfterFailure()
        {
            if (!displayFinished)
            {
                Display(currentPath);
                return;
            }
            imageRequest = new CancellationTokenSource();
            upgradeState = UpgradeState.Ready;
            displayTask = RestoreViewAsync(imageRequest.Token);
        }

        private async Task RestoreViewAsync(CancellationToken token)
        {
            // Keep the rendered frame, zoom and pan until a replacement decoder is ready.
            if (currentImage?.IsAnimated == true)
            {
                try
                {
                    var pending = ImagePreview.Load(currentPath, Canvas.PreviewSize, token);
                    ImagePreview preview;
                    using (ImagePreview.ReleaseIfAbandoned(pending, token))
                    {
                        preview = await pending;
                    }
                    if (token.IsCancellationRequested)
                    {
                        preview.Image.Dispose();
                        return;
                    }
                    ApplyLoadedImage(preview, reset: false);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception)
                {
                    if (token.IsCancellationRequested) return;
                    ShowNotice("无法重新读取动图，已保留当前帧");
                }
            }
            detailsTask = ReadDetails();
            OnViewChanged();
            StartPrefetch();
        }
    }
}
