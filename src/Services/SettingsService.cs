using System;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Orbit.Models;

namespace Orbit.Services
{
    /// <summary>Loads and saves settings.json. Create and use it on the UI thread.</summary>
    public class SettingsService
    {
        private readonly string _settingsPath;
        private AppSettings _currentSettings;
        private readonly DispatcherTimer _saveTimer;
        private bool _dirty;
        private bool _blocked;
        private readonly string? _loadStatus;
        public string? RecoveryStatus { get; private set; }
        public event Action? StatusChanged;
        internal bool HasPendingSave => _dirty;

        public SettingsService() : this(Path.Combine(AppPaths.UserDataDirectory, "settings.json")) { }

        /// <summary>Alternate location for isolated verification without touching the user's settings.</summary>
        internal SettingsService(string settingsPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            _settingsPath = settingsPath;
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveTimer.Tick += (_, _) => Flush();
            _currentSettings = LoadSettings();
            _loadStatus = RecoveryStatus;
        }

        public AppSettings Current => _currentSettings;

        public AppSettings LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    string json = File.ReadAllText(_settingsPath);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json);
                    if (settings != null)
                    {
                        if (settings.SchemaVersion > 1)
                        {
                            _blocked = true;
                            RecoveryStatus = "Settings belong to a newer Orbit version. Defaults are in use; saving is paused to preserve that file.";
                            return new AppSettings();
                        }
                        if (Normalize(settings)) SaveSettings(settings);
                        return settings;
                    }
                    throw new JsonException("Settings were empty.");
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                try
                {
                    if (File.Exists(_settingsPath)) Backup("unreadable");
                    RecoveryStatus = "Settings could not be loaded. The previous file was preserved in settings-backups; defaults are in use.";
                }
                catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException)
                {
                    _blocked = true;
                    RecoveryStatus = "Settings could not be loaded or backed up. Defaults are in use; saving is paused to preserve the existing file.";
                }
            }

            var def = new AppSettings();
            SaveSettings(def);
            return def;
        }

        /// <summary>
        /// Saves shortly after the last change, so dragging a slider writes the file once instead of on every tick.
        /// Call <see cref="Flush"/> before exiting.
        /// </summary>
        public void SaveSettings(AppSettings settings)
        {
            _currentSettings = settings;
            _dirty = true;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        /// <summary>Writes pending changes now.</summary>
        public void Flush()
        {
            _saveTimer.Stop();
            if (!_dirty || _blocked) return;

            string tmp = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Normalize(_currentSettings);
                string json = JsonSerializer.Serialize(_currentSettings, new JsonSerializerOptions { WriteIndented = true });
                // Write-then-swap so a crash mid-write can't leave a truncated settings file
                File.WriteAllText(tmp, json);
                if (File.Exists(_settingsPath)) Backup("saved");
                File.Move(tmp, _settingsPath, overwrite: true);
                _dirty = false;
                RecoveryStatus = _loadStatus;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RecoveryStatus = "Settings could not be saved. Changes remain pending; check available space and folder permissions.";
            }
            finally { OutputService.Delete(tmp); StatusChanged?.Invoke(); }
        }

        private void Backup(string reason)
        {
            string directory = Path.Combine(Path.GetDirectoryName(_settingsPath)!, "settings-backups");
            Directory.CreateDirectory(directory);
            File.Copy(_settingsPath, Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd-HHmmssfffffff}-{reason}-{Guid.NewGuid():N}.json"));
            foreach (string old in Directory.GetFiles(directory, "*.json").OrderByDescending(Path.GetFileName).Skip(10))
                File.Delete(old);
        }

        internal static bool Normalize(AppSettings settings)
        {
            if (settings.SchemaVersion > 1) throw new JsonException("Settings were created by a newer Orbit version.");
            string before = JsonSerializer.Serialize(settings);
            settings.SchemaVersion = 1;
            settings.EnsureUniqueKeyBindings();
            settings.ImageQuality = Math.Clamp(settings.ImageQuality, 1, 100);
            settings.VideoCrf = Math.Clamp(settings.VideoCrf, 0, 51);
            settings.WheelScale = double.IsFinite(settings.WheelScale) ? Math.Clamp(settings.WheelScale, 0.5, 2) : 0.85;
            settings.CustomOutputDirectory ??= "";
            settings.LastCompression ??= new();
            settings.Presets = PresetService.Sanitize(settings.Presets);
            settings.NotificationHistory ??= new();
            settings.SeenNotificationIds ??= new();
            settings.DismissedNotificationIds ??= new();
            return before != JsonSerializer.Serialize(settings);
        }
    }
}
