using System.Text;
using System.Xml.Linq;
using Jeffijoe.MessageFormat;
using Jeffijoe.MessageFormat.Parsing;

namespace Kitara.App.Tests.Localisation;

/// <summary>
/// Kitara's English resource files, read as translators get them: every string has a value and a
/// comment for translators, and every string is a valid ICU message.
/// </summary>
/// <remarks>The product's <c>.resx</c> files are copied beside the tests (Kitara.App.Tests.csproj).</remarks>
public sealed class ResourceFilesTests
{
    public static TheoryData<string> Files { get; } = new(["Strings.resx", "CommandLabels.resx", "MenuLabels.resx"]);

    private static IReadOnlyList<(string Key, string Value, string? Comment)> Read(string file) =>
        [.. XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Localisation", "Product", file))
            .Root!.Elements("data")
            .Select(data => ((string)data.Attribute("name")!, (string?)data.Element("value") ?? "", (string?)data.Element("comment")))];

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_string_has_an_English_value_and_a_comment_for_translators(string file)
    {
        var strings = Read(file);

        Assert.NotEmpty(strings);
        Assert.All(strings, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Value), $"{file}: {s.Key} has no value");
            Assert.False(string.IsNullOrWhiteSpace(s.Comment), $"{file}: {s.Key} has no comment");
        });
        Assert.Equal(strings.Count, strings.Select(s => s.Key).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_string_is_an_ICU_message_that_formats(string file)
    {
        var formatter = new MessageFormatter(useCache: false, culture: System.Globalization.CultureInfo.GetCultureInfo("en-GB"));

        Assert.All(Read(file), s =>
        {
            var arguments = Arguments(s.Value).Distinct().ToDictionary(name => name, object? (_) => 2, StringComparer.Ordinal);
            var formatted = formatter.FormatMessage(s.Value, arguments);
            Assert.DoesNotContain("{", formatted);
            // A string without arguments is shown as it is, so it must read the same formatted.
            if (arguments.Count == 0) Assert.Equal(s.Value, formatted);
        });
    }

    /// <summary>The argument names a message uses, at any depth.</summary>
    internal static IEnumerable<string> Arguments(string message)
    {
        var parser = new PatternParser(new LiteralParser());
        foreach (var request in parser.Parse(new StringBuilder(message)))
        {
            yield return request.Variable;
            if (request.FormatterArguments is not { } arguments) continue;
            foreach (var nested in NestedMessages(arguments)) foreach (var name in Arguments(nested)) yield return name;
        }
    }

    // The sub-messages of a plural or select argument: the text inside each case's braces.
    private static IEnumerable<string> NestedMessages(string cases)
    {
        var depth = 0;
        var start = -1;
        for (var i = 0; i < cases.Length; i++)
        {
            if (cases[i] == '{' && depth++ == 0) start = i + 1;
            else if (cases[i] == '}' && --depth == 0) yield return cases[start..i];
        }
    }
}
