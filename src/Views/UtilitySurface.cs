using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Orbit.Services;

namespace Orbit.Views;

/// <summary>Shared presentation for the compact code-built utility windows.</summary>
internal static class UtilitySurface
{
    private const int ImmersiveDarkMode = 20;
    private const int WindowCornerPreference = 33;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    internal static void Apply(Window window)
    {
        window.Style = (Style)window.FindResource("UtilityWindow");
        void UpdateChrome()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == 0) return;
            try
            {
                int dark = !SystemParameters.HighContrast && !AppThemeService.IsLight ? 1 : 0;
                DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref dark, sizeof(int));
                int rounded = 2;
                DwmSetWindowAttribute(handle, WindowCornerPreference, ref rounded, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        window.SourceInitialized += (_, _) => UpdateChrome();
        AppThemeService.Changed += UpdateChrome;
        window.Closed += (_, _) => AppThemeService.Changed -= UpdateChrome;
    }

    internal static TextBlock Title(string text) => new() { Text = text, Style = (Style)Application.Current.FindResource("UtilityTitle") };
    internal static TextBlock Description(string text) => new() { Text = text, Style = (Style)Application.Current.FindResource("UtilityDescription") };
    internal static TextBlock Label(string text) => new() { Text = text, Style = (Style)Application.Current.FindResource("UtilityLabel") };
    internal static Border Card(UIElement content) => new() { Style = (Style)Application.Current.FindResource("UtilityCard"), Child = content };
    internal static Button Primary(string text) => new() { Content = text, Style = (Style)Application.Current.FindResource("UtilityPrimaryButton") };
    internal static Button Secondary(string text) => new() { Content = text, Style = (Style)Application.Current.FindResource("UtilitySecondaryButton") };
}
