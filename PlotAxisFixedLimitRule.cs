using System.Linq;

using ScottPlot;

namespace QuickLook.Plugin.WavLabelViewer;

public class PlotAxisFixedLimitRule(CoordinateRange range, IAxis axis) : IAxisRule
{
    public CoordinateRange Range { get; set; } = range;
    public IAxis Axis { get; set; } = axis;

    public void Apply(RenderPack rp, bool beforeLayout)
    {
        if (rp.Plot.Axes.GetAxes().Any(ax => ax == this.Axis))
        {
            if (!double.IsNaN(this.Range.Max))
                this.Axis.Max = this.Range.Max;
            if (!double.IsNaN(this.Range.Min))
                this.Axis.Min = this.Range.Min;
        }
    }
}
