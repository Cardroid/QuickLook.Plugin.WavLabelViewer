using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuickLook.Plugin.WavLabelViewer;

/// <summary>파형, 스펙트로그램, 라벨, 재생 위치를 그리고 마우스 조작을 받음</summary>
public sealed class GraphView : FrameworkElement
{
    public const double LeftMargin = 58;
    public const double RightMargin = 12;
    public const double TierHeight = 28;
    private const double AxisHeight = 22;
    private const double MinSpan = 0.005;

    private static readonly Typeface TextFace = new("Segoe UI, Malgun Gothic");

    // 재생 위치만 바뀔 때 파형과 라벨을 다시 그리지 않도록 층을 나눔
    private readonly DrawingVisual _graphLayer = new();
    private readonly DrawingVisual _labelLayer = new();
    private readonly DrawingVisual _cursorLayer = new();

    private readonly Settings _settings;
    private AudioData _audio;
    private LabelEditor _editor;

    private Spectrogram _spectrogram;
    private BitmapSource _image;
    private double _imageStart;
    private double _imageEnd;
    private bool _isRendering;
    private bool _isRenderPending;

    private double _duration = 1;
    private double _position;
    private double? _hover;
    private (int tier, int index, bool isEnd)? _hoverBoundary;

    private Point _dragOrigin;
    private double _dragViewStart;
    private bool _isDragging;
    private bool _hasDragged;
    private (int tier, int index, bool isEnd)? _dragBoundary;
    private int _dragId;

    public event Action<double> SeekRequested;
    public event Action RenameRequested;
    public event Action ViewChanged;

    public GraphView(Settings settings)
    {
        this._settings = settings;
        this.Focusable = true;
        this.FocusVisualStyle = null;
        this.ClipToBounds = true;
        this.AddVisualChild(this._graphLayer);
        this.AddVisualChild(this._labelLayer);
        this.AddVisualChild(this._cursorLayer);
        this.SizeChanged += (_, _) => this.Redraw();
    }

    public double ViewStart { get; private set; }
    public double ViewEnd { get; private set; } = 1;
    public bool IsEditing { get; set; }

    public double Position
    {
        get => this._position;
        set
        {
            this._position = value;
            this.DrawCursor();
        }
    }

    protected override int VisualChildrenCount => 3;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => this._graphLayer,
        1 => this._labelLayer,
        _ => this._cursorLayer,
    };

    // 빈 곳에서도 마우스를 받게 함
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    #region 좌표

    private double PlotWidth => Math.Max(1, this.ActualWidth - LeftMargin - RightMargin);
    private IReadOnlyList<LabelTier> VisibleTiers => this._editor != null && this._settings.ShowLabels ? this._editor.Tiers : [];
    private double AxisTop => Math.Max(1, this.ActualHeight - AxisHeight);
    private double TiersTop => Math.Max(1, this.AxisTop - this.VisibleTiers.Count * TierHeight);
    private bool HasSpectrogram => this._audio != null && this._settings.Spectrogram != SpectrogramType.Off;
    private bool HasWaveform => this._audio != null && this._settings.ShowWaveform;
    private double SplitHeight => this.HasWaveform && this.HasSpectrogram && this._settings.SplitWaveform ? Math.Round(this.TiersTop * 0.27) : 0;

    private double ToX(double time) => LeftMargin + (time - this.ViewStart) / (this.ViewEnd - this.ViewStart) * this.PlotWidth;
    private double ToTime(double x) => this.ViewStart + (x - LeftMargin) / this.PlotWidth * (this.ViewEnd - this.ViewStart);

    private double MaxFrequency
    {
        get
        {
            var nyquist = this._audio.SampleRate / 2.0;
            return this._settings.MaxFrequency > 0 ? Math.Min(nyquist, this._settings.MaxFrequency) : nyquist;
        }
    }

    /// <summary>이름 입력란이 놓일 자리</summary>
    public Rect GetLabelRect(int tier, int index)
    {
        var label = this._editor.Tiers[tier].Labels[index];
        double left = this.ToX(label.Start), right = this.ToX(label.End);
        var width = Math.Min(this.PlotWidth, Math.Max(100, right - left));
        var x = Math.Max(LeftMargin, Math.Min(LeftMargin + this.PlotWidth - width, (left + right - width) / 2));
        return new Rect(x, this.TiersTop + tier * TierHeight, width, TierHeight);
    }

    #endregion

    #region 상태 변경

    public void SetAudio(AudioData audio)
    {
        this._audio = audio;
        this.UpdateSpectrogram();
    }

    public void SetEditor(LabelEditor editor)
    {
        this._editor = editor;
        this.Redraw();
    }

    public void SetDuration(double duration)
    {
        var wasFull = this.ViewStart <= 0 && this.ViewEnd >= this._duration;
        this._duration = Math.Max(MinSpan, duration);
        if (wasFull)
            this.SetView(0, this._duration);
        else
            this.SetView(this.ViewStart, this.ViewEnd);
    }

    /// <summary>스펙트로그램 설정이 바뀌었을 때 부름</summary>
    public void UpdateSpectrogram()
    {
        var s = this._settings;
        this._spectrogram = this.HasSpectrogram
            ? new Spectrogram(this._audio, s.Spectrogram == SpectrogramType.Mel, s.FFTSize, s.MelBands, this.MaxFrequency, s.SpectrogramColor)
            : null;
        if (this._spectrogram == null)
            this._image = null;
        this.Redraw();
    }

    public void SetView(double start, double end)
    {
        var span = Math.Max(MinSpan, Math.Min(this._duration, end - start));
        this.ViewStart = Math.Max(0, Math.Min(this._duration - span, start));
        this.ViewEnd = this.ViewStart + span;
        this.Redraw();
        this.ViewChanged?.Invoke();
    }

    public void ShowAll() => this.SetView(0, this._duration);

    public void Zoom(double factor, double? center = null)
    {
        var c = center ?? (this.ViewStart + this.ViewEnd) / 2;
        var span = this.ViewEnd - this.ViewStart;
        var next = Math.Max(MinSpan, Math.Min(this._duration, span * factor));
        var start = c - (c - this.ViewStart) * next / span;
        this.SetView(start, start + next);
    }

    /// <summary>재생 위치가 화면을 벗어나면 다음 화면으로 넘김</summary>
    public void Follow(double time)
    {
        var span = this.ViewEnd - this.ViewStart;
        if (!this._isDragging && span < this._duration && (time > this.ViewEnd || time < this.ViewStart))
            this.SetView(time, time + span);
    }

    #endregion

    #region 스펙트로그램 계산

    /// <summary>보이는 구간을 작업 스레드에서 계산함. 계산 중 다시 부르면 끝난 뒤 최신 구간을 한 번만 계산함</summary>
    private async void RequestImage()
    {
        if (this._isRendering)
        {
            this._isRenderPending = true;
            return;
        }

        this._isRendering = true;
        try
        {
            do
            {
                this._isRenderPending = false;
                var spectrogram = this._spectrogram;
                var dpi = VisualTreeHelper.GetDpi(this);
                var width = (int)Math.Round(this.PlotWidth * dpi.DpiScaleX);
                var height = (int)Math.Round((this.TiersTop - this.SplitHeight) * dpi.DpiScaleY);
                if (spectrogram == null || width < 2 || height < 2)
                    break;

                double start = this.ViewStart, end = this.ViewEnd;
                var image = await Task.Run(() => spectrogram.Render(start, end, width, height));
                if (spectrogram == this._spectrogram)
                {
                    this._image = image;
                    this._imageStart = start;
                    this._imageEnd = end;
                    this.DrawGraph();
                }
            }
            while (this._isRenderPending);
        }
        finally
        {
            this._isRendering = false;
        }
    }

    #endregion

    #region 그리기

    private Brush Theme(string key) => (Brush)this.TryFindResource(key) ?? Brushes.Gray;

    private static Brush Fade(Brush brush, double opacity)
    {
        var copy = brush.Clone();
        copy.Opacity = opacity;
        copy.Freeze();
        return copy;
    }

    private FormattedText Text(string text, double size, Brush brush)
        => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, TextFace, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>경계선이 흐려지지 않게 화면 픽셀에 맞춤</summary>
    private double Snap(double v)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return Math.Round(v * scale) / scale;
    }

    public void Redraw()
    {
        if (this.ActualWidth <= LeftMargin + RightMargin || this.ActualHeight <= AxisHeight)
            return;
        this.DrawGraph();
        this.DrawLabels();
        this.DrawCursor();
        this.RequestImage();
    }

    private void DrawGraph()
    {
        using var dc = this._graphLayer.RenderOpen();
        double top = this.SplitHeight, bottom = this.TiersTop, width = this.PlotWidth;
        dc.DrawRectangle(this.Theme("WindowBrush"), null, new Rect(this.RenderSize));
        dc.DrawRectangle(this.Theme("PlotBrush"), null, new Rect(LeftMargin, 0, width, bottom));

        dc.PushClip(new RectangleGeometry(new Rect(LeftMargin, 0, width, bottom)));
        if (this._image != null && this.HasSpectrogram)
        {
            var x = this.ToX(this._imageStart);
            dc.DrawImage(this._image, new Rect(x, top, this.ToX(this._imageEnd) - x, bottom - top));
        }
        if (this.HasWaveform)
            this.DrawWaveform(dc, top > 0 ? top : bottom);
        if (top > 0)
            dc.DrawRectangle(this.Theme("LineBrush"), null, new Rect(LeftMargin, top - 1, width, 1));
        dc.Pop();

        if (this.HasSpectrogram)
            this.DrawFrequencies(dc, top, bottom);
        this.DrawTimes(dc);
    }

    private void DrawFrequencies(DrawingContext dc, double top, double bottom)
    {
        var brush = this.Theme("SubTextBrush");
        var isMel = this._settings.Spectrogram == SpectrogramType.Mel;
        var max = this.MaxFrequency;
        IEnumerable<double> ticks = [125, 250, 500, 1000, 2000, 4000, 8000, 16000, 32000, 64000];
        if (!isMel)
        {
            var step = new double[] { 500, 1000, 2000, 5000, 10000, 20000 }.FirstOrDefault(s => s / max * (bottom - top) > 40);
            ticks = step > 0 ? Enumerable.Range(1, (int)(max / step)).Select(i => i * step) : [];
        }

        var last = double.MaxValue;
        foreach (var f in ticks.Where(f => f <= max))
        {
            var ratio = isMel ? Spectrogram.ToMel(f) / Spectrogram.ToMel(max) : f / max;
            var y = bottom - ratio * (bottom - top);
            var text = this.Text(f < 1000 ? $"{f:0}" : $"{f / 1000:0.#}k", 11, brush);
            var ty = Math.Max(top, y - text.Height / 2);
            if (ty + text.Height > last || ty + text.Height > bottom)
                continue;
            last = ty;
            dc.DrawRectangle(brush, null, new Rect(LeftMargin - 4, this.Snap(y), 4, 1));
            dc.DrawText(text, new Point(LeftMargin - 8 - text.Width, ty));
        }
    }

    private static readonly double[] TimeSteps = [0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 21600];

    private void DrawTimes(DrawingContext dc)
    {
        var brush = this.Theme("SubTextBrush");
        var step = TimeSteps.FirstOrDefault(s => s / (this.ViewEnd - this.ViewStart) * this.PlotWidth > 68);
        if (step == 0)
            step = TimeSteps[TimeSteps.Length - 1];
        for (var i = (long)Math.Ceiling(this.ViewStart / step - 1e-9); i * step <= this.ViewEnd + 1e-9; i++)
        {
            var time = i * step;
            var text = this.Text(FormatTick(time, step), 11, brush);
            var x = this.ToX(time);
            dc.DrawRectangle(brush, null, new Rect(this.Snap(x), this.AxisTop, 1, 4));
            dc.DrawText(text, new Point(Math.Min(x - text.Width / 2, this.ActualWidth - text.Width - 2), this.AxisTop + 5));
        }
    }

    private static string FormatTick(double time, double step)
    {
        var digits = step < 0.01 ? 3 : step < 0.1 ? 2 : step < 1 ? 1 : 0;
        if (time < 60)
            return time.ToString("F" + Math.Max(digits, step < 60 && digits == 0 ? 0 : digits), CultureInfo.InvariantCulture) + "s";
        var rounded = Math.Round(time, digits);
        var minutes = (long)(rounded / 60);
        var seconds = (rounded - minutes * 60).ToString((digits == 0 ? "00" : "00." + new string('0', digits)), CultureInfo.InvariantCulture);
        return minutes < 60 ? $"{minutes}:{seconds}" : $"{minutes / 60}:{minutes % 60:00}:{seconds}";
    }

    private void DrawWaveform(DrawingContext dc, double height)
    {
        var audio = this._audio;
        var isOverlay = this.HasSpectrogram && this.SplitHeight == 0;
        var middle = height / 2;
        var amplitude = height * (isOverlay ? 0.25 : 0.46) / Math.Max(0.01, audio.Peak);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var columns = (int)Math.Ceiling(this.PlotWidth * scale);
        var first = this.ViewStart * audio.SampleRate;
        var perColumn = (this.ViewEnd - this.ViewStart) * audio.SampleRate / columns;
        var brush = isOverlay ? Brushes.White : this.Theme("AccentBrush");
        var outline = Fade(Brushes.Black, 0.75);

        if (perColumn < 4)
        {
            this.DrawSampleLine(dc, middle, amplitude, perColumn, brush, isOverlay ? outline : null);
            return;
        }

        // 요약보다 촘촘하게 보면 실제 샘플을 읽음
        float[] samples = null;
        var from = Math.Max(0, (long)first - 1);
        if (perColumn < AudioData.PeakSize)
        {
            var count = (int)Math.Max(1, Math.Min(audio.Frames - from, (long)(columns * perColumn) + 3));
            samples = new float[count * audio.Channels];
            audio.ReadMono(from, samples, count);
        }

        var tops = new List<Point>(columns);
        var bottoms = new List<Point>(columns);
        for (int i = 0; i < columns; i++)
        {
            var a = (long)(first + i * perColumn);
            var b = Math.Max(a + 1, (long)(first + (i + 1) * perColumn));
            if (a >= audio.Frames)
                break;

            float low, high;
            if (samples == null)
                (low, high) = audio.GetPeak(a, b);
            else
            {
                (low, high) = (1, -1);
                // 앞 칸의 마지막 샘플부터 세어 칸 사이가 끊기지 않게 함
                for (var k = Math.Max(0, a - 1 - from); k < b - from && k < samples.Length / audio.Channels; k++)
                {
                    low = Math.Min(low, samples[k]);
                    high = Math.Max(high, samples[k]);
                }
            }
            if (low > high)
                (low, high) = (0, 0);
            var x = LeftMargin + i / scale;
            tops.Add(new Point(x, middle - high * amplitude - 0.5));
            bottoms.Add(new Point(x, middle - low * amplitude + 0.5));
        }
        if (tops.Count == 0)
            return;

        bottoms.Reverse();
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(tops[0], true, true);
            g.PolyLineTo(tops, true, false);
            g.PolyLineTo(bottoms, true, false);
        }
        geometry.Freeze();

        // 확대할수록 칠해지는 넓이가 줄어 흐려 보이므로 점점 불투명하게 함
        var opacity = Math.Max(this._settings.WaveformOpacity / 100.0, Math.Min(1, 1.15 - perColumn / 60));
        dc.PushOpacity(opacity);
        if (isOverlay)
            dc.DrawGeometry(null, new Pen(outline, 2), geometry);
        dc.DrawGeometry(brush, null, geometry);
        dc.Pop();
    }

    /// <summary>크게 확대하면 샘플을 선으로 잇고, 더 확대하면 샘플마다 점을 찍음</summary>
    private void DrawSampleLine(DrawingContext dc, double middle, double amplitude, double perColumn, Brush brush, Brush outline)
    {
        var audio = this._audio;
        var from = Math.Max(0, (long)(this.ViewStart * audio.SampleRate) - 1);
        var count = (int)Math.Min(audio.Frames - from, (long)((this.ViewEnd - this.ViewStart) * audio.SampleRate) + 4);
        if (count < 2)
            return;
        var samples = new float[count * audio.Channels];
        audio.ReadMono(from, samples, count);

        var points = new Point[count];
        for (int i = 0; i < count; i++)
            points[i] = new Point(this.ToX((from + i) / (double)audio.SampleRate), middle - samples[i] * amplitude);

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(points[0], false, false);
            g.PolyLineTo(points, true, true);
        }
        geometry.Freeze();
        if (outline != null)
            dc.DrawGeometry(null, new Pen(outline, 4), geometry);
        dc.DrawGeometry(null, new Pen(brush, 1.6), geometry);
        if (perColumn < 0.12)
        {
            foreach (var p in points)
                dc.DrawEllipse(brush, null, p, 2.8, 2.8);
        }
    }

    private void DrawLabels()
    {
        using var dc = this._labelLayer.RenderOpen();
        var tiers = this.VisibleTiers;
        if (tiers.Count == 0)
            return;

        var accent = this.Theme("AccentBrush");
        var textBrush = this.Theme("TextBrush");
        var subBrush = this.Theme("SubTextBrush");
        var guide = Fade(accent, 0.6);
        double left = LeftMargin, right = LeftMargin + this.PlotWidth, plotBottom = this.TiersTop;
        var activeTier = this._editor.SelectedTier >= 0 ? this._editor.SelectedTier : 0;

        for (int t = 0; t < tiers.Count; t++)
        {
            var tier = tiers[t];
            var y = plotBottom + t * TierHeight;
            var name = this.Text(tier.Name, 11, subBrush);
            name.MaxTextWidth = LeftMargin - 10;
            name.MaxLineCount = 1;
            name.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(name, new Point(Math.Max(4, LeftMargin - 8 - name.Width), y + (TierHeight - name.Height) / 2));

            dc.PushClip(new RectangleGeometry(new Rect(left, 0, right - left, this.AxisTop)));
            dc.DrawRectangle(this.Theme(t % 2 == 0 ? "BarBrush" : "WindowBrush"), null, new Rect(left, y, right - left, TierHeight));

            // 라벨이 빽빽하면 경계선이 그래프와 라벨 칸을 덮으므로 안내선을 숨기고 옅게 그림
            var visibleCount = tier.Labels.Count(l => l.End >= this.ViewStart && l.Start <= this.ViewEnd);
            var isDense = visibleCount * 5 > this.PlotWidth;
            var line = isDense ? Fade(accent, 0.3) : accent;
            var lastLine = double.MinValue;
            for (int i = 0; i < tier.Labels.Count; i++)
            {
                var label = tier.Labels[i];
                if (label.End < this.ViewStart || label.Start > this.ViewEnd)
                    continue;

                double a = this.ToX(label.Start), b = this.ToX(label.End);
                var isPoint = tier.IsPointAt(i);
                if (t == this._editor.SelectedTier && i == this._editor.SelectedIndex)
                {
                    if (isPoint)
                        dc.DrawRectangle(Fade(accent, 0.3), null, new Rect(a - 3, y, 7, TierHeight));
                    else
                    {
                        dc.DrawRectangle(Fade(accent, 0.3), null, new Rect(a, y, b - a, TierHeight));
                        dc.DrawRectangle(Fade(accent, 0.12), null, new Rect(a, 0, b - a, plotBottom));
                    }
                }

                // 전체 보기에서 라벨이 수만 개여도 화면 픽셀 수만큼만 그림
                foreach (var x in isPoint ? [a] : new[] { a, b })
                {
                    var snapped = this.Snap(x);
                    if (snapped <= lastLine)
                        continue;
                    lastLine = snapped;
                    dc.DrawRectangle(line, null, new Rect(snapped, y, 1, TierHeight));
                    if (t == activeTier && !isDense)
                        dc.DrawRectangle(guide, null, new Rect(snapped, 0, 1, plotBottom));
                }

                if (label.Text.Length == 0)
                    continue;
                if (isPoint)
                {
                    var limit = i + 1 < tier.Labels.Count ? this.ToX(tier.Labels[i + 1].Start) : right;
                    if (limit - a > 12)
                    {
                        var text = this.Text(label.Text, 13, textBrush);
                        if (text.Width + 8 < limit - a)
                            dc.DrawText(text, new Point(a + 5, y + (TierHeight - text.Height) / 2));
                    }
                }
                else
                {
                    double visibleLeft = Math.Max(a, left), visibleRight = Math.Min(b, right);
                    if (visibleRight - visibleLeft < 9)
                        continue;
                    var text = this.Text(label.Text, 13, textBrush);
                    if (text.Width + 4 < visibleRight - visibleLeft)
                        dc.DrawText(text, new Point((visibleLeft + visibleRight - text.Width) / 2, y + (TierHeight - text.Height) / 2));
                    else if (visibleRight - visibleLeft > 40)
                    {
                        text.MaxTextWidth = visibleRight - visibleLeft - 6;
                        text.MaxLineCount = 1;
                        text.Trimming = TextTrimming.CharacterEllipsis;
                        dc.DrawText(text, new Point(visibleLeft + 3, y + (TierHeight - text.Height) / 2));
                    }
                }
            }
            dc.Pop();
        }

        if ((this._dragBoundary ?? this._hoverBoundary) is { } hover && hover.tier < tiers.Count && hover.index < tiers[hover.tier].Labels.Count)
        {
            var label = tiers[hover.tier].Labels[hover.index];
            var x = this.ToX(hover.isEnd ? label.End : label.Start);
            dc.DrawRectangle(accent, null, new Rect(x - 1.5, plotBottom + hover.tier * TierHeight, 3, TierHeight));
            dc.DrawRectangle(accent, null, new Rect(x - 1, 0, 2, plotBottom));
        }
    }

    private void DrawCursor()
    {
        using var dc = this._cursorLayer.RenderOpen();
        double left = LeftMargin, right = LeftMargin + this.PlotWidth, bottom = this.AxisTop;

        // 마우스 위치를 옅은 선과 시각으로 표시
        if (this._hover is { } time && !this._isDragging && this._hoverBoundary == null)
        {
            var x = this.Snap(this.ToX(time));
            dc.DrawRectangle(Fade(Brushes.Black, 0.35), null, new Rect(x - 1, 0, 3, bottom));
            dc.DrawRectangle(Fade(Brushes.White, 0.55), null, new Rect(x, 0, 1, bottom));
            var text = this.Text(ViewerPanel.FormatTime(time, 3), 11, this.Theme("TextBrush"));
            var width = text.Width + 10;
            var box = new Rect(Math.Max(0, Math.Min(this.ActualWidth - width, x - width / 2)), bottom + 2, width, text.Height + 3);
            dc.DrawRoundedRectangle(this.Theme("PressBrush"), null, box, 3, 3);
            dc.DrawText(text, new Point(box.X + 5, box.Y + 1));
        }

        if (this._audio != null)
        {
            var x = this.ToX(this._position);
            if (x >= left - 1 && x <= right + 1)
                dc.DrawRectangle(CursorBrush, null, new Rect(this.Snap(x) - 1, 0, 2, bottom));
        }
    }

    private static readonly Brush CursorBrush = CreateCursorBrush();

    private static Brush CreateCursorBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xff, 0x4d, 0x4d));
        brush.Freeze();
        return brush;
    }

    #endregion

    #region 마우스

    private int TierAt(double y) => y >= this.TiersTop && y < this.AxisTop ? Math.Min(this.VisibleTiers.Count - 1, (int)((y - this.TiersTop) / TierHeight)) : -1;

    private (int, int, bool)? BoundaryAt(Point p)
    {
        if (!this.IsEditing || p.Y > this.AxisTop || p.X < LeftMargin - 6)
            return null;
        var tiers = this.VisibleTiers;
        var t = this.TierAt(p.Y);
        if (t < 0)
            t = Math.Max(0, this._editor.SelectedTier);
        if (t >= tiers.Count)
            return null;

        (int, int, bool)? best = null;
        var distance = 6.0;
        var labels = tiers[t].Labels;
        for (int i = 0; i < labels.Count; i++)
        {
            foreach (var isEnd in tiers[t].IsPointAt(i) ? [false] : new[] { false, true })
            {
                var d = Math.Abs(this.ToX(isEnd ? labels[i].End : labels[i].Start) - p.X);
                // 맞닿은 경계는 선택한 라벨 쪽을 우선함
                if (d < distance || d == distance && best != null && t == this._editor.SelectedTier && i == this._editor.SelectedIndex)
                {
                    distance = d;
                    best = (t, i, isEnd);
                }
            }
        }
        return best;
    }

    private void SelectAt(Point p)
    {
        var t = this.TierAt(p.Y);
        if (t < 0)
            return;
        var tier = this.VisibleTiers[t];
        var time = this.ToTime(p.X);
        var index = tier.Labels.FindIndex(l => l.Start < l.End && time >= l.Start && time < l.End);
        for (int i = 0; i < tier.Labels.Count; i++)
        {
            var x = this.ToX(tier.Labels[i].Start);
            if (tier.IsPointAt(i) && p.X > x - 6 && p.X < x + 18)
                index = i;
        }
        this._editor.Select(t, index);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        this.Focus();
        var p = e.GetPosition(this);
        if (e.ClickCount == 2 && this.TierAt(p.Y) >= 0)
        {
            this.SelectAt(p);
            if (this.IsEditing && this._editor.Selected != null)
                this.RenameRequested?.Invoke();
            e.Handled = true;
            return;
        }

        this._dragOrigin = p;
        this._dragViewStart = this.ViewStart;
        this._dragBoundary = this.BoundaryAt(p);
        this._dragId++;
        this._hasDragged = false;
        this._isDragging = this.CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        this._hover = p.X >= LeftMargin && p.X <= LeftMargin + this.PlotWidth ? this.ToTime(p.X) : null;

        if (!this._isDragging)
        {
            var boundary = this.BoundaryAt(p);
            if (boundary != this._hoverBoundary)
            {
                this._hoverBoundary = boundary;
                this.DrawLabels();
            }
            this.Cursor = boundary != null ? Cursors.SizeWE : this.TierAt(p.Y) >= 0 ? Cursors.Hand : Cursors.Arrow;
            this.DrawCursor();
            return;
        }

        if (!this._hasDragged && Math.Abs(p.X - this._dragOrigin.X) <= 3)
            return;
        this._hasDragged = true;

        if (this._dragBoundary is { } drag)
        {
            this._editor.MoveBoundary(drag.tier, drag.index, drag.isEnd, this.ToTime(p.X), "drag" + this._dragId);
            return;
        }
        this.Cursor = Cursors.ScrollWE;
        var span = this.ViewEnd - this.ViewStart;
        var start = this._dragViewStart - (p.X - this._dragOrigin.X) / this.PlotWidth * span;
        this.SetView(start, start + span);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!this._isDragging)
            return;
        var wasClick = !this._hasDragged;
        var boundary = this._dragBoundary;
        this.ReleaseMouseCapture();
        if (!wasClick)
            return;

        var p = e.GetPosition(this);
        if (this.TierAt(p.Y) >= 0)
            this.SelectAt(p);
        else if (boundary == null && p.X >= LeftMargin && p.X <= LeftMargin + this.PlotWidth && this._audio != null)
            this.SeekRequested?.Invoke(this.ToTime(p.X));
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        this._isDragging = false;
        this._dragBoundary = null;
        this._hoverBoundary = null;
        this.DrawLabels();
        this.DrawCursor();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        this._hover = null;
        this._hoverBoundary = null;
        this.DrawLabels();
        this.DrawCursor();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (this._isDragging)
            return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            var delta = -Math.Sign(e.Delta) * (this.ViewEnd - this.ViewStart) * 0.12;
            this.SetView(this.ViewStart + delta, this.ViewEnd + delta);
        }
        else
            this.Zoom(e.Delta > 0 ? 1 / 1.2 : 1.2, this.ToTime(Math.Max(LeftMargin, e.GetPosition(this).X)));
        e.Handled = true;
    }

    #endregion
}
