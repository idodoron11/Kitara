using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Kitara.Audio;

/// <summary>
/// The product <see cref="IAudioEngine"/>: each file has a deck of the output, and a producer thread
/// ("kitara-producer") that decodes it with Kitara's FFmpeg and keeps that deck full. Two files can be
/// open: the one that plays, and beside it the one prepared to follow it or the one that still fades out. In shared mode the output opens at
/// the device's own rate and Kitara resamples to it; exclusively it opens at that of the file, or at the fixed one.
/// </summary>
public sealed partial class AudioEngine : IAudioEngine
{
    private const int Channels = 2;

    /// <summary>
    /// How much is decoded at a time, and so what a file or a new place plays from until its producer has
    /// given more: 100 ms. A flush of the output brings no more than that to a full deck.
    /// </summary>
    private const int ChunksPerSecond = 10;

    /// <summary>How long a producer may take to end before its file is left behind, which it then closes itself: longer than any read that doesn't hang.</summary>
    private static readonly TimeSpan ReadingLimit = TimeSpan.FromMilliseconds(100);

    private readonly DiskPatience _patience;
    private readonly IAudioOutput _output;
    private readonly ILogger<AudioEngine> _logger;
    private volatile OpenedFile? _file; // the open one; changes under _positionLock, and while a producer runs under _endLock too
    private OpenedFile? _next; // in the other deck
    private volatile OpenedFile? _fading; // or this: the one before the open one, still heard beside it or closed by now
    private Loading? _loading; // what is still being opened for that, or waits to be put there
    private Loading? _opening; // what Open or Prepare asked for, until FinishOpening
    private Loading? _late; // the last of those that the disk held up
    private readonly long[] _written = new long[2]; // frames written to each deck since the output opened; its producer's while that runs
    private volatile int _fadesOut; // asked for so far
    private volatile bool _isCut; // the last one is over in milliseconds, and something waits for that
    private int _fadesReported; // of those; the open file's producer's
    private volatile int _sampleRate;
    private long _bufferLength = BufferLengths.Normal.Ticks; // the controlling thread's to change
    private bool _isRunning; // the output was started and not stopped, as far as the controlling thread knows
    private TimeSpan? _heldPosition; // while the output changes; under _positionLock

    private readonly Lock _equaliserLock = new();
    private readonly IFileEqualiser?[] _equalisers = new IFileEqualiser?[2]; // of the file in each deck, or the last there

    // Whether the end of the open file is where the next one joins or an end to report is one decision.
    private readonly Lock _endLock = new();
    private bool _joins; // until FollowJoin, also when it has joined
    private Overlap? _overlap; // how it joins, while it does; null for directly after the end

    private readonly Lock _lengthLock = new();
    private readonly List<Thread> _fileThreads = []; // that open a file, count its length or were left with it, also for earlier files; the controlling thread's

    private readonly Lock _positionLock = new();

    /// <param name="time">What times the waits for a device that is not free yet.</param>
    /// <param name="patience">
    /// How long a call waits for a disk. After that it goes on without: the disk is left to a thread of its own, and what comes from it is heard when it comes.
    /// Null for as long as it takes, which a disk that hangs then holds up.
    /// </param>
    public AudioEngine(IAudioOutput output, ILogger<AudioEngine> logger, TimeProvider? time = null, TimeSpan? patience = null)
    {
        _patience = new DiskPatience(patience ?? Timeout.InfiniteTimeSpan);
        _time = time ?? TimeProvider.System;
        _output = output;
        _logger = logger;
        _output.DeviceLost += OnDeviceLost;
        _output.Error += OnOutputError;
        _output.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    public event EventHandler? Ended;

    public event EventHandler? Joined;

    public event EventHandler<AudioFailedEventArgs>? Failed;

    public event EventHandler<AudioFileInfo>? DurationChanged;

    public event EventHandler? FadedOut;

    public event EventHandler? DefaultDeviceChanged;

    public TimeSpan BufferLength
    {
        get => new(Volatile.Read(ref _bufferLength));
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, BufferLengths.Normal);
            if (value == BufferLength) return;
            Volatile.Write(ref _bufferLength, value.Ticks);
            // The producers see to their decks. One that no file is in gives its memory back here.
            if (_file is not { } file || _next is not null || _fading is { HasLeftDeck: false }) return;
            _output.Flush([], 1 - file.Deck);
            _output.ResizeDeck(BufferLengths.Normal, 1 - file.Deck);
        }
    }

    /// <summary>For tests: called before a file is read on or searched, with its path, on the thread that reads it. As long as it doesn't return, the source hangs.</summary>
    internal Action<string>? Reading { get; set; }

    /// <summary>For tests: likewise, before a file is opened.</summary>
    internal Action<string>? Opening { get; set; }

    /// <summary>For tests: called with its path after some of a file was decoded, on that thread, before the frames go anywhere.</summary>
    internal Action<string>? Decoded { get; set; }

    /// <summary>For tests: as <see cref="DiskPatience.Each"/>.</summary>
    internal TimeSpan Patience { set => _patience.Each = value; }

    public bool IsFadedOut => _output.IsFadedOut;

    public bool HasEnded => _file?.Producer.HasEnded ?? false;

    public bool IsHeldUp => _file?.Producer is { IsLate: true, IsEndMarked: false }; // not when it failed

    public TimeSpan Position
    {
        get
        {
            // Under the lock the file keeps its deck.
            lock (_positionLock)
            {
                if (_file is not { } file) return TimeSpan.Zero;
                if (_heldPosition is { } held) return held;
                return new TimeSpan((long)((Int128)FrameIn(file) * TimeSpan.TicksPerSecond / _sampleRate));
            }
        }
    }

    public AudioOpenResult Open(string path, IFileEqualiser? equaliser = null)
    {
        CloseAll(); // a file that was left with a hanging disk holds up no other
        return Await(StartLoading(path, reading =>
        {
            var opened = OpenDecoder(path, reading, out var decoder);
            return (opened, decoder is null ? null : new OpenedFile(this, path, opened.File!, decoder, deck: 0, outputRate: 0, reading, equaliser)); // the output says at which rate
        }));
    }

    /// <summary>
    /// Gives what was asked for some time to open: little when its drive is known to hang, as several files of that can be asked for quickly. On Linux and macOS all drives
    /// have one root, so there a file of another drive has little time meanwhile too; asking which drive it is on can hang itself.
    /// </summary>
    private AudioOpenResult Await(Loading opening)
    {
        _opening = opening;
        var hangs = _late is { Opened.IsCompleted: false } late && Path.GetPathRoot(late.Path) == Path.GetPathRoot(opening.Path);
        _patience.Wait(opening.Opened.Wait, hangs ? _patience.Part(10) : null);
        if (!opening.Opened.IsCompleted)
        {
            _late = opening;
            LogOpenLate(_logger, opening.Path);
        }

        return FinishOpening();
    }

    public AudioOpenResult FinishOpening()
    {
        if (_opening is not { } opening) throw new InvalidOperationException("Nothing was to be opened.");
        if (!opening.Opened.IsCompleted) return AudioOpenResult.OnItsWay;
        _opening = null;
        var opened = opening.Opened.Result;
        if (opening.File is not { } file) return opened;
        if (_file is null) return OpenOutputFor(opening.Take()!, opened);
        if (_fading is { HasLeftDeck: false } || !HasRateFor(file)) _loading = opening; // its deck is still heard, or the output runs at another rate, until the switch
        else PutInDeck(opening.Take()!, isUrgent: true);
        return opened;
    }

    /// <summary>Opens the output for the file and makes that the open one.</summary>
    private AudioOpenResult OpenOutputFor(OpenedFile file, AudioOpenResult opened)
    {
        var output = OpenOutput(FindOutputDevice(), file.Info.SampleRate, (device, rate, isExclusive) => _output.Open(new AudioFormat(rate, Channels, isExclusive), device));
        if (!output.Succeeded)
        {
            file.Decoder.Dispose();
            return OpenFailed(file.Path, new AudioOpenResult(ErrorOf(output), opened.File, $"The output device could not be opened ({output.Error})."));
        }

        var configured = ConfigureDecoder(file.Path, file.Decoder, output.Format.SampleRate);
        if (!configured.Succeeded)
        {
            CloseOutput();
            return OpenFailed(file.Path, configured);
        }

        _sampleRate = output.Format.SampleRate;
        Array.Clear(_written);
        GiveDeckEqualiser(file);

        // Fill the deck before returning (its first second, however long the buffer is to be), so the first frame is ready the moment Play starts the output.
        // A file that fails here (damaged from its first frames) fails the open rather than play.
        var producer = file.Producer = file.ReadOn(_sampleRate);
        producer.Start(producer.Prefill, waits: true);
        if (!producer.WaitForFirst(_patience))
        {
            producer.BeLate();
        }
        else if (producer.Failure is { } failure)
        {
            producer.StopAndJoin();
            CloseOutput();
            file.Decoder.Dispose();
            _sampleRate = 0;
            return OpenFailed(file.Path, failure);
        }

        lock (_positionLock) _file = file;
        producer.GoOn();
        CountLengthIfEstimated(file);
        return opened;
    }

    private AudioOpenResult OpenDecoder(string path, CancellationTokenSource reading, out FFmpegDecoder? decoder)
    {
        Opening?.Invoke(path);
        var opened = FFmpegDecoder.Open(path, reading.Token, out decoder);
        return opened.Succeeded ? opened : OpenFailed(path, opened);
    }

    /// <summary>Has the decoder make frames for the output, or disposes it.</summary>
    private AudioOpenResult ConfigureDecoder(string path, FFmpegDecoder decoder, int outputRate)
    {
        var configured = decoder.ConfigureOutput(outputRate, Channels);
        if (!configured.Succeeded)
        {
            decoder.Dispose();
            return configured;
        }

        var info = decoder.Info;
        LogFileOpened(_logger, path, info.Codec, info.SampleRate, info.Channels, info.Duration, outputRate, decoder.ResamplerName);
        return configured;
    }

    /// <summary>Opens <paramref name="path"/> for an output that is open and decodes its first frames, touching nothing that plays. Any thread.</summary>
    private AudioOpenResult Load(string path, IFileEqualiser? equaliser, int deck, Func<int, int> rateFor, CancellationTokenSource reading, out OpenedFile? file)
    {
        file = null;
        var opened = OpenDecoder(path, reading, out var decoder);
        if (!opened.Succeeded) return opened;
        var outputRate = rateFor(decoder!.Info.SampleRate);
        var configured = ConfigureDecoder(path, decoder, outputRate);
        if (!configured.Succeeded) return OpenFailed(path, configured);
        var loaded = new OpenedFile(this, path, opened.File!, decoder, deck, outputRate, reading, equaliser);
        if (loaded.Producer.DecodeFirst() is { } failed)
        {
            decoder.Dispose();
            return OpenFailed(path, failed);
        }

        file = loaded;
        return opened;
    }

    /// <summary>Puts a loaded file in its deck, which is free, and has the rest of it follow.</summary>
    /// <param name="isUrgent">It is to be heard now, so its first frames are there when this returns, unless the disk holds them up.</param>
    private void PutInDeck(OpenedFile file, bool isUrgent)
    {
        file.StartWritten = _written[file.Deck];
        GiveDeckEqualiser(file); // before its frames, so the first has it
        if (file.Producer.OutputRate == _sampleRate && !file.WaitsToBeOpened)
        {
            file.Producer.FlushOutput();
            file.Producer.Start();
        }
        else
        {
            // The output has changed since it was loaded.
            _output.Flush([], file.Deck);
            file.ReadAgain(_sampleRate);
            file.Producer.Start(file.Producer.OpenAgain);
            if (isUrgent && !file.Producer.WaitForFirst(_patience)) file.Producer.BeLate();
        }

        _next = file;
        CountLengthIfEstimated(file);
    }

    public AudioOpenResult Prepare(string path, IFileEqualiser? equaliser = null)
    {
        var open = OpenFileToFollow();
        open.DropPlace();
        CancelLengthCount(open); // from here on a length is of the prepared file
        var (deck, rate) = (1 - open.Deck, RateForFiles());
        return Await(StartLoading(path, reading => (Load(path, equaliser, deck, rate, reading, out var file), file)));
    }

    public Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser = null)
    {
        var open = OpenFileToFollow();
        var (deck, rate, fading) = (1 - open.Deck, RateForFiles(), _fading);
        _loading = StartLoading(path, reading =>
        {
            var opened = Load(path, equaliser, deck, rate, reading, out var file);
            try
            {
                if (file is not null) fading?.WaitUntilDeckIsLeft(reading.Token);
            }
            catch (OperationCanceledException)
            {
                // It is dropped, and closed with that.
            }

            return (opened, file);
        });
        return _loading.Opened;
    }

    /// <summary>Has a thread of its own open a file, so that a slow disk holds up nothing.</summary>
    private Loading StartLoading(string path, Func<CancellationTokenSource, (AudioOpenResult Opened, OpenedFile? File)> load)
    {
        var loading = new Loading(path);
        StartFileThread("kitara-prepare", () =>
        {
            (AudioOpenResult Opened, OpenedFile? File) loaded;
            try
            {
                loaded = load(loading.Reading);
            }
            catch (Exception ex)
            {
                loaded = (OpenFailed(path, AudioOpenResult.Failed(AudioError.CorruptFile, ex.Message)), null);
            }

            loading.Finish(loaded.Opened, loaded.File);
        });
        return loading;
    }

    /// <summary>The open file, once the deck beside it is free for another.</summary>
    private OpenedFile OpenFileToFollow()
    {
        if (_file is null) throw new InvalidOperationException("Only while a file is open can another be prepared.");
        KeepFromJoining();
        DropPrepared();
        return _file;
    }

    public bool CanJoinPrepared => (_next ?? _loading?.File) is not { } file || HasRateFor(file);

    public void JoinPrepared(Crossfade? crossfade = null)
    {
        if (_file is not { } open) throw new InvalidOperationException("Nothing is prepared.");
        if (!CanJoinPrepared) throw new InvalidOperationException("The output has to change its rate first.");
        if (_next is null)
        {
            var file = _loading?.Take() ?? throw new InvalidOperationException("Nothing is prepared.");
            _loading = null;
            file.WaitsToJoin = true;
            PutInDeck(file, isUrgent: false);
        }

        LetPreparedStart(open, crossfade is null ? null : OverlapOf(open, crossfade));
    }

    /// <summary>Has the file in the other deck start by itself, with <paramref name="overlap"/> or at the end of the open one.</summary>
    private void LetPreparedStart(OpenedFile open, Overlap? overlap)
    {
        lock (_endLock)
        {
            if (_joins && _overlap == overlap) return;
            if (!HoldJoin()) return; // it has started the other way: FollowJoin is next
            open.Producer.TakeBackEnd(); // when that has come already, the next file goes on at once
            (_joins, _overlap) = (true, overlap);
            if (overlap is null) _output.SetJoin(true);
            else _output.SetOverlappingJoin(overlap.Start, overlap.Frames, overlap.FadeInFrames);
        }
    }

    /// <summary>Where a crossfade out of the open file begins; null when its length is not known.</summary>
    private Overlap? OverlapOf(OpenedFile open, Crossfade crossfade)
    {
        TimeSpan length;
        lock (_lengthLock) length = open.Info.Duration;
        if (length <= TimeSpan.Zero) return null;
        var frames = FramesIn(crossfade.Period);
        var start = open.StartWritten + FramesIn(length) - frames - open.StartFrame;
        // After a seek the start can lie before all that the deck was ever given.
        var missed = Math.Max(0, -start);
        return new Overlap(start + missed, (int)Math.Max(0, frames - missed), (int)FramesIn(crossfade.FadeIn));
    }

    public Task EndCrossfadeAsync()
    {
        if (_fading is not { HasLeftDeck: false } fading) return Task.CompletedTask;
        _output.EndOverlap();
        return fading.LeftDeck;
    }

    public bool IsCrossfadeHeldUp => _fading is { HasLeftDeck: false } fading && _output.IsOverlapping && _output.ReadPosition(fading.Deck) >= Volatile.Read(ref _written[fading.Deck]);

    /// <summary>Once an overlap is over, frees the deck of the file that was heard beside the open one; that file's own producer may still wait for the disk. The open file's producer.</summary>
    private void FreeSilentDeck()
    {
        if (_fading is { HasLeftDeck: false } fading && !_output.IsOverlapping) fading.LeaveDeck();
    }

    public void CrossfadeToPrepared(Crossfade crossfade)
    {
        if (_fading is { HasLeftDeck: false }) throw new InvalidOperationException("The file before the open one is still heard.");
        if (!CanJoinPrepared) throw new InvalidOperationException("The output has to change its rate first.");
        if (_next is null && _loading?.Take() is { } waiting)
        {
            _loading = null;
            PutInDeck(waiting, isUrgent: true);
        }

        if (_file is not { } open || _next is null) throw new InvalidOperationException("Nothing is prepared.");
        TimeSpan length;
        lock (_lengthLock) length = open.Info.Duration;
        // After a seek the consumer can still be before the frames of the new place.
        var start = Math.Max(_output.ReadPosition(open.Deck), open.StartWritten);
        var frames = FramesIn(crossfade.Period);
        if (length > TimeSpan.Zero) frames = Math.Clamp(open.StartWritten + FramesIn(length) - open.StartFrame - start, 1, frames);
        LetPreparedStart(open, new Overlap(start, (int)frames, (int)FramesIn(crossfade.FadeIn)));
    }

    private long FramesIn(TimeSpan time) => (long)((Int128)time.Ticks * _sampleRate / TimeSpan.TicksPerSecond);

    public bool HoldJoin()
    {
        lock (_endLock)
        {
            if (!_joins) return true;
            if (_output.SetJoin(false) != _file!.Deck) return false;
            _joins = false;
            return true;
        }
    }

    /// <summary>From here on the open file stays the open one, until <see cref="JoinPrepared"/>: if the next has started already, that is it.</summary>
    private void KeepFromJoining()
    {
        if (!HoldJoin()) FollowJoin();
    }

    public bool HasJoined => _next is { } next && _output.PlayingDeck == next.Deck;

    public AudioFileInfo? FollowJoin()
    {
        if (!HasJoined) return null;
        var (old, next) = (_file!, _next!);
        if (_output.IsOverlapping)
        {
            CancelLengthCount(old); // a length is of the next file from here on
            MakeNextTheOpenFile(playNow: false);
            _fileThreads.Add(old.Producer.Thread!);
            (old.IsLeft, _fading) = (true, old);
        }
        else
        {
            old.StopReading();
            MakeNextTheOpenFile(playNow: false);
            LeaveFile(old);
        }

        lock (_lengthLock)
        {
            next.WaitsToJoin = false;
            return next.Info;
        }
    }

    public void PrepareSeek(TimeSpan position)
    {
        if (_file is null) return;
        KeepFromJoining();
        var file = _file;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        var waiting = file.Reader.TryFindInstead(position) ? file.Reader : null;
        if (file.Place is null)
        {
            // The decoder goes to the new place; what the deck holds of the old one plays meanwhile.
            if (waiting is null) file.Producer.MakeWay(_patience);
            var isEndKnown = file.Producer.IsEndMarked;
            file.Producer = file.Producer.WithoutDecoding();
            file.Producer.Start();
            // Nothing more comes of the old place. Before the search, which on a slow disk can take longer than what is left plays. The end of the file stays one.
            if (!isEndKnown) _output.MarkEndOfStream(file.Deck, isComplete: false);
        }

        LogSeek(_logger, position);
        if (waiting is not null)
        {
            file.Place = new PreparedPlace(waiting, FramesIn(position));
            return;
        }

        file.DropPlace();
        FindPlace(file, position, FramesIn(position));
    }

    /// <summary>Has a producer, which takes over the decoder, find another place in the file, and gives it some time for that.</summary>
    private void FindPlace(OpenedFile file, TimeSpan position, long frame)
    {
        var producer = file.ReadOn(_sampleRate, isInDeck: false);
        file.Place = new PreparedPlace(producer, frame);
        producer.StartToFind(position);
        if (!producer.WaitForFirst(_patience)) LogSeekLate(_logger, file.Path);
    }

    public AudioError SwitchToPrepared()
    {
        if (_file is { Place: { } place } file)
        {
            DropFading();
            file.Producer.StopAndJoin();
            (file.Producer, file.Place) = (place.Producer, null);
            lock (_positionLock) (file.StartFrame, file.StartWritten) = (place.Frame, _written[file.Deck]);
            // What is decoded takes the place of what the deck holds in one step: the device's next read
            // finds the new frames. The rest is left to the producer, so a slow disk doesn't hold up Play.
            file.Producer.EnterDeck();
            return AudioError.None;
        }

        if (!CanJoinPrepared) return SwitchAtItsRate();
        if (_next is null && _loading?.Take() is { } waiting)
        {
            _loading = null;
            DropFading();
            PutInDeck(waiting, isUrgent: true);
        }

        if (_file is not { } old || _next is null) throw new InvalidOperationException("Nothing is prepared.");
        MakeNextTheOpenFile(playNow: true);
        LeaveFile(old);
        return AudioError.None;
    }

    /// <summary>Takes the file that is still heard beside the open one away, at once: no click only when nothing sounds.</summary>
    private void DropFading()
    {
        if (_fading is not { } fading) return;
        _fading = null;
        if (fading.HasLeftDeck) return;
        _output.PlayDeck(_file!.Deck);
        fading.LeaveDeck();
    }

    private void MakeNextTheOpenFile(bool playNow)
    {
        lock (_endLock)
        lock (_positionLock)
        {
            if (playNow) _output.PlayDeck(_next!.Deck);
            (_file, _next, _joins, _overlap) = (_next, null, false, null);
        }
    }

    /// <summary>
    /// Has nothing more of the file go to its deck, and closes it; or, when its disk holds up its producer, leaves that to its producer, whose thread
    /// <see cref="Close"/> waits for.
    /// </summary>
    private void LeaveFile(OpenedFile file)
    {
        if (file.IsLeft) return;
        CancelLengthCount(file);
        file.DropPlace();
        if (file.Reader != file.Producer)
        {
            // That one only notices ends. The one that has the decoder, or waits for it, sees to the file.
            file.Producer.StopAndJoin();
            file.Producer = file.Reader;
        }

        var isStopped = file.Producer.LeaveFile();
        file.LeaveDeck();
        if (isStopped)
        {
            CloseFile(file);
            return;
        }

        file.Producer.CloseWhenStopped();
        if (!_patience.Wait(file.Producer.Thread!.Join, ReadingLimit)) _fileThreads.Add(file.Producer.Thread);
    }

    /// <summary>Closes a file whose producer has stopped.</summary>
    private void CloseFile(OpenedFile file)
    {
        CancelLengthCount(file);
        file.Decoder.Dispose();
        LogClosed(_logger, file.Path);
    }

    public void DropPrepared()
    {
        if (!HoldJoin()) return; // it plays: FollowJoin is next
        OpenedFile?[] dropped = [_opening?.Drop(), _loading?.Drop(), _next];
        (_opening, _loading, _next) = (null, null, null);
        foreach (var file in dropped)
        {
            if (file is not null) LeaveFile(file);
        }
    }

    private void CountLengthIfEstimated(OpenedFile file)
    {
        if (!file.Info.DurationEstimated || file.IsLengthCounted) return;
        file.IsLengthCounted = true;
        StartLengthCount(file);
    }

    private void CancelLengthCount(OpenedFile file)
    {
        lock (_lengthLock) file.LengthCount.Cancel();
    }

    /// <summary>Counts the exact length on a background thread and reports it unless the file was closed first.</summary>
    private void StartLengthCount(OpenedFile file) => StartFileThread("kitara-length-count", () =>
    {
        LogCountingLength(_logger, file.Path);
        var exact = FFmpegDecoder.PacketDuration(file.Path, file.Decoder.StreamIndex, file.LengthCount.Token);
        if (exact is null) return;
        // Under the lock, so Close cannot finish (and another file open) between the check and the event.
        lock (_lengthLock)
        {
            if (file.LengthCount.IsCancellationRequested) return;
            LogLengthCounted(_logger, file.Path, exact.Value);
            file.Info = file.Info with { Duration = exact.Value, DurationEstimated = false };
            if (!file.WaitsToJoin) DurationChanged?.Invoke(this, file.Info); // else FollowJoin gives it
        }
    });

    /// <summary>Starts a thread that opens a file, which Close waits for.</summary>
    private void StartFileThread(string name, Action run)
    {
        var thread = new Thread(() => run()) { IsBackground = true, Name = name }; // not a low priority: Start and Close wait for it
        _fileThreads.RemoveAll(other => !other.IsAlive);
        _fileThreads.Add(thread);
        thread.Start();
    }

    /// <summary>Waits until none of the threads that were to stop has its file open. Those that the disk holds up are left: they touch nothing but their file any more, and close it. This has a limit of its own, whatever was waited before: the output is closed next, which one that isn't held up may be using until it stops.</summary>
    private void JoinFileThreads()
    {
        var since = Stopwatch.GetTimestamp();
        foreach (var thread in _fileThreads)
        {
            if (_patience.IsEndless) thread.Join();
            else if (!thread.Join(Max(_patience.Part(1) - Stopwatch.GetElapsedTime(since), TimeSpan.Zero))) LogThreadLeft(_logger, thread.Name);
        }

        _fileThreads.Clear();

        static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    }

    public AudioError Play(TimeSpan fadeIn = default)
    {
        _isCut = false;
        _output.FadeIn(fadeIn);
        var error = Transport(_output.Start, LogStarted);
        _isRunning = error == AudioError.None;
        return error;
    }

    public void FadeOut(TimeSpan length)
    {
        if (_file?.Producer.IsLate == true) length = TimeSpan.Zero; // it is silent anyway, and whatever comes next isn't to wait for more of that
        _output.FadeOut(length);
        _isCut = length == TimeSpan.Zero;
        _fadesOut++; // after it: the producer then never takes the end of an earlier fade for this one's
    }

    public AudioError Pause()
    {
        LetDevicePlayOut();
        _isRunning = false;
        return Transport(_output.Stop, LogPaused);
    }

    /// <summary>Starts or stops the output (the decks keep their frames) and logs the result.</summary>
    private AudioError Transport(Func<AudioOutputResult> action, Action<ILogger, AudioOutputError> log)
    {
        if (_file is null) return AudioError.OutputFailed;
        var result = action();
        log(_logger, result.Error);
        return result.Succeeded ? AudioError.None : AudioError.OutputFailed;
    }

    public void Seek(TimeSpan position)
    {
        if (_file is null) return;
        PrepareSeek(position);
        SwitchToPrepared();
    }

    public void SetVolume(double gain) => _output.SetVolume(gain);

    public void UpdateEqualiser()
    {
        lock (_equaliserLock) // the curve asked for last is the one that stays, whoever asks at the same time
            for (var deck = 0; deck < _equalisers.Length; deck++) _output.SetEqualiser(_equalisers[deck]?.Curve, deck);
    }

    /// <summary>From here on the equaliser of the deck, in which nothing is heard now, is that of the file.</summary>
    private void GiveDeckEqualiser(OpenedFile file)
    {
        lock (_equaliserLock)
        {
            _equalisers[file.Deck] = file.Equaliser;
            _output.SetEqualiser(file.Equaliser?.Curve, file.Deck);
        }
    }

    public void Close()
    {
        var thread = Thread.CurrentThread;
        if (thread == _file?.Producer.Thread || thread == _next?.Producer.Thread || thread == _fading?.Producer.Thread || _fileThreads.Contains(thread))
            throw new InvalidOperationException("Close the engine from the controlling thread, not from an Audio event handler.");
        CloseAll();
        JoinFileThreads(); // last: the sound has stopped by now, also when a slow disk holds one up
    }

    /// <summary>As <see cref="Close"/>, but without waiting for the threads that a slow disk holds up.</summary>
    private void CloseAll()
    {
        _isCut = false;
        KeepFromJoining();
        DropPrepared();
        if (_file is { } file)
        {
            LetDevicePlayOut();
            _fading?.LeaveDeck();
            _fading = null;
            LeaveFile(file);
            _isRunning = false;
            lock (_positionLock) (_file, _heldPosition) = (null, null);
            CloseOutput();
            _sampleRate = 0;
            _exclusiveDevice = null;
        }
    }

    public void Dispose()
    {
        Close();
        _stopsWaiting.Dispose();
        _output.DeviceLost -= OnDeviceLost;
        _output.Error -= OnOutputError;
        _output.DefaultDeviceChanged -= OnDefaultDeviceChanged;
    }

    private static AudioError ErrorOf(AudioOutputResult failed) =>
        failed.Error == AudioOutputError.NoOutputDevice ? AudioError.NoOutputDevice : AudioError.OutputFailed;

    private AudioOpenResult OpenFailed(string path, AudioOpenResult result)
    {
        LogOpenFailed(_logger, path, result.Error, result.Message ?? "");
        return result;
    }

    private void OnDefaultDeviceChanged(object? sender, EventArgs e) => DefaultDeviceChanged?.Invoke(this, EventArgs.Empty);

    private void OnDeviceLost(object? sender, AudioOutputErrorEventArgs e)
    {
        LogDeviceLost(_logger, e.Message);
        RaiseFailed(AudioError.DeviceLost, e.Message);
    }

    private void OnOutputError(object? sender, AudioOutputErrorEventArgs e)
    {
        LogOutputError(_logger, e.Message);
        RaiseFailed(AudioError.OutputFailed, e.Message);
    }

    private void RaiseFailed(AudioError error, string message, string? path = null) => Failed?.Invoke(this, new AudioFailedEventArgs(error, message, path));

    /// <summary>Another place in the open file, whose first frames are decoded or on their way: what plays once <see cref="SwitchToPrepared"/> is called.</summary>
    /// <param name="Producer">What plays from there on.</param>
    /// <param name="Frame">Where in the file its first frame is.</param>
    private sealed record PreparedPlace(Producer Producer, long Frame);

    /// <summary>How a crossfade is asked of the output: from which frame of the deck on, and for how many.</summary>
    private sealed record Overlap(long Start, int Frames, int FadeInFrames);

    /// <summary>A file with its decoder, in or on its way to a deck of the output.</summary>
    private sealed class OpenedFile
    {
        private CancellationTokenSource _reading;
        private CancellationToken _decoderReading; // what the decoder was opened with
        private readonly TaskCompletionSource _leftDeck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _isLeft;

        /// <param name="reading">Cancelled once nobody needs the file any more, so that a slow disk holds nobody up.</param>
        public OpenedFile(AudioEngine engine, string path, AudioFileInfo info, FFmpegDecoder decoder, int deck, int outputRate, CancellationTokenSource reading, IFileEqualiser? equaliser)
        {
            (Path, Info, Decoder, Deck, _reading, Equaliser) = (path, info, decoder, deck, reading, equaliser);
            _decoderReading = reading.Token;
            _engine = engine;
            Producer = Reader = new Producer(engine, this, outputRate);
        }

        private readonly AudioEngine _engine;

        public string Path { get; }

        /// <summary>Read and changed under the lock of the lengths once a count of its length runs.</summary>
        public AudioFileInfo Info { get; set; }

        public FFmpegDecoder Decoder { get; private set; }

        public int Deck { get; }

        public IFileEqualiser? Equaliser { get; }

        /// <summary>The one that sees to the deck.</summary>
        public Producer Producer { get; set; }

        /// <summary>The one that has the decoder, or waits until the one before gives it up, which on a slow disk can take long. Another than <see cref="Producer"/> only while that plays what was read of an old place.</summary>
        public Producer Reader { get; private set; }

        public PreparedPlace? Place { get; set; }

        public void DropPlace()
        {
            Place?.Producer.LeaveDeck();
            Place = null;
        }

        /// <summary>A producer that takes over the decoder once it is started and the one before has stopped. It is to be told to.</summary>
        /// <param name="isInDeck">Else it puts nothing there before <see cref="Producer.EnterDeck"/>.</param>
        public Producer ReadOn(int outputRate, bool isInDeck = true) => Reader = new Producer(_engine, this, outputRate, Reader, isInDeck);

        // Position = the frame a seek landed on + frames the consumer has passed since the flush.

        /// <summary>The output's frame, from the file's start, at which what is in the deck starts.</summary>
        public long StartFrame { get; set; }

        /// <summary>Frames written to the deck before that one.</summary>
        public long StartWritten { get; set; }

        /// <summary>It starts by itself, so until then nobody knows it.</summary>
        public bool WaitsToJoin { get; set; }

        /// <summary>Cancelled when its exact length is of no interest any more.</summary>
        public CancellationTokenSource LengthCount { get; } = new();

        /// <summary>That has begun.</summary>
        public bool IsLengthCounted { get; set; }

        /// <summary>Another file is the open one now, and this only fades out: its own producer closes it once the output is done with it.</summary>
        public bool IsLeft
        {
            get => _isLeft;
            set => _isLeft = value;
        }

        /// <summary>For a file that was left: another may have its deck.</summary>
        public bool HasLeftDeck => _leftDeck.Task.IsCompleted;

        public Task LeftDeck => _leftDeck.Task;

        public void WaitUntilDeckIsLeft(CancellationToken cancellation) => _leftDeck.Task.Wait(cancellation);

        /// <summary>For a file that was left: gives up its deck at once, without waiting for a producer that waits for the disk. That one closes the file when it gets to it.</summary>
        public void LeaveDeck()
        {
            StopReading();
            _leftDeck.TrySetResult();
        }

        /// <summary>From here on nothing more is read by its producer, and nothing of it goes to the deck.</summary>
        public void StopReading()
        {
            Producer.LeaveDeck(); // first: a read that is cancelled is then not taken for a damaged file
            _reading.Cancel();
        }

        /// <summary>Has a new producer read the file from its start, for an output with another rate. It is still to be started.</summary>
        public void ReadAgain(int outputRate)
        {
            StopReading(); // its producer, whose frames nobody hears yet, isn't waited for
            _reading = new CancellationTokenSource();
            Producer = ReadOn(outputRate);
        }

        /// <summary>The reading of the decoder was ended to read the file again, so nothing comes from it before <see cref="OpenDecoderAgain"/>. For whoever has the decoder.</summary>
        public bool WaitsToBeOpened => _decoderReading != _reading.Token;

        /// <summary>For whoever has the decoder: the producer, or after it has stopped the one who goes on with the file.</summary>
        /// <exception cref="AudioDecodeException">It can't be opened any more.</exception>
        public void OpenDecoderAgain(int outputRate)
        {
            Decoder.Dispose();
            var reading = _reading.Token; // taken once: ReadAgain can replace it while this opens the file
            var opened = FFmpegDecoder.Open(Path, reading, out var decoder);
            if (decoder is not null)
            {
                Decoder = decoder;
                opened = decoder.ConfigureOutput(outputRate, Channels);
            }

            if (!opened.Succeeded) throw new AudioDecodeException(opened.Error, opened.Message ?? "");
            _decoderReading = reading;
        }
    }

    /// <summary>A file that a thread of its own opens, until somebody takes it or it is dropped.</summary>
    private sealed class Loading(string path)
    {
        private readonly TaskCompletionSource<AudioOpenResult> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _lock = new();
        private OpenedFile? _file;
        private bool _isDropped;

        public string Path { get; } = path;

        /// <summary>Completes when the thread is done with it, also when it was dropped.</summary>
        public Task<AudioOpenResult> Opened => _opened.Task;

        public CancellationTokenSource Reading { get; } = new();

        /// <summary>The file, once it is open and as long as nobody has taken it.</summary>
        public OpenedFile? File
        {
            get
            {
                lock (_lock) return _file;
            }
        }

        public void Finish(AudioOpenResult opened, OpenedFile? file)
        {
            lock (_lock)
            {
                if (_isDropped) file?.Decoder.Dispose();
                else _file = file;
            }

            _opened.SetResult(opened);
        }

        public OpenedFile? Take()
        {
            lock (_lock)
            {
                var file = _file;
                _file = null;
                return file;
            }
        }

        /// <summary>Nobody wants the file any more. Gives it to be closed if it is open; else it is closed once it is.</summary>
        public OpenedFile? Drop()
        {
            Reading.Cancel();
            lock (_lock) _isDropped = true;
            return Take();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Output opened: {SampleRate} Hz, {Channels} ch, {Mode}")]
    private static partial void LogOutputOpened(ILogger logger, int sampleRate, int channels, string mode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Opened {Path}: {Codec}, {SampleRate} Hz, {Channels} ch, {Duration}; output {OutputRate} Hz, resampler {Resampler}")]
    private static partial void LogFileOpened(ILogger logger, string path, string codec, int sampleRate, int channels, TimeSpan duration, int outputRate, string resampler);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not open {Path}: {Error} ({Detail})")]
    private static partial void LogOpenFailed(ILogger logger, string path, AudioError error, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The disk holds up the opening of {Path}")]
    private static partial void LogOpenLate(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The disk holds up a seek in {Path}")]
    private static partial void LogSeekLate(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A disk holds up the thread {Name}, which is left behind")]
    private static partial void LogThreadLeft(ILogger logger, string? name);

    [LoggerMessage(Level = LogLevel.Error, Message = "Decoding {Path} failed: {Detail}")]
    private static partial void LogDecodeFailed(ILogger logger, string path, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "The producer thread failed while playing {Path}")]
    private static partial void LogProducerCrashed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "There is not enough memory to read {Seconds} s ahead of {Path}; the buffer stays as it was")]
    private static partial void LogBufferNotChanged(ILogger logger, double seconds, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Output device lost: {Detail}")]
    private static partial void LogDeviceLost(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "Output device error: {Detail}")]
    private static partial void LogOutputError(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Output started ({Result})")]
    private static partial void LogStarted(ILogger logger, AudioOutputError result);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Output stopped for pause ({Result})")]
    private static partial void LogPaused(ILogger logger, AudioOutputError result);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Seek to {Position}")]
    private static partial void LogSeek(ILogger logger, TimeSpan position);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Every frame of {Path} was played")]
    private static partial void LogEnded(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Path} follows the file before it")]
    private static partial void LogJoined(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Counting the exact length of {Path}")]
    private static partial void LogCountingLength(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Counted the exact length of {Path}: {Duration}")]
    private static partial void LogLengthCounted(ILogger logger, string path, TimeSpan duration);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Closed {Path}")]
    private static partial void LogClosed(ILogger logger, string path);
}
