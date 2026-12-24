using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Views;

public partial class NotificationCenterWindow : Window
{
    private readonly RemoteNotificationService _notifications;

    public NotificationCenterWindow(RemoteNotificationService notifications)
    {
        InitializeComponent();
        UtilitySurface.Apply(this);
        _notifications = notifications;
        _notifications.Changed += Refresh;
        Closed += (_, _) => _notifications.Changed -= Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var items = _notifications.History.ToList();
        NotificationItems.ItemsSource = items;
        EmptyMessage.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int unread = items.Count(x => !x.IsRead);
        HistorySummary.Text = items.Count == 0 ? "No announcements yet"
            : unread == 0 ? $"All read · {items.Count} in history"
            : $"{unread} unread · {items.Count} in history";
        MarkAllButton.IsEnabled = unread > 0;
    }

    private void OnOpenButtonLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is RemoteNotification item)
            button.Visibility = RemoteNotificationService.IsSafeActionUrl(item.ActionUrl) ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string? IdFrom(object sender) => (sender as Button)?.Tag as string;

    private void OnMarkAllReadClick(object sender, RoutedEventArgs e) => _notifications.MarkAllRead();

    private void OnReadToggleClick(object sender, RoutedEventArgs e)
    {
        if (IdFrom(sender) is not { } id || _notifications.Find(id) is not { } item) return;
        _notifications.SetRead(id, !item.IsRead);
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (IdFrom(sender) is { } id) _notifications.Remove(id);
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (IdFrom(sender) is not { } id || _notifications.Find(id) is not { } item) return;
        _notifications.SetRead(id, true);
        if (RemoteNotificationService.IsSafeActionUrl(item.ActionUrl))
        {
            try { Process.Start(new ProcessStartInfo(item.ActionUrl!) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            { OrbitPrompt.Show(this, "Could not open the link in your browser.", "Orbit", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }
}
