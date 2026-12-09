namespace Kitara.Fields.Tests;

public sealed class DependencyTests
{
    [Fact]
    public void Fields_references_only_the_dotnet_runtime()
    {
        var references = typeof(FieldRegistry).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => name != "netstandard" && !name.StartsWith("System", StringComparison.Ordinal));

        Assert.Empty(references);
    }
}
