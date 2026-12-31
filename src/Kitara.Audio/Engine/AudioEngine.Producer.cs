using System.Diagnostics;

namespace Kitara.Audio;

public sealed partial class AudioEngine
{
    /// <summary>The producer of one opened file: decode, write, and notice what the output has reached: the file's start when it joined, the end of a fade out, and the file's end.</summary>
    private sealed class Producer(AudioEngine engine, OpenedFile file, int outputRate)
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
        private readonly ManualResetEventSlim _stopRequested = new(false, spinCount: 0);

        public Thread? Thread { get; private set; }

        public bool HasEnded => _ended;

        /// <summary>The output knows that nothing follows what is in the deck. For whoever has stopped this one.</summary>
        public bool IsEndMarked => _isEndMarked;

        /// <summary>
        /// It is the file that plays as far as the controlling thread knows; what happens to another waits until it is. Whoever
        /// acts on that asks under the lock of the ends: else it can have been left since, however short the way is.
        /// </summary>
        private bool IsOpenFile => engine._file == file;

        /// <summary>Seeks the decoder and decodes the first chunk, writing nothing. A failure is reported, and nothing follows then.</summary>
        public void SeekAndDecode(TimeSpan position)
        {
            try
            {
                if (file.WaitsToBeOpened) file.OpenDecoderAgain(outputRate);
                else if (file.Decoder.OutputRate != outputRate && file.Decoder.ConfigureOutput(outputRate, Channels) is { Succeeded: false } failed)
                    throw new AudioDecodeException(failed.Error, failed.Message ?? "");
                file.Decoder.Seek(position);
                Decode();
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        /// <summary>Decodes the first chunk, writing nothing. Null, or why that failed.</summary>
        public AudioOpenResult? DecodeFirst() => FailureOf(Decode);

        /// <summary>Flushes the deck, with what is decoded and not written yet in place of what it held.</summary>
        public void FlushOutput() => Wrote(engine._output.Flush(Pending, file.Deck));

        /// <summary>One to go on from this stopped one, which only notices ends: the decoder is no longer its own.</summary>
        public Producer WithoutDecoding() => new(engine, file, outputRate) { _isOver = true, _ended = _ended, _endOfFile = true, _isEndMarked = true };

        /// <summary>
        /// One to go on from this stopped one with an output of another rate, whose deck is empty. What this one had noticed
        /// it knows too: a file that has ended, or failed, does not do that again. A failure that was still to be heard comes again, after what is before it.
        /// </summary>
        public Producer AtRate(int rate) =>
            _isOver && _failure is null ? new(engine, file, rate) { _isOver = true, _ended = _ended, _endOfFile = true, _isEndMarked = true, _hasReadAll = true } : new(engine, file, rate);

        /// <summary>Decodes the first chunk from the position on and puts it in the deck, which holds nothing. One that is over only says so there.</summary>
        public void GoOnFrom(TimeSpan position)
        {
            if (!_isOver) SeekAndDecode(position);
            lock (_deckLock)
            {
                if (_hasLeftDeck) return;
                if (_isOver) engine._output.MarkEndOfStream(file.Deck, isComplete: _ended);
                else FlushOutput();
            }
        }

        /// <summary>
        /// Stops this producer of a file that was left, so that another goes on with it. False when it closes the file
        /// instead, as soon as the disk lets it: it doesn't stop in time, or had just finished.
        /// </summary>
        public bool TryHandOver(TimeSpan patience)
        {
            lock (_deckLock)
            {
                if (_hasFinished) return false;
                _isHandedOver = true;
            }

            RequestStop();
            if (Thread!.Join(patience)) return true;
            lock (_deckLock)
            {
                if (_hasFinished) return true;
                _isHandedOver = false;
                return false;
            }
        }

        /// <summary>Writes until the deck is full or the file ends. Null, or why decoding failed.</summary>
        public AudioOpenResult? Prefill() => FailureOf(() =>
        {
            while (Pump()) { }
        });

        private static AudioOpenResult? FailureOf(Action decoding)
        {
            try
            {
                decoding();
                return null;
            }
            catch (Exception ex)
            {
                return AudioOpenResult.Failed(ErrorOf(ex), ex.Message);
            }
        }

        private static AudioError ErrorOf(Exception ex) => ex is AudioDecodeException decode ? decode.Error : AudioError.CorruptFile;

        /// <summary>The next file follows after all: the end that was noticed is not one to stop at. Under the lock of the ends.</summary>
        public void TakeBackEnd()
        {
            if (_ended) _ended = _isOver = false;
        }

        /// <summary>
        /// One to make this one's frames again from the start of the file, at another rate, once <see cref="OpenAgain"/> is called. This one, whose
        /// file nobody hears yet, puts nothing in the deck from here on, and is not waited for: it may be reading from a slow disk.
        /// </summary>
        public Producer Again(int rate)
        {
            LeaveDeck();
            return new(engine, file, rate) { _before = Thread is null && _before is not null ? _before : this };
        }

        private Producer? _before; // which may still use the decoder

        /// <summary>
        /// Opens the file anew and puts its first frames in the deck, which holds nothing. A seek to the start isn't enough: in MP3 and AAC what an
        /// encoder put before the sound is then not cut off as it is when the file opens.
        /// </summary>
        public void OpenAgain()
        {
            try
            {
                _before?.Thread?.Join();
                _before = null;
                if (_stopRequested.IsSet) return; // whoever goes on with the file opens it
                file.OpenDecoderAgain(outputRate);
                Decode();
            }
            catch (Exception ex)
            {
                Fail(ex);
                return;
            }

            lock (_deckLock)
            {
                if (!_hasLeftDeck) FlushOutput();
            }
        }

        /// <param name="opensAgain">For one of <see cref="Again"/>: <see cref="OpenAgain"/> first, on its own thread, so that a slow disk holds up nobody.</param>
        public void Start(bool opensAgain = false)
        {
            Thread = new Thread(() => Run(opensAgain)) { IsBackground = true, Name = "kitara-producer", Priority = ThreadPriority.AboveNormal };
            Thread.Start();
        }

        public void RequestStop() => _stopRequested.Set();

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
            if (Thread is null) Start(opensAgain: true);
        }

        public void StopAndJoin()
        {
            RequestStop();
            Thread?.Join();
            _before?.Thread?.Join(); // when this one never began
        }

        private void Run(bool opensAgain)
        {
            if (opensAgain) OpenAgain();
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
                if (!file.IsLeft || _isHandedOver) return;
            }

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
                if (_frames > 0) return Wrote(engine._output.Write(Pending, file.Deck)) > 0;
                if (!_isEndMarked) engine._output.MarkEndOfStream(file.Deck);
                _isEndMarked = _hasReadAll = true;
                return false;
            }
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
            _endOfFile = _frames == 0;
        }

        /// <summary>Nothing more is decoded, and the failure is reported once what is in the deck has been heard; of no interest once another takes over.</summary>
        private void Fail(Exception ex)
        {
            if (_stopRequested.IsSet) return;
            _endOfFile = _isEndMarked = _hasReadAll = _isOver = true;
            _frames = 0;
            lock (_deckLock)
            {
                if (_hasLeftDeck) return;
                engine._output.MarkEndOfStream(file.Deck, isComplete: false);
            }

            if (ex is AudioDecodeException) LogDecodeFailed(engine._logger, file.Path, ex.Message);
            else LogProducerCrashed(engine._logger, ex, file.Path);
            _failure = ex;
            if (IsOpenFile) ReportFailure();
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
