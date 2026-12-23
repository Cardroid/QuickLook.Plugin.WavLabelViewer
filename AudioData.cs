using System;
using System.IO;
using System.Linq;
using System.Threading;

using NAudio.Wave;

namespace QuickLook.Plugin.WavLabelViewer;

/// <summary>
/// 음원의 샘플과 파형 요약. 압축하지 않은 파일은 원본에서 바로 읽고, 압축 파일은 16비트로 풀어 보관함
/// </summary>
public sealed class AudioData : IDisposable
{
    public static readonly string[] Extensions = [".wav", ".wave", ".flac", ".mp3", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".wma", ".aif", ".aiff", ".aifc", ".mp2", ".ac3", ".amr", ".mka"];

    /// <summary>파형 요약의 최솟값과 최댓값 한 쌍이 담당하는 프레임 수</summary>
    public const int PeakSize = 256;

    private const long MemoryLimit = 128L << 20;
    private const long StereoLimit = 512L << 20;

    [ThreadStatic]
    private static byte[] _bytes;

    private readonly object _lock = new();
    private WaveStream _reader;
    private FileStream _source;
    private Stream _store;
    private bool _isDirect;
    private bool _isFloat;
    private int _bytesPerSample;
    private bool _isDisposed;

    private short[] _mins;
    private short[] _maxs;
    private long _frames;

    public int SampleRate { get; private set; }
    public int SourceChannels { get; private set; }

    /// <summary>보관한 샘플의 채널 수</summary>
    public int Channels { get; private set; }

    /// <summary>지금까지 읽은 프레임 수</summary>
    public long Frames => Volatile.Read(ref this._frames);

    /// <summary>전체 프레임 수. 다 읽기 전에는 파일이 알려 준 예상값</summary>
    public long TotalFrames { get; private set; }

    public bool IsComplete { get; private set; }

    /// <summary>파형을 창에 맞춰 키울 때 쓰는 최대 진폭</summary>
    public float Peak { get; private set; }

    public double Duration => this.TotalFrames / (double)this.SampleRate;

    public static bool IsAudio(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static bool CanOpen(string path)
    {
        try
        {
            using (Open(path))
                return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static AudioData Open(string path)
    {
        var data = new AudioData();
        try
        {
            data.OpenReader(path);

            var format = data._reader.WaveFormat;
            data.SampleRate = format.SampleRate;
            data.SourceChannels = format.Channels;
            data._bytesPerSample = format.BitsPerSample / 8;
            data.TotalFrames = Math.Max(0, data._reader.Length / format.BlockAlign);
            data.Channels = data._isDirect ? format.Channels
                : format.Channels == 2 && data.TotalFrames * 4 <= StereoLimit ? 2 : 1;
            data._mins = new short[data.TotalFrames / PeakSize + 2];
            data._maxs = new short[data._mins.Length];
            return data;
        }
        catch
        {
            data.Dispose();
            throw;
        }
    }

    private void OpenReader(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".wav" or ".wave" or ".aif" or ".aiff" or ".aifc")
        {
            try
            {
                this._source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                this._reader = extension[1] == 'w' ? new WaveFileReader(this._source) : new AiffFileReader(this._source);

                var format = this._reader.WaveFormat;
                var encoding = format.Encoding;
                if (encoding == WaveFormatEncoding.Extensible && format is WaveFormatExtraData extensible)
                    encoding = (WaveFormatEncoding)BitConverter.ToUInt16(extensible.ExtraData, 6); // SubFormat GUID의 앞 2바이트가 실제 인코딩

                this._isFloat = encoding == WaveFormatEncoding.IeeeFloat;
                this._isDirect = this._isFloat ? format.BitsPerSample is 32 or 64 : encoding == WaveFormatEncoding.Pcm && (format.BitsPerSample is 16 or 24 or 32 || format.BitsPerSample == 8 && extension[1] == 'w'); // 8비트 AIFF는 부호 있는 값이라 제외
                if (this._isDirect && format.BlockAlign == format.Channels * format.BitsPerSample / 8)
                    return;
            }
            catch (Exception e) when (e is FormatException or InvalidDataException or ArgumentException or EndOfStreamException)
            {
                // 확장자와 내용이 다른 파일은 아래에서 다시 시도
            }

            this._isDirect = false;
            this._isFloat = false;
            this._reader?.Dispose();
            this._reader = null;
            this._source?.Dispose();
            this._source = null;
        }

        if (extension is ".ogg" or ".oga" or ".opus")
        {
            try
            {
                this._reader = new OggReader(path);
                return;
            }
            catch (Exception e) when (e is not (IOException or UnauthorizedAccessException) || e is InvalidDataException)
            {
                // Vorbis와 Opus가 아닌 Ogg는 아래에서 다시 시도
            }
        }

        this._reader = new MediaFoundationReader(path);
        if (this._reader.WaveFormat.Channels < 1 || this._reader.WaveFormat.BitsPerSample is not (8 or 16 or 24 or 32))
            throw new InvalidDataException("지원하지 않는 음원 형식입니다.");
    }

    /// <summary>파일 전체를 읽어 파형 요약을 만듦. 작업 스레드에서 부름</summary>
    public void Load(CancellationToken token)
    {
        try
        {
            this.LoadCore(token);
        }
        finally
        {
            if (!this._isDirect)
                this._reader.Dispose();
        }
    }

    private void LoadCore(CancellationToken token)
    {
        const int chunk = 1 << 15;
        var channels = this.SourceChannels;
        var block = channels * this._bytesPerSample;
        var bytes = new byte[chunk * block];
        var samples = new float[chunk * channels];
        var stored = this._isDirect ? null : new byte[chunk * this.Channels * 2];

        if (!this._isDirect)
        {
            var size = this.TotalFrames * this.Channels * 2;
            this._store = size <= MemoryLimit
                ? new MemoryStream((int)size)
                : new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
        }

        float low = 1, high = -1, peak = 0;
        long frames = 0;

        while (!token.IsCancellationRequested)
        {
            int read = 0;
            if (this._isDirect)
            {
                lock (this._lock)
                {
                    if (this._isDisposed)
                        return;
                    read = this.ReadDirect(frames * block, bytes, bytes.Length);
                }
            }
            else
                read = ReadFully(this._reader, bytes, bytes.Length);

            var count = read / block;
            if (count == 0)
                break;
            this.ToFloat(bytes, samples, count * channels);

            if (frames + count > (long)(this._mins.Length - 1) * PeakSize)
            {
                var length = Math.Max(this._mins.Length * 2, (int)((frames + count) / PeakSize) + 2);
                var mins = this._mins;
                var maxs = this._maxs;
                Array.Resize(ref mins, length);
                Array.Resize(ref maxs, length);
                this._mins = mins;
                this._maxs = maxs;
            }

            for (int i = 0; i < count; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                    sum += samples[i * channels + c];
                var value = Math.Max(-1f, Math.Min(1f, sum / channels));
                if (value < low)
                    low = value;
                if (value > high)
                    high = value;

                if (stored != null)
                {
                    for (int c = 0; c < this.Channels; c++)
                    {
                        var s = (short)Math.Round(Math.Max(-1f, Math.Min(1f, this.Channels == 1 ? value : samples[i * channels + c])) * short.MaxValue);
                        var o = (i * this.Channels + c) * 2;
                        stored[o] = (byte)s;
                        stored[o + 1] = (byte)(s >> 8);
                    }
                }

                var isLast = i == count - 1;
                if ((frames + i + 1) % PeakSize == 0 || isLast)
                {
                    var p = (frames + i) / PeakSize;
                    this._mins[p] = (short)(low * short.MaxValue);
                    this._maxs[p] = (short)(high * short.MaxValue);
                    peak = Math.Max(peak, Math.Max(-low, high));
                    if ((frames + i + 1) % PeakSize == 0)
                        (low, high) = (1, -1);
                }
            }

            if (stored != null)
            {
                lock (this._lock)
                {
                    if (this._isDisposed)
                        return;
                    this._store.Position = this._store.Length;
                    this._store.Write(stored, 0, count * this.Channels * 2);
                }
            }

            frames += count;
            this.Peak = peak;
            if (frames > this.TotalFrames)
                this.TotalFrames = frames;
            Volatile.Write(ref this._frames, frames);
        }

        if (token.IsCancellationRequested)
            return;
        this.TotalFrames = frames;
        this.IsComplete = true;
    }

    /// <summary>AiffFileReader는 offset이 0이 아니면 예외를 내므로 한 번에 읽음</summary>
    private int ReadDirect(long position, byte[] buffer, int count)
    {
        this._reader.Position = position;
        count = (int)Math.Min(count, this._reader.Length - position);
        return count <= 0 ? 0 : this._reader.Read(buffer, 0, count - count % this._reader.WaveFormat.BlockAlign);
    }

    private static int ReadFully(Stream stream, byte[] buffer, int count)
    {
        int total = 0, read;
        while (total < count && (read = stream.Read(buffer, total, count - total)) > 0)
            total += read;
        return total;
    }

    private void ToFloat(byte[] source, float[] target, int count)
    {
        switch (this._bytesPerSample)
        {
            case 1:
                for (int i = 0; i < count; i++)
                    target[i] = (source[i] - 128) / 128f;
                break;
            case 2:
                ShortToFloat(source, target, count);
                break;
            case 3:
                for (int i = 0, o = 0; i < count; i++, o += 3)
                    target[i] = (source[o] | source[o + 1] << 8 | (sbyte)source[o + 2] << 16) / 8388608f;
                break;
            case 4 when this._isFloat:
                Buffer.BlockCopy(source, 0, target, 0, count * 4);
                break;
            case 4:
                for (int i = 0; i < count; i++)
                    target[i] = BitConverter.ToInt32(source, i * 4) / 2147483648f;
                break;
            case 8:
                for (int i = 0; i < count; i++)
                    target[i] = (float)BitConverter.ToDouble(source, i * 8);
                break;
        }

        if (this._isFloat)
        {
            for (int i = 0; i < count; i++)
            {
                if (float.IsNaN(target[i]) || float.IsInfinity(target[i]))
                    target[i] = 0;
            }
        }
    }

    private static void ShortToFloat(byte[] source, float[] target, int count)
    {
        for (int i = 0, o = 0; i < count; i++, o += 2)
            target[i] = (short)(source[o] | source[o + 1] << 8) / 32768f;
    }

    /// <summary>채널이 섞인 샘플을 읽음. 읽지 않은 구간과 파일 밖은 0으로 채움</summary>
    public void Read(long frame, float[] target, int count)
    {
        var channels = this.Channels;
        var skip = (int)Math.Min(count, Math.Max(0, -frame));
        var available = (int)Math.Max(0, Math.Min(count - skip, this.Frames - frame - skip));
        Array.Clear(target, 0, count * channels);
        if (available == 0)
            return;

        var block = channels * (this._isDirect ? this._bytesPerSample : 2);
        var bytes = _bytes;
        if (bytes == null || bytes.Length < available * block)
            _bytes = bytes = new byte[available * block];

        lock (this._lock)
        {
            if (this._isDisposed)
                return;
            var position = (frame + skip) * block;
            if (this._isDirect)
            {
                var read = this.ReadDirect(position, bytes, available * block);
                Array.Clear(bytes, read, available * block - read);
            }
            else
            {
                this._store.Position = position;
                ReadFully(this._store, bytes, available * block);
            }
        }

        if (skip == 0)
        {
            this.Convert(bytes, target, available * channels);
            return;
        }
        var part = new float[available * channels];
        this.Convert(bytes, part, part.Length);
        Array.Copy(part, 0, target, skip * channels, part.Length);
    }

    private void Convert(byte[] bytes, float[] target, int count)
    {
        if (this._isDirect)
            this.ToFloat(bytes, target, count);
        else
            ShortToFloat(bytes, target, count);
    }

    /// <summary>모든 채널의 평균을 읽음. buffer는 count * Channels 이상이어야 함</summary>
    public void ReadMono(long frame, float[] buffer, int count)
    {
        this.Read(frame, buffer, count);
        var channels = this.Channels;
        if (channels == 1)
            return;
        for (int i = 0; i < count; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++)
                sum += buffer[i * channels + c];
            buffer[i] = sum / channels;
        }
    }

    /// <summary>[from, to) 프레임을 포함하는 요약 구간의 최솟값과 최댓값</summary>
    public (float min, float max) GetPeak(long from, long to)
    {
        var last = (Math.Min(to, this.Frames) - 1) / PeakSize;
        int low = short.MaxValue, high = short.MinValue;
        for (var p = Math.Max(0, from) / PeakSize; p <= last; p++)
        {
            low = Math.Min(low, this._mins[p]);
            high = Math.Max(high, this._maxs[p]);
        }
        return low > high ? (0, 0) : (low / (float)short.MaxValue, high / (float)short.MaxValue);
    }

    public void Dispose()
    {
        lock (this._lock)
        {
            this._isDisposed = true;
            this._store?.Dispose();
            if (this._isDirect)
                this._reader?.Dispose();
            this._source?.Dispose();
        }
        if (!this._isDirect && this._store == null)
            this._reader?.Dispose();
    }
}
