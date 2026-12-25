using System.Globalization;

namespace Hp20.App;

internal static class Text
{
    private static readonly bool Portuguese = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt";

    /// <summary>Portuguese on Portuguese systems, English everywhere else.</summary>
    public static string T(string english, string portuguese) => Portuguese ? portuguese : english;
}

/// <summary>The same for XAML: <c>{app:T 'Scan', 'Procurar'}</c>.</summary>
public sealed class TExtension(string english, string portuguese)
{
    public string ProvideValue() => Text.T(english, portuguese);
}
