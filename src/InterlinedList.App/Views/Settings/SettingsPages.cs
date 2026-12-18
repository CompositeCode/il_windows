using InterlinedList.App.Views.SettingsSections;
using InterlinedList.Presentation.Services;

namespace InterlinedList.App.Views;

public static partial class PageRegistry
{
    /// <summary>Settings (spec §10). The navigation parameter is a section key, e.g. "notifications".</summary>
    static partial void RegisterSettings(Dictionary<string, Type> map)
    {
        map[Pages.Settings] = typeof(SettingsPage);
    }
}
