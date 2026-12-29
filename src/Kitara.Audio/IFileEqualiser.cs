namespace Kitara.Audio;

/// <summary>
/// The equaliser of one file. Whoever opens the file decides its curve and keeps the right to change it: the engine asks for it as the
/// file goes to its deck, and again at each <see cref="IAudioEngine.UpdateEqualiser"/>, for as long as anything of the file can be heard.
/// </summary>
public interface IFileEqualiser
{
    /// <summary>The curve, or null for off. Read on any thread, and not to wait for anything.</summary>
    EqualiserCurve? Curve { get; }
}
