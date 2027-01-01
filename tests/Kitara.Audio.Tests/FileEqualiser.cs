namespace Kitara.Audio.Tests;

/// <summary>The equaliser of a file, whose curve the test sets.</summary>
public sealed class FileEqualiser : IFileEqualiser
{
    public EqualiserCurve? Curve { get; set; }
}
