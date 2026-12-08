using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Kitara.App.Theme;

namespace Kitara.App.Tests.Theme;

/// <summary>
/// The token test (Look-and-feel fidelity bar, Q7): every Kitara Light token equals its row in the
/// factory skin table, or carries a recorded reason.
/// </summary>
/// <remarks>
/// <c>default-skin-elements.tsv</c> beside this file is a verbatim copy of
/// <c>docs/spec/data/default-skin-elements.tsv</c> in the musicbee-clone spec repository (commit
/// 15576d8): the factory skin <c>MusicBee3</c> decoded into colours, one element per row, columns
/// <c>element bg bg2 fg fg2 bdr value</c>. The spec repository is not available in CI, so the copy is committed.
/// </remarks>
public sealed class KitaraLightTokenTests
{
    private static readonly Dictionary<string, Dictionary<SkinColumn, string>> Skin = LoadSkinTable();

    private static Dictionary<string, Dictionary<SkinColumn, string>> LoadSkinTable()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Theme", "default-skin-elements.tsv");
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

    public static TheoryData<string> TokenKeys() => [.. KitaraLight.Tokens.Select(t => t.Key)];

    [Theory]
    [MemberData(nameof(TokenKeys))]
    public void Each_token_equals_its_factory_skin_row_or_carries_a_reason(string key)
    {
        var token = KitaraLight.Tokens.Single(t => t.Key == key);
        if (token.Row is not { } row)
        {
            Assert.False(string.IsNullOrWhiteSpace(token.Reason), $"{key} names no skin row, so it needs a recorded reason");
            return;
        }

        Assert.True(Skin.TryGetValue(row.Element, out var columns), $"{key}: the factory skin has no element {row.Element}");
        Assert.True(columns.TryGetValue(row.Column, out var value), $"{key}: {row.Element} has no {row.Column} value");
        if (string.IsNullOrWhiteSpace(token.Reason))
        {
            Assert.Equal(Color.Parse(value), token.Color);
        }
    }

    [Fact]
    public void The_factory_player_bar_rows_are_tokens()
    {
        // Spot checks against the table, written out by hand (the spec names these values).
        Assert.Equal(Color.Parse("#3C3C3C"), KitaraLight.Tokens.Single(t => t.Key == "K.Caption").Color);
        Assert.Equal(Color.Parse("#C8C8C8"), KitaraLight.Tokens.Single(t => t.Key == "K.PlayerBg").Color);
        Assert.Equal(Color.Parse("#EBEBEB"), KitaraLight.Tokens.Single(t => t.Key == "K.PlayerDisplay").Color);
        Assert.Equal(Color.Parse("#C1C1C1"), KitaraLight.Tokens.Single(t => t.Key == "K.PlayerTrack").Color);
        Assert.Equal(Color.Parse("#646464"), KitaraLight.Tokens.Single(t => t.Key == "K.PlayerFill").Color);
    }

    [AvaloniaFact]
    public void Only_Kitara_Light_is_defined_and_the_app_resolves_every_token_in_the_light_scope()
    {
        var app = Application.Current!;
        Assert.Equal([ThemeVariant.Light], app.Resources.ThemeDictionaries.Keys);

        var scope = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Light };
        var window = new Window { RequestedThemeVariant = ThemeVariant.Dark, Content = scope };
        window.Show();
        foreach (var token in KitaraLight.Tokens)
        {
            Assert.True(scope.TryFindResource(token.Key, scope.ActualThemeVariant, out var resource), $"{token.Key} is not found in the Kitara Light scope");
            Assert.Equal(token.Color, Assert.IsType<SolidColorBrush>(resource).Color);
        }
        window.Close();
    }
}
