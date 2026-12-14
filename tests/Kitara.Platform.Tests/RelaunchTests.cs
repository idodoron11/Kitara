namespace Kitara.Platform.Tests;

public sealed class RelaunchTests
{
    [Fact]
    public void Kitara_starts_again_from_the_same_executable_with_the_same_arguments()
    {
        var start = Relaunch.StartInfo("/opt/kitara/Kitara", ["--library", "/music lib", "a b.flac"]);

        Assert.Equal("/opt/kitara/Kitara", start.FileName);
        Assert.Equal(["--library", "/music lib", "a b.flac"], start.ArgumentList);
        Assert.False(start.UseShellExecute);
    }

    [Fact]
    public void Without_arguments_it_starts_with_none() =>
        Assert.Empty(Relaunch.StartInfo(@"C:\Kitara\Kitara.exe", []).ArgumentList);
}
