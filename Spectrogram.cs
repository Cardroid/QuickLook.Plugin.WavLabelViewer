using System;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using NWaves.Transforms;

namespace QuickLook.Plugin.WavLabelViewer;

public enum SpectrogramType
{
    Off,
    Linear,
    Mel,
}

public enum SpectrogramColor
{
    Inferno,
    Gray,
}

/// <summary>
/// 화면에 보이는 구간만 화면 해상도로 계산하는 스펙트로그램. 계산량이 파일 길이와 무관함
/// </summary>
public sealed class Spectrogram
{
    private const float DynamicRange = 72; // dB
    private const int MaxFramesPerColumn = 4;

    private readonly AudioData _audio;
    private readonly bool _isMel;
    private readonly int _fftSize;
    private readonly int _bands;
    private readonly double _maxFrequency;
    private readonly float[] _window;
    private readonly float _scale;
    private readonly int[] _colors;
    private readonly (int first, float[] weights)[] _filters;

    private long _referenceFrames = -1;
    private float _reference;

    public Spectrogram(AudioData audio, bool isMel, int fftSize, int melBands, double maxFrequency, SpectrogramColor color)
    {
        this._audio = audio;
        this._isMel = isMel;
        this._fftSize = fftSize;
        this._maxFrequency = maxFrequency;
        this._bands = isMel ? melBands : fftSize / 2 + 1;
        this._window = new float[fftSize];
        double sum = 0;
        for (int i = 0; i < fftSize; i++)
            sum += this._window[i] = (float)(0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (fftSize - 1)));
        this._scale = (float)(4 / (sum * sum)); // 최대 진폭의 사인파가 0 dB가 되게 함
        this._colors = CreateColors(color);
        if (isMel)
            this._filters = this.CreateFilters();
    }

    public static double ToMel(double frequency) => 2595 * Math.Log10(1 + frequency / 700);

    public static double FromMel(double mel) => 700 * (Math.Pow(10, mel / 2595) - 1);

    private (int, float[])[] CreateFilters()
    {
        var filters = new (int, float[])[this._bands];
        double Bin(int i) => FromMel(ToMel(this._maxFrequency) * i / (this._bands + 1)) * this._fftSize / this._audio.SampleRate;

        for (int b = 0; b < this._bands; b++)
        {
            double left = Bin(b), center = Bin(b + 1), right = Bin(b + 2);
            var first = (int)Math.Ceiling(left);
            var last = Math.Min(this._fftSize / 2, (int)Math.Floor(right));
            var weights = new float[Math.Max(0, last - first + 1)];
            float sum = 0;
            for (int k = first; k <= last; k++)
                sum += weights[k - first] = (float)(k < center ? (k - left) / (center - left) : (right - k) / (right - center));

            if (sum < 1e-3f)
            {
                // 낮은 주파수에서는 필터 폭이 FFT 간격보다 좁을 수 있으므로 이웃한 두 값을 보간
                first = Math.Min(this._fftSize / 2 - 1, (int)center);
                var t = (float)(center - first);
                weights = [1 - t, t];
                sum = 1;
            }
            for (int i = 0; i < weights.Length; i++)
                weights[i] /= sum;
            filters[b] = (first, weights);
        }
        return filters;
    }

    private static int[] CreateColors(SpectrogramColor color)
    {
        byte[][] inferno = [[0, 0, 4], [31, 12, 72], [85, 15, 109], [136, 34, 106], [186, 54, 85], [227, 89, 51], [249, 140, 10], [249, 201, 50], [252, 255, 164]];
        var colors = new int[256];
        for (int i = 0; i < 256; i++)
        {
            var p = i / 255.0 * 8;
            var k = Math.Min(7, (int)p);
            int Channel(int c) => color == SpectrogramColor.Gray ? i * 235 / 255 : (int)(inferno[k][c] + (inferno[k + 1][c] - inferno[k][c]) * (p - k));
            colors[i] = 255 << 24 | Channel(0) << 16 | Channel(1) << 8 | Channel(2);
        }
        return colors;
    }

    private sealed class Worker(int fftSize, int bands, int channels)
    {
        public readonly RealFft Fft = new(fftSize);
        public readonly float[] Samples = new float[fftSize * channels];
        public readonly float[] Frame = new float[fftSize];
        public readonly float[] Power = new float[fftSize / 2 + 1];
        public readonly float[] Sum = new float[fftSize / 2 + 1];
        public readonly float[] Level = new float[bands];
    }

    private Worker CreateWorker() => new(this._fftSize, this._bands, this._audio.Channels);

    /// <summary>center를 중심으로 width 프레임 안의 평균 세기를 dB로 구함</summary>
    private void Analyze(Worker w, double center, double width)
    {
        var count = Math.Max(1, Math.Min(MaxFramesPerColumn, (int)Math.Ceiling(width / this._fftSize)));
        Array.Clear(w.Sum, 0, w.Sum.Length);
        for (int f = 0; f < count; f++)
        {
            var middle = center + width * ((f + 0.5) / count - 0.5);
            this._audio.ReadMono((long)Math.Round(middle) - this._fftSize / 2, w.Samples, this._fftSize);
            for (int i = 0; i < this._fftSize; i++)
                w.Frame[i] = w.Samples[i] * this._window[i];
            w.Fft.PowerSpectrum(w.Frame, w.Power, false);
            for (int k = 0; k < w.Sum.Length; k++)
                w.Sum[k] += w.Power[k];
        }

        var scale = this._scale / count;
        for (int b = 0; b < this._bands; b++)
        {
            float power = 0;
            if (this._isMel)
            {
                var (first, weights) = this._filters[b];
                for (int i = 0; i < weights.Length; i++)
                    power += w.Sum[first + i] * weights[i];
            }
            else
                power = w.Sum[b];
            w.Level[b] = 10 * (float)Math.Log10(power * scale + 1e-12);
        }
    }

    /// <summary>확대하거나 옮겨도 색이 변하지 않게 파일 전체에서 고르게 뽑은 구간의 최댓값을 기준으로 삼음</summary>
    private float GetReference()
    {
        var frames = this._audio.Frames;
        if (frames == this._referenceFrames)
            return this._reference;

        const int count = 600;
        var gate = new object();
        var max = -70f; // 무음에 가까운 파일의 잡음이 밝게 나오지 않게 하는 하한
        Parallel.For(0, count, this.CreateWorker, (i, _, w) =>
        {
            this.Analyze(w, (i + 0.5) * frames / count, 1);
            var level = float.MinValue;
            foreach (var v in w.Level)
                level = Math.Max(level, v);
            lock (gate)
                max = Math.Max(max, level);
            return w;
        }, _ => { });

        this._reference = max;
        this._referenceFrames = frames;
        return max;
    }

    public BitmapSource Render(double start, double end, int width, int height)
    {
        var reference = this.GetReference();
        var rate = this._audio.SampleRate;
        var frames = this._audio.Frames;
        var framesPerColumn = (end - start) * rate / width;
        var pixels = new int[width * height];

        // 세로 픽셀마다 대응하는 띠의 위치
        var positions = new float[height + 1];
        for (int y = 0; y <= height; y++)
        {
            var ratio = 1 - y / (double)height;
            positions[y] = (float)(this._isMel ? ratio * (this._bands + 1) - 1 : ratio * this._maxFrequency * this._fftSize / rate);
        }

        Parallel.For(0, width, this.CreateWorker, (x, _, w) =>
        {
            var center = start * rate + (x + 0.5) * framesPerColumn;
            if (center < 0 || center >= frames)
                return w;
            this.Analyze(w, center, framesPerColumn);

            for (int y = 0; y < height; y++)
            {
                float high = positions[y], low = positions[y + 1], level;
                if (high - low > 1)
                {
                    // 픽셀 하나에 띠가 여러 개면 가는 선이 사라지지 않게 최댓값을 씀
                    level = float.MinValue;
                    for (int b = Math.Max(0, (int)Math.Ceiling(low)); b <= Math.Min(this._bands - 1, (int)high); b++)
                        level = Math.Max(level, w.Level[b]);
                }
                else
                {
                    var p = Math.Max(0, Math.Min(this._bands - 1, (high + low) / 2));
                    var b = Math.Min(this._bands - 2, (int)p);
                    level = w.Level[b] + (w.Level[b + 1] - w.Level[b]) * (p - b);
                }
                var color = (level - reference + DynamicRange) / DynamicRange * 255;
                pixels[y * width + x] = this._colors[color <= 0 ? 0 : color >= 255 ? 255 : (int)color];
            }
            return w;
        }, _ => { });

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
