using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace TCFModManager.App.Tours;

internal sealed class TourRing : Adorner
{
    private const double Gap = 3;
    private const double Thickness = 2;

    // How far a maximized window reaches past the screen.
    private const double MaximizedOverhang = 8;

    public TourRing(UIElement target) : base(target)
    {
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var color = Application.Current?.TryFindResource("SystemAccentColor") is Color accent ? accent : Colors.DodgerBlue;
        var pen = new Pen(new SolidColorBrush(color), Thickness);
        pen.Freeze();

        var radius = Application.Current?.TryFindResource("ControlCornerRadius") is CornerRadius corner ? corner.TopLeft + Gap : 4 + Gap;
        drawingContext.DrawRoundedRectangle(null, pen, Ring(), radius, radius);
    }

    // Around the target. A side with no room before the window's edge goes just inside the target instead.
    private Rect Ring()
    {
        var target = new Rect(AdornedElement.RenderSize);
        var ring = Rect.Inflate(target, Gap, Gap);
        if (Window.GetWindow(AdornedElement) is not { } window || !window.IsAncestorOf(AdornedElement)) return ring;

        var edges = window.TransformToDescendant(AdornedElement).TransformBounds(new Rect(window.RenderSize));
        var room = Gap + Thickness / 2 + (window.WindowState == WindowState.Maximized ? MaximizedOverhang : 0);
        const double inside = Thickness / 2;

        return new Rect(
            new Point(
                target.Left - edges.Left < room ? target.Left + inside : ring.Left,
                target.Top - edges.Top < room ? target.Top + inside : ring.Top),
            new Point(
                edges.Right - target.Right < room ? target.Right - inside : ring.Right,
                edges.Bottom - target.Bottom < room ? target.Bottom - inside : ring.Bottom));
    }
}
