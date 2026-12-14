using System.Text.RegularExpressions;

namespace Kitara.App.Tests.Localisation;

/// <summary>
/// No user-visible text is written in the product's XAML: texts, captions, titles and tooltips
/// come from the string resources (<c>{x:Static l:Strings.Name}</c>) or from bindings.
/// </summary>
/// <remarks>The product's <c>.axaml</c> files are copied beside the tests (Kitara.App.Tests.csproj).</remarks>
public sealed partial class XamlStringsTests
{
    [GeneratedRegex("""\b(Text|Content|Title|ToolTip\.Tip|Header|Watermark|PlaceholderText)="(?!\{)([^"]*\p{L}[^"]*)""")]
    private static partial Regex LiteralText();

    [Fact]
    public void No_XAML_file_holds_a_literal_text()
    {
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Localisation", "ProductXaml"), "*.axaml", SearchOption.AllDirectories);

        Assert.NotEmpty(files);
        Assert.All(files, file =>
            Assert.Empty(LiteralText().Matches(File.ReadAllText(file)).Select(m => $"{Path.GetFileName(file)}: {m.Value}")));
    }
}
