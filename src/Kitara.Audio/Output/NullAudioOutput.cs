namespace Kitara.Audio;

/// <summary>
/// miniaudio's null backend: a real device thread that consumes frames in real time and makes no
/// sound. For lifecycle tests on machines without an audio device (CI), and for the random-playback tool.
/// </summary>
public sealed class NullAudioOutput() : NativeAudioOutput(NativeMethods.BackendNull);
