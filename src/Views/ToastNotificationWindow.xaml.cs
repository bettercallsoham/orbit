using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Orbit.Models;
using Orbit.Controls;

namespace Orbit.Views
{
    public partial class ToastNotificationWindow : Window
    {
        private string? _targetPath;
        private DispatcherTimer? _autoCloseTimer;
        private bool _dismissing;
        private bool _closed;

        /// <summary>True once dismissed; a closed window can't be shown again.</summary>
        public bool IsClosed => _closed || _dismissing;

        public ToastNotificationWindow()
        {
            InitializeComponent();
            Closed += (_, _) => { _autoCloseTimer?.Stop(); SetSweep(false); _closed = true; };
        }

        private void SetStatus(string glyph, string brushKey, string backgroundKey)
        {
            StatusIcon.Text = glyph;
            StatusIcon.Foreground = (System.Windows.Media.Brush)FindResource(brushKey);
            StatusBg.Background = (System.Windows.Media.Brush)FindResource(backgroundKey);
        }

        /// <summary>Shows a "working" toast that stays up until <see cref="ShowJob"/> replaces it with the result.</summary>
        public void ShowProgress(string title, string sourcePath)
        {
            SetStatus("\uE895", "ModeToolsBrush", "AccentSubtleBrush");
            TitleText.Text = title;
            SubtitleText.Text = Path.GetFileName(sourcePath);
            MetricsText.Text = "Working…";
            OpenFileBtn.Visibility = Visibility.Collapsed;
            ProgressTrack.Visibility = Visibility.Visible;
            ProgressScale.ScaleX = 0;
            SetSweep(!RadialWheelCanvas.ReduceMotion);
            PlaceAndShow();
        }

        private void SetSweep(bool on)
        {
            ProgressSweep.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            SweepShift.BeginAnimation(TranslateTransform.XProperty, on
                ? new DoubleAnimation(-1, 1, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }

        /// <summary>0–1. Safe to call from any thread.</summary>
        public void ReportProgress(double fraction)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsVisible) return;
                if (ProgressSweep.Visibility == Visibility.Visible) SetSweep(false);
                ProgressScale.ScaleX = Math.Clamp(fraction, 0, 1);
                MetricsText.Text = $"{fraction * 100:0}%";
            });
        }

        private void PlaceAndShow()
        {
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - Width - 16;
            Top = workArea.Bottom - Height - 16;
            if (!IsVisible)
            {
                bool animate = !RadialWheelCanvas.ReduceMotion && !SystemParameters.HighContrast;
                if (animate) { ToastCard.Opacity = 0; ToastOffset.Y = 8; }
                Show();
                if (animate)
                {
                    ToastCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
                    ToastOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
                    ToastCard.Opacity = 1;
                    ToastOffset.Y = 0;
                }
            }
        }

        public void ShowJob(ConversionJob job)
        {
            _autoCloseTimer?.Stop();
            _targetPath = job.TargetPath;
            SetSweep(false);
            ProgressTrack.Visibility = Visibility.Collapsed;

            if (job.IsSuccess)
            {
                SetStatus("\uE73E", "SuccessBrush", "SuccessSubtleBrush");
                TitleText.Text = job.Option.Mode switch
                {
                    WheelMode.Convert => $"Converted to {job.Option.Title}",
                    WheelMode.Tools => $"{job.Option.Title} finished",
                    _ => job.Option.Title
                };
                SubtitleText.Text = job.Option.Mode == WheelMode.Actions || job.ResultText != null
                    ? Path.GetFileName(job.SourcePath)
                    : $"{Path.GetFileName(job.SourcePath)}  →  {Path.GetFileName(job.TargetPath)}";

                string detail = job.DetailText;
                MetricsText.Text = string.IsNullOrEmpty(detail) ? job.DurationText : $"{detail}  ·  {job.DurationText}";
                MetricsText.ToolTip = job.ResultText;
                // Nothing new to open when the result went to the clipboard
                OpenFileBtn.Visibility = File.Exists(job.TargetPath) && job.ResultText == null ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (job.State == JobState.Skipped)
            {
                SetStatus("\uE7BA", "WarningBrush", "WarningSubtleBrush");
                TitleText.Text = $"{job.Option.Title} skipped";
                SubtitleText.Text = job.ErrorMessage ?? Path.GetFileName(job.SourcePath);
                MetricsText.Text = "No file changed";
                OpenFileBtn.Visibility = Visibility.Collapsed;
            }
            else if (job.State == JobState.Canceled)
            {
                SetStatus("\uE946", "ModeToolsBrush", "AccentSubtleBrush");
                TitleText.Text = $"{job.Option.Title} canceled";
                SubtitleText.Text = Path.GetFileName(job.SourcePath);
                MetricsText.Text = job.DurationText;
                OpenFileBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                SetStatus("\uE711", "DangerBrush", "DangerSubtleBrush");
                TitleText.Text = $"{job.Option.Title} failed";
                SubtitleText.Text = job.ErrorMessage ?? "Unknown error";
                SubtitleText.ToolTip = job.ErrorDetails;
                MetricsText.Text = Path.GetFileName(job.SourcePath);
                OpenFileBtn.Visibility = Visibility.Collapsed;
            }

            // Position at bottom-right of primary screen
            PlaceAndShow();

            _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(job.IsSuccess ? 5 : 7) };
            _autoCloseTimer.Tick += (s, e) =>
            {
                _autoCloseTimer.Stop();
                Dismiss();
            };
            if (!ToastCard.IsMouseOver) _autoCloseTimer.Start();
        }

        private void OnPointerEnter(object sender, System.Windows.Input.MouseEventArgs e) => _autoCloseTimer?.Stop();
        private void OnPointerLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_dismissing) _autoCloseTimer?.Start();
        }

        private void Dismiss()
        {
            if (_dismissing || IsClosed) return;
            _dismissing = true;
            _autoCloseTimer?.Stop();
            SetSweep(false);
            if (RadialWheelCanvas.ReduceMotion || SystemParameters.HighContrast) { Close(); return; }
            var fade = new DoubleAnimation(ToastCard.Opacity, 0, TimeSpan.FromMilliseconds(140))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            fade.Completed += (_, _) => { if (!_closed) Close(); };
            ToastCard.BeginAnimation(OpacityProperty, fade);
        }

        private void OnOpenFileClick(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_targetPath))
            {
                if (File.Exists(_targetPath))
                {
                    Process.Start(new ProcessStartInfo(_targetPath) { UseShellExecute = true });
                }
                else if (Directory.Exists(_targetPath))
                {
                    Process.Start(new ProcessStartInfo(_targetPath) { UseShellExecute = true });
                }
            }
            Dismiss();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Dismiss();
        }
    }
}
