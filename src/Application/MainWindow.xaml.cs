using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Orbit.Controls;
using Orbit.Models;
using Orbit.Services;
using Orbit.Views;

namespace Orbit
{
    public partial class MainWindow : Window
    {
        private readonly ConversionEngine _engine;
        private readonly SettingsService _settingsService;
        private readonly NotificationService _notifyService;
        private readonly GlobalHookService _hookService;
        private readonly TrayIconService _trayService;
        private readonly RadialWheelOverlay _overlay;
        private bool _exitRequested;

        private readonly ObservableCollection<ConversionJob> _history = new();
        private string? _playgroundLoadedFile;
        private IReadOnlyList<string> _playgroundFiles = Array.Empty<string>();

        public MainWindow()
        {
            // Theme first, so the window never shows a frame in the default colors
            _settingsService = new SettingsService();
            // Retain the saved template id for compatibility, but present one public identity.
            TemplateManager.Instance.Apply(BuiltInTemplates.DefaultId);
            AppThemeService.Apply(_settingsService.Current.Theme);

            InitializeComponent();
            SettingsRecoveryText.Text = _settingsService.RecoveryStatus;
            _settingsService.StatusChanged += () => SettingsRecoveryText.Text = _settingsService.RecoveryStatus;

            _engine = new ConversionEngine();
            _notifyService = new NotificationService();
            _hookService = new GlobalHookService();
            _trayService = new TrayIconService();
            _overlay = new RadialWheelOverlay();

            HistoryList.ItemsSource = _history;

            LoadSettingsIntoUi();
            CheckFFmpegStatus();
            SetupGlobalHooks();
            SetupOverlay();
            SetupTray();
            SetupPlaygroundWheelInteraction();
            RefreshInstallState();
            SetupUpdates();
            SetupExtrasPrompt();
            SetupRemoteNotifications();

            StateChanged += (_, _) => UpdateMaximizeState();

            Closing += MainWindow_Closing;
            Loaded += (_, _) =>
            {
                if (_settingsService.RecoveryStatus is { } status)
                    OrbitPrompt.Show(this, status, "Settings recovery", MessageBoxButton.OK, MessageBoxImage.Information);
            };
        }

        private bool _loadingSettings;

        private void LoadSettingsIntoUi()
        {
            // Setting each control fires OnSettingChanged, which would save the not-yet-loaded controls' defaults
            _loadingSettings = true;
            var s = _settingsService.Current;
            s.Theme = AppThemeService.Normalize(s.Theme);
            SelectTheme(s.Theme);
            SaveSameDirRadio.IsChecked = s.SaveInSameDirectory;
            SaveCustomDirRadio.IsChecked = !s.SaveInSameDirectory;
            CustomDirPanel.Visibility = s.SaveInSameDirectory ? Visibility.Collapsed : Visibility.Visible;
            CustomDirBox.Text = s.CustomOutputDirectory;
            ShowToastCheck.IsChecked = s.ShowToastOnComplete;
            AnnouncementCheck.IsChecked = s.FetchAnnouncements;
            OverwriteCheck.IsChecked = s.OverwriteExisting;

            WheelScaleSlider.Value = s.WheelScale;
            UpdateWheelScaleLabel(s.WheelScale);
            SoundFeedbackCheck.IsChecked = s.SoundFeedbackEnabled;
            CloseOnReleaseCheck.IsChecked = s.CloseWheelOnKeyRelease;
            _overlay.SetHoldToUse(s.CloseWheelOnKeyRelease);
            SoundService.Instance.IsEnabled = s.SoundFeedbackEnabled;
            ShowKeyHintsCheck.IsChecked = s.ShowKeyHints;
            ReduceMotionCheck.IsChecked = s.ReduceMotion;
            RadialWheelCanvas.ReduceMotion = s.ReduceMotion;

            // Selecting items fires OnKeyMappingChanged; suppress it so half-loaded combos aren't treated as conflicts
            _suppressKeyMappingEvents = true;
            SelectComboItem(ConvertKeyCombo, s.ConvertKey);
            SelectComboItem(ToolsKeyCombo, s.ToolsKey);
            SelectComboItem(ActionsKeyCombo, s.ActionsKey);
            _suppressKeyMappingEvents = false;

            _hookService.UpdateKeyBindings(s.ConvertKey, s.ToolsKey, s.ActionsKey);
            _overlay.UpdateKeyLabels(s.ConvertKey, s.ToolsKey, s.ActionsKey);
            EmptyHistoryKeyRun.Text = s.ConvertKey;
            _overlay.ApplyScale(s.WheelScale, s.ShowKeyHints);
            _loadingSettings = false;
        }

        private static void SelectComboItem(ComboBox combo, string text)
        {
            if (combo == null || string.IsNullOrEmpty(text)) return;
            foreach (var item in combo.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Content?.ToString(), text, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = cbi;
                    return;
                }
            }
        }

        private void SelectTheme(string theme)
        {
            if (theme == "Boreal") BorealThemeRadio.IsChecked = true;
            else if (theme == "Solstice") SolsticeThemeRadio.IsChecked = true;
            else EclipseThemeRadio.IsChecked = true;
        }

        private void OnThemeChanged(object sender, RoutedEventArgs e)
        {
            if (_loadingSettings || _overlay == null) return;
            string theme = BorealThemeRadio.IsChecked == true ? "Boreal" :
                SolsticeThemeRadio.IsChecked == true ? "Solstice" : "Eclipse";
            AppThemeService.Apply(theme);
            _settingsService.Current.Theme = theme;
            _settingsService.SaveSettings(_settingsService.Current);
            _settingsService.Flush();
        }

        private void CheckFFmpegStatus()
        {
            if (FFmpegStatusText == null || FFmpegBadge == null) return;

            bool ok = _engine.IsFFmpegAvailable;
            FFmpegStatusText.Text = ok ? "Ready" : "Not found";
            FFmpegStatusText.SetResourceReference(TextBlock.ForegroundProperty, ok ? "SuccessBrush" : "WarningBrush");
            FFmpegBadge.SetResourceReference(Border.BackgroundProperty, ok ? "SuccessSubtleBrush" : "WarningSubtleBrush");
            FFmpegPathText.Text = ok
                ? _engine.FFmpegPath
                : "Optional helper for video, audio, GIF, WebP, AVIF and JPEG XL";
            FFmpegPathText.ToolTip = ok ? _engine.FFmpegPath : null;

            bool docs = DocumentEngine.HasAnyBackend;
            DocEngineStatusText.Text = docs ? "Ready" : "Not found";
            DocEngineStatusText.SetResourceReference(TextBlock.ForegroundProperty, docs ? "SuccessBrush" : "WarningBrush");
            DocEngineBadge.SetResourceReference(Border.BackgroundProperty, docs ? "SuccessSubtleBrush" : "WarningSubtleBrush");
            DocEngineText.Text = docs ? "Using " + DocumentEngine.DescribeBackends() : DocumentEngine.LibreOfficeInstallHint;

            InstallFFmpegButton.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            InstallLibreOfficeButton.Visibility = docs ? Visibility.Collapsed : Visibility.Visible;

            // Status only: Edge ships with Windows
            bool browser = BrowserRenderService.IsAvailable;
            BrowserStatusText.Text = browser ? "Ready" : "Not found";
            BrowserStatusText.SetResourceReference(TextBlock.ForegroundProperty, browser ? "SuccessBrush" : "WarningBrush");
            BrowserBadge.SetResourceReference(Border.BackgroundProperty, browser ? "SuccessSubtleBrush" : "WarningSubtleBrush");
            BrowserEngineText.Text = browser ? BrowserRenderService.BrowserPath : BrowserRenderService.MissingBrowserHint;
            BrowserEngineText.ToolTip = browser ? BrowserRenderService.BrowserPath : null;
        }

        private void SetupGlobalHooks()
        {
            // Mouse traffic is only forwarded from the hook thread while the wheel is open
            _overlay.IsVisibleChanged += (_, _) => _hookService.TrackMouse = _overlay.IsVisible;

            _hookService.TriggerWheelRequested += (mode, screenPt, filePath) =>
            {
                _overlay.ShowAt(screenPt, mode, filePath);
            };

            _hookService.DismissWheelRequested += () =>
            {
                _overlay.Dismiss();
            };

            _hookService.MouseMoved += (screenPt) =>
            {
                _overlay.UpdateCursorPosition(screenPt);
            };

            _hookService.MouseReleased += () =>
            {
                _overlay.HandleMouseDrop();
            };

            _hookService.WheelNavigationRequested += key => _overlay.HandleNavigationKey(key);

            // Hold-to-use mode: letting go of the active wheel's key cancels it
            _hookService.ShortcutReleased += (mode) =>
            {
                if (_settingsService.Current.CloseWheelOnKeyRelease && _overlay.IsVisible && _overlay.CurrentMode == mode)
                {
                    _overlay.Dismiss();
                }
            };

            try
            {
                _hookService.Start();
            }
            catch { }
        }

        /// <summary>Opens links (About tab) in the default browser.</summary>
        private void OnLinkRequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        }

        private void SetupOverlay()
        {
            _overlay.FilesActionRequested += async (files, option) =>
            {
                await ProcessSelectionAsync(files, option);
            };
        }

        private void SetupTray()
        {
            _trayService.Initialize(this);
            _trayService.TrayClicked += () =>
            {
                Show();
                WindowState = WindowState.Normal;
                Activate();
            };
            _trayService.ExitRequested += ExitOrbit;
        }

        private async Task ProcessJobAsync(string filePath, WheelItem option, ToolParameters? prepared = null)
        {
            if (_exitRequested) return;
            string? unavailable = OperationRegistry.Query(filePath, option.Mode).FirstOrDefault(item => item.Id == option.Id)?.UnavailableReason;
            if (unavailable != null) { OrbitPrompt.Show(unavailable, option.Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            ToolParameters? parameters;
            try
            {
                if (prepared != null) parameters = prepared;
                else if (!TryCollectToolParameters(filePath, option, out parameters)) return; // user cancelled
            }
            catch (Exception ex)
            {
                // e.g. encrypted/damaged PDF can't be opened to count pages
                var failed = new ConversionJob { SourcePath = filePath, Option = option, TargetFormat = option.Title, State = JobState.Failed, ErrorMessage = ex.Message, EndTime = DateTime.Now };
                _history.Insert(0, failed);
                EmptyHistoryNotice.Visibility = Visibility.Collapsed;
                ClearHistoryButton.Visibility = Visibility.Visible;
                if (_settingsService.Current.ShowToastOnComplete) _notifyService.ShowCompleted(failed);
                return;
            }

            if (_exitRequested) return;
            // Every operation may wait for a queue slot and needs a cancelable activity row.
            // Keep progress toasts for long work or actions waiting behind another job.
            ToastNotificationWindow? progressToast = null;
            ConversionJob? running = null;
            IProgress<double>? progress = null;
            bool showProgressToast = option.Mode != WheelMode.Actions || option.Id is "act_zip" or "act_protect" or "act_unlock" or "act_sha256" || JobQueue.ActiveCount > 0;
            {
                running = new ConversionJob { SourcePath = filePath, Option = option, TargetFormat = option.Title, IsRunning = true,
                    Cancellation = new System.Threading.CancellationTokenSource() };
                _history.Insert(0, running);
                EmptyHistoryNotice.Visibility = Visibility.Collapsed;
                ClearHistoryButton.Visibility = Visibility.Visible;

                if (_settingsService.Current.ShowToastOnComplete && showProgressToast)
                {
                    string title = option.Id == ConversionEngine.CompressToolId ? "Compressing…"
                                 : option.Id == "act_zip" ? "Creating archive…"
                                 : option.Id == "act_protect" ? "Protecting…"
                                 : option.Mode == WheelMode.Convert ? $"Converting to {option.Title}…"
                                 : $"{option.Title}…";
                    progressToast = _notifyService.ShowProgress(title, filePath);
                }

                // Progress<T> captures this (UI) thread, so both updates land on the dispatcher
                progress = new Progress<double>(f =>
                {
                    running.Progress = f;
                    progressToast?.ReportProgress(f);
                });
            }

            var job = await _engine.ExecuteAsync(filePath, option, _settingsService.Current, parameters, progress,
                running?.Cancellation?.Token ?? default, state => { if (running != null) running.State = state; });
            running?.Cancellation?.Dispose();

            Dispatcher.Invoke(() =>
            {
                int index = running != null ? _history.IndexOf(running) : -1;
                if (index >= 0) _history[index] = job;
                else _history.Insert(0, job);
                EmptyHistoryNotice.Visibility = Visibility.Collapsed;
                ClearHistoryButton.Visibility = Visibility.Visible;

                if (_settingsService.Current.ShowToastOnComplete)
                {
                    _notifyService.ShowCompleted(job, progressToast);
                }
            });
        }

        /// <summary>
        /// Shows the input dialog for tools that need more than one click. Returns false if the user cancelled.
        /// </summary>
        private bool TryCollectToolParameters(string filePath, WheelItem option, out ToolParameters? parameters, IReadOnlyList<string>? selection = null)
        {
            parameters = null;
            if (option.Id == "tool_image_sequence")
            {
                var frames = new ImageSequenceDialog(filePath, _engine.FFmpegPath);
                if (frames.ShowDialog() != true) return false;
                parameters = frames.Result; return true;
            }
            if (option.Id == "tool_resize" || IsPdfImageExport(filePath, option))
            {
                var dialog = new CoreOptionsDialog(filePath, option.Id == "tool_resize");
                if (dialog.ShowDialog() != true) return false;
                parameters = dialog.Result;
                return true;
            }

            switch (option.Id)
            {
                case ConversionEngine.CompressToolId:
                {
                    // Reopen with the choices last used for this kind of file
                    var settings = _settingsService.Current;
                    string key = (CompressionService.KindOf(filePath) ?? CompressionKind.General).ToString();
                    settings.LastCompression.TryGetValue(key, out var last);

                    var dlg = new CompressDialog(filePath, last, _engine.FFmpegPath);
                    if (dlg.ShowDialog() != true || dlg.Result == null) return false;
                    settings.LastCompression[key] = dlg.Result;
                    _settingsService.SaveSettings(settings);
                    parameters = new ToolParameters { Compression = dlg.Result };
                    return true;
                }

                case "act_zip":
                {
                    var settings = _settingsService.Current;
                    var dlg = new ArchiveDialog(filePath, settings.LastArchive, selection?.Count > 1);
                    if (selection?.Count > 1) dlg.Title = $"Archive {selection.Count} selected items";
                    if (dlg.ShowDialog() != true || dlg.Result == null) return false;
                    // Remember the choices, never the password
                    var remembered = dlg.Result.Clone();
                    remembered.Password = string.Empty;
                    settings.LastArchive = remembered;
                    _settingsService.SaveSettings(settings);
                    parameters = new ToolParameters { Archive = dlg.Result };
                    return true;
                }

                case "tool_crop":
                {
                    var dlg = new CropDialog(filePath, FormatRegistry.DetectCategory(filePath) == FileCategory.Video, _engine.FFmpegPath);
                    if (dlg.ShowDialog() != true) return false;
                    parameters = dlg.Result;
                    return true;
                }

                case "tool_trim":
                {
                    var dlg = new TrimDialog(filePath, _engine.FFmpegPath);
                    if (dlg.ShowDialog() != true) return false;
                    parameters = dlg.Result;
                    return true;
                }

                case "tool_pdf_split":
                {
                    var dlg = new PdfSplitDialog(filePath);
                    if (dlg.ShowDialog() != true) return false;
                    parameters = dlg.Result;
                    return true;
                }

                case "tool_pdf_merge":
                {
                    if (selection?.Count > 1)
                    {
                        var selectedDialog = new PdfMergeDialog(selection);
                        if (selectedDialog.ShowDialog() != true) return false;
                        parameters = selectedDialog.Result;
                        return true;
                    }
                    // Pre-fill with the other PDFs selected in Explorer, keeping the dragged file first
                    var files = new List<string> { filePath };
                    var shellSelection = ShellSelectionService.GetSelectedOrFocusedFiles();
                    if (shellSelection.Exists(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase)))
                    {
                        files.AddRange(shellSelection.Where(p => !string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase)));
                    }

                    var dlg = new PdfMergeDialog(files);
                    if (dlg.ShowDialog() != true) return false;
                    parameters = dlg.Result;
                    return true;
                }

                case "tool_pdf_protect":
                case "act_protect":
                {
                    var dlg = new ProtectDialog(filePath, option.Id == "tool_pdf_protect" ? ProtectionMethod.PdfPassword : null);
                    if (dlg.ShowDialog() != true) return false;
                    parameters = dlg.Result;
                    return true;
                }

                case "tool_pdf_unlock":
                case "act_unlock":
                {
                    var dlg = new UnlockDialog(filePath);
                    if (dlg.ShowDialog() != true) return false;
                    parameters = dlg.Result;
                    return true;
                }

                default:
                    return true;
            }
        }

        private void SetupPlaygroundWheelInteraction()
        {
            PlaygroundWheel.PreviewKeyDown += async (s, e) =>
            {
                int count = PlaygroundWheel.Items.Count;
                if (e.Key is Key.D1 or Key.D2 or Key.D3)
                {
                    var mode = e.Key == Key.D1 ? WheelMode.Convert : e.Key == Key.D2 ? WheelMode.Tools : WheelMode.Actions;
                    PlaygroundWheel.CurrentMode = mode;
                    PlaygroundWheel.Items = OperationRegistry.Query(_playgroundFiles, mode).Select(item => item.ToWheelItem()).ToList();
                    PlaygroundWheel.HoveredIndex = -1;
                    PlaygroundInstructions.Text = $"{_playgroundFiles.Count} selected · {PlaygroundWheel.Items.Count} common options. 1 Convert / 2 Tools / 3 Actions. Arrows + Enter to choose.";
                    if (_playgroundFiles.Count > 1) PlaygroundWheel.SetMessage("\uE8A5", $"{_playgroundFiles.Count} selected", "Choose a common operation");
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Escape)
                {
                    OnCancelPlaygroundWheel(this, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                }
                if (count == 0) return;
                if (e.Key is Key.Left or Key.Up or Key.Right or Key.Down)
                {
                    int step = e.Key is Key.Left or Key.Up ? -1 : 1;
                    int current = PlaygroundWheel.HoveredIndex;
                    PlaygroundWheel.HoveredIndex = current < 0 ? 0 : (current + step + count) % count;
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && PlaygroundWheel.HoveredIndex >= 0 && !string.IsNullOrEmpty(_playgroundLoadedFile))
                {
                    var option = PlaygroundWheel.Items[PlaygroundWheel.HoveredIndex];
                    var files = _playgroundFiles;
                    SoundService.Instance.Play(UiSound.Select, PlaygroundWheel.ActiveTemplate);
                    OnCancelPlaygroundWheel(this, new RoutedEventArgs());
                    e.Handled = true;
                    await ProcessSelectionAsync(files, option);
                }
            };
            PlaygroundWheel.MouseMove += (s, e) =>
            {
                Point pos = e.GetPosition(PlaygroundWheel);
                int idx = PlaygroundWheel.HitTestSlice(pos);
                if (idx != PlaygroundWheel.HoveredIndex)
                {
                    PlaygroundWheel.HoveredIndex = idx;
                }
            };

            PlaygroundWheel.MouseLeave += (s, e) =>
            {
                PlaygroundWheel.HoveredIndex = -1;
            };

            PlaygroundWheel.MouseLeftButtonUp += async (s, e) =>
            {
                int idx = PlaygroundWheel.HoveredIndex;
                if (idx >= 0 && idx < PlaygroundWheel.Items.Count && !string.IsNullOrEmpty(_playgroundLoadedFile))
                {
                    var opt = PlaygroundWheel.Items[idx];
                    var files = _playgroundFiles;
                    SoundService.Instance.Play(UiSound.Select, PlaygroundWheel.ActiveTemplate);
                    OnCancelPlaygroundWheel(this, new RoutedEventArgs());
                    await ProcessSelectionAsync(files, opt);
                }
            };
        }

        #region Playground Drag and Drop Events
        private bool _playgroundDragHasPaths;

        private void OnPlaygroundDragEnter(object sender, DragEventArgs e)
        {
            _playgroundDragHasPaths = DroppedFiles.HasPaths(e.Data);
            if (_playgroundDragHasPaths)
            {
                PlaygroundPanel.SetResourceReference(Border.BorderBrushProperty, "AccentHoverBrush");
                PlaygroundPanel.SetResourceReference(Border.BackgroundProperty, "AccentFaintBrush");
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
            else e.Effects = DragDropEffects.None;
        }

        private void OnPlaygroundDragOver(object sender, DragEventArgs e)
        {
            e.Effects = _playgroundDragHasPaths ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnPlaygroundDragLeave(object sender, DragEventArgs e)
        {
            _playgroundDragHasPaths = false;
            PlaygroundPanel.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            PlaygroundPanel.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        }

        private void OnPlaygroundDrop(object sender, DragEventArgs e)
        {
            OnPlaygroundDragLeave(sender, e);
            var files = DroppedFiles.GetPaths(e.Data);
            if (files.Count > 0)
            {
                LoadFilesIntoPlayground(files);
                e.Handled = true;
            }
        }

        internal void LoadFileIntoPlayground(string filePath) => LoadFilesIntoPlayground(new[] { filePath });

        internal void LoadFilesIntoPlayground(IEnumerable<string> files)
        {
            _playgroundFiles = FileSelection.Normalize(files);
            if (_playgroundFiles.Count == 0) return;
            string filePath = _playgroundFiles[0];
            _playgroundLoadedFile = filePath;
            PlaygroundWheelContainer.Visibility = Visibility.Visible;

            var items = OperationRegistry.Query(_playgroundFiles, WheelMode.Convert).Select(item => item.ToWheelItem()).ToList();
            PlaygroundWheel.PlaySounds = false;
            PlaygroundWheel.Items = items;
            PlaygroundWheel.CurrentMode = WheelMode.Convert;
            PlaygroundWheel.HoveredIndex = -1;
            PlaygroundWheel.PlaySounds = true;

            if (_playgroundFiles.Count == 1) PlaygroundWheel.SetFile(filePath, "Click an option");
            else PlaygroundWheel.SetMessage("\uE8A5", $"{_playgroundFiles.Count} selected", "Choose a common format");

            PlaygroundInstructions.Text = $"{(_playgroundFiles.Count == 1 ? Path.GetFileName(filePath) : $"{_playgroundFiles.Count} selected items")} · {items.Count} common options. 1 Convert / 2 Tools / 3 Actions. Arrows + Enter to choose.";
            PlaygroundWheel.Focus();
            SoundService.Instance.Play(UiSound.Open, PlaygroundWheel.ActiveTemplate);
        }

        private void OnCancelPlaygroundWheel(object sender, RoutedEventArgs e)
        {
            _playgroundLoadedFile = null;
            _playgroundFiles = Array.Empty<string>();
            PlaygroundWheelContainer.Visibility = Visibility.Collapsed;
        }

        #endregion

        #region Actions and Settings

        private void OnTestWheelClick(object sender, RoutedEventArgs e)
        {
            _overlay.ShowCentered(this, WheelMode.Convert);
        }

        /// <summary>Started with Windows: create the window (hooks and tray need its handle) without showing it.</summary>
        public void StartHidden()
        {
            new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        }

        private void OnMinimizeToTrayClick(object sender, RoutedEventArgs e)
        {
            Hide();
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_exitRequested)
            {
                e.Cancel = true;
                _overlay.Dismiss();
                Hide();
                return;
            }

            _remoteNotificationTimer?.Stop();
            _settingsService.Flush();
            _hookService.Dispose();
            _trayService.Dispose();
            _overlay.Close();
        }

        private async void ExitOrbit()
        {
            if (_exitRequested) return;
            _exitRequested = true;
            foreach (var batch in _batchCancellations) batch.Cancel();
            JobQueue.CancelAll();
            // Noninterruptible Office APIs must finish before their temporary output can be removed safely.
            while (JobQueue.ActiveCount > 0) await Task.Delay(100);
            Close();
            Application.Current.Shutdown();
        }

        private void OnCancelHistoryJob(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ConversionJob job }) job.Cancellation?.Cancel();
        }

        private void OnSettingChanged(object sender, RoutedEventArgs e)
        {
            if (_overlay == null || _loadingSettings) return; // still inside InitializeComponent

            var s = _settingsService.Current;
            s.SaveInSameDirectory = SaveSameDirRadio.IsChecked == true;
            s.ShowToastOnComplete = ShowToastCheck.IsChecked == true;
            s.FetchAnnouncements = AnnouncementCheck.IsChecked == true;
            s.OverwriteExisting = OverwriteCheck.IsChecked == true;
            s.SoundFeedbackEnabled = SoundFeedbackCheck.IsChecked == true;
            s.CloseWheelOnKeyRelease = CloseOnReleaseCheck.IsChecked == true;
            _overlay.SetHoldToUse(s.CloseWheelOnKeyRelease);
            s.ReduceMotion = ReduceMotionCheck.IsChecked == true;
            RadialWheelCanvas.ReduceMotion = s.ReduceMotion;
            if (s.ShowKeyHints != (ShowKeyHintsCheck.IsChecked == true))
            {
                s.ShowKeyHints = ShowKeyHintsCheck.IsChecked == true;
                _overlay.ApplyScale(s.WheelScale, s.ShowKeyHints);
            }

            SoundService.Instance.IsEnabled = s.SoundFeedbackEnabled;

            if (CustomDirPanel != null)
            {
                CustomDirPanel.Visibility = s.SaveInSameDirectory ? Visibility.Collapsed : Visibility.Visible;
            }

            _settingsService.SaveSettings(s);
            if (ReferenceEquals(sender, AnnouncementCheck))
            {
                RefreshRemoteNotificationUi();
                if (s.FetchAnnouncements && _remoteNotifications != null) _ = _remoteNotifications.FetchIfDueAsync();
            }
        }

        private void OnWheelScaleSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_overlay == null || WheelScaleText == null) return;

            double val = Math.Round(e.NewValue, 2);
            UpdateWheelScaleLabel(val);

            _settingsService.Current.WheelScale = val;
            _settingsService.SaveSettings(_settingsService.Current);

            _overlay.ApplyScale(val, _settingsService.Current.ShowKeyHints);
        }

        private void UpdateWheelScaleLabel(double val)
        {
            if (WheelScaleText == null) return;
            string label = val switch
            {
                <= 0.47 => "Tiny",
                <= 0.57 => "Mini",
                <= 0.7 => "Small",
                <= 0.95 => "Compact",
                <= 1.05 => "Default",
                <= 1.15 => "Medium",
                <= 1.25 => "Large",
                _ => "Extra large"
            };
            WheelScaleText.Text = $"{label}  ·  {(int)Math.Round(val * 100)}%";
        }

        private void OnBrowseOutputDirClick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Select Custom Output Directory"
            };

            if (dlg.ShowDialog() == true)
            {
                CustomDirBox.Text = dlg.FolderName;
                _settingsService.Current.CustomOutputDirectory = dlg.FolderName;
                _settingsService.SaveSettings(_settingsService.Current);
            }
        }

        private void OnClearHistoryClick(object sender, RoutedEventArgs e)
        {
            // Jobs still running stay; their result replaces them when done
            for (int i = _history.Count - 1; i >= 0; i--)
            {
                if (!_history[i].IsRunning) _history.RemoveAt(i);
            }
            EmptyHistoryNotice.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearHistoryButton.Visibility = _history.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnOpenHistoryFileClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string path && File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
        }

        private void OnOpenHistoryFolderClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string path)
            {
                if (File.Exists(path))
                {
                    Process.Start("explorer.exe", $"/select,\"{path}\"");
                }
                else if (Directory.Exists(path))
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
            }
        }

        private void OnMinimizeWindowClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void OnMaximizeWindowClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void UpdateMaximizeState()
        {
            bool max = WindowState == WindowState.Maximized;
            MaximizeBtn.Content = max ? "\uE923" : "\uE922";
            MaximizeBtn.ToolTip = max ? "Restore" : "Maximize";
            // A maximized WindowChrome window overhangs the screen by the resize border; pad it back in
            ((FrameworkElement)Content).Margin = max ? new Thickness(7) : new Thickness(0);
        }

        private void OnCloseWindowClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnTabNavChanged(object sender, RoutedEventArgs e)
        {
            if (ViewOverview == null || ViewSettings == null || ViewAbout == null) return;

            if (TabOverview?.IsChecked == true)
            {
                ViewOverview.Visibility = Visibility.Visible;
                ViewSettings.Visibility = Visibility.Collapsed;
                ViewAbout.Visibility = Visibility.Collapsed;
            }
            else if (TabSettings?.IsChecked == true)
            {
                ViewOverview.Visibility = Visibility.Collapsed;
                ViewSettings.Visibility = Visibility.Visible;
                ViewAbout.Visibility = Visibility.Collapsed;
            }
            else if (TabAbout?.IsChecked == true)
            {
                ViewOverview.Visibility = Visibility.Collapsed;
                ViewSettings.Visibility = Visibility.Collapsed;
                ViewAbout.Visibility = Visibility.Visible;
            }
            RefreshRemoteNotificationUi();
        }

        private bool _suppressKeyMappingEvents;
        private System.Windows.Threading.DispatcherTimer? _keyMappingNoticeTimer;

        private void OnKeyMappingChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressKeyMappingEvents) return;
            if (_hookService == null || ConvertKeyCombo == null || ToolsKeyCombo == null || ActionsKeyCombo == null) return;

            // Resolve conflicts by swapping: the wheel that already owned the new key takes over the old key
            if (sender is ComboBox changed && e.AddedItems.Count > 0 && e.RemovedItems.Count > 0)
            {
                string? newKey = (e.AddedItems[0] as ComboBoxItem)?.Content?.ToString();
                string? oldKey = (e.RemovedItems[0] as ComboBoxItem)?.Content?.ToString();

                foreach (var (other, wheelName) in new[] { (ConvertKeyCombo, "Conversion"), (ToolsKeyCombo, "File Tools"), (ActionsKeyCombo, "File Actions") })
                {
                    if (other == changed || newKey == null || oldKey == null) continue;
                    if (string.Equals(GetComboKey(other), newKey, StringComparison.OrdinalIgnoreCase))
                    {
                        _suppressKeyMappingEvents = true;
                        SelectComboItem(other, oldKey);
                        _suppressKeyMappingEvents = false;
                        ShowKeyMappingNotice($"{newKey} was already used by the {wheelName} wheel, so it now uses {oldKey}");
                    }
                }
            }

            string convertKey = GetComboKey(ConvertKeyCombo) ?? "Shift";
            string toolsKey = GetComboKey(ToolsKeyCombo) ?? "Control";
            string actionsKey = GetComboKey(ActionsKeyCombo) ?? "Alt";

            var s = _settingsService.Current;
            s.ConvertKey = convertKey;
            s.ToolsKey = toolsKey;
            s.ActionsKey = actionsKey;

            // Safety net: never persist duplicate bindings
            if (s.EnsureUniqueKeyBindings())
            {
                _suppressKeyMappingEvents = true;
                SelectComboItem(ConvertKeyCombo, s.ConvertKey);
                SelectComboItem(ToolsKeyCombo, s.ToolsKey);
                SelectComboItem(ActionsKeyCombo, s.ActionsKey);
                _suppressKeyMappingEvents = false;
                (convertKey, toolsKey, actionsKey) = (s.ConvertKey, s.ToolsKey, s.ActionsKey);
            }

            _settingsService.SaveSettings(s);

            _hookService.UpdateKeyBindings(convertKey, toolsKey, actionsKey);
            _overlay.UpdateKeyLabels(convertKey, toolsKey, actionsKey);
            EmptyHistoryKeyRun.Text = convertKey;
        }

        private static string? GetComboKey(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Content?.ToString();

        private void ShowKeyMappingNotice(string message)
        {
            KeyMappingNoticeText.Text = message;
            KeyMappingNotice.Visibility = Visibility.Visible;

            _keyMappingNoticeTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _keyMappingNoticeTimer.Stop();
            _keyMappingNoticeTimer.Tick -= OnKeyMappingNoticeTimeout;
            _keyMappingNoticeTimer.Tick += OnKeyMappingNoticeTimeout;
            _keyMappingNoticeTimer.Start();
        }

        private void OnKeyMappingNoticeTimeout(object? sender, EventArgs e)
        {
            _keyMappingNoticeTimer?.Stop();
            KeyMappingNotice.Visibility = Visibility.Collapsed;
        }

        private void OnTestSoundClick(object sender, RoutedEventArgs e)
        {
            SoundService.Instance.Play(UiSound.Tick, TemplateManager.Instance.Current, force: true);
        }

        #endregion
    }
}
