namespace EOE1700Setup;

/// <summary>Simple green fill bar (WinForms ProgressBar ForeColor is unreliable with visual styles).</summary>
public sealed class GreenBar : Control
{
    private double _value;

    public GreenBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Height = 22;
        BackColor = Color.FromArgb(230, 230, 230);
    }

    public double Value
    {
        get => _value;
        set
        {
            var v = Math.Clamp(value, 0, 1);
            if (Math.Abs(v - _value) < 0.0005) return;
            _value = v;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var w = (int)Math.Round((Width - 2) * _value);
        if (w > 0)
        {
            using var brush = new SolidBrush(Color.FromArgb(46, 160, 67)); // green
            g.FillRectangle(brush, 1, 1, w, Height - 2);
        }
        using var pen = new Pen(Color.FromArgb(160, 160, 160));
        g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        var pct = $"{_value * 100:0}%";
        var sz = g.MeasureString(pct, Font);
        g.DrawString(pct, Font, Brushes.Black, (Width - sz.Width) / 2, (Height - sz.Height) / 2);
    }
}
