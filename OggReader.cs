using System;
using System.IO;

using Concentus;
using Concentus.Oggfile;

using NAudio.Wave;

using NVorbis;

namespace QuickLook.Plugin.WavLabelViewer;

/// <summary>Windows가 기본으로 열지 못하는 Ogg Vorbis와 Opus를 16비트로 풀어 앞에서부터 읽음</summary>
public sealed class OggReader : WaveStream
{
    private const int OpusRate = 48000;

    private readonly FileStream _file;
    private readonly VorbisReader _vorbis;
    private readonly OpusOggReadStream _opus;
    private readonly WaveFormat _format;
    private readonly long _length;

    private float[] _samples = [];
    private short[] _packet = [];
    private int _packetPosition;
    private int _skip;
    private long _position;

    public OggReader(string path)
    {
        this._file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            // 첫 Ogg 페이지에 코덱 이름이 들어 있음
            var head = new byte[128];
            this._file.Read(head, 0, head.Length);
            this._file.Position = 0;
            var opus = System.Text.Encoding.ASCII.GetString(head).IndexOf("OpusHead", StringComparison.Ordinal);
            if (opus > 0)
            {
                var channels = head[opus + 9];
                if (channels is not (1 or 2))
                    throw new InvalidDataException("3채널 이상 Opus는 지원하지 않습니다.");
                this._opus = new OpusOggReadStream(OpusCodecFactory.CreateDecoder(OpusRate, channels), this._file);
                this._format = new WaveFormat(OpusRate, 16, channels);
                this._skip = BitConverter.ToUInt16(head, opus + 10) * channels; // 인코더가 앞에 덧붙인 샘플(pre-skip)
                this._length = Math.Max(0, this._opus.GranuleCount - this._skip / channels) * this._format.BlockAlign;
            }
            else
            {
                this._vorbis = new VorbisReader(this._file, false);
                this._format = new WaveFormat(this._vorbis.SampleRate, 16, this._vorbis.Channels);
                this._length = this._vorbis.TotalSamples * this._format.BlockAlign;
            }
        }
        catch
        {
            this._file.Dispose();
            throw;
        }
    }

    public override WaveFormat WaveFormat => this._format;
    public override long Length => this._length;

    public override long Position
    {
        get => this._position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = this._vorbis != null ? this.ReadVorbis(buffer, offset, count / 2) : this.ReadOpus(buffer, offset, count / 2);
        this._position += read * 2;
        return read * 2;
    }

    private int ReadVorbis(byte[] buffer, int offset, int count)
    {
        if (this._samples.Length < count)
            this._samples = new float[count];
        var read = this._vorbis.ReadSamples(this._samples, 0, count);
        for (int i = 0; i < read; i++)
        {
            var s = (short)Math.Round(Math.Max(-1f, Math.Min(1f, this._samples[i])) * short.MaxValue);
            buffer[offset + i * 2] = (byte)s;
            buffer[offset + i * 2 + 1] = (byte)(s >> 8);
        }
        return read;
    }

    private int ReadOpus(byte[] buffer, int offset, int count)
    {
        var total = 0;
        count = (int)Math.Min(count, (this._length - this._position) / 2); // 마지막 조각 뒤의 채움은 버림
        while (total < count)
        {
            if (this._packetPosition == this._packet.Length)
            {
                if (!this._opus.HasNextPacket)
                    break;
                this._packet = this._opus.DecodeNextPacket() ?? [];
                this._packetPosition = Math.Min(this._skip, this._packet.Length);
                this._skip -= this._packetPosition;
                continue;
            }
            var n = Math.Min(count - total, this._packet.Length - this._packetPosition);
            Buffer.BlockCopy(this._packet, this._packetPosition * 2, buffer, offset + total * 2, n * 2);
            this._packetPosition += n;
            total += n;
        }
        return total;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this._vorbis?.Dispose();
            this._file.Dispose();
        }
        base.Dispose(disposing);
    }
}
