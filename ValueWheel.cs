using System.Diagnostics;
using System.Drawing.Text;
using Timer = System.Windows.Forms.Timer;

namespace WalkingPad;

internal sealed class ValueWheel : Control
{
    private static readonly Color Surface = Color.FromArgb(19, 19, 19);
    private readonly Timer timer = new() { Interval = 16 };
    private int[] values = [];
    private Func<int, string> format = value => value.ToString();
    private double position;
    private int previewIndex, targetIndex, settledIndex;
    private double animationFrom, dragFrom;
    private long startedAt;
    private int? dragY;
    private bool dragged;
    private int wheelRemainder;

    internal ValueWheel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Surface;
        AccessibleRole = AccessibleRole.SpinButton;
        timer.Tick += Animate;
    }

    internal event Action<int>? Settled;
    internal int Value => values.Length == 0 ? 0 : values[previewIndex];
    internal int Choice => values.Length == 0 ? 0 : values[targetIndex];
    private float Row => Math.Max(1f, ClientSize.Height / 5f);

    internal void Configure(IReadOnlyList<int> values, int selected, Func<int, string> format)
    {
        this.values = values.ToArray();
        this.format = format;
        settledIndex = 0;
        for (int i = 1; i < this.values.Length; i++)
        {
            if (Math.Abs((long)this.values[i] - selected) < Math.Abs((long)this.values[settledIndex] - selected))
                settledIndex = i;
        }
        CancelGesture();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.Clear(BackColor);
        if (values.Length == 0 || Width < 4 || Height < 4) return;

        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float center = Height / 2f, row = Row;
        using var align = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        int first = Math.Max(0, (int)Math.Ceiling(position - 3));
        int last = Math.Min(values.Length - 1, (int)Math.Floor(position + 3));
        for (int i = first; i <= last; i++)
        {
            double delta = i - position;
            double emphasis = 1 - Math.Min(1, Math.Abs(delta) / 2.8);
            int gray = (int)Math.Round(53 + 186 * emphasis);
            float scale = DeviceDpi / 96f;
            int pixels = Math.Max(1, (int)Math.Min(row * .86f, (14 + 14 * Math.Pow(emphasis, 3)) * scale));
            using var brush = new SolidBrush(Color.FromArgb(gray, gray, gray));
            float y = center + (float)delta * row - row / 2;
            g.DrawString(format(values[i]), Art.Font(pixels, emphasis > .8 ? 2 : 1), brush,
                new RectangleF(5, y, Math.Max(1, Width - 10), row), align);
        }

        using var line = new Pen(Color.FromArgb(52, 52, 52));
        float inset = Math.Min(Width / 4f, DeviceDpi / 8f);
        g.DrawLine(line, inset, center - row / 2, Width - inset, center - row / 2);
        g.DrawLine(line, inset, center + row / 2, Width - inset, center + row / 2);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, new Rectangle(2, 2, Width - 4, Height - 4));
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (values.Length == 0 || dragY is not null) return;
        wheelRemainder += e.Delta;
        const int wheelStep = 120;
        int amount = wheelRemainder / wheelStep;
        wheelRemainder %= wheelStep;
        if (amount != 0) SnapTo(targetIndex - amount);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (CanFocus) Focus();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || values.Length == 0) return;
        Focus();
        timer.Stop();
        dragY = e.Y;
        dragFrom = position;
        dragged = false;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragY is not { } start) return;
        int delta = e.Y - start;
        dragged |= Math.Abs(delta) >= 4 * DeviceDpi / 96f;
        if (dragged) SetPosition(Math.Clamp(dragFrom - delta / Row, 0, values.Length - 1));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || dragY is null) return;
        dragY = null;
        Capture = false;
        SnapTo(dragged ? previewIndex : (int)Math.Round(position + (e.Y - Height / 2f) / Row,
            MidpointRounding.AwayFromZero));
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (dragY is not null && !Capture) CancelGesture();
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || values.Length == 0 || dragY is not null || e.Modifiers != Keys.None) return;
        int next = e.KeyCode switch
        {
            Keys.Up => targetIndex - 1,
            Keys.Down => targetIndex + 1,
            Keys.Home => 0,
            Keys.End => values.Length - 1,
            _ => -2
        };
        if (next == -2) return;
        e.SuppressKeyPress = true;
        SnapTo(next);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) CancelGesture();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        if (!Enabled) CancelGesture();
    }

    private void SnapTo(int next)
    {
        next = Math.Clamp(next, 0, values.Length - 1);
        if (timer.Enabled && next == targetIndex) return;
        targetIndex = next;
        animationFrom = position;
        startedAt = Stopwatch.GetTimestamp();
        timer.Start();
    }

    private void Animate(object? sender, EventArgs e)
    {
        long start = startedAt;
        double progress = Math.Min(1, Stopwatch.GetElapsedTime(start).TotalMilliseconds / 200);
        SetPosition(animationFrom + (targetIndex - animationFrom) * (1 - Math.Pow(1 - progress, 3)));
        if (!timer.Enabled || startedAt != start || progress < 1) return;
        timer.Stop();
        if (settledIndex == targetIndex) return;
        settledIndex = targetIndex;
        Settled?.Invoke(Value);
    }

    private void SetPosition(double next)
    {
        position = next;
        Invalidate();
        int index = (int)Math.Round(next, MidpointRounding.AwayFromZero);
        if (index == previewIndex) return;
        previewIndex = index;
        AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
    }

    private void CancelGesture()
    {
        timer.Stop();
        wheelRemainder = 0;
        dragY = null;
        Capture = false;
        position = previewIndex = targetIndex = settledIndex;
        Invalidate();
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new WheelAccessibility(this);

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }

    private sealed class WheelAccessibility(ValueWheel wheel) : ControlAccessibleObject(wheel)
    {
        public override string? Value
        {
            get => wheel.values.Length == 0 ? null : wheel.format(wheel.Value);
            set { }
        }
    }
}
