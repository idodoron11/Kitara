using System.Globalization;

namespace Kitara.App.Tests.Localisation;

/// <summary>Sets the current thread's UI culture until disposed, so a test reads strings in that language.</summary>
public sealed class UiCulture : IDisposable
{
    private readonly CultureInfo _previous = CultureInfo.CurrentUICulture;

    private UiCulture(CultureInfo culture) => CultureInfo.CurrentUICulture = culture;

    public static UiCulture Use(string name) => new(CultureInfo.GetCultureInfo(name));

    public void Dispose() => CultureInfo.CurrentUICulture = _previous;
}
