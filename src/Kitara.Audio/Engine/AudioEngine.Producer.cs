using System.Diagnostics;

namespace Kitara.Audio;

public sealed partial class AudioEngine
{
    /// <summary>The producer of one opened file: decode, write, and notice what the output has reached: the file's start when it joined, the end of a fade out, and the file's end.</summary>
    /// <param name="before">The one that had the decoder before, which is waited for on this one's thread.</param>
    /// <param name="isInDeck">It may put frames in the deck from the start.</param>
    private sealed class Producer(AudioEngine engine, OpenedFile file, int outputRate, Producer? before = null, bool isInDeck = true)
    {
        /// <summary>
        /// How long it works without a rest once it is a second ahead. Rests are at least 5 ms, so filling a long buffer takes about half of a core at most,
        /// also with a file that is slow to decode.
        /// </summary>
        private static readonly TimeSpan LongestWork = TimeSpan.FromMilliseconds(10);

        /// <summary>The rate of the frames it makes.</summary>
        public int OutputRate => outputRate;

        private readonly float[] _buffer = new float[Math.Max(1, outputRate / ChunksPerSecond) * Channels];
        private int _offset, _frames;
        private bool _endOfFile;       // nothing more is decoded
        private bool _isEndMarked;     // and all of it is written, which the output knows
        private volatile bool _hasReadAll; // of the file, or all that can be read
        private bool _readsFar;        // so much as is asked for
        private volatile bool _ended;  // the output has played it all; changes under the lock of the ends
        private bool _isOver;          // no end is to come: it has ended, failed, or never decodes
        private bool _isJoinReported;
        private Exception? _failure;   // not reported yet
        private TimeSpan _deckLength;  // as it has made its deck
        private long _restedAt;
        private readonly Lock _deckLock = new(); // one step into the deck, or leaving it
        private bool _hasLeftDeck;
        private bool _isHandedOver; // another producer goes on with the file, so this one doesn't close it; under the lock of the deck, as is:
        private bool _hasFinished;
        private bool _isInDeck = isInDeck;
        private bool _hasFirst;    // the first frames are decoded, or there are none
        private volatile bool _isLate; // they were to be heard before that
        private bool _hasSought;
        private TimeSpan? _placeToFind; // until it has the decoder; under the lock of the deck
        private readonly ManualResetEventSlim _hasBegun = new(), _mayGoOn = new();
        private volatile bool _isHeldUp; // the disk took longer for it than anybody waits, and isn't done yet
        private Producer? _before = before is { Thread: null } ? before._before : before; // may still use the decoder
        private readonly ManualResetEventSlim _stopRequested = new(false, spinCount: 0);

        public Thread? Thread { get; private set; }

        public bool HasEnded => _ended;

        /// <summary>Its disk holds up what is to be heard now.</summary>
        public bool IsLate => _isLate;

        /// <summary>The output knows that nothing follows what is in the deck. For whoever has stopped this one.</summary>
        public bool IsEndMarked => _isEndMarked;

        /// <summary>
        /// It is the file that plays as far as the controlling thread knows; what happens to another waits until it is. Whoever
        /// acts on that asks under the lock of the ends: else it can have been left since, however short the way is.
        /// </summary>
        private bool IsOpenFile => engine._file == file;

        /// <summary>Starts it out of the deck, to find a place as soon as it has the decoder, and then to wait for <see cref="EnterDeck"/>.</summary>
        public void StartToFind(TimeSpan position)
        {
            _placeToFind = position;
            Start(
                () =>
                {
                    lock (_deckLock) (position, _placeToFind) = (_placeToFind.Value, null);
                    SeekAndDecode(position);
                },
                waits: true);
        }

        /// <summary>
        /// While the disk holds up the one before, this one has yet to begin, so it can as well find another place: many seeks then leave no more than one thread waiting.
        /// It is out of the deck again after that. False when it has begun.
        /// </summary>
        public bool TryFindInstead(TimeSpan position)
        {
            lock (_deckLock)
            {
                if (_placeToFind is null || _stopRequested.IsSet) return false;
                _placeToFind = position;
                _isInDeck = _isLate = false;
                _mayGoOn.Reset();
                return true;
            }
        }

        /// <summary>To begin with: seeks the decoder and decodes the first chunk, which goes to the deck if this may.</summary>
        public void SeekAndDecode(TimeSpan position)
        {
            _hasSought = position > TimeSpan.Zero;
            if (file.WaitsToBeOpened) OpenDecoderAgain();
            else if (file.Decoder.OutputRate != outputRate && file.Decoder.ConfigureOutput(outputRate, Channels) is { Succeeded: false } failed)
                throw new AudioDecodeException(failed.Error, failed.Message ?? "");
            engine.Reading?.Invoke(file.Path);
            file.Decoder.Seek(position);
            Decode();
            PutFirst();
        }

        private void OpenDecoderAgain()
        {
            engine.Opening?.Invoke(file.Path);
            file.OpenDecoderAgain(outputRate);
        }

        /// <summary>What is decoded first goes to the deck, unless this one has to wait for that or has left it.</summary>
        private void PutFirst()
        {
            lock (_deckLock)
            {
                _hasFirst = true;
                _isHeldUp = false;
                if (!_isInDeck || _hasLeftDeck) return;
                FlushOutput();
                _isLate = false; // also when there are none
            }
        }

        /// <summary>
        /// What it has decoded takes the place of what the deck holds, and the rest follows. When the disk still holds that up, the deck is silent until it comes.
        /// </summary>
        public void EnterDeck()
        {
            lock (_deckLock)
            {
                _isInDeck = true;
                // Its thread can be between decoding the first and putting them there, which it then does itself.
                if (_hasFirst) FlushOutput();
                else Wrote(engine._output.Flush([], file.Deck));
            }

            BeLate();
            GoOn();
        }

        /// <summary>Its first frames are to be heard now. If they aren't there, nothing is missing until they come, and a fade can end without them.</summary>
        public void BeLate()
        {
            lock (_deckLock)
            {
                if (_hasFirst || _hasLeftDeck || (_isEndMarked && _failure is null)) return;
                _isLate = true;
                engine._output.MarkEndOfStream(file.Deck, isComplete: false);
            }
        }

        /// <summary>Waits until it has begun, which is not worth it when the disk is known to hold up the one before.</summary>
        /// <returns>False when the disk holds it up.</returns>
        public bool WaitForFirst(DiskPatience patience)
        {
            if (_before is not { _isHeldUp: true, Thread.IsAlive: true } && patience.Wait(_hasBegun.Wait)) return true;
            lock (_deckLock) _isHeldUp = !_hasFirst;
            return false;
        }

        /// <summary>Decodes the first chunk, writing nothing. Null, or why that failed.</summary>
        public AudioOpenResult? DecodeFirst() => FailureOf(Decode);

        /// <summary>Flushes the deck, with what is decoded and not written yet in place of what it held.</summary>
        public void FlushOutput()
        {
            RiseIfLate();
            Wrote(engine._output.Flush(Pending, file.Deck));
            MarkEndOnceWritten();
        }

        /// <summary>Frames from the middle of a file that come after silence would click, so they rise over 5 ms. The fade in of the output was over before.</summary>
        private void RiseIfLate()
        {
            if (!_isLate || _frames == 0) return;
            _isLate = false;
            if (!_hasSought) return;
            var ramp = Math.Min(outputRate / 200, _frames);
            for (var i = 0; i < ramp * Channels; i++) _buffer[(_offset * Channels) + i] *= (float)(i / Channels) / ramp;
        }

        /// <summary>One to go on from this stopped one, which only notices ends: the decoder is no longer its own.</summary>
        public Producer WithoutDecoding() => new(engine, file, outputRate) { _isOver = true, _ended = _ended, _endOfFile = true, _isEndMarked = true };

        /// <summary>
        /// One to go on from this stopped one with an output of another rate, whose deck is empty. What this one had noticed
        /// it knows too: a file that has ended, or failed, does not do that again. A failure that was still to be heard comes again, after what is before it.
        /// </summary>
        public Producer AtRate(int rate) =>
            _isOver && _failure is null ? new(engine, file, rate) { _isOver = true, _ended = _ended, _endOfFile = true, _isEndMarked = true, _hasReadAll = true } : file.ReadOn(rate);

        /// <summary>Starts it, for a deck that holds nothing, with the first chunk from the position on. One that is over only says so there.</summary>
        public void GoOnFrom(TimeSpan position, DiskPatience patience)
        {
            if (_isOver)
            {
                engine._output.MarkEndOfStream(file.Deck, isComplete: _ended);
                Start();
                return;
            }

            Start(() => SeekAndDecode(position));
            if (!WaitForFirst(patience)) BeLate();
        }

        /// <summary>
        /// Stops this producer of a file that was left, so that another goes on with it. False when it closes the file
        /// instead, as soon as the disk lets it: it doesn't stop in time, or had just finished.
        /// </summary>
        public bool TryHandOver(TimeSpan limit)
        {
            lock (_deckLock)
            {
                if (_hasFinished) return false;
                _isHandedOver = true;
            }

            RequestStop();
            if (Thread!.Join(limit)) return true;
            lock (_deckLock)
            {
                if (_hasFinished) return true;
                _isHandedOver = false;
                return false;
            }
        }

        /// <summary>To begin with: writes until the deck is full or the file ends.</summary>
        public void Prefill()
        {
            while (!_stopRequested.IsSet && Pump()) { }
            lock (_deckLock) (_hasFirst, _isHeldUp, _isLate) = (true, false, false);
        }

        /// <summary>Why decoding failed, when nobody was told. For one that has begun and waits.</summary>
        public AudioOpenResult? Failure => _failure is { } failure ? FailureIn(failure) : null;

        private static AudioOpenResult FailureIn(Exception ex) => AudioOpenResult.Failed(ErrorOf(ex), ex.Message);

        private static AudioOpenResult? FailureOf(Action decoding)
        {
            try
            {
                decoding();
                return null;
            }
            catch (Exception ex)
            {
                return FailureIn(ex);
            }
        }

        private static AudioError ErrorOf(Exception ex) => ex is AudioDecodeException decode ? decode.Error : AudioError.CorruptFile;

        /// <summary>The next file follows after all: the end that was noticed is not one to stop at. Under the lock of the ends.</summary>
        public void TakeBackEnd()
        {
            if (_ended) _ended = _isOver = false;
        }

        /// <summary>
        /// To begin with: opens the file anew and puts its first frames in the deck, which holds nothing. A seek to the start isn't enough: in MP3 and AAC what an
        /// encoder put before the sound is then not cut off as it is when the file opens.
        /// </summary>
        public void OpenAgain()
        {
            OpenDecoderAgain();
            Decode();
            PutFirst();
        }

        /// <param name="begin">What it does first, on its own thread, so that a slow disk holds up nobody.</param>
        /// <param name="waits">After that it waits for <see cref="GoOn"/>.</param>
        public void Start(Action? begin = null, bool waits = false)
        {
            if (!waits) _mayGoOn.Set();
            Thread = new Thread(() => Run(begin)) { IsBackground = true, Name = "kitara-producer", Priority = ThreadPriority.AboveNormal };
            engine.Starting?.Invoke(Thread);
            Thread.Start();
        }

        public void GoOn() => _mayGoOn.Set();

        public void RequestStop()
        {
            _stopRequested.Set();
            _mayGoOn.Set();
        }

        /// <summary>Nothing of it goes to the deck from here on. It stops as soon as the disk lets it.</summary>
        public void LeaveDeck()
        {
            RequestStop();
            lock (_deckLock) _hasLeftDeck = true;
        }

        /// <summary>The file is left. True when this one has stopped, or never ran, so that it doesn't close the file: whoever asks does.</summary>
        public bool LeaveFile()
        {
            lock (_deckLock)
            {
                file.IsLeft = true;
                return _hasFinished || (Thread is null && _before?.Thread is not { IsAlive: true });
            }
        }

        /// <summary>For a file that was left: one that never ran begins only to wait for the one before it, and to close the file then.</summary>
        public void CloseWhenStopped()
        {
            if (Thread is null) Start(() => { });
        }

        /// <summary>Another is to go on with the file, which waits for this one. So does the caller, unless the disk holds this up. Nothing of it goes to the deck from here on.</summary>
        public void MakeWay(DiskPatience patience)
        {
            RequestStop();
            if (!_isHeldUp && Thread is { } thread) _isHeldUp = !patience.Wait(thread.Join);
            LeaveDeck();
        }

        public void StopAndJoin()
        {
            RequestStop();
            Thread?.Join();
        }

        private void Begin(Action begin)
        {
            try
            {
                _before?.Thread!.Join();
                _before = null;
                if (!_stopRequested.IsSet) begin(); // else whoever goes on with the file does that
            }
            catch (Exception ex)
            {
                Fail(ex);
            }

            _hasBegun.Set();
        }

        private void Run(Action? begin)
        {
            if (begin is not null) Begin(begin);
            _mayGoOn.Wait();
            while (!_stopRequested.IsSet && !(file.IsLeft && !engine._output.IsOverlapping))
            {
                try
                {
                    Report();
                    if (IsOpenFile) engine.FreeSilentDeck();
                    ResizeDeck();
                    if (Pump())
                    {
                        if (IsFarAhead && Stopwatch.GetElapsedTime(_restedAt) >= LongestWork) Rest();
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    Fail(ex); // and goes on: what is in the deck still plays, and may fade out
                }

                Rest();
            }

            lock (_deckLock)
            {
                _hasFinished = true;
                if (!file.IsLeft || _isHandedOver || file.Producer != this) return; // one of an earlier place: another sees to the file
            }

            if (file.Reader != this) file.Reader.Thread?.Join(); // which has the decoder
            engine.CloseFile(file);
            file.LeaveDeck();
        }

        private void Rest()
        {
            // A wait can take 15 ms, which after a cut would be silence that a listener hears.
            if (engine._isCut && IsOpenFile && engine._fadesOut != engine._fadesReported) Thread.Yield();
            else _stopRequested.Wait(5);
            _restedAt = Stopwatch.GetTimestamp();
        }

        /// <summary>What is in the deck lasts for a while, so nobody waits for more.</summary>
        private bool IsFarAhead => engine._written[file.Deck] - engine._output.ReadPosition(file.Deck) > outputRate;

        /// <summary>Has the deck hold as much as is asked for now. A file that waits to follow takes no more than a second from the disk as long as the open one still reads.</summary>
        private void ResizeDeck()
        {
            _readsFar = _readsFar || IsOpenFile || file.IsLeft || engine._file is { Producer._hasReadAll: true };
            var length = _readsFar ? engine.BufferLength : BufferLengths.Normal;
            if (length == _deckLength) return;
            lock (_deckLock)
            {
                if (_hasLeftDeck) return;
                var resized = engine._output.ResizeDeck(length, file.Deck);
                if (resized == DeckResize.HoldsMore) return;
                _deckLength = length; // also when it failed: more memory is hardly there a moment later
                if (resized == DeckResize.Failed) LogBufferNotChanged(engine._logger, length.TotalSeconds, file.Path);
            }
        }

        /// <summary>Raises what the output has reached since the last time: the start of a file that joined, or of the open one its failure, its end, and then that of a fade out.</summary>
        private void Report()
        {
            if (!IsOpenFile)
            {
                ReportJoin();
                return;
            }

            ReportFailure();
            if (HasJustEnded())
            {
                LogEnded(engine._logger, file.Path);
                engine.Ended?.Invoke(engine, EventArgs.Empty);
            }

            if (HasJustFadedOut()) engine.FadedOut?.Invoke(engine, EventArgs.Empty);
        }

        private void ReportJoin()
        {
            lock (engine._endLock) // a switch to this file is not a join
            {
                if (_isJoinReported || IsOpenFile || file.IsLeft || engine._output.PlayingDeck != file.Deck) return;
                _isJoinReported = true;
            }

            LogJoined(engine._logger, file.Path);
            engine.Joined?.Invoke(engine, EventArgs.Empty);
        }

        private bool HasJustEnded()
        {
            lock (engine._endLock)
            {
                if (!IsOpenFile || _isOver || !_isEndMarked || engine._joins || engine._output.IsOverlapping) return false;
                if (engine._output.ReadPosition(file.Deck) < engine._written[file.Deck]) return false;
                return _isOver = _ended = true;
            }
        }

        private bool HasJustFadedOut()
        {
            lock (engine._endLock)
            {
                var fades = engine._fadesOut; // before asking about the last one
                if (!IsOpenFile || fades == engine._fadesReported || !engine.IsFadedOut) return false;
                engine._fadesReported = fades;
                return true;
            }
        }

        /// <summary>One step: decode a chunk if none is pending, write what fits. True if frames moved.</summary>
        private bool Pump()
        {
            Decode();
            lock (_deckLock)
            {
                if (_hasLeftDeck) return false;
                RiseIfLate();
                if (_frames > 0) return Wrote(engine._output.Write(Pending, file.Deck)) > 0;
                MarkEndOnceWritten();
                return false;
            }
        }

        /// <summary>The output learns of the end with the last frames: what stops this one right after them doesn't make a stream of it that breaks off.</summary>
        private void MarkEndOnceWritten()
        {
            if (!_endOfFile || _frames > 0 || _isEndMarked) return;
            engine._output.MarkEndOfStream(file.Deck);
            _isEndMarked = _hasReadAll = true;
        }

        private ReadOnlySpan<float> Pending => _buffer.AsSpan(_offset * Channels, _frames * Channels);

        private int Wrote(int frames)
        {
            _offset += frames;
            _frames -= frames;
            Volatile.Write(ref engine._written[file.Deck], engine._written[file.Deck] + frames);
            return frames;
        }

        /// <summary>Decodes the next chunk if none is pending.</summary>
        private void Decode()
        {
            if (_frames != 0 || _endOfFile) return;
            _offset = 0;
            engine.Reading?.Invoke(file.Path);
            _frames = file.Decoder.Read(_buffer);
            _endOfFile = _frames * Channels < _buffer.Length; // only at the end it gives less than it is asked for
            engine.Decoded?.Invoke(file.Path);
        }

        /// <summary>Nothing more is decoded, and the failure is reported once what is in the deck has been heard; of no interest once another takes over.</summary>
        private void Fail(Exception ex)
        {
            if (_stopRequested.IsSet) return;
            lock (_deckLock)
            {
                if (_hasLeftDeck) return;
                _endOfFile = _isEndMarked = _hasReadAll = _isOver = true;
                _frames = 0;
                _failure = ex;
                if (_isInDeck) engine._output.MarkEndOfStream(file.Deck, isComplete: false);
            }

            if (ex is AudioDecodeException) LogDecodeFailed(engine._logger, file.Path, ex.Message);
            else LogProducerCrashed(engine._logger, ex, file.Path);
            if (IsOpenFile && _mayGoOn.IsSet) ReportFailure();
        }

        private void ReportFailure()
        {
            if (_failure is not { } failure || engine._output.ReadPosition(file.Deck) < Volatile.Read(ref engine._written[file.Deck])) return;
            lock (_deckLock)
            {
                if (_hasLeftDeck) return; // another producer makes this one's frames
            }

            lock (engine._endLock)
            {
                if (!IsOpenFile) return;
                _failure = null;
            }

            engine.RaiseFailed(ErrorOf(failure), failure.Message, file.Path);
        }
    }
}
