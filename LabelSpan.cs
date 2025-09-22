using ScottPlot;
using ScottPlot.Plottables;

using SkiaSharp;

namespace QuickLook.Plugin.WavLabelViewer;

public class LabelSpan : HorizontalSpan, IRenderLast
{
    public LabelSpan(LabelLine labelLine) : base()
    {
        this.LabelStyle.Alignment = Alignment.LowerRight;
        this.LabelStyle.BackgroundColor = Colors.Transparent;
        this.LabelStyle.Bold = true;
        this.LabelStyle.FontSize = 14f;
        this.LabelStyle.ForeColor = Colors.White;
        this.LabelStyle.BackgroundColor = Colors.Black.WithAlpha(0.5);
        this.LabelStyle.Padding = 5f;

        this.LineStyle.Width = 1;
        //this.LineStyle.Color = PrimaryColor;

        //this.FillStyle.Color = PrimaryColor.WithAlpha(0.25);

        this.IsDraggable = false;
        this.IsResizable = false;

        this.Left = labelLine.Start;
        this.Right = labelLine.End;
        this.Text = labelLine.Text;
    }

    public void RenderLast(RenderPack rp)
    {
        if (!this.LabelStyle.IsVisible || string.IsNullOrEmpty(this.LabelStyle.Text))
            return;

        float currPixelX = this.Axes.GetPixelX(this.Right);
        float prevPixelX = this.Axes.GetPixelX(this.Left);

        if (this.LabelStyle.LastRenderPixelRect.Width > currPixelX - prevPixelX)
            return;

        if (!rp.DataRect.ContainsX(currPixelX))
            return;

        // 랜더링 위치 수정
        var fontPixels = this.LabelStyle.FontSize * 96 / 72; // 96 = DPI
        this.LabelStyle.OffsetX = -(fontPixels / 2);
        this.LabelStyle.OffsetY = -(fontPixels / 3) * 2;

        float y = rp.DataRect.Bottom + this.LabelStyle.PixelPadding.Bottom;
        rp.CanvasState.DisableClipping();
        using SKPaint paint = new();
        this.LabelStyle.Render(rp.Canvas, new Pixel(currPixelX, y), paint);
    }

    public LabelStyle LabelStyle { get; } = new LabelStyle();

    public string Text
    {
        get => this.LabelStyle.Text;
        set => this.LabelStyle.Text = value;
    }
}
