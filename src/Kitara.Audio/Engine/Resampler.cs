using FFmpeg.AutoGen;

namespace Kitara.Audio;

/// <summary>
/// Changes the rate of one file's interleaved f32 frames, so that files played one after the other still
/// join. A resampler takes what is before and after its input for silence, which bends the first and
/// last milliseconds and is heard as a click where the sound goes on in the next file. This one gives
/// it a prediction of what is there instead, and gives back exactly the frames that belong to the file.
/// </summary>
internal sealed unsafe class Resampler : IDisposable
{
    /// <summary>Frames that a prediction is made from.</summary>
    private const int Window = 1024;

    /// <summary>More than the resampler's filter reaches to either side.</summary>
    private const int MinimumMargin = 512;

    private readonly int _inputRate, _outputRate, _channels;
    private readonly int _margin; // frames predicted on either side
    private readonly int _marginOutput; // what becomes of them
    private readonly float[] _window; // the first frames until there are enough of them, then the latest
    private SwrContext* _swr;
    private int _inWindow;
    private bool _hasBegun;
    private long _input;  // frames of the file taken
    private long _output; // and given
    private int _toDrop;  // frames of the prediction still to come out

    private Resampler(SwrContext* swr, int inputRate, int outputRate, int channels)
    {
        _swr = swr;
        (_inputRate, _outputRate, _channels) = (inputRate, outputRate, channels);
        // Whole periods of the two rates, where there are short ones: the file's own frames then come out just where they would without a margin.
        var period = inputRate / (int)ffmpeg.av_gcd(inputRate, outputRate);
        _margin = period > MinimumMargin * 8 ? MinimumMargin : (MinimumMargin + period - 1) / period * period;
        _marginOutput = (int)InOutput(_margin);
        _window = new float[Window * channels];
        _toDrop = _marginOutput;
    }

    /// <param name="soxr">With libsoxr, which FFmpeg must have; else swresample's own.</param>
    /// <param name="error">FFmpeg's, when it is null.</param>
    public static Resampler? Create(int inputRate, int outputRate, int channels, bool soxr, out int error)
    {
        AVChannelLayout layout;
        ffmpeg.av_channel_layout_default(&layout, channels);
        SwrContext* swr = null;
        error = ffmpeg.swr_alloc_set_opts2(&swr, &layout, AVSampleFormat.AV_SAMPLE_FMT_FLT, outputRate,
                                           &layout, AVSampleFormat.AV_SAMPLE_FMT_FLT, inputRate, 0, null);
        if (error >= 0 && soxr)
        {
            // Probed at load time (KitaraFFmpeg.Describe): av_opt_set alone accepts "soxr" even without libsoxr.
            error = ffmpeg.av_opt_set(swr, "resampler", "soxr", 0);
            if (error >= 0) error = ffmpeg.av_opt_set_int(swr, "precision", 28, 0);
        }

        if (error >= 0) error = ffmpeg.swr_init(swr);
        if (error >= 0) return new Resampler(swr, inputRate, outputRate, channels);
        ffmpeg.swr_free(&swr);
        return null;
    }

    private long InOutput(long inputFrames) => (((inputFrames * _outputRate * 2) / _inputRate) + 1) / 2;

    /// <summary>Forgets everything: another part of the file follows.</summary>
    /// <returns>FFmpeg's error, or not negative.</returns>
    public int Reset()
    {
        (_inWindow, _hasBegun, _input, _output, _toDrop) = (0, false, 0, 0, _marginOutput);
        return ffmpeg.swr_init(_swr); // which empties its delay line
    }

    /// <summary>Takes the file's next frames.</summary>
    /// <param name="output">Receives what is ready, from its start; replaced by a bigger one when that needs it.</param>
    /// <returns>Frames that are ready, or FFmpeg's error.</returns>
    public int Convert(ReadOnlySpan<float> input, ref float[] output)
    {
        _input += input.Length / _channels;
        if (_hasBegun)
        {
            Remember(input);
            return Run(input, ref output);
        }

        var first = Math.Min(input.Length, _window.Length - (_inWindow * _channels));
        input[..first].CopyTo(_window.AsSpan(_inWindow * _channels));
        _inWindow += first / _channels;
        return _inWindow < Window ? 0 : Begin(input[first..], ref output);
    }

    /// <summary>The file has ended: gives the frames that were held back.</summary>
    /// <inheritdoc cref="Convert"/>
    public int Finish(ref float[] output)
    {
        if (_input == 0) return 0;
        var all = new List<float>();
        var part = output;
        var frames = _hasBegun ? 0 : Begin([], ref part);
        for (var margin = Predict(backwards: false); frames >= 0; margin = [])
        {
            all.AddRange(part.AsSpan(0, frames * _channels));
            frames = Run(margin, ref part);
            if (frames == 0 && margin.Length == 0) break; // nothing is left inside
        }

        if (frames < 0) return frames;
        var surplus = (int)Math.Max(0, _output - InOutput(_input)); // the prediction's
        output = [.. all];
        return Math.Max(0, (output.Length / _channels) - surplus);
    }

    /// <summary>Starts with what precedes the window, the window and <paramref name="rest"/>.</summary>
    private int Begin(ReadOnlySpan<float> rest, ref float[] output)
    {
        _hasBegun = true;
        float[] all = [.. Predict(backwards: true), .. _window.AsSpan(0, _inWindow * _channels), .. rest];
        Remember(rest);
        return Run(all, ref output);
    }

    private void Remember(ReadOnlySpan<float> input)
    {
        if (input.Length > _window.Length) input = input[^_window.Length..];
        var kept = Math.Min(_inWindow * _channels, _window.Length - input.Length);
        _window.AsSpan((_inWindow * _channels) - kept, kept).CopyTo(_window);
        input.CopyTo(_window.AsSpan(kept));
        _inWindow = (kept + input.Length) / _channels;
    }

    /// <summary>The margin before what the window holds, or after it.</summary>
    private float[] Predict(bool backwards)
    {
        var margin = new float[_margin * _channels];
        var known = new double[_inWindow];
        var predicted = new double[_margin];
        for (var c = 0; c < _channels; c++)
        {
            for (var i = 0; i < known.Length; i++) known[i] = _window[(i * _channels) + c];
            if (backwards) Array.Reverse(known);
            LinearPrediction.Extend(known, predicted);
            if (backwards) Array.Reverse(predicted);
            for (var i = 0; i < predicted.Length; i++) margin[(i * _channels) + c] = (float)predicted[i];
        }

        return margin;
    }

    /// <param name="input">Empty at the end: what is still inside comes out.</param>
    private int Run(ReadOnlySpan<float> input, ref float[] output)
    {
        var inputFrames = input.Length / _channels;
        var capacity = ffmpeg.swr_get_out_samples(_swr, inputFrames) + 64;
        if (output.Length < capacity * _channels) output = new float[capacity * _channels];
        int frames;
        fixed (float* from = input)
        fixed (float* to = output)
        {
            byte* source = (byte*)from, target = (byte*)to;
            frames = ffmpeg.swr_convert(_swr, &target, capacity, input.IsEmpty ? null : &source, inputFrames);
        }

        if (frames <= 0) return frames;
        var dropped = Math.Min(_toDrop, frames);
        _toDrop -= dropped;
        frames -= dropped;
        if (dropped > 0) output.AsSpan(dropped * _channels, frames * _channels).CopyTo(output);
        _output += frames;
        return frames;
    }

    public void Dispose()
    {
        var swr = _swr;
        ffmpeg.swr_free(&swr);
        _swr = null;
    }
}
