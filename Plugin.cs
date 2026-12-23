using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;

using NAudio.Wave;

using NWaves.Transforms;

using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;

using ScottPlot;
using ScottPlot.Interactivity.UserActionResponses;
using ScottPlot.TickGenerators;
using ScottPlot.WPF;

namespace QuickLook.Plugin.WavLabelViewer
{
    public class Plugin : IViewer
    {
        public int Priority => 0;

        private string DllLocation;

        public bool IsSettingsUpdated = false;

        public void Init()
        {
            this.DllLocation = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

            AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve += AssemblyResolve;
            AppDomain.CurrentDomain.AssemblyResolve += AssemblyResolve;
        }

        public bool CanHandle(string path)
        {
            if (!Directory.Exists(path))
            {
                var ext = Path.GetExtension(path).ToLower();
                return ext == ".lab";
            }
            return false;
        }

        public void Prepare(string path, ContextObject context)
        {
            var max = WindowHelper.GetCurrentDesktopSize();
            context.PreferredSize = new Size(max.Width * 0.75, max.Height * 0.75);
        }

        public void View(string path, ContextObject context)
        {
            if (!this.IsSettingsUpdated)
            {
                Settings.Update();
                this.IsSettingsUpdated = true;
            }

            var settings = Settings.Load();

            var wavpath = Path.ChangeExtension(path, ".wav");
            var labpath = Path.ChangeExtension(path, ".lab");

            bool isWavExists = File.Exists(wavpath);

            var labels = LabelLine.LoadFrom(labpath);

            var viewer = new WpfPlot();
            var plot = viewer.Plot;

            double duration = labels.Length > 0 ? labels[labels.Length - 1].End : 0;

            viewer.Menu.AddSeparator();

            viewer.UserInputProcessor.RemoveAll<DoubleClickBenchmark>();
            //viewer.UserInputProcessor.RemoveAll<MouseDragPan>();
            //viewer.UserInputProcessor.RemoveAll<MouseDragZoom>();
            //viewer.UserInputProcessor.UserActionResponses.Add(new MouseDragPan(StandardMouseButtons.Right));
            viewer.UserInputProcessor.Enable();

            static string SampleCountToTimeTickFormatter(double position)
            {
                if (position == 0)
                    return "0s";
                else
                    return $"{position:f2}s";
            }

            plot.Axes.Left.RemoveTickGenerator();
            plot.Axes.Bottom.TickGenerator = new NumericAutomatic() { LabelFormatter = SampleCountToTimeTickFormatter };

            //plot.Add.Palette = new ScottPlot.Palettes.Penumbra();

            if (OSThemeHelper.AppsUseDarkTheme())
            {
                // change figure colors
                plot.FigureBackground.Color = Color.FromHex("#181818");
                plot.DataBackground.Color = Color.FromHex("#1f1f1f");

                // change axis and grid colors
                plot.Axes.Color(Color.FromHex("#d7d7d7"));
                plot.Grid.MajorLineColor = Color.FromHex("#404040");

                // change legend colors
                plot.Legend.BackgroundColor = Color.FromHex("#404040");
                plot.Legend.FontColor = Color.FromHex("#d7d7d7");
                plot.Legend.OutlineColor = Color.FromHex("#d7d7d7");

                plot.Grid.YAxisStyle.MajorLineStyle.IsVisible = false;
                plot.Grid.XAxisStyle.MajorLineStyle.Color = Color.FromHex("#545a6a");
            }

            if (isWavExists)
            {
                using var audio = new WaveFileReader(wavpath);
                var reader = ToSampleProvider(audio);
                var sampleCount = audio.Length / audio.WaveFormat.BlockAlign;
                float[] samples = new float[Math.Max(1, sampleCount)]; // SignalConst는 빈 배열을 받지 못함
                var wf = audio.WaveFormat;
                var wavDuration = sampleCount / (double)wf.SampleRate;

                if (duration < wavDuration)
                    duration = wavDuration;

                int channels = wf.Channels;
                float[] buffer = new float[4096 * channels];
                int samplesIndex = 0;
                int samplesRead;
                while ((samplesRead = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    for (int i = 0; i + channels <= samplesRead; i += channels)
                    {
                        float sum = 0;
                        for (int c = 0; c < channels; c++)
                            sum += buffer[i + c];
                        samples[samplesIndex++] = sum / channels;
                    }
                }

                var fftSize = settings.FFTSize;
                var hopSize = settings.HopSize;
                var windowType = settings.WindowType;

                int frameSize = fftSize;
                int fftBins = fftSize / 2 + 1;
                int frameCount = samples.Length / hopSize + 1;

                var spectrogram = new double[fftBins, frameCount];

                var window = NWaves.Windows.Window.OfType(windowType, frameSize);

                Parallel.For(0, frameCount, () => (fft: new Fft(fftSize), re: new float[fftSize], im: new float[fftSize]), (frameIndex, _, local) => {
                    var (fft, re, im) = local;
                    Array.Clear(im, 0, im.Length);

                    // 프레임의 중심이 frameIndex * hopSize 샘플에 오도록 하고, 범위 밖은 0으로 채움
                    int pos = frameIndex * hopSize - frameSize / 2;

                    for (int n = 0; n < frameSize; n++)
                    {
                        int index = pos + n;
                        re[n] = index >= 0 && index < samples.Length ? samples[index] * window[n] : 0;
                    }

                    fft.Direct(re, im);

                    for (int k = 0; k < fftBins; k++)
                    {
                        var mag = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
                        spectrogram[(fftBins - 1) - k, frameIndex] = 20 * Math.Log10(mag + 1e-10f);
                    }

                    return local;
                }, _ => { });

                double freq = (fftBins - 1) * ((wf.SampleRate / 2) / (fftBins - 1));
                var logYMax = Math.Log10(freq + 1);

                var heatmapAxis = plot.Axes.AddLeftAxis();
                heatmapAxis.RemoveTickGenerator();

                LogMinorTickGenerator minorTickGen = new();
                NumericAutomatic tickGen = new() {
                    MinorTickGenerator = minorTickGen
                };
                heatmapAxis.TickGenerator = tickGen;
                heatmapAxis.IsVisible = false;

                // Extent와 Colormap은 설정할 때마다 모든 셀의 색을 다시 계산하므로 실제 데이터는 마지막에 한 번만 넣음
                var heatmapPlot = plot.Add.Heatmap(new double[1, 1]);
                heatmapPlot.IsVisible = settings.ShowSpectrogram;
                heatmapPlot.Axes.YAxis = heatmapAxis;
                double hopSeconds = hopSize / (double)wf.SampleRate;
                heatmapPlot.Extent = new CoordinateRect(-hopSeconds / 2, (frameCount - 0.5) * hopSeconds, 0, logYMax);
                heatmapPlot.Colormap = new ScottPlot.Colormaps.Inferno();
                heatmapPlot.Intensities = spectrogram;
                heatmapPlot.Update(); // Intensities만 바꾸면 비트맵 크기가 맞지 않아 렌더링 중 잘못된 메모리를 읽음

                // 자동 범위는 Y축별로 계산되어 스펙트로그램 쪽 X 범위가 마지막에 적용되므로, WAV보다 긴 라벨도 보이도록 전체 길이를 포함시킴
                var fullRange = plot.Add.HorizontalSpan(0, duration, Colors.Transparent);
                fullRange.LineStyle.IsVisible = false;
                fullRange.Axes.YAxis = heatmapAxis;

                if (settings.UseAxesLock)
                {
                    plot.Axes.Rules.Add(new PlotAxisLimitRule(new AxisLimits(0.0, duration, 0, logYMax), heatmapAxis));
                    plot.Axes.Rules.Add(new PlotAxisFixedLimitRule(new CoordinateRange(0, logYMax), heatmapAxis));
                }

                var signalPlot = plot.Add.SignalConst(samples, 1.0 / wf.SampleRate);
                signalPlot.IsVisible = settings.ShowWaveform;
                signalPlot.Color = Colors.Blue.WithAlpha(0.5);

                viewer.Menu.Add("Toggle Waveform", (p) => {
                    settings.ShowWaveform = !settings.ShowWaveform;
                    signalPlot.IsVisible = settings.ShowWaveform;
                    viewer.Refresh();
                    settings.Save();
                });
                viewer.Menu.Add("Toggle Spectrogram", (p) => {
                    settings.ShowSpectrogram = !settings.ShowSpectrogram;
                    heatmapPlot.IsVisible = settings.ShowSpectrogram;
                    viewer.Refresh();
                    settings.Save();
                });
            }

            if (duration <= 0)
                duration = 1;

            if (settings.UseAxesLock)
            {
                plot.Axes.Rules.Add(new PlotAxisLimitRule(new AxisLimits(0.0, duration, -1f, 1f), plot.Axes.Left));
                plot.Axes.Rules.Add(new PlotAxisFixedLimitRule(new CoordinateRange(-1f, 1f), plot.Axes.Left));
            }

            var labelSpans = new List<LabelSpan>();
            var labelSpanLineStyleColor = Colors.Red;
            var labelSpanFillStyleColor = Colors.Transparent;
            //var labelSpanFillStyleColor = labelSpanLineStyleColor.WithAlpha(0.15);
            foreach (var label in labels)
            {
                LabelSpan labelSpan = new(label) {
                    IsVisible = settings.ShowLabels
                };
                labelSpan.LineStyle.Color = labelSpanLineStyleColor;
                labelSpan.FillStyle.Color = labelSpanFillStyleColor;
                plot.PlottableList.Add(labelSpan);
                labelSpans.Add(labelSpan);
            }

            viewer.Menu.Add("Toggle Label", (p) => {
                settings.ShowLabels = !settings.ShowLabels;
                foreach (var labelSpan in labelSpans)
                    labelSpan.IsVisible = settings.ShowLabels;
                viewer.Refresh();
                settings.Save();
            });

            viewer.Refresh();

            context.ViewerContent = viewer;
            context.Title = Path.GetFileName(path);

            context.IsBusy = false;
        }

        public void Cleanup()
        {
            AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve -= AssemblyResolve;
            AppDomain.CurrentDomain.AssemblyResolve -= AssemblyResolve;
        }

        private static ISampleProvider ToSampleProvider(WaveFileReader audio)
        {
            var wf = audio.WaveFormat;
            if (wf.Encoding != WaveFormatEncoding.Extensible || wf is not WaveFormatExtraData extensible)
                return audio.ToSampleProvider();

            // NAudio는 WAVE_FORMAT_EXTENSIBLE을 변환하지 못하므로 SubFormat GUID 앞 2바이트의 실제 인코딩으로 바꿈
            var encoding = (WaveFormatEncoding)BitConverter.ToUInt16(extensible.ExtraData, 6);
            var format = WaveFormat.CreateCustomFormat(encoding, wf.SampleRate, wf.Channels, wf.AverageBytesPerSecond, wf.BlockAlign, wf.BitsPerSample);
            return new RawSourceWaveStream(audio, format).ToSampleProvider();
        }

        private Assembly AssemblyResolve(object sender, ResolveEventArgs e)
        {
            var assemblyPath = Path.Combine(this.DllLocation, new AssemblyName(e.Name).Name + ".dll");
            if (File.Exists(assemblyPath))
                return Assembly.LoadFrom(assemblyPath);
            else if (Environment.Is64BitProcess)
            {
                assemblyPath = Path.Combine(this.DllLocation, "x64", new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(assemblyPath))
                    return Assembly.LoadFrom(assemblyPath);
            }
            else
            {
                assemblyPath = Path.Combine(this.DllLocation, "x86", new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(assemblyPath))
                    return Assembly.LoadFrom(assemblyPath);
            }

            return null;
        }
    }
}