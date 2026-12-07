namespace Kitara.Audio;

/// <summary>An interleaved f32 output format. A sample rate of 0 in a request means the device's own rate.</summary>
public readonly record struct AudioFormat(int SampleRate, int Channels);

public enum AudioOutputError
{
    None,
    NoOutputDevice,
    DeviceLost,
    DeviceFailed,
    FormatUnsupported,
    NotOpen,
}

/// <summary>The typed result of an output operation.</summary>
public readonly record struct AudioOutputResult(AudioOutputError Error, AudioFormat Format = default)
{
    public bool Succeeded => Error == AudioOutputError.None;
}

public sealed class AudioOutputErrorEventArgs(AudioOutputError error, string message) : EventArgs
{
    public AudioOutputError Error { get; } = error;

    public string Message { get; } = message;
}
