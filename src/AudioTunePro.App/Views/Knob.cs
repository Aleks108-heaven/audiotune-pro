using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Cursors = System.Windows.Input.Cursors;
using Brushes = System.Windows.Media.Brushes;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AudioTunePro.App.Views;

/// <summary>
/// A rotary knob for an amount (3D intensity, spatial stereo): a 270° arc whose filled part shows the value, with a
/// handle dot at the end. Drag up/right to raise, down/left to lower (Shift for fine steps); the mouse wheel, arrow
/// keys, Page Up/Down and Home/End work as on a slider, and screen readers see it as a slider. Colors come from the
/// design tokens at render time, so the high-contrast remap applies: <c>track-guide</c> (3:1 contrast) for the thin unfilled arc,
/// <c>accent-teal</c> for the value (<c>accent-muted</c> when disabled) and a <c>focus-ring</c> circle for keyboard focus.
/// </summary>
public sealed class Knob : RangeBase
{
    private const double StartAngle = 135;  // degrees, clockwise from +X (screen coordinates): lower left
    private const double SweepAngle = 270;
    private const double PixelsForFullRange = 160;
    private const double FineFactor = 0.1;

    private Point _dragOrigin;
    private double _dragStartValue;

    static Knob()
    {
        FocusableProperty.OverrideMetadata(typeof(Knob), new FrameworkPropertyMetadata(true));
        IsTabStopProperty.OverrideMetadata(typeof(Knob), new FrameworkPropertyMetadata(true));
        MaximumProperty.OverrideMetadata(typeof(Knob), new FrameworkPropertyMetadata(1.0));
        SmallChangeProperty.OverrideMetadata(typeof(Knob), new FrameworkPropertyMetadata(0.05));
        LargeChangeProperty.OverrideMetadata(typeof(Knob), new FrameworkPropertyMetadata(0.1));
        CursorProperty.OverrideMetadata(typeof(Knob), new FrameworkPropertyMetadata(Cursors.SizeNS));
        // Knobs have no visual template of their own: the focus ring is drawn in OnRender.
        FocusVisualStyleProperty.OverrideMetadata(typeof(Knob), new FrameworkPropertyMetadata(null));
    }

    public Knob()
    {
        Width = 64;
        Height = 64;
        IsEnabledChanged += (_, _) => InvalidateVisual();
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>0..1: how far along the arc the value is.</summary>
    public double Fraction => Maximum > Minimum ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) : 0;

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 8) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // whole square is clickable

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        const double thickness = 4;
        double radius = size / 2 - thickness - 3; // room for the focus ring
        var track = Brush("track-guide", Brushes.DimGray);
        var value = IsEnabled ? Brush("accent-teal", Brushes.Teal) : Brush("accent-muted", Brushes.Gray);
        var guide = Brush("track-guide", Brushes.Gray);

        // A filled disc first, so the knob reads as one object rather than a floating arc.
        dc.DrawEllipse(Brush("surface-raised", Brushes.Black), new Pen(Brush("border-panel", Brushes.Gray), 1), center, radius - 7, radius - 7);

        dc.DrawGeometry(null, Stroke(track, 2), Arc(center, radius, StartAngle, SweepAngle));
        double sweep = SweepAngle * Fraction;
        if (sweep > 0.5) dc.DrawGeometry(null, Stroke(value, thickness), Arc(center, radius, StartAngle, sweep));

        // The handle: a dot at the value's end of the arc, plus a pointer line on the disc.
        var end = PointOn(center, radius, StartAngle + sweep);
        dc.DrawEllipse(value, null, end, 5, 5);
        var inner = PointOn(center, radius - 14, StartAngle + sweep);
        dc.DrawLine(Stroke(IsEnabled ? Brush("text-primary", Brushes.White) : guide, 2), PointOn(center, radius - 22, StartAngle + sweep), inner);

        if (IsKeyboardFocused)
            dc.DrawEllipse(null, new Pen(Brush("focus-ring", Brushes.Teal), 2), center, size / 2 - 1, size / 2 - 1);
    }

    private Brush Brush(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private static Pen Stroke(Brush brush, double thickness) =>
        new(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

    private static Point PointOn(Point center, double radius, double degrees)
    {
        double rad = degrees * Math.PI / 180;
        return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
    }

    private static Geometry Arc(Point center, double radius, double start, double sweep)
    {
        var figure = new PathFigure { StartPoint = PointOn(center, radius, start), IsFilled = false };
        figure.Segments.Add(new ArcSegment(PointOn(center, radius, start + sweep), new Size(radius, radius), 0,
            sweep > 180, SweepDirection.Clockwise, isStroked: true));
        var geometry = new PathGeometry(new[] { figure });
        geometry.Freeze();
        return geometry;
    }

    // --- Input ---

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsEnabled) return;
        Focus();
        if (e.ClickCount == 2)
        {
            // Double-click resets, like the faders.
            Value = Minimum;
            e.Handled = true;
            return;
        }
        _dragOrigin = e.GetPosition(this);
        _dragStartValue = Value;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured) return;
        var p = e.GetPosition(this);
        double pixels = (_dragOrigin.Y - p.Y) + (p.X - _dragOrigin.X);
        double factor = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? FineFactor : 1;
        Value = Math.Clamp(_dragStartValue + pixels / PixelsForFullRange * (Maximum - Minimum) * factor, Minimum, Maximum);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!IsEnabled) return;
        Step(e.Delta > 0 ? SmallChange : -SmallChange);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsEnabled) return;
        switch (e.Key)
        {
            case Key.Up or Key.Right: Step(SmallChange); break;
            case Key.Down or Key.Left: Step(-SmallChange); break;
            case Key.PageUp: Step(LargeChange); break;
            case Key.PageDown: Step(-LargeChange); break;
            case Key.Home: Value = Minimum; break;
            case Key.End: Value = Maximum; break;
            default: return;
        }
        e.Handled = true;
    }

    private void Step(double delta) => Value = Math.Clamp(Value + delta, Minimum, Maximum);

    protected override AutomationPeer OnCreateAutomationPeer() => new KnobAutomationPeer(this);

    private sealed class KnobAutomationPeer(Knob owner) : RangeBaseAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string GetClassNameCore() => nameof(Knob);
    }
}
