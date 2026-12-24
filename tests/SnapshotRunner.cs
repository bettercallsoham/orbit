using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Orbit.Models;
using Orbit.Services;
using Orbit.Views;

namespace Orbit.Tests
{
    /// <summary>
    /// Dev aid: `Orbit.exe --snapshot &lt;dir&gt;` renders every screen to PNG for visual review.
    /// </summary>
    public static class SnapshotRunner
    {
        public static void RunCore(string outDir)
        {
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Directory.CreateDirectory(outDir);
            AppThemeService.Apply("Eclipse");
            string pdf = Path.Combine(outDir, "sample.pdf");
            VerificationRunner.CreateDummyPdf(pdf, 3);
            foreach (bool resize in new[] { true, false })
            {
                var dialog = new CoreOptionsDialog(pdf, resize) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false };
                dialog.Show();
                Save((FrameworkElement)dialog.Content, Path.Combine(outDir, resize ? "resize.png" : "pdf-export.png"), Color.FromRgb(0x15, 0x18, 0x20));
                dialog.Close();
            }
            var sources = new[] { "photo.png", "scan.pdf", "missing.png" };
            var option = new WheelItem { Id = "png", Title = "PNG", Mode = WheelMode.Convert };
            var batch = new BatchWindow(sources, option, () => { }) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false };
            batch.Show();
            batch.Finish(new BatchResult(sources.Select((path, index) => new ConversionJob { SourcePath = path, Option = option,
                State = index == 2 ? JobState.Failed : JobState.Succeeded, IsSuccess = index != 2,
                TargetPath = index == 2 ? "" : "export.png", ErrorMessage = index == 2 ? "The selected input no longer exists." : null }).ToArray()));
            Save((FrameworkElement)batch.Content, Path.Combine(outDir, "batch.png"), Color.FromRgb(0x15, 0x18, 0x20));
            batch.Close();
            var settings = new SettingsService(Path.Combine(outDir, "snapshot-settings.json"));
            PresetService.Save(settings.Current, PresetService.Create("PDF preview", pdf, new WheelItem { Id = "png", Mode = WheelMode.Convert, Extension = "png" },
                new ToolParameters { PdfExport = new PdfExportOptions { Dpi = 96 } }));
            var presets = new PresetWindow(new[] { pdf }, settings, _ => null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false };
            presets.Show(); Save((FrameworkElement)presets.Content, Path.Combine(outDir, "presets.png"), Color.FromRgb(0x15, 0x18, 0x20)); presets.Close();
            var sequence = new ImageSequenceDialog(pdf, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false };
            sequence.Show(); Save((FrameworkElement)sequence.Content, Path.Combine(outDir, "frames.png"), Color.FromRgb(0x15, 0x18, 0x20)); sequence.Close();
            var metadata = new MetadataWindow(new[] { pdf }, new ConversionEngine(), settings.Current) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false };
            metadata.Show();
            var until = DateTime.UtcNow.AddSeconds(3);
            while (!metadata.HasResult && DateTime.UtcNow < until) PumpFor(TimeSpan.FromMilliseconds(30));
            Save((FrameworkElement)metadata.Content, Path.Combine(outDir, "metadata.png"), Color.FromRgb(0x15, 0x18, 0x20));
            var previewButton = FindVisual<Button>(metadata, button => Equals(button.Content, "Show preview"))
                ?? throw new InvalidOperationException("File information preview action is missing.");
            previewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            until = DateTime.UtcNow.AddSeconds(3);
            while (!metadata.HasPreview && DateTime.UtcNow < until)
                PumpFor(TimeSpan.FromMilliseconds(30));
            if (!metadata.HasPreview)
                throw new InvalidOperationException("File information preview did not load.");
            Save((FrameworkElement)metadata.Content, Path.Combine(outDir, "metadata-preview.png"), Color.FromRgb(0x15, 0x18, 0x20));
            previewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            metadata.Close();
            Controls.RadialWheelCanvas.ReduceMotion = true;
            settings.Current.NotificationHistory.Add(new RemoteNotification
            {
                Id = "snapshot-announcement", Title = "A cleaner way to work", Message = "Your recent changes are ready to review.",
                Description = "Open the details whenever you have a moment.", ActionUrl = "https://example.com/",
                FirstSeenUtc = DateTimeOffset.UtcNow
            });
            settings.Current.NotificationHistory.Add(new RemoteNotification
            {
                Id = "snapshot-read", Title = "Earlier update", Message = "This announcement has already been read.",
                FirstSeenUtc = DateTimeOffset.UtcNow.AddDays(-2), IsRead = true
            });
            var center = new NotificationCenterWindow(new RemoteNotificationService(settings)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false };
            center.Show(); Save((FrameworkElement)center.Content, Path.Combine(outDir, "notification-center.png"), Color.FromRgb(0x15, 0x18, 0x20)); center.Close();
            var notificationJob = new ConversionJob { SourcePath = pdf, TargetPath = pdf, Option = new WheelItem { Title = "PNG", Mode = WheelMode.Convert }, IsSuccess = true, State = JobState.Succeeded, EndTime = DateTime.Now };
            notificationJob.StartTime = notificationJob.EndTime.Value.AddSeconds(-1);
            var notificationToast = new ToastNotificationWindow();
            notificationToast.ShowJob(notificationJob);
            Save((FrameworkElement)notificationToast.Content, Path.Combine(outDir, "notification-toast.png"), Color.FromRgb(0x15, 0x18, 0x20));
            notificationToast.Close();
            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                var prompt = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.Title == "Review changes");
                if (prompt == null) return;
                Save((FrameworkElement)prompt.Content, Path.Combine(outDir, "prompt.png"), Color.FromRgb(0x15, 0x18, 0x20));
                prompt.Close();
            }, DispatcherPriority.ApplicationIdle);
            if (OrbitPrompt.Show("The selected files will be updated. Continue?", "Review changes", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.Cancel)
                throw new InvalidOperationException("Closing a confirmation prompt must cancel it.");
        }

        public static void Run(string outDir)
        {
            Directory.CreateDirectory(outDir);
            // Snapshots capture a single frame: no open/hover animations in flight
            Controls.RadialWheelCanvas.ReduceMotion = true;
            string pdf = Path.Combine(outDir, "Quarterly Report.pdf");
            VerificationRunner.CreateDummyPdf(pdf, 12);

            // Main window, every tab, at default and large sizes
            var main = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, OfferExtras = false };
            main.Show();
            Controls.RadialWheelCanvas.ReduceMotion = true;
            foreach (var (w, h) in new[] { (900, 620), (1020, 720), (1440, 900) })
            {
                main.Width = w;
                main.Height = h;
                foreach (var (tab, name) in new[] { (main.TabOverview, "overview"), (main.TabSettings, "settings"), (main.TabAbout, "about") })
                {
                    tab.IsChecked = true;
                    Save((FrameworkElement)main.Content, Path.Combine(outDir, $"main_{name}_{w}.png"), null);
                    if (w == 900 && name == "settings")
                    {
                        main.ViewSettings.ScrollToVerticalOffset(900);
                        Save((FrameworkElement)main.Content, Path.Combine(outDir, "main_settings_900_system.png"), null);
                        main.ViewSettings.UpdateLayout();
                        main.ViewSettings.ScrollToVerticalOffset(main.ViewSettings.ScrollableHeight);
                        Save((FrameworkElement)main.Content, Path.Combine(outDir, "main_settings_900_scrolled.png"), null);
                        main.ViewSettings.ScrollToHome();
                    }
                    if (w == 1020 && name is "settings" or "about")
                        Save((FrameworkElement)main.Content, Path.Combine(outDir, $"main_{name}_{w}_125dpi.png"), null, 1.25);
                }
            }
            main.TabOverview.IsChecked = true;

            // Wheel overlay in each mode with a hovered slice, over light and dark backdrops
            var overlay = new RadialWheelOverlay { Left = -20000, Top = -20000, ShowActivated = false };
            overlay.UpdateKeyLabels("Shift", "Control", "Alt");
            overlay.Show();
            foreach (var mode in new[] { WheelMode.Convert, WheelMode.Tools, WheelMode.Actions })
            {
                overlay.SwitchMode(mode);
                overlay.SetCurrentFile(pdf);
                overlay.WheelCanvas.HoveredIndex = 1;
                Save((FrameworkElement)overlay.Content, Path.Combine(outDir, $"wheel_{mode.ToString().ToLowerInvariant()}_dark.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
                Save((FrameworkElement)overlay.Content, Path.Combine(outDir, $"wheel_{mode.ToString().ToLowerInvariant()}_light.png"), Color.FromRgb(0xF3, 0xF4, 0xF6));
            }
            overlay.WheelCanvas.HoveredIndex = -1;
            overlay.SwitchMode(WheelMode.Convert);
            overlay.SetCurrentFile(pdf);
            Save((FrameworkElement)overlay.Content, Path.Combine(outDir, "wheel_idle_light.png"), Color.FromRgb(0xF3, 0xF4, 0xF6));

            // Office document wheels
            foreach (string doc in new[] { "Proposal.docx", "Budget 2026.xlsx", "Pitch.pptx" })
            {
                string docPath = Path.Combine(outDir, doc);
                File.WriteAllText(docPath, "placeholder");
                overlay.SetCurrentFile(docPath);
                overlay.WheelCanvas.HoveredIndex = 0;
                Save((FrameworkElement)overlay.Content, Path.Combine(outDir, $"wheel_doc_{Path.GetExtension(doc).TrimStart('.')}.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            }

            // Smallest wheel size, idle and hovered, with the 8-option Actions wheel
            overlay.ApplyScale(0.6);
            overlay.SwitchMode(WheelMode.Actions);
            overlay.SetCurrentFile(pdf);
            Save((FrameworkElement)overlay.Content, Path.Combine(outDir, "wheel_60_idle.png"), Color.FromRgb(0xF3, 0xF4, 0xF6));
            overlay.WheelCanvas.HoveredIndex = 6;
            Save((FrameworkElement)overlay.Content, Path.Combine(outDir, "wheel_60_hover.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            overlay.SwitchMode(WheelMode.Tools);
            overlay.SetCurrentFile(pdf);
            overlay.WheelCanvas.HoveredIndex = 1;
            Save((FrameworkElement)overlay.Content, Path.Combine(outDir, "wheel_60_tools.png"), Color.FromRgb(0xF3, 0xF4, 0xF6));
            overlay.ApplyScale(1.0);
            overlay.Close();

            // Dialogs
            var split = new PdfSplitDialog(pdf) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            split.Show();
            split.RangesBox.Text = "1-3, 7, 10-";
            Save((FrameworkElement)split.Content, Path.Combine(outDir, "dialog_split.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            split.Close();

            // Protect: PDF (with restrictions), Office, and a generic file
            var protect = new ProtectDialog(pdf) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            protect.Show();
            protect.PasswordInput.Password = "correct horse battery";
            protect.ConfirmInput.Password = "correct horse battery";
            protect.AllowCopyCheck.IsChecked = false;
            Save((FrameworkElement)protect.Content, Path.Combine(outDir, "dialog_protect_pdf.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            protect.Close();

            string docx = Path.Combine(outDir, "Proposal.docx");
            if (!File.Exists(docx)) File.WriteAllText(docx, "placeholder");
            var protectDoc = new ProtectDialog(docx) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            protectDoc.Show();
            Save((FrameworkElement)protectDoc.Content, Path.Combine(outDir, "dialog_protect_office.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            protectDoc.Close();

            string other = Path.Combine(outDir, "secrets.csv.bak");
            File.WriteAllText(other, "x");
            var protectOther = new ProtectDialog(other) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            protectOther.Show();
            protectOther.PasswordInput.Password = "abc";
            Save((FrameworkElement)protectOther.Content, Path.Combine(outDir, "dialog_protect_file.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            protectOther.Close();

            string locked = Path.Combine(outDir, "Quarterly Report_locked.pdf");
            PdfToolsService.Protect(pdf, locked, "secret");
            var unlockDlg = new UnlockDialog(locked) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            unlockDlg.Show();
            Save((FrameworkElement)unlockDlg.Content, Path.Combine(outDir, "dialog_unlock.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            unlockDlg.Close();

            var extras = new ExtrasDialog(true, true, _ => Task.FromResult<string?>(null)) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            extras.Show();
            Save((FrameworkElement)extras.Content, Path.Combine(outDir, "dialog_extras.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            extras.Close();

            File.Copy(pdf, pdf.Replace("Quarterly Report", "Appendix A"), true);
            var merge = new PdfMergeDialog(new[] { pdf, pdf.Replace("Quarterly Report", "Appendix A") }) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            merge.Show();
            Save((FrameworkElement)merge.Content, Path.Combine(outDir, "dialog_merge.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            merge.Close();

            // Archive: default ZIP, 7z with a password (Advanced open), tar.zst with Guetzli pictures; Protect as a 7z
            string album = Path.Combine(outDir, "Holiday Album");
            Directory.CreateDirectory(album);
            File.WriteAllText(Path.Combine(album, "notes.txt"), "notes");
            void SnapArchive(string name, Action<ArchiveDialog>? setup = null)
            {
                var dlg = new ArchiveDialog(album, null) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                dlg.Show();
                Pump();
                setup?.Invoke(dlg);
                Pump();
                Save((FrameworkElement)dlg.Content, Path.Combine(outDir, name), Color.FromRgb(0x1E, 0x23, 0x2E));
                dlg.Close();
            }
            static void PickFormat(ArchiveDialog d, string key) =>
                d.FormatCombo.SelectedItem = d.FormatCombo.Items.Cast<System.Windows.Controls.ComboBoxItem>().First(i => (string)i.Tag == key);
            SnapArchive("dialog_archive_zip.png");
            SnapArchive("dialog_archive_7z_password.png", d =>
            {
                PickFormat(d, "7z");
                d.AdvancedPanel.Visibility = Visibility.Visible;
                d.PasswordInput.Password = d.ConfirmInput.Password = "correct horse battery";
            });
            SnapArchive("dialog_archive_zst.png", d => PickFormat(d, "tar.zst"));

            // Guetzli: a 36.6 MP photo, a folder of 12 MP photos (parallel jobs), and an 81 MP photo (over the free memory)
            void SnapGuetzli(string source, string name)
            {
                var dlg = new ArchiveDialog(source, new ArchiveOptions { Images = ImageRecompression.Guetzli }) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                dlg.Show();
                PumpFor(TimeSpan.FromSeconds(1.5)); // picture sizes are read in the background
                Save((FrameworkElement)dlg.Content, Path.Combine(outDir, name), Color.FromRgb(0x1E, 0x23, 0x2E));
                dlg.Close();
            }
            string GrayJpeg(string path, int w, int h)
            {
                if (!File.Exists(path)) ImageCodec.SaveJpeg(BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, new byte[w * h], w), path, 90, null);
                return path;
            }
            SnapGuetzli(GrayJpeg(Path.Combine(outDir, "Big photo.jpg"), 8064, 4536), "dialog_archive_guetzli_photo.png");
            string shoot = Path.Combine(outDir, "Photo shoot");
            Directory.CreateDirectory(shoot);
            for (int n = 1; n <= 8; n++) GrayJpeg(Path.Combine(shoot, $"IMG_{n:0000}.jpg"), 4240, 2832);
            SnapGuetzli(shoot, "dialog_archive_guetzli_folder.png");
            SnapGuetzli(GrayJpeg(Path.Combine(outDir, "Panorama.jpg"), 9000, 9000), "dialog_archive_guetzli_too_big.png");

            var protectArchive = new ProtectDialog(album) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            protectArchive.Show();
            protectArchive.ArchiveFormatCombo.SelectedIndex = 1;
            protectArchive.PasswordInput.Password = protectArchive.ConfirmInput.Password = "correct horse battery";
            Pump();
            Save((FrameworkElement)protectArchive.Content, Path.Combine(outDir, "dialog_protect_archive_7z.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            protectArchive.Close();

            // Compress dialog: every file kind, both modes, with real media so file details and GPU detection show
            string? ffmpeg = ConversionEngine.FindFFmpeg();
            string png = Path.Combine(outDir, "Holiday photo.png");
            VerificationRunner.CreateDummyImage(png);
            string mp4 = Path.Combine(outDir, "Screen recording.mp4");
            string wav = Path.Combine(outDir, "Podcast episode.wav");
            if (ffmpeg != null)
            {
                Task.Run(() => MediaToolkit.RunAsync(ffmpeg, new[] { "-f", "lavfi", "-i", "testsrc2=s=1920x1080:r=60:d=3", "-f", "lavfi", "-i", "sine=d=3",
                                                                    "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", mp4 })).GetAwaiter().GetResult();
                Task.Run(() => MediaToolkit.RunAsync(ffmpeg, new[] { "-f", "lavfi", "-i", "sine=d=3", wav })).GetAwaiter().GetResult();
            }
            string pptx = Path.Combine(outDir, "Pitch.pptx");
            File.WriteAllText(pptx, "placeholder");
            string log = Path.Combine(outDir, "server.log");
            File.WriteAllText(log, "log");

            void SnapCompress(string file, string name, Action<CompressDialog>? setup = null)
            {
                if (!File.Exists(file)) return;
                var dlg = new CompressDialog(file, null, ffmpeg) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                dlg.Show();
                PumpFor(TimeSpan.FromSeconds(4)); // background inspection (probe, GPU detection)
                setup?.Invoke(dlg);
                Save((FrameworkElement)dlg.Content, Path.Combine(outDir, $"dialog_compress_{name}.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
                dlg.Close();
            }

            SnapCompress(png, "image_lossy");
            SnapCompress(png, "image_lossless", d => d.LosslessCard.IsChecked = true);
            SnapCompress(mp4, "video_lossy");
            SnapCompress(mp4, "video_target", d => ClickChip(d, "Discord · 10 MB"));
            SnapCompress(mp4, "video_lossless", d => d.LosslessCard.IsChecked = true);
            SnapCompress(wav, "audio_lossy", d => d.LossyCard.IsChecked = true);
            SnapCompress(wav, "audio_lossless");
            SnapCompress(pdf, "pdf_lossy");
            SnapCompress(pptx, "office_lossy");
            SnapCompress(log, "general");

            // Crop (image with a 16:9 selection, video) and Trim
            void SnapWindow(Window dlg, string name, Action? setup = null)
            {
                dlg.Left = -20000;
                dlg.Top = -20000;
                dlg.ShowActivated = false;
                dlg.WindowStartupLocation = WindowStartupLocation.Manual;
                dlg.Show();
                PumpFor(TimeSpan.FromSeconds(3)); // preview frames load in the background
                setup?.Invoke();
                PumpFor(TimeSpan.FromSeconds(1));
                Save((FrameworkElement)dlg.Content, Path.Combine(outDir, $"dialog_{name}.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
                dlg.Close();
            }

            if (ffmpeg != null)
            {
                string photo = Path.Combine(outDir, "Landscape.png");
                Task.Run(() => MediaToolkit.RunAsync(ffmpeg, new[] { "-f", "lavfi", "-i", "testsrc2=s=1600x1000", "-frames:v", "1", photo })).GetAwaiter().GetResult();
                var crop = new CropDialog(photo, isVideo: false, ffmpeg);
                SnapWindow(crop, "crop_image", () => crop.RatioPanel.Children.OfType<RadioButton>().First(r => (string)r.Content == "16:9").IsChecked = true);

                var cropVideo = new CropDialog(mp4, isVideo: true, ffmpeg);
                SnapWindow(cropVideo, "crop_video", () => cropVideo.Cropper.SetSelection(new Rect(400, 150, 900, 700)));

                var trim = new TrimDialog(mp4, ffmpeg);
                SnapWindow(trim, "trim", () => trim.Timeline.SetRange(0.8, 2.2));
            }

            static void ClickChip(CompressDialog d, string label)
            {
                foreach (var chip in d.PresetPanel.Children.OfType<RadioButton>().ToList())
                {
                    if ((string)chip.Content == label) chip.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
            }

            // Notifications
            var okJob = new ConversionJob { SourcePath = pdf, TargetPath = pdf, Option = new WheelItem { Title = "PNG", Mode = WheelMode.Convert }, IsSuccess = true, OriginalSizeBytes = 1_200_000, ConvertedSizeBytes = 340_000, EndTime = DateTime.Now.AddSeconds(0.4) };
            okJob.StartTime = okJob.EndTime.Value.AddSeconds(-0.4);
            var toast = new ToastNotificationWindow();
            toast.ShowJob(okJob);
            Save((FrameworkElement)toast.Content, Path.Combine(outDir, "toast_success.png"), Color.FromRgb(0xF3, 0xF4, 0xF6));
            toast.Close();

            var failJob = new ConversionJob { SourcePath = pdf, Option = new WheelItem { Title = "Compress", Mode = WheelMode.Tools }, ErrorMessage = "This PDF is already compact; compression couldn't make it smaller." };
            toast = new ToastNotificationWindow();
            toast.ShowJob(failJob);
            Save((FrameworkElement)toast.Content, Path.Combine(outDir, "toast_failure.png"), Color.FromRgb(0x1E, 0x23, 0x2E));
            toast.Close();

            // Home with history and a loaded playground
            main.Show();
            main.Width = 1080; main.Height = 720;
            var history = (System.Collections.ObjectModel.ObservableCollection<ConversionJob>)main.HistoryList.ItemsSource;
            history.Insert(0, failJob);
            history.Insert(0, okJob);
            history.Insert(0, new ConversionJob { SourcePath = Path.Combine(outDir, "holiday-photo.heic.jpg"), TargetPath = pdf, Option = new WheelItem { Title = "WEBP" }, TargetFormat = "WEBP", IsSuccess = true, OriginalSizeBytes = 4_800_000, ConvertedSizeBytes = 610_000 });
            history.Insert(0, new ConversionJob { SourcePath = Path.Combine(outDir, "quarterly-report-final-review-with-a-very-long-file-name.pdf"), Option = new WheelItem { Title = "Compress" }, TargetFormat = "Compress", ErrorMessage = "The selected PDF could not be compressed because the output folder is unavailable. Choose another output location and try again." });
            okJob.TargetFormat = "PNG"; failJob.TargetFormat = "Compress";
            main.HistoryList.Items.Refresh();
            main.EmptyHistoryNotice.Visibility = Visibility.Collapsed;
            main.ClearHistoryButton.Visibility = Visibility.Visible;
            main.TabOverview.IsChecked = true;
            foreach (var (w, h) in new[] { (900, 620), (1080, 720), (1440, 900) })
            {
                main.Width = w; main.Height = h;
                Save((FrameworkElement)main.Content, Path.Combine(outDir, $"main_overview_history_{w}.png"), null);
                if (w == 900)
                {
                    main.ViewOverview.ScrollToEnd();
                    Save((FrameworkElement)main.Content, Path.Combine(outDir, "main_overview_history_900_scrolled.png"), null);
                    main.ViewOverview.ScrollToHome();
                }
            }
            main.Width = 1080; main.Height = 720;
            Save((FrameworkElement)main.Content, Path.Combine(outDir, "main_overview_history_125dpi.png"), null, 1.25);

            main.LoadFileIntoPlayground(pdf);
            main.PlaygroundWheel.HoveredIndex = 2;
            Save((FrameworkElement)main.Content, Path.Combine(outDir, "main_overview_playground.png"), null);

            // Every wheel template: the app in its colors, each wheel, and the smallest size
            Controls.RadialWheelCanvas.ReduceMotion = true; // MainWindow applied the user's setting
            string originalTemplate = TemplateManager.Instance.Current.Id;
            var wheel = new RadialWheelOverlay { Left = -20000, Top = -20000, ShowActivated = false };
            wheel.UpdateKeyLabels("Shift", "Control", "Alt");
            wheel.Show();
            foreach (var template in TemplateManager.Instance.Templates.ToList())
            {
                TemplateManager.Instance.Apply(template.Id);
                string id = template.Id;
                main.TabOverview.IsChecked = true;
                Save((FrameworkElement)main.Content, Path.Combine(outDir, $"tpl_{id}_home.png"), null);
                main.TabSettings.IsChecked = true;
                Save((FrameworkElement)main.Content, Path.Combine(outDir, $"tpl_{id}_settings.png"), null);

                wheel.ApplyScale(1.0, true);
                foreach (var mode in new[] { WheelMode.Convert, WheelMode.Tools, WheelMode.Actions })
                {
                    wheel.SwitchMode(mode);
                    wheel.SetCurrentFile(pdf);
                    wheel.WheelCanvas.HoveredIndex = 1;
                    Save((FrameworkElement)wheel.Content, Path.Combine(outDir, $"tpl_{id}_wheel_{mode.ToString().ToLowerInvariant()}.png"), Color.FromRgb(0x5A, 0x6B, 0x86));
                }
                wheel.WheelCanvas.HoveredIndex = -1;
                Save((FrameworkElement)wheel.Content, Path.Combine(outDir, $"tpl_{id}_wheel_idle_light.png"), Color.FromRgb(0xF3, 0xF4, 0xF6));

                wheel.ApplyScale(0.6, true);
                wheel.SwitchMode(WheelMode.Convert);
                wheel.SetCurrentFile(pdf);
                wheel.WheelCanvas.HoveredIndex = 2;
                Save((FrameworkElement)wheel.Content, Path.Combine(outDir, $"tpl_{id}_wheel_60.png"), Color.FromRgb(0x5A, 0x6B, 0x86));
                wheel.ApplyScale(0.6, false);
                Save((FrameworkElement)wheel.Content, Path.Combine(outDir, $"tpl_{id}_wheel_60_nohints.png"), Color.FromRgb(0x5A, 0x6B, 0x86));
            }
            wheel.Close();
            TemplateManager.Instance.Apply(originalTemplate);
            main.TabOverview.IsChecked = true;

            main.Close();
        }

        private static void Save(FrameworkElement element, string path, Color? backdrop, double dpiScale = 1)
        {
            Pump();
            element.UpdateLayout();
            Pump();

            int w = (int)Math.Ceiling(element.ActualWidth);
            int h = (int)Math.Ceiling(element.ActualHeight);
            if (w <= 0 || h <= 0) return;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                if (backdrop.HasValue) dc.DrawRectangle(new SolidColorBrush(backdrop.Value), null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, w, h));
            }

            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w * dpiScale), (int)Math.Ceiling(h * dpiScale), 96 * dpiScale, 96 * dpiScale, PixelFormats.Pbgra32);
            rtb.Render(visual);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
        }

        private static T? FindVisual<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
        {
            if (root is T found && match(found)) return found;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = FindVisual(VisualTreeHelper.GetChild(root, i), match);
                if (child != null) return child;
            }
            return null;
        }

        private static void PumpFor(TimeSpan duration)
        {
            var until = DateTime.UtcNow + duration;
            while (DateTime.UtcNow < until)
            {
                Pump();
                System.Threading.Thread.Sleep(30);
            }
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }
}
