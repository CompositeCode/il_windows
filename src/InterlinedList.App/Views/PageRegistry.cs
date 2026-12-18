using InterlinedList.Presentation.Services;

namespace InterlinedList.App.Views;

/// <summary>
/// Page key → Page type. Each feature adds its pages in its own partial file
/// (Views/{Feature}/{Feature}Pages.cs) by implementing its Register method.
/// </summary>
public static partial class PageRegistry
{
    private static readonly Dictionary<string, Type> Map = Build();

    private static Dictionary<string, Type> Build()
    {
        var map = new Dictionary<string, Type> { [Pages.SignIn] = typeof(SignInPage) };
        RegisterMessages(map);
        RegisterDocuments(map);
        RegisterLists(map);
        RegisterSettings(map);
        RegisterSocial(map);
        return map;
    }

    static partial void RegisterMessages(Dictionary<string, Type> map);
    static partial void RegisterDocuments(Dictionary<string, Type> map);
    static partial void RegisterLists(Dictionary<string, Type> map);
    static partial void RegisterSettings(Dictionary<string, Type> map);
    static partial void RegisterSocial(Dictionary<string, Type> map);

    public static Type? TypeFor(string key) => Map.GetValueOrDefault(key);

    public static string? KeyFor(Type type) => Map.FirstOrDefault(kv => kv.Value == type).Key;
}
