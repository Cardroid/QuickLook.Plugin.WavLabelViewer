using System;

using NAudio.Wave;

namespace QuickLook.Plugin.WavLabelViewer;

/// <summary>AudioData를 재생함. 화면 스레드에서만 부름</summary>
public sealed class Player(AudioData audio) : IDisposable
{
    private WaveOutEvent _output;
    private PlaybackSource _source;
    private double _volume = 1;

    /// <summary>끝까지 재생했거나 장치 오류로 멈춤</summary>
    public event Action<Exception> Finished;

    public bool IsPlaying => this._output != null;

    public double Volume
    {
        get => this._volume;
        set
        {
            this._volume = value;
            if (this._source != null)
                this._source.Gain = (float)(value * value); // 귀에 고르게 들리도록 제곱
        }
    }

    public bool IsLooping
    {
        get => this._isLooping;
        set
        {
            this._isLooping = value;
            if (this._source != null)
                this._source.IsLooping = value;
        }
    }
    private bool _isLooping;

    public void Play(double from, double loopStart, double? end, double speed)
    {
        this.Stop();
        var rate = audio.SampleRate;
        var source = new PlaybackSource(audio, (long)(from * rate), (long)(loopStart * rate), end == null ? null : (long)(end * rate), speed)
        {
            Gain = (float)(this._volume * this._volume),
            IsLooping = this._isLooping,
        };
        var output = new WaveOutEvent { DesiredLatency = 150 };
        try
        {
            output.PlaybackStopped += (_, e) =>
            {
                if (this._output != output)
                    return;
                this.Stop();
                this.Finished?.Invoke(e.Exception);
            };
            output.Init(source.ToWaveProvider16());
            output.Play();
        }
        catch
        {
            output.Dispose();
            throw;
        }
        this._output = output;
        this._source = source;
    }

    /// <summary>지금 들리는 위치(초)</summary>
    public double Position
        => this._source.ToFrame(this._output.GetPosition() / (2 * audio.Channels)) / (double)audio.SampleRate;

    public void Stop()
    {
        var output = this._output;
        this._output = null;
        this._source = null;
        output?.Dispose();
    }

    public void Dispose() => this.Stop();
}

/// <summary>음높이를 유지한 채 속도를 바꾸고(WSOLA) 구간을 반복하는 재생 원본</summary>
public sealed class PlaybackSource : ISampleProvider
{
    private readonly AudioData _audio;
    private readonly long _from;
    private readonly long _loopStart;
    private readonly long? _end;
    private readonly double _speed;
    private readonly int _channels;

    private long _next;
    private long _stalled;
    private bool _isEnded;

    // WSOLA: 겹치는 부분의 모양이 가장 비슷한 위치를 찾아 이어 붙임
    private readonly int _overlap;
    private readonly int _sequence;
    private readonly int _seek;
    private readonly float[] _input;
    private readonly float[] _tail;
    private readonly float[] _output;
    private int _inputCount;
    private int _realCount;
    private double _skipFraction;
    private bool _hasTail;
    private int _outputPosition;
    private int _outputCount;

    public float Gain = 1;
    public bool IsLooping;

    public WaveFormat WaveFormat { get; }

    public PlaybackSource(AudioData audio, long from, long loopStart, long? end, double speed)
    {
        this._audio = audio;
        this._from = this._next = from;
        this._loopStart = loopStart;
        this._end = end;
        this._speed = speed;
        this._channels = audio.Channels;
        this.WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(audio.SampleRate, audio.Channels);

        this._overlap = audio.SampleRate / 100;
        this._sequence = audio.SampleRate * 6 / 100;
        this._seek = audio.SampleRate * 15 / 1000;
        this._input = new float[(this._sequence * 3 + this._seek) * this._channels];
        this._tail = new float[this._overlap * this._channels];
        this._output = new float[this._sequence * this._channels];
    }

    // 다 읽기 전에는 전체 길이가 예상값이므로 끝으로 쓰지 않음
    private long End => Math.Min(this._end ?? long.MaxValue, this._audio.IsComplete ? this._audio.TotalFrames : long.MaxValue);

    /// <summary>출력한 프레임 수를 음원 위치로 바꿈</summary>
    public long ToFrame(long played)
    {
        var frame = this._from + (long)(Math.Max(0, played - this._stalled) * this._speed);
        var end = this.End;
        if (frame < end)
            return frame;
        return this.IsLooping && end > this._loopStart ? this._loopStart + (frame - end) % (end - this._loopStart) : end;
    }

    /// <summary>반복을 반영해 이어지는 샘플을 읽음. 아직 읽지 못한 구간에서는 waiting이 true</summary>
    private int ReadSource(float[] target, int offset, int count, out bool waiting)
    {
        waiting = false;
        var total = 0;
        while (total < count)
        {
            var end = this.End;
            if (this._next >= end)
            {
                if (!this.IsLooping || end <= this._loopStart)
                    break;
                this._next = this._loopStart;
            }
            var available = Math.Min(end, this._audio.Frames) - this._next;
            if (available <= 0)
            {
                waiting = !this._audio.IsComplete;
                break;
            }
            var n = (int)Math.Min(count - total, available);
            var part = new float[n * this._channels];
            this._audio.Read(this._next, part, n);
            Array.Copy(part, 0, target, (offset + total) * this._channels, part.Length);
            this._next += n;
            total += n;
        }
        return total;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var frames = count / this._channels;
        int written;
        if (this._speed == 1)
        {
            written = this.ReadSource(buffer, offset / this._channels, frames, out var waiting);
            if (waiting && written < frames)
            {
                Array.Clear(buffer, offset + written * this._channels, (frames - written) * this._channels);
                this._stalled += frames - written;
                written = frames;
            }
        }
        else
            written = this.ReadStretched(buffer, offset, frames);

        for (int i = 0; i < written * this._channels; i++)
            buffer[offset + i] *= this.Gain;
        return written * this._channels;
    }

    private int ReadStretched(float[] buffer, int offset, int frames)
    {
        var written = 0;
        while (written < frames)
        {
            if (this._outputPosition == this._outputCount && !this.Stretch(out var waiting))
            {
                if (!waiting)
                    break;
                Array.Clear(buffer, offset + written * this._channels, (frames - written) * this._channels);
                this._stalled += frames - written;
                return frames;
            }
            var n = Math.Min(frames - written, this._outputCount - this._outputPosition);
            Array.Copy(this._output, this._outputPosition * this._channels, buffer, offset + written * this._channels, n * this._channels);
            this._outputPosition += n;
            written += n;
        }
        return written;
    }

    private bool Stretch(out bool waiting)
    {
        waiting = false;
        if (this._isEnded)
            return false;

        var ch = this._channels;
        var step = this._sequence - this._overlap;
        var needed = Math.Max(this._seek + this._sequence, (int)Math.Ceiling(step * this._speed) + 1);
        if (this._inputCount < needed)
        {
            var read = this.ReadSource(this._input, this._inputCount, needed - this._inputCount, out waiting);
            this._inputCount += read;
            this._realCount = this._inputCount;
            if (waiting)
                return false;
            if (this._inputCount < needed) // 음원 끝은 무음으로 채워 남은 소리를 모두 내보냄
                Array.Clear(this._input, this._inputCount * ch, (needed - this._inputCount) * ch);
        }
        if (this._realCount <= 0)
        {
            this._isEnded = true;
            return false;
        }

        var best = this._hasTail ? this.FindBestOffset() : 0;
        for (int i = 0; i < this._overlap; i++)
        {
            var t = i / (float)this._overlap;
            for (int c = 0; c < ch; c++)
            {
                var v = this._input[(best + i) * ch + c];
                this._output[i * ch + c] = this._hasTail ? this._tail[i * ch + c] * (1 - t) + v * t : v;
            }
        }
        Array.Copy(this._input, (best + this._overlap) * ch, this._output, this._overlap * ch, (step - this._overlap) * ch);
        Array.Copy(this._input, (best + step) * ch, this._tail, 0, this._overlap * ch);
        this._hasTail = true;
        this._outputPosition = 0;

        var skip = step * this._speed + this._skipFraction;
        var whole = (int)skip;
        this._skipFraction = skip - whole;
        // 음원이 끝나는 조각은 남은 길이만큼만 내보냄
        this._outputCount = Math.Min(step, Math.Max(1, (int)(this._realCount / this._speed)));
        this._inputCount = Math.Max(0, this._inputCount - whole);
        this._realCount = this._inputCount;
        Array.Copy(this._input, whole * ch, this._input, 0, this._inputCount * ch);
        return true;
    }

    private int FindBestOffset()
    {
        var ch = this._channels;
        var best = 0;
        var bestScore = double.MinValue;
        // shortcut: 2칸씩 건너 비교함. 재생 품질이 모자라면 간격을 1로 줄일 것
        for (int o = 0; o < this._seek; o += 2)
        {
            double dot = 0, energy = 1e-9;
            for (int i = 0; i < this._overlap; i += 2)
            {
                var v = this._input[(o + i) * ch];
                dot += this._tail[i * ch] * v;
                energy += v * v;
            }
            var score = dot / Math.Sqrt(energy);
            if (score > bestScore)
            {
                bestScore = score;
                best = o;
            }
        }
        return best;
    }
}
