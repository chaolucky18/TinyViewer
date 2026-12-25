using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace TinyViewer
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
                if (!missing && (permanent || AppSettings.Current.ConfirmRecycleDelete) && ShowModal(new DeleteDialog(this, target, permanent)) != true) return;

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
                    FileDeletion.RecycleOnly(target, canRecycle,
                        p => FileDeletion.Recycle(p, new WindowInteropHelper(this).Handle));
                    removed = true;
                    return;
                }
                FileDeletion.Permanent(target);
                removed = true;
            }
            catch (Exception error)
            {
                removed = ImageFiles.Missing(target);
                if (!closing && (!removed || error is not (System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException)))
                    ShowModal(new DeleteDialog(this, target, error: FileDeletion.Failure(error, target)));
            }
            finally
            {
                IsEnabled = true;
                if (!closing && currentPath == target)
                {
                    if (removed) await SelectSuccessorAsync(true);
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
            var waits = new System.Collections.Generic.List<Task> { animation, cached, detailsTask, displayTask };
            foreach (var preview in previews.Values)
                if (preview.Image.Animation != null) waits.Add(preview.Image.Animation.CloseAsync());
            ClearPreviews();
            waits.Add(ImagePreview.BackgroundLane.Run(() => true, CancellationToken.None));
            await Task.WhenAll(waits);
        }

        private async Task SelectSuccessorAsync(bool deletion)
        {
            // A folder may have gained images since the original scan. Never close on a stale singleton.
            string path = currentPath;
            if (!paths.Exists(p => !OrganizeFiles.Paths.Equals(p, path) && !ImageFiles.Missing(p)))
            {
                try
                {
                    var live = await Task.Run(() => ImageFiles.Scan(path, CancellationToken.None));
                    if (closing || currentPath != path) return;
                    paths = live;
                    index = 0;
                }
                catch (Exception)
                {
                    // An inaccessible directory is not proof that the last image was removed.
                    deletion = false;
                }
            }
            ShowSuccessor(deletion);
        }

        private void ShowSuccessor(bool deletion)
        {
            var s = AppSettings.Current;
            int dir = s.AfterDeleteTarget == AfterDeleteNavigation.PreferNext ? 1 : -1;
            string old = currentPath;
            int oldIndex = paths.FindIndex(p => OrganizeFiles.Paths.Equals(p, old));
            if (oldIndex < 0) oldIndex = index;
            paths.RemoveAll(p => OrganizeFiles.Paths.Equals(p,old));
            int candidate = oldIndex + (dir < 0 ? -1 : 0);
            while (paths.Count > 0)
            {
                if (candidate < 0 || candidate >= paths.Count)
                {
                    if (!s.LoopNavigation) dir = -dir;
                    candidate = dir > 0 ? 0 : paths.Count - 1;
                }
                if (!ImageFiles.Missing(paths[candidate]))
                {
                    index = candidate;
                    Display(paths[index], direction: dir);
                    RescanCurrentDirectory();
                    return;
                }
                paths.RemoveAt(candidate);
                if (dir < 0) candidate--;
            }
            index = 0;
            Display(null);
            if (deletion && s.AfterDeleteLastImage == LastImageDeleteBehavior.CloseWindow) Close();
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
