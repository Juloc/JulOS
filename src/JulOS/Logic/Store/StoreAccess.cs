namespace JulOS.Store;

/// <summary>
/// Who reaches an app, as the one question of an install (decision 150): <see cref="Protected"/> everywhere but only behind JulOS's sign-in (the internet, protected), <see cref="Home"/> the home network only, <see cref="Open"/> the internet with no sign-in in front. The server
/// applies the safe default when nothing is sent; an owner who set another default (<c>store.default_access</c>) can choose <see cref="Home"/>, never <see cref="Open"/>.
/// </summary>
public static class StoreAccess
{
    public const string Protected = "protected", Home = "home", Open = "open";

    public static bool Ok(string? access) => access is Protected or Home or Open;

    /// <summary>The default an install takes: the owner's setting when it is <see cref="Home"/>, else <see cref="Protected"/>; anything else in the setting is not believed.</summary>
    public static string DefaultOf(string? setting) => setting == Home ? Home : Protected;

    public static (string Reach, bool Protect) Of(string access) => access switch
    {
        Home => (StoreRules.Home, false),
        Open => (StoreRules.Internet, false),
        _ => (StoreRules.Internet, true),
    };
}
