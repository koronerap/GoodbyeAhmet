namespace GoodbyeAhmet.Mobile.Controls;

/// <summary>A short arc that circles the switch while connecting.</summary>
public sealed class Spinner : GraphicsView, IDrawable
{
    public Spinner() => Drawable = this;

    public void SetRunning(bool run)
    {
        this.AbortAnimation("Spin");
        if (run) new Animation(v => Rotation = v, 0, 360).Commit(this, "Spin", 16, 900, Easing.Linear, repeat: () => true);
        _ = this.FadeToAsync(run ? 1 : 0, 150);
    }

    public void Draw(ICanvas canvas, RectF area)
    {
        canvas.StrokeColor = Color.FromArgb("#FFD27F");
        canvas.StrokeSize = 5;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.DrawArc(area.Inflate(-4, -4), 90, 30, true, false);
    }
}
