using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Orbit.Controls;
using Orbit.Models;
using Orbit.Services;
using Orbit.Wheel;

namespace Orbit.Views
{
    public partial class RadialWheelOverlay : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        public event Action<string, WheelItem>? FileActionRequested;
        public event Action<IReadOnlyList<string>, WheelItem>? FilesActionRequested;

        private string? _currentFilePath;
        private IReadOnlyList<string> _currentFiles = Array.Empty<string>();
        public IReadOnlyList<string> CurrentFiles => _currentFiles;
        private WheelMode _currentMode = WheelMode.Convert;
        private string _convertKey = "Shift";
        private double _scale = 1.0;
        private bool _showHints = true;
        private bool _demoMode;

        public RadialWheelOverlay()
        {
            InitializeComponent();
            SourceInitialized += (s, e) => MakeNonActivating();
            TemplateManager.Instance.CurrentChanged += ApplyTemplateChrome;
            AppThemeService.Changed += ApplyTemplateChrome;
            Closed += (s, e) =>
            {
                TemplateManager.Instance.CurrentChanged -= ApplyTemplateChrome;
                AppThemeService.Changed -= ApplyTemplateChrome;
            };
            ApplyTemplateChrome();
        }

        private void MakeNonActivating()
        {
            var helper = new WindowInteropHelper(this);
            int exStyle = GetWindowLong(helper.Handle, GWL_EXSTYLE);
            SetWindowLong(helper.Handle, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        }

        public string? CurrentFilePath => _currentFilePath;
        public WheelMode CurrentMode => _currentMode;

        /// <summary>Wheel size (0.4–1.4) and whether the shortcut hint bar is shown under it.</summary>
        public void ApplyScale(double scale, bool showHints)
        {
            _scale = Math.Clamp(scale, RadialWheelCanvas.MinScale, RadialWheelCanvas.MaxScale);
            _showHints = showHints;
            WheelCanvas.WheelScale = _scale;
            double canvasDim = RadialWheelCanvas.BaseSize * _scale;
            WheelCanvas.Width = canvasDim;
            WheelCanvas.Height = canvasDim;

            // The hint bar shrinks with the wheel, but not so far that the key names become unreadable.
            // Small wheels get just the key caps (the active one in its wheel's color), so the bar stays narrower than the wheel.
            double hintScale = Math.Clamp(0.55 + 0.45 * _scale, 0.8, 1.0);
            HintScale.ScaleX = hintScale;
            HintScale.ScaleY = hintScale;
            bool compactHints = _scale < 0.7;
            var labelVisibility = compactHints ? Visibility.Collapsed : Visibility.Visible;
            foreach (var label in new[] { ConvertLabel, ToolsLabel, ActionsLabel, CancelLabel }) label.Visibility = labelVisibility;
            foreach (var cap in new[] { ConvertKeyCap, ToolsKeyCap, ActionsKeyCap, CancelKeyCap }) cap.Margin = new Thickness(0, 0, compactHints ? 0 : 5, 0);
            HintBar.Visibility = showHints ? Visibility.Visible : Visibility.Collapsed;
            // The canvas leaves room for the wheel's shadow; tuck the bar into it
            double tuck = 22 * _scale;
            HintBar.Margin = new Thickness(0, -tuck, 0, 0);
            UpdateWindowSize();
        }

        public void ApplyScale(double scale) => ApplyScale(scale, _showHints);

        private void UpdateWindowSize()
        {
            double canvasDim = RadialWheelCanvas.BaseSize * _scale;
            double width = canvasDim + 16;
            double height = canvasDim + 8;
            if (_showHints)
            {
                HintBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var hint = HintBar.DesiredSize;
                width = Math.Max(width, hint.Width + 24);
                height += hint.Height - 22 * _scale + 14;
            }
            Width = Math.Ceiling(width);
            Height = Math.Ceiling(height);
        }

        public void UpdateKeyLabels(string convertKey, string toolsKey, string actionsKey)
        {
            _convertKey = convertKey;
            ConvertKeyText.Text = FormatKeyText(convertKey);
            ToolsKeyText.Text = FormatKeyText(toolsKey);
            ActionsKeyText.Text = FormatKeyText(actionsKey);
            UpdateWindowSize();
        }

        /// <summary>Hold-to-use mode cancels by letting go of the key, so the hint says so.</summary>
        public void SetHoldToUse(bool holdToUse)
        {
            CancelKeyText.Text = holdToUse ? "Release" : "Esc";
            CancelLabel.Text = holdToUse ? "key to cancel" : "Cancel";
            UpdateWindowSize();
        }

        public static string FormatKeyText(string key)
        {
            return key.Trim().ToLowerInvariant() switch
            {
                "shift" => "Shift",
                "control" or "ctrl" => "Ctrl",
                "alt" => "Alt",
                "win" or "windows" => "Win",
                "space" => "Space",
                _ => key
            };
        }

        /// <summary>Colors the hint bar to match the template's wheel.</summary>
        private void ApplyTemplateChrome()
        {
            var p = WheelPalette.For(TemplateManager.Instance.Current);
            Resources["HintBarBrush"] = WheelPainter.Solid(ColorUtil.WithAlpha(p.Ring, Math.Max(p.Ring.A, (byte)0xF0)));
            Resources["HintEdgeBrush"] = WheelPainter.Solid(p.Edge);
            Resources["KeyCapBrush"] = WheelPainter.Solid(ColorUtil.Mix(p.Hub, p.IsLight ? Colors.White : Colors.Black, 0.1));
            Resources["KeyCapEdgeBrush"] = WheelPainter.Solid(ColorUtil.Lerp(p.Edge, p.TextFaint, 0.35));
            Resources["KeyTextBrush"] = WheelPainter.Solid(p.TextMuted);
            Resources["HintLabelBrush"] = WheelPainter.Solid(p.Text);
            UpdateBadges();
        }

        /// <summary>
        /// Opens the wheel centered on <paramref name="screenPoint"/>, in physical screen pixels (what the
        /// low-level hooks report).
        /// </summary>
        public void ShowAt(Point screenPoint, WheelMode mode, string? initialFile = null, bool isDemo = false, Func<bool>? stillHeld = null)
        {
            if (IsVisible)
            {
                if (_currentMode != mode) SwitchMode(mode);
                return;
            }

            _demoMode = isDemo;
            WheelCanvas.PreviewLogoOnly = isDemo;

            // Opening on a different wheel than last time is not a "switch": only the open sound should play
            _currentMode = mode;
            WheelCanvas.PlaySounds = false;
            WheelCanvas.CurrentMode = mode;
            WheelCanvas.HoveredIndex = -1;
            WheelCanvas.PlaySounds = true;
            UpdateBadges();

            var activeFiles = initialFile == null ? ShellSelectionService.GetSelectedOrFocusedFiles() : new List<string> { initialFile };
            if (activeFiles.Count > 0) SetCurrentFiles(activeFiles);
            else ShowNoFile();

            // Explorer selection lookup can outlive a quick key tap. Never show a stale wheel.
            if (stillHeld != null && !stillHeld()) return;

            // Hidden until it's in place: Show() first appears wherever the window was last time.
            // Clear the last open animation first, or its held end value would override this.
            RootGrid.BeginAnimation(OpacityProperty, null);
            RootGrid.Opacity = 0;
            Show();
            PositionAt(new POINT { X = (int)screenPoint.X, Y = (int)screenPoint.Y });

            if (RadialWheelCanvas.ReduceMotion) RootGrid.Opacity = 1;
            else ((Storyboard)Resources["OpenAnimation"]).Begin();
            WheelCanvas.PlayIntro();
            SoundService.Instance.Play(UiSound.Open);
        }

        /// <summary>Opens the wheel in the middle of the monitor showing <paramref name="owner"/> (the Preview button).</summary>
        public void ShowCentered(Window owner, WheelMode mode)
        {
            if (IsVisible) Dismiss();
            IntPtr monitor = MonitorFromWindow(new WindowInteropHelper(owner).Handle, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(monitor, ref info);
            var center = new Point((info.rcWork.Left + info.rcWork.Right) / 2.0, (info.rcWork.Top + info.rcWork.Bottom) / 2.0);
            ShowAt(center, mode, "Orbit demo.png", isDemo: true);
        }

        private void PositionAt(POINT cursor)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            IntPtr monitor = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            bool haveMonitor = GetMonitorInfo(monitor, ref info);

            // Two passes: moving onto a monitor with a different DPI resizes the window, which shifts the center
            for (int pass = 0; pass < 2; pass++)
            {
                UpdateLayout();
                if (!GetWindowRect(hwnd, out RECT wr) || ActualWidth <= 0) return;
                int wPx = wr.Right - wr.Left, hPx = wr.Bottom - wr.Top;
                double toPx = wPx / ActualWidth;

                Point c = WheelCanvas.TranslatePoint(new Point(WheelCanvas.ActualWidth / 2.0, WheelCanvas.ActualHeight / 2.0), this);
                int x = (int)Math.Round(cursor.X - c.X * toPx);
                int y = (int)Math.Round(cursor.Y - c.Y * toPx);

                if (haveMonitor)
                {
                    var work = info.rcWork;
                    x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - wPx));
                    y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - hPx));
                }

                if (x == wr.Left && y == wr.Top) return;
                SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            }
        }

        public void UpdateCursorPosition(Point screenPoint)
        {
            if (!IsVisible) return;

            Point clientPoint;
            try
            {
                clientPoint = WheelCanvas.PointFromScreen(screenPoint);
            }
            catch (InvalidOperationException)
            {
                return;
            }

            // The canvas renders the hovered option's title and description in the hub itself
            int idx = WheelCanvas.HitTestSlice(clientPoint);
            if (idx != WheelCanvas.HoveredIndex)
            {
                WheelCanvas.HoveredIndex = idx;
            }
        }

        public void HandleMouseDrop()
        {
            if (!IsVisible) return;

            if (_demoMode)
            {
                if (WheelCanvas.HoveredIndex >= 0) SoundService.Instance.Play(UiSound.Select, WheelCanvas.ActiveTemplate);
                Dismiss();
                return;
            }

            int selectedIdx = WheelCanvas.HoveredIndex;
            var files = _currentFiles.Count > 0 ? _currentFiles : FileSelection.Normalize(ShellSelectionService.GetSelectedOrFocusedFiles());

            Dismiss();

            if (files.Count > 0 && selectedIdx >= 0 && selectedIdx < WheelCanvas.Items.Count)
            {
                SoundService.Instance.Play(UiSound.Select);
                var selectedOption = WheelCanvas.Items[selectedIdx];
                FilesActionRequested?.Invoke(files, selectedOption);
                FileActionRequested?.Invoke(files[0], selectedOption);
            }
        }

        public void HandleNavigationKey(int key)
        {
            if (!IsVisible || WheelCanvas.Items.Count == 0) return;
            if (key == 0x0D) { HandleMouseDrop(); return; }
            int step = key is 0x25 or 0x26 ? -1 : 1;
            int count = WheelCanvas.Items.Count;
            int current = WheelCanvas.HoveredIndex;
            WheelCanvas.HoveredIndex = current < 0 ? 0 : (current + step + count) % count;
        }

        public void Dismiss()
        {
            if (IsVisible)
            {
                Hide();
                _currentFilePath = null;
                _currentFiles = Array.Empty<string>();
                WheelCanvas.HoveredIndex = -1;
                _demoMode = false;
                WheelCanvas.PreviewLogoOnly = false;
            }
        }

        public void SwitchMode(WheelMode newMode)
        {
            _currentMode = newMode;
            WheelCanvas.CurrentMode = newMode;
            UpdateBadges();

            if (_currentFiles.Count > 0) SetCurrentFiles(_currentFiles);
            else ShowNoFile();
        }

        public void SetCurrentFile(string filePath) => SetCurrentFiles(new[] { filePath });

        public void SetCurrentFiles(IEnumerable<string> paths)
        {
            _currentFiles = FileSelection.Normalize(paths);
            if (_currentFiles.Count == 0) { ShowNoFile(); return; }
            string filePath = _currentFiles[0];
            _currentFilePath = filePath;
            var items = OperationRegistry.Query(_currentFiles, _currentMode).Select(item => item.ToWheelItem()).ToList();
            WheelCanvas.Items = items;
            WheelCanvas.HoveredIndex = -1;

            string hint = items.Count == 0 ? "No options for this file" : _currentMode switch
            {
                WheelMode.Convert => "Choose a format",
                WheelMode.Tools => "Choose a tool",
                WheelMode.Actions => "Choose an action",
                _ => "Choose an option"
            };
            if (_demoMode) WheelCanvas.SetMessage(string.Empty, string.Empty, string.Empty);
            else if (_currentFiles.Count == 1) WheelCanvas.SetFile(filePath, hint);
            else WheelCanvas.SetMessage("\uE8A5", $"{_currentFiles.Count} selected", items.Count == 0 ? "No common options; try Tools or Actions" : "Choose a common operation");
        }

        private void ShowNoFile()
        {
            _currentFilePath = null;
            _currentFiles = Array.Empty<string>();
            WheelCanvas.Items = FormatRegistry.GetWheelItems(null, _currentMode);
            WheelCanvas.SetMessage("", "Drop a file here", $"Or drag one from Explorer or your editor and tap {FormatKeyText(_convertKey)}");
        }

        private void UpdateBadges()
        {
            SetBadge(ConvertBadge, ConvertKeyCap, ConvertKeyText, WheelMode.Convert);
            SetBadge(ToolsBadge, ToolsKeyCap, ToolsKeyText, WheelMode.Tools);
            SetBadge(ActionsBadge, ActionsKeyCap, ActionsKeyText, WheelMode.Actions);
        }

        private void SetBadge(Border segment, Border keyCap, TextBlock keyText, WheelMode mode)
        {
            bool active = _currentMode == mode;
            Color accent = RadialWheelCanvas.AccentFor(mode);
            segment.Background = active ? WheelPainter.Solid(ColorUtil.WithAlpha(accent, (byte)0x2E)) : Brushes.Transparent;
            if (active)
            {
                keyCap.BorderBrush = WheelPainter.Solid(accent);
                keyText.Foreground = WheelPainter.Solid(accent);
            }
            else
            {
                keyCap.ClearValue(Border.BorderBrushProperty);
                keyText.ClearValue(TextBlock.ForegroundProperty);
            }
            segment.Opacity = active ? 1.0 : 0.75;
        }

        private bool _dragHasFile;

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            if (_demoMode) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            // Explorer drags carry a file list; IDE file trees (VS Code, JetBrains…) carry file:// URLs or path text
            var files = DroppedFiles.GetPaths(e.Data);
            _dragHasFile = files.Count > 0;
            if (_dragHasFile)
            {
                SetCurrentFiles(files);
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            if (_dragHasFile)
            {
                int idx = WheelCanvas.HitTestSlice(e.GetPosition(WheelCanvas));
                if (idx != WheelCanvas.HoveredIndex)
                {
                    WheelCanvas.HoveredIndex = idx;
                }

                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void OnDragLeave(object sender, DragEventArgs e)
        {
            WheelCanvas.HoveredIndex = -1;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (_demoMode) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            var files = DroppedFiles.GetPaths(e.Data);
            if (files.Count > 0)
            {
                string? chosen = WheelCanvas.HoveredIndex >= 0 && WheelCanvas.HoveredIndex < WheelCanvas.Items.Count
                    ? WheelCanvas.Items[WheelCanvas.HoveredIndex].Id : null;
                SetCurrentFiles(files);
                WheelCanvas.HoveredIndex = WheelCanvas.Items.FindIndex(item => item.Id == chosen);
            }
            _dragHasFile = false;

            HandleMouseDrop();
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }
}
