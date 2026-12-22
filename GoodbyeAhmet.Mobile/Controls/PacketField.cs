namespace GoodbyeAhmet.Mobile.Controls;

/// <summary>
/// The home screen's backdrop. Packets travel towards an inspection wall. While
/// the bypass is off they break against it; while it is on, each one splits in
/// two, slips through and joins up again. Connecting floods the screen with blue
/// from behind the switch.
/// </summary>
public sealed class PacketField : GraphicsView, IDrawable
{
    public static readonly BindableProperty IsActiveProperty = BindableProperty.Create(nameof(IsActive), typeof(bool), typeof(PacketField), false,
        propertyChanged: (view, _, _) => ((PacketField)view).UpdateLoop());
    public static readonly BindableProperty IsPausedProperty = BindableProperty.Create(nameof(IsPaused), typeof(bool), typeof(PacketField), false,
        propertyChanged: (view, _, _) => ((PacketField)view).UpdateLoop());
    public static readonly BindableProperty CentreYProperty = BindableProperty.Create(nameof(CentreY), typeof(double), typeof(PacketField), 300.0);

    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    /// <summary>Set while the field is covered or the app is in the background.</summary>
    public bool IsPaused { get => (bool)GetValue(IsPausedProperty); set => SetValue(IsPausedProperty, value); }
    /// <summary>Height of the switch's centre, where the wall and the flood are centred.</summary>
    public double CentreY { get => (double)GetValue(CentreYProperty); set => SetValue(CentreYProperty, value); }

    private const int Lanes = 11, PacketCount = 26;
    private const float BandHeight = 340, PacketHeight = 7, SplitZone = 110;

    private static readonly Color Night = Color.FromArgb("#1A2344"), Blue = Color.FromArgb("#1769F0");
    private static readonly Color Idle = Color.FromArgb("#7C8CC4"), Blocked = Color.FromArgb("#FF7A5C"), Free = Color.FromArgb("#FFD27F"), Wall = Color.FromArgb("#55659C");

    private sealed class PacketShape
    {
        public float X, Speed, Length, HitAge;
        public int Lane;
        public bool Hit;
    }

    private readonly Random _random = new(7);
    private readonly List<PacketShape> _packets = [];
    private IDispatcherTimer? _timer;
    private long _lastFrame;
    private float _openness; // 0 = wall closed, 1 = wall open
    private float _flood;

    public PacketField()
    {
        Drawable = this;
        InputTransparent = true;
        Loaded += (_, _) => UpdateLoop();
        Unloaded += (_, _) => _timer?.Stop();
    }

    // Android's "Remove animations" setting.
    private static bool AnimationsOn =>
#if ANDROID
        global::Android.Provider.Settings.Global.GetFloat(Platform.AppContext.ContentResolver, global::Android.Provider.Settings.Global.AnimatorDurationScale, 1) > 0;
#else
        true;
#endif

    private void UpdateLoop()
    {
        if (!IsLoaded) return;
        if (_timer == null)
        {
            _timer = Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += (_, _) => Step();
        }
        if (!AnimationsOn)
        {
            _timer.Stop();
            _openness = _flood = IsActive ? 1 : 0;
            Invalidate();
        }
        else if (IsPaused) _timer.Stop();
        else if (!_timer.IsRunning)
        {
            _lastFrame = Environment.TickCount64;
            _timer.Start();
        }
    }

    private void Step()
    {
        var now = Environment.TickCount64;
        var dt = Math.Min((now - _lastFrame) / 1000f, 0.05f);
        _lastFrame = now;
        if (Width <= 0) return;

        _openness = Math.Clamp(_openness + (IsActive ? dt : -dt) * 2.2f, 0, 1);
        _flood = Math.Clamp(_flood + (IsActive ? dt : -dt) * 1.6f, 0, 1);
        EnsurePackets();
        var wall = (float)Width / 2;
        foreach (var p in _packets)
        {
            if (p.Hit)
            {
                if ((p.HitAge += dt) > 0.55f) Respawn(p, -p.Length - _random.NextSingle() * 120);
                continue;
            }
            var before = p.X;
            p.X += p.Speed * (IsActive ? 1.7f : 1) * dt;
            if (!IsActive && before + p.Length <= wall && p.X + p.Length > wall) (p.X, p.Hit, p.HitAge) = (wall - p.Length, true, 0);
            if (p.X > Width + 10) Respawn(p, -p.Length - _random.NextSingle() * 80);
        }
        Invalidate();
    }

    private void EnsurePackets()
    {
        while (_packets.Count < PacketCount)
        {
            var p = new PacketShape();
            // Start mid-flight so the first frame is already alive.
            Respawn(p, _random.NextSingle() * (float)Width * (IsActive ? 1 : 0.45f));
            _packets.Add(p);
        }
    }

    private void Respawn(PacketShape p, float x)
    {
        (p.X, p.Hit) = (x, false);
        p.Length = 16 + _random.NextSingle() * 26;
        p.Speed = 55 + _random.NextSingle() * 60;
        p.Lane = _random.Next(Lanes);
    }

    public void Draw(ICanvas canvas, RectF area)
    {
        float w = area.Width, h = area.Height, wall = w / 2, centre = (float)CentreY;
        if (w <= 0 || h <= 0) return;
        canvas.FillColor = _flood >= 1 ? Blue : Night;
        canvas.FillRectangle(area);
        if (_flood is > 0 and < 1)
        {
            var ease = 1 - MathF.Pow(1 - _flood, 3);
            canvas.FillColor = Blue;
            canvas.FillCircle(wall, centre, ease * MathF.Sqrt(wall * wall + MathF.Pow(Math.Max(centre, h - centre), 2)));
        }

        if (Width > 0) EnsurePackets();
        var top = centre - BandHeight / 2;

        // The wall: short bars that slide apart as it opens.
        const int bars = 13;
        const float barHeight = BandHeight / bars;
        canvas.FillColor = Wall.WithAlpha(1 - _openness * 0.75f);
        for (var i = 0; i < bars; i++)
        {
            var length = (barHeight - 5) * (1 - _openness * 0.7f);
            canvas.FillRoundedRectangle(wall - 1.5f, top + i * barHeight + (barHeight - length) / 2, 3, length, 1.5f);
        }

        foreach (var p in _packets)
        {
            var y = top + BandHeight / Lanes * (p.Lane + 0.5f) - PacketHeight / 2;
            if (p.Hit) DrawBroken(canvas, p, y, wall);
            else DrawTravelling(canvas, p, y, wall, w);
        }
    }

    private static void DrawBroken(ICanvas canvas, PacketShape p, float y, float wall)
    {
        var t = p.HitAge / 0.55f;
        canvas.FillColor = Blocked.WithAlpha(Math.Clamp(1 - t, 0, 1));
        // Compresses against the wall while three shards fly back.
        var squeezed = p.Length * Math.Max(0, 1 - t * 3);
        if (squeezed > 1) canvas.FillRoundedRectangle(wall - squeezed - 2, y, squeezed, PacketHeight, 3);
        var ease = 1 - (1 - t) * (1 - t);
        for (var i = -1; i <= 1; i++)
            canvas.FillCircle(wall - 5 - ease * (26 - Math.Abs(i) * 6), y + PacketHeight / 2 + i * ease * 15, Math.Max(0, 2 - t));
    }

    private void DrawTravelling(ICanvas canvas, PacketShape p, float y, float wall, float w)
    {
        var centre = p.X + p.Length / 2;
        // Fade at the screen edges.
        canvas.FillColor = (IsActive ? Free : Idle).WithAlpha(Math.Clamp(Math.Min(centre, w - centre) / 50, 0, 1) * 0.95f);
        var split = _openness * Math.Max(0, 1 - Math.Abs(centre - wall) / SplitZone);
        split = split * split * (3 - 2 * split);
        if (split < 0.02f)
        {
            canvas.FillRoundedRectangle(p.X, y, p.Length, PacketHeight, 3.5f);
            return;
        }
        var half = p.Length / 2;
        float gap = split * 5, lift = split * 7;
        canvas.FillRoundedRectangle(p.X - gap, y + lift, half - 1, PacketHeight, 3);
        canvas.FillRoundedRectangle(p.X + half + gap, y - lift, half - 1, PacketHeight, 3);
    }
}
