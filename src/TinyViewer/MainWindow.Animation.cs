using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace TinyViewer
{
    internal enum AnimationPlaybackState { Stopped, Playing, Paused, Completed }

    public partial class MainWindow
    {
        internal const int MinScheduledDelayMs = 15;
        private readonly DispatcherTimer animationTimer = new(DispatcherPriority.Render);
        private readonly DispatcherTimer autoHideTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly DispatcherTimer scrubThrottleTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
        private readonly Stopwatch animationClock = new();
        private AnimationPlaybackState playbackState;
        private CancellationTokenSource animationLifetimeCts;
        private CancellationTokenSource frameFetchCts;
        private int animationFrame, requestedFrame, animationPlaysCompleted;
        private int? pendingTargetFrame;
        private bool pendingAutomatic;
        private bool framePumpRunning, windowMinimized, isScrubbing, fadingOut;
        private double playbackSpeed = 1;
        private long frameDue;

        private bool Playing => playbackState == AnimationPlaybackState.Playing;
        private bool Completed => playbackState == AnimationPlaybackState.Completed;
        private bool BarPinned => !Playing || AnimationBar.IsMouseOver || isScrubbing || AnimationBar.SpeedMenu.IsOpen;

        partial void OnAnimationFramePresented(int frameIndex, bool isPlaying);

        private void InitializeAnimation()
        {
            animationTimer.Tick += OnAnimationTick;
            autoHideTimer.Tick += FadeOut;
            scrubThrottleTimer.Tick += (_, _) => FlushScrub();
            StateChanged += (_, _) =>
            {
                windowMinimized = WindowState == WindowState.Minimized;
                ScheduleFrame();
            };
            Viewport.SizeChanged += (_, _) =>
            {
                AnimationBar.Resize(Viewport.ActualWidth);
                UpdateAnimationBarReadout();
            };
            Viewport.PreviewMouseMove += (_, _) => ShowAnimationBar();
            AnimationBar.MouseEnter += (_, _) => ShowAnimationBar();
            AnimationBar.MouseLeave += (_, _) => ShowAnimationBar();
            AnimationBar.SpeedMenu.Opened += (_, _) => ShowAnimationBar();
            AnimationBar.SpeedMenu.Closed += (_, _) => ShowAnimationBar();
            AnimationBar.SpeedSelected += SetPlaybackSpeed;
            AnimationBar.PlayPauseButton.Click += AnimationClicked;
            AnimationBar.PrevFrameButton.Click += (_, _) => StepFrame(-1);
            AnimationBar.NextFrameButton.Click += (_, _) => StepFrame(1);
            AnimationBar.SeekRequested += Seek;
            AnimationBar.ScrubbingChanged += SetScrubbing;
        }

        private void StartAnimation(AnimatedImage animation)
        {
            StopAnimation();
            animationLifetimeCts = new CancellationTokenSource();
            animation.StartFilling();
            animationFrame = requestedFrame = animationPlaysCompleted = 0;
            playbackSpeed = 1;
            windowMinimized = WindowState == WindowState.Minimized;
            AnimationBar.Resize(Viewport.ActualWidth);
            AnimationBar.ShowSpeed(playbackSpeed);
            Motion.FadeTo(AnimationBar, 0, 0);
            Motion.AnimateTranslate(AnimationBar.BarOffset, 8, 0);
            fadingOut = true;
            AnimationBar.Visibility = AnimationMenu.Visibility = Visibility.Visible;
            frameDue = Delay(animation, 0);
            SetPlaybackState(AnimationPlaybackState.Playing);
        }

        private void StopAnimation()
        {
            playbackState = AnimationPlaybackState.Stopped;
            animationTimer.Stop();
            animationClock.Reset();
            playbackSpeed = 1;
            autoHideTimer.Stop();
            scrubThrottleTimer.Stop();
            isScrubbing = false;
            pendingTargetFrame = null;
            Cancel(ref animationLifetimeCts);
            AnimationBar.SpeedMenu.IsOpen = false;
            AnimationBar.Visibility = AnimationMenu.Visibility = Visibility.Collapsed;
            AnimationBar.ResetTimeline();
            Motion.FadeTo(AnimationBar, 1, 0);
            Motion.AnimateTranslate(AnimationBar.BarOffset, 0, 0);
            AnimationBar.IsHitTestVisible = true;
            fadingOut = false;
        }

        private void UpdateAnimationHints()
        {
            string key = AppSettings.Current.GetShortcut(ShortcutAction.ToggleAnimationPlayback).Format();
            string caption = Playing ? "暂停动图" : Completed ? "重新播放" : "继续播放";
            AnimationMenu.Header = caption;
            AnimationMenu.InputGestureText = key;
            AnimationBar.ShowPlayback(Playing, string.IsNullOrEmpty(key) ? caption : $"{caption} ({key})");
            AnimationMenu.Tag = AnimationBar.PlaybackIcon.Data;
        }

        private void SetPlaybackState(AnimationPlaybackState state)
        {
            playbackState = state;
            UpdateAnimationHints();
            UpdateAnimationBarReadout();
            ShowAnimationBar();
            ScheduleFrame();
            OnAnimationFramePresented(animationFrame, Playing);
        }

        private void AnimationClicked(object sender, RoutedEventArgs e) => ToggleAnimationPlayback();

        private void ToggleAnimationPlayback()
        {
            if (animationLifetimeCts == null || isScrubbing) return;
            if (Playing)
            {
                // Freeze the visible frame even if a timer tick is still decoding.
                if (requestedFrame == animationFrame)
                {
                    frameFetchCts?.Cancel();
                    pendingTargetFrame = null;
                }
                SetPlaybackState(AnimationPlaybackState.Paused);
            }
            else if (Completed)
            {
                animationPlaysCompleted = 0;
                requestedFrame = 0;
                SetPlaybackState(AnimationPlaybackState.Playing);
                RequestSeek(0);
            }
            else
            {
                SetPlaybackState(AnimationPlaybackState.Playing);
            }
        }

        private void StepFrame(int delta)
        {
            if (animationLifetimeCts == null || isScrubbing) return;
            int count = currentImage.Animation.FrameCount;
            Seek((requestedFrame + delta + count) % count);
        }

        private void SetScrubbing(bool active)
        {
            if (animationLifetimeCts == null) return;
            isScrubbing = active;
            if (active)
            {
                Seek(requestedFrame);
            }
            else
            {
                if (scrubThrottleTimer.IsEnabled) FlushScrub();
                ShowAnimationBar();
                ScheduleFrame();
            }
        }

        private void Seek(int target)
        {
            if (animationLifetimeCts == null) return;
            if (Completed) animationPlaysCompleted = 0;
            requestedFrame = target;
            if (playbackState != AnimationPlaybackState.Paused)
                SetPlaybackState(AnimationPlaybackState.Paused);
            else
                UpdateAnimationBarReadout();

            if (isScrubbing && !currentImage.Animation.IsCached)
            {
                scrubThrottleTimer.Stop();
                scrubThrottleTimer.Start();
            }
            else
            {
                RequestSeek(target);
            }
        }

        private void FlushScrub()
        {
            scrubThrottleTimer.Stop();
            RequestSeek(requestedFrame);
        }

        private void UpdateAnimationBarReadout()
        {
            if (animationLifetimeCts != null)
                AnimationBar.ShowFrame(currentImage.Animation, requestedFrame, Completed);
        }

        private int Delay(AnimatedImage animation, int index) =>
            Math.Max(MinScheduledDelayMs, (int)Math.Round(animation.GetDelayMs(index) / playbackSpeed));

        private void SetPlaybackSpeed(double speed)
        {
            if (animationLifetimeCts == null || Array.IndexOf(AnimationControlBar.SpeedPresets, speed) < 0) return;
            long now = animationClock.ElapsedMilliseconds;
            int oldDelay = Delay(currentImage.Animation, animationFrame);
            double remaining = Math.Max(0, Math.Min(1, (frameDue - now) / (double)oldDelay));
            playbackSpeed = speed;
            frameDue = now + (long)Math.Round(remaining * Delay(currentImage.Animation, animationFrame));
            AnimationBar.ShowSpeed(speed);
            AnimationBar.FlashSpeed();
            ScheduleFrame();
        }

        private void ScheduleFrame()
        {
            animationTimer.Stop();
            if (!Playing || windowMinimized || isScrubbing)
            {
                animationClock.Stop();
                return;
            }
            animationClock.Start();
            if (framePumpRunning) return;
            animationTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(MinScheduledDelayMs,
                frameDue - animationClock.ElapsedMilliseconds));
            animationTimer.Start();
        }

        private void OnAnimationTick(object sender, EventArgs e)
        {
            animationTimer.Stop();
            if (!Playing || windowMinimized || isScrubbing || framePumpRunning) return;
            AnimatedImage animation = currentImage.Animation;
            int next = (animationFrame + 1) % animation.FrameCount;
            if (next == 0 && animation.LoopCount > 0 && animationPlaysCompleted + 1 >= animation.LoopCount)
            {
                animationPlaysCompleted++;
                SetPlaybackState(AnimationPlaybackState.Completed);
                return;
            }
            RequestSeek(next, automatic: true);
        }

        private void RequestSeek(int target, bool automatic = false)
        {
            pendingTargetFrame = target;
            pendingAutomatic = automatic;
            frameFetchCts?.Cancel();
            if (!framePumpRunning) _ = PumpFrameRequestsAsync();
        }

        // One UI-thread consumer across image switches. Never release the pump on cancellation
        // until GetFrameAsync has actually returned its lease.
        private async Task PumpFrameRequestsAsync()
        {
            framePumpRunning = true;
            try
            {
                while (pendingTargetFrame is int target && animationLifetimeCts != null && !closing)
                {
                    bool automatic = pendingAutomatic;
                    pendingTargetFrame = null;
                    AnimatedImage animation = currentImage.Animation;
                    using var fetch = CancellationTokenSource.CreateLinkedTokenSource(animationLifetimeCts.Token);
                    frameFetchCts = fetch;
                    try
                    {
                        var bitmap = await animation.GetFrameAsync(target, fetch.Token);
                        if (fetch.IsCancellationRequested || currentImage?.Animation != animation || closing ||
                            bitmap == null || (isScrubbing && target != requestedFrame)) continue;

                        if (automatic && target == 0) animationPlaysCompleted++;
                        animationFrame = requestedFrame = target;
                        Canvas.UpdateFrame(bitmap);
                        UpdateAnimationBarReadout();
                        long now = animationClock.ElapsedMilliseconds;
                        // Preserve accumulated deadlines with bounded catch-up on slow decoders.
                        frameDue = (automatic ? Math.Max(frameDue, now - 50) : now) + Delay(animation, target);
                        OnAnimationFramePresented(target, Playing);
                    }
                    catch (OperationCanceledException) when (fetch.IsCancellationRequested) { }
                    catch (Exception exception)
                    {
                        if (fetch.IsCancellationRequested) continue;
                        Trace.TraceWarning("Animation playback failed: {0}.", exception.GetType().Name);
                        StopAnimation();
                        animation.Dispose();
                        ShowNotice("无法继续播放：动图损坏或可用内存不足");
                    }
                    finally
                    {
                        frameFetchCts = null;
                    }
                }
            }
            finally
            {
                framePumpRunning = false;
                ScheduleFrame();
            }
        }

        private void ShowAnimationBar()
        {
            if (animationLifetimeCts == null) return;
            autoHideTimer.Stop();
            AnimationBar.IsHitTestVisible = true;
            if (fadingOut)
            {
                fadingOut = false;
                if (AnimationBar.Opacity == 0) Motion.AnimateTranslate(AnimationBar.BarOffset, 8, 0);
                Motion.AnimateTranslate(AnimationBar.BarOffset, 0, 150);
                Motion.FadeTo(AnimationBar, 1, 150);
            }
            if (!BarPinned) autoHideTimer.Start();
        }

        private void FadeOut(object sender, EventArgs e)
        {
            autoHideTimer.Stop();
            if (BarPinned) return;
            fadingOut = true;
            Motion.AnimateTranslate(AnimationBar.BarOffset, 6, 220);
            Motion.FadeTo(AnimationBar, 0, 220, () =>
            {
                if (fadingOut && !BarPinned) AnimationBar.IsHitTestVisible = false;
            });
        }
    }
}
