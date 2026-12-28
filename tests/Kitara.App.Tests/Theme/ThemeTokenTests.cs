using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Theme;
using Kitara.Audio.Tests;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Theme;

/// <summary>
/// The token test: Kitara Light and Kitara Dark define the same tokens, every token equals its
/// row in its skin table or carries a recorded reason, and body text is readable in both.
/// </summary>
/// <remarks>
/// The skin tables beside this file are the skins decoded into colours, one element per row,
/// columns <c>element bg bg2 fg fg2 bdr value</c>: <c>default-skin-elements.tsv</c> (the factory
/// skin, Kitara Light's source) and <c>darkcyan-skin-elements.tsv</c> (DarkCYAN, Kitara Dark's).
/// </remarks>
public sealed partial class ThemeTokenTests
{
    private const string Light = "Kitara Light";
    private const string Dark = "Kitara Dark";

    private static readonly Dictionary<string, Dictionary<SkinColumn, string>> FactorySkin = LoadSkinTable("default-skin-elements.tsv");
    private static readonly Dictionary<string, Dictionary<SkinColumn, string>> DarkCyanSkin = LoadSkinTable("darkcyan-skin-elements.tsv");

    private static Dictionary<string, Dictionary<SkinColumn, string>> LoadSkinTable(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Theme", fileName);
        var rows = new Dictionary<string, Dictionary<SkinColumn, string>>();
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var cells = line.Split('\t');
            var values = new Dictionary<SkinColumn, string>();
            for (var i = 1; i <= 5 && i < cells.Length; i++)
            {
                if (cells[i].Length > 0) values[(SkinColumn)(i - 1)] = cells[i];
            }
            rows[cells[0]] = values;
        }
        return rows;
    }

    private static IReadOnlyList<ThemeToken> TokensOf(string theme) => theme == Dark ? KitaraDark.Tokens : KitaraLight.Tokens;

    private static Dictionary<string, Dictionary<SkinColumn, string>> SkinOf(string theme) => theme == Dark ? DarkCyanSkin : FactorySkin;

    private static Color ColorOf(string theme, string key) => TokensOf(theme).Single(t => t.Key == key).Color;

    public static TheoryData<string, string> Tokens()
    {
        var data = new TheoryData<string, string>();
        foreach (var token in KitaraLight.Tokens) data.Add(Light, token.Key);
        foreach (var token in KitaraDark.Tokens) data.Add(Dark, token.Key);
        return data;
    }

    [Theory]
    [MemberData(nameof(Tokens))]
    public void Each_token_equals_its_skin_row_or_carries_a_reason(string theme, string key)
    {
        var token = TokensOf(theme).Single(t => t.Key == key);
        if (token.Row is not { } row)
        {
            Assert.False(string.IsNullOrWhiteSpace(token.Reason), $"{theme} {key} names no skin row, so it needs a recorded reason");
            return;
        }

        Assert.True(SkinOf(theme).TryGetValue(row.Element, out var columns), $"{theme} {key}: the skin has no element {row.Element}");
        Assert.True(columns.TryGetValue(row.Column, out var value), $"{theme} {key}: {row.Element} has no {row.Column} value");
        if (string.IsNullOrWhiteSpace(token.Reason))
        {
            Assert.Equal(Color.Parse(value), token.Color);
        }
        else
        {
            Assert.NotEqual(Color.Parse(value), token.Color); // a reason is only for a value that differs
        }
    }

    [Fact]
    public void Both_themes_define_the_same_tokens_once_each()
    {
        var light = KitaraLight.Tokens.Select(t => t.Key).ToList();
        var dark = KitaraDark.Tokens.Select(t => t.Key).ToList();

        Assert.Equal(light.Count, light.Distinct().Count());
        Assert.Equal(dark.Count, dark.Distinct().Count());
        Assert.Equal(light.Order(StringComparer.Ordinal), dark.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_factory_player_bar_rows_are_tokens()
    {
        // Spot checks against the table, written out by hand, so a misread table fails too.
        Assert.Equal(Color.Parse("#3C3C3C"), ColorOf(Light, "K.Caption"));
        Assert.Equal(Color.Parse("#C8C8C8"), ColorOf(Light, "K.PlayerBg"));
        Assert.Equal(Color.Parse("#EBEBEB"), ColorOf(Light, "K.PlayerDisplay"));
        Assert.Equal(Color.Parse("#C1C1C1"), ColorOf(Light, "K.PlayerTrack"));
        Assert.Equal(Color.Parse("#646464"), ColorOf(Light, "K.PlayerFill"));
    }

    [Fact]
    public void Kitara_Dark_has_the_cyan_accent_and_a_flat_near_black_player_bar()
    {
        // Spot checks against the table, written out by hand.
        Assert.Equal(Color.Parse("#141414"), ColorOf(Dark, "K.Caption"));
        Assert.Equal(Color.Parse("#292929"), ColorOf(Dark, "K.ContentBg"));
        Assert.Equal(Color.Parse("#B6B6B6"), ColorOf(Dark, "K.ListFg"));
        Assert.Equal(Color.Parse("#1BA1E2"), ColorOf(Dark, "K.ListSelectionBg"));
        Assert.Equal(Color.Parse("#141414"), ColorOf(Dark, "K.PlayerBg"));
        Assert.Equal(Color.Parse("#E6E6E6"), ColorOf(Dark, "K.PlayerControl"));
        Assert.Equal(Color.Parse("#1BA1E2"), ColorOf(Dark, "K.PlayerControlHighlight"));
        Assert.Equal(Color.Parse("#1BA1E2"), ColorOf(Dark, "K.PlayerFill"));
    }

    /// <summary>Body text and the background it is drawn on, in each place that shows it, in both themes.</summary>
    public static TheoryData<string, string, string> BodyTextPairs()
    {
        var pairs = new[]
        {
            ("K.ContentFg", "K.ContentBg"),
            ("K.ListFg", "K.ListBg"),
            ("K.ListFg", "K.ListAltBg"),
            ("K.ListFg", "K.ListHoverBg"),
            ("K.PanelListFg", "K.PanelListBg"),
            ("K.PanelListFg", "K.PanelListHoverBg"),
            ("K.PlayingFg", "K.ListBg"),
            ("K.PlayingFg", "K.ListAltBg"),
            ("K.PlayingFg", "K.PanelListBg"),
            ("K.MessageFg", "K.MessageBg"),
            ("K.PlayerDisplayFg", "K.PlayerDisplay"),
            ("K.ContentFg", "K.PreferencesBg"),
        };
        var data = new TheoryData<string, string, string>();
        foreach (var theme in new[] { Light, Dark })
        {
            foreach (var (fg, bg) in pairs) data.Add(theme, fg, bg);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(BodyTextPairs))]
    public void Body_text_has_a_contrast_of_at_least_4_5_to_1(string theme, string foreground, string background)
    {
        var ratio = ContrastRatio(ColorOf(theme, foreground), ColorOf(theme, background));

        Assert.True(ratio >= 4.5, $"{theme}: {foreground} on {background} is {ratio:F2}:1");
    }

    [Fact]
    public void The_contrast_ratio_matches_known_pairs()
    {
        Assert.Equal(21.0, ContrastRatio(Colors.Black, Colors.White), 2);
        Assert.Equal(1.0, ContrastRatio(Color.Parse("#777777"), Color.Parse("#777777")), 2);
        Assert.Equal(4.48, ContrastRatio(Color.Parse("#777777"), Colors.White), 2); // the well-known near miss
    }

    /// <summary>The WCAG 2 contrast ratio of two opaque colours.</summary>
    private static double ContrastRatio(Color a, Color b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);

        static double Luminance(Color c) => (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));

        static double Channel(byte value)
        {
            var s = value / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
    }

    [AvaloniaFact]
    public void The_app_holds_Kitara_Light_in_the_light_scope_and_Kitara_Dark_in_the_dark_scope()
    {
        var dictionaries = Application.Current!.Resources.ThemeDictionaries;
        Assert.Equal(2, dictionaries.Count);

        foreach (var (variant, tokens) in new[] { (ThemeVariant.Light, KitaraLight.Tokens), (ThemeVariant.Dark, KitaraDark.Tokens) })
        {
            var scope = new ThemeVariantScope { RequestedThemeVariant = variant };
            var window = new Window { RequestedThemeVariant = ThemeVariant.Dark, Content = scope };
            window.Show();
            foreach (var token in tokens)
            {
                Assert.True(scope.TryFindResource(token.Key, scope.ActualThemeVariant, out var resource), $"{token.Key} is not found in the {variant} scope");
                Assert.Equal(token.Color, Assert.IsType<SolidColorBrush>(resource).Color);
            }
            window.Close();
        }
    }

    [GeneratedRegex("""(?:"|\{DynamicResource\s+)(K\.[A-Za-z0-9]+)(?:"|\})""")]
    private static partial Regex ResourceKey();

    /// <summary>Every <c>K.*</c> resource key the product's XAML and code name (both are copied beside the tests).</summary>
    private static SortedSet<string> KeysTheUiUses()
    {
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Localisation", "ProductXaml"), "*.axaml", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Theme", "ProductSource"), "*.cs", SearchOption.AllDirectories));
        return new SortedSet<string>(files.SelectMany(f => ResourceKey().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)), StringComparer.Ordinal);
    }

    [AvaloniaFact]
    public void Every_resource_key_the_UI_uses_has_a_value_in_both_themes()
    {
        var keys = KeysTheUiUses();
        Assert.Contains("K.ListSelectionBg", keys); // named in code only
        Assert.Contains("K.PlayerFill", keys); // named in XAML only

        var folder = TestMedia.TempFolder();
        var settings = SettingsStore.Open(folder, NullLogger<SettingsStore>.Instance);
        MainWindow? window = null;
        try
        {
            window = new MainWindow { Settings = settings };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var scope = window.GetVisualDescendants().OfType<ThemeVariantScope>().First();
            foreach (var theme in new[] { BuiltInTheme.KitaraLight, BuiltInTheme.KitaraDark })
            {
                ActiveTheme.Show(Application.Current!.Resources, theme);
                Assert.Equal(theme == BuiltInTheme.KitaraDark ? ThemeVariant.Dark : ThemeVariant.Light, scope.ActualThemeVariant);
                Assert.All(keys, key => Assert.True(scope.TryFindResource(key, scope.ActualThemeVariant, out _), $"{key} has no value in {theme}"));
            }
        }
        finally
        {
            ActiveTheme.Show(Application.Current!.Resources, BuiltInTheme.KitaraLight);
            window?.Close();
            settings.Dispose();
            Directory.Delete(folder, recursive: true);
        }
    }
}
