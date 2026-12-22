using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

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
            ProgressSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(
                (_, _) => ScrubbingChanged?.Invoke(true)), true);
            ProgressSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(
                (_, _) => ScrubbingChanged?.Invoke(false)), true);
            ProgressSlider.ValueChanged += (_, e) =>
            {
                if (!updating) SeekRequested?.Invoke((int)Math.Round(e.NewValue));
            };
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
            PlaybackIcon.Data = playing ? PauseIcon : PlayIcon;
            PlayPauseButton.ToolTip = hint;
        }

        internal void Resize(double width)
        {
            compact = width < 520;
            Capsule.Width = Math.Max(320, Math.Min(620, width - 32));
            ProgressSlider.MinWidth = compact ? 48 : 96;
        }

        internal void ShowFrame(AnimatedImage animation, int index, bool completed)
        {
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
