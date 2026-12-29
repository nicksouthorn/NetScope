using System.Windows;
using Microsoft.Win32;
using NetScope.Core.Storage;

namespace NetScope.Themes;

/// <summary>Applies the light, dark or system theme to the whole application.</summary>
public static class ThemeManager
{
    private static ResourceDictionary? _colours;
    private static ThemeChoice _choice;
    private static bool _listening;

    public static void Apply(ThemeChoice choice)
    {
        _choice = choice;
        var application = Application.Current;
        application.ThemeMode = choice switch
        {
            ThemeChoice.Light => ThemeMode.Light,
            ThemeChoice.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };

        var dark = choice == ThemeChoice.Dark || choice == ThemeChoice.System && SystemUsesDarkTheme();
        var colours = new ResourceDictionary
        {
            Source = new Uri($"/NetScope;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };
        // ThemeMode manages its own dictionary in this collection, so replace only ours.
        if (_colours is not null) application.Resources.MergedDictionaries.Remove(_colours);
        application.Resources.MergedDictionaries.Add(_colours = colours);

        if (_listening) return;
        _listening = true;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        application.Exit += (_, _) => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
    }

    private static void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && _choice == ThemeChoice.System)
            Application.Current.Dispatcher.BeginInvoke(() => Apply(_choice));
    }

    private static bool SystemUsesDarkTheme() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0;
}
