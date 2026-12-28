// Adapted from Roda's DecoBorder by way of Spoke-Imaguncula's CutBorder (same owner, Apache-2.0).
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Quadrum.UI;

/// <summary>Roda's box (2722): a Border whose corners are cut at 45 degrees. CornerRadius is the length of the cut.</summary>
public sealed class CutBorder : Border
{
    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        if (size.Width <= 0 || size.Height <= 0) return;
        double line = BorderThickness.Left;
        double cut = Math.Min(CornerRadius.TopLeft, Math.Min(size.Width, size.Height) / 2);
        var outer = Octagon(0, size, cut);
        var inner = Octagon(line, size, Math.Max(0, cut - 0.586 * line)); // the frame is as wide along the cuts as along the sides
        dc.DrawGeometry(Background, null, inner);
        dc.DrawGeometry(BorderBrush, null, new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { outer, inner } });
    }

    private static Geometry Octagon(double inset, Size size, double cut)
    {
        double right = Math.Max(inset, size.Width - inset), bottom = Math.Max(inset, size.Height - inset);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(inset + cut, inset), isFilled: true, isClosed: true);
            g.PolyLineTo(
            [
                new(right - cut, inset), new(right, inset + cut), new(right, bottom - cut), new(right - cut, bottom),
                new(inset + cut, bottom), new(inset, bottom - cut), new(inset, inset + cut),
            ], isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        return geometry;
    }
}
