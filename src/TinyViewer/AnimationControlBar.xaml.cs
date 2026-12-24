using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace TinyViewer
{
    public partial class AnimationControlBar : UserControl
    {
        internal static readonly double[] SpeedPresets = [0.25, 0.5, 1.0, 2.0, 4.0];
        private static readonly Geometry PauseIcon = Geometry.Parse("M0,0 H5 V14 H0 Z M9,0 H14 V14 H9 Z");
        private static readonly Geometry PlayIcon = Geometry.Parse("M0,0 L12,7 0,14 Z");
        private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(117, 202, 255));
        private bool updating;
        private bool compact;
        private bool dragging;
        private AnimatedImage timeline;
        private readonly ToolTip preview = new();

        internal event Action<double> SpeedSelected;
        internal event Action<int> SeekRequested;
        internal event Action<bool> ScrubbingChanged;
        internal ContextMenu SpeedMenu => SpeedButton.ContextMenu;

        public AnimationControlBar()
        {
            InitializeComponent();
            foreach (double speed in SpeedPresets)
            {
                var item = new MenuItem { Header = speed.ToString(CultureInfo.InvariantCulture) + "x", Tag = speed };
                item.Click += (_, _) => SpeedSelected?.Invoke(speed);
                SpeedMenu.Items.Add(item);
            }
            ProgressSlider.ToolTip = preview;
            ProgressSlider.MouseEnter += (_, _) => UpdateTrack();
            ProgressSlider.MouseLeave += (_, _) => UpdateTrack();
            ProgressSlider.PreviewMouseMove += (_, e) => PreviewFrame(e.GetPosition(ProgressSlider));
            ProgressSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(
                (_, _) => SetDragging(true)), true);
            ProgressSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(
                (_, _) => SetDragging(false)), true);
            ProgressSlider.ValueChanged += (_, e) =>
            {
                if (!updating) SeekRequested?.Invoke((int)Math.Round(e.NewValue));
            };
        }

        internal void ResetTimeline()
        {
            timeline = null;
            preview.IsOpen = false;
            dragging = false;
            UpdateTrack();
        }

        private void SetDragging(bool active)
        {
            dragging = active;
            UpdateTrack();
            ScrubbingChanged?.Invoke(active);
        }

        private Track TrackElement => ProgressSlider.Template?.FindName("PART_Track", ProgressSlider) as Track;

        private void PreviewFrame(Point position)
        {
            if (timeline == null || TrackElement is not Track track || track.ActualWidth <= 12) return;
            double value = track.ValueFromPoint(ProgressSlider.TranslatePoint(position, track));
            if (double.IsNaN(value)) return;
            int index = (int)Math.Round(Math.Max(0, Math.Min(timeline.FrameCount - 1, value)));
            preview.Content = $"第 {index + 1}/{timeline.FrameCount} 帧 · {timeline.GetFrameStartMs(index) / 1000d:0.0}s";
        }

        private void UpdateTrack()
        {
            if (TrackElement is not Track track) return;
            bool hot = dragging || ProgressSlider.IsMouseOver;
            ScaleTransform Scale(UIElement part)
            {
                if (part.RenderTransform is ScaleTransform existing && !existing.IsFrozen) return existing;
                part.RenderTransformOrigin = new Point(.5, .5);
                var transform = new ScaleTransform();
                part.RenderTransform = transform;
                return transform;
            }

            double height = hot ? 5d / 3 : 1;
            Motion.AnimateDouble(Scale(track.DecreaseRepeatButton), ScaleTransform.ScaleYProperty, height, Motion.Micro);
            Motion.AnimateDouble(Scale(track.IncreaseRepeatButton), ScaleTransform.ScaleYProperty, height, Motion.Micro);
            var thumb = track.Thumb;
            Motion.AnimateDouble(Scale(thumb), ScaleTransform.ScaleXProperty, hot ? 1.25 : 1, Motion.Micro);
            Motion.AnimateDouble(Scale(thumb), ScaleTransform.ScaleYProperty, hot ? 1.25 : 1, Motion.Micro);
            if (thumb.Effect.IsFrozen) thumb.Effect = thumb.Effect.Clone();
            Motion.AnimateDouble(thumb.Effect, DropShadowEffect.OpacityProperty, hot ? .8 : 0, Motion.Micro);
        }

        internal void FlashSpeed()
        {
            Motion.FadeTo(SpeedFlash, 1, 0);
            Motion.FadeTo(SpeedFlash, 0, 210);
        }

        private void OpenSpeedMenu(object sender, RoutedEventArgs e)
        {
            SpeedMenu.PlacementTarget = SpeedButton;
            SpeedMenu.IsOpen = true;
        }

        internal void ShowSpeed(double speed)
        {
            foreach (MenuItem item in SpeedMenu.Items)
            {
                bool selected = (double)item.Tag == speed;
                item.Foreground = selected ? Accent : Foreground;
                if (selected) SpeedButton.Content = item.Header;
            }
        }

        internal void ShowPlayback(bool playing, string hint)
        {
            Geometry next = playing ? PauseIcon : PlayIcon;
            if (PlaybackIcon.Data != next && Motion.IsEnabled)
            {
                var pop = new DoubleAnimation(.78, 1, TimeSpan.FromMilliseconds(100))
                {
                    EasingFunction = new BackEase { Amplitude = 1.5, EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                IconScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                IconScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
            PlaybackIcon.Data = next;
            PlayPauseButton.ToolTip = hint;
        }

        internal void Resize(double width)
        {
            compact = width < 520;
            bool stacked = width < 360;
            double inset = stacked ? 1 : 9;
            Margin = new Thickness(inset, 0, inset, stacked ? 1 : 11);
            Capsule.Width = Math.Max(162, Math.Min(606, width - 2 * (inset + 7)));
            Capsule.Height = stacked ? 70 : 44;
            Capsule.Padding = stacked ? new Thickness(8, 0, 8, 0) : new Thickness(10, 0, 12, 0);
            Grid.SetRow(TimelinePanel, stacked ? 1 : 0);
            Grid.SetColumn(TimelinePanel, stacked ? 0 : 3);
            Grid.SetColumnSpan(TimelinePanel, stacked ? 5 : 1);
            ProgressSlider.MinWidth = compact ? 48 : 96;
            ProgressSlider.Margin = stacked ? new Thickness(3, 0, 8, 0) : new Thickness(10, 0, 10, 0);
            ReadoutText.Margin = new Thickness(0, 0, stacked ? 3 : 10, 0);
        }

        internal void ShowFrame(AnimatedImage animation, int index, bool completed)
        {
            timeline = animation;
            updating = true;
            try
            {
                ProgressSlider.Maximum = animation.FrameCount - 1;
                ProgressSlider.Value = index;
            }
            finally
            {
                updating = false;
            }

            int total = animation.TotalDurationMs;
            int current = completed ? total : animation.GetFrameStartMs(index);
            string frames = FormattableString.Invariant($"{index + 1}/{animation.FrameCount}");
            ReadoutText.Text = compact ? frames : frames + " · " + Time(current) + "/" + Time(total);

            string Time(int ms)
            {
                if (total < 60000) return FormattableString.Invariant($"{ms / 1000d:0.0}s");
                long tenths = (ms + 50L) / 100;
                return FormattableString.Invariant($"{tenths / 600}:{tenths % 600 / 10d:00.0}");
            }
        }
    }
}
