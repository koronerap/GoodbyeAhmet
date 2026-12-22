using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace GoodbyeAhmetWPF.Controls
{
    /// <summary>
    /// Draws what the app does: packets travel left to right towards an
    /// inspection wall. While the bypass is off they break against it; while it
    /// is on, each one splits in two, slips through and joins up again.
    /// </summary>
    public sealed class PacketField : FrameworkElement
    {
        public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
            nameof(IsActive), typeof(bool), typeof(PacketField),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public bool IsActive
        {
            get => (bool)GetValue(IsActiveProperty);
            set => SetValue(IsActiveProperty, value);
        }

        private const int LaneCount = 11;
        private const int PacketCount = 26;
        private const double PacketHeight = 7;
        private const double SplitZone = 110;

        private static readonly Brush Idle = Frozen("#7C8CC4");
        private static readonly Brush Blocked = Frozen("#FF7A5C");
        private static readonly Brush Free = Frozen("#FFD27F");
        private static readonly Brush WallIdle = Frozen("#55659C");

        private sealed class Packet
        {
            public double X, Speed, Length, HitAge;
            public int Lane;
            public bool Hit;
        }

        private readonly Random _random = new(7);
        private readonly List<Packet> _packets = [];
        private TimeSpan _lastFrame;
        private double _openness; // 0 = wall closed, 1 = wall open
        private bool _running;

        public PacketField()
        {
            IsHitTestVisible = false;
            IsVisibleChanged += (_, _) => UpdateLoop();
            Loaded += (_, _) => UpdateLoop();
            Unloaded += (_, _) => SetLoop(false);
        }

        // No frames are produced while the window is hidden in the tray, or when
        // the user has turned Windows animations off.
        private void UpdateLoop() => SetLoop(IsVisible && SystemParameters.ClientAreaAnimation);

        private void SetLoop(bool run)
        {
            if (run == _running) return;
            _running = run;
            if (run) CompositionTarget.Rendering += OnFrame;
            else CompositionTarget.Rendering -= OnFrame;
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _lastFrame) return;
            var dt = Math.Min((now - _lastFrame).TotalSeconds, 0.05);
            _lastFrame = now;
            Step(dt);
            InvalidateVisual();
        }

        private void Step(double dt)
        {
            if (ActualWidth <= 0) return;
            EnsurePackets();
            var wall = ActualWidth / 2;
            _openness = Math.Clamp(_openness + (IsActive ? dt : -dt) * 2.2, 0, 1);

            foreach (var p in _packets)
            {
                if (p.Hit)
                {
                    p.HitAge += dt;
                    if (p.HitAge > 0.55) Respawn(p, -p.Length - _random.NextDouble() * 120);
                    continue;
                }

                var before = p.X;
                p.X += p.Speed * (IsActive ? 1.7 : 1) * dt;
                if (!IsActive && before + p.Length <= wall && p.X + p.Length > wall)
                {
                    p.X = wall - p.Length;
                    p.Hit = true;
                    p.HitAge = 0;
                }
                if (p.X > ActualWidth + 10) Respawn(p, -p.Length - _random.NextDouble() * 80);
            }
        }

        private void EnsurePackets()
        {
            while (_packets.Count < PacketCount)
            {
                var p = new Packet();
                // Start mid-flight so the first frame is already alive.
                Respawn(p, _random.NextDouble() * ActualWidth * (IsActive ? 1 : 0.45));
                _packets.Add(p);
            }
        }

        private void Respawn(Packet p, double x)
        {
            p.Length = 16 + _random.NextDouble() * 26;
            p.X = x;
            p.Speed = 55 + _random.NextDouble() * 60;
            p.Lane = _random.Next(LaneCount);
            p.Hit = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, wall = w / 2;
            if (w <= 0 || h <= 0) return;
            if (!SystemParameters.ClientAreaAnimation) _openness = IsActive ? 1 : 0;
            EnsurePackets();

            // The wall: short bars that slide apart as it opens.
            const int bars = 13;
            var barHeight = h / bars;
            dc.PushOpacity(1 - _openness * 0.75);
            for (var i = 0; i < bars; i++)
            {
                var length = (barHeight - 5) * (1 - _openness * 0.7);
                var y = i * barHeight + (barHeight - length) / 2;
                dc.DrawRoundedRectangle(WallIdle, null, new Rect(wall - 1.5, y, 3, length), 1.5, 1.5);
            }
            dc.Pop();

            var laneHeight = h / LaneCount;
            foreach (var p in _packets)
            {
                var y = laneHeight * (p.Lane + 0.5) - PacketHeight / 2;
                if (p.Hit) DrawBroken(dc, p, y, wall);
                else DrawTravelling(dc, p, y, wall, w);
            }
        }

        private static void DrawBroken(DrawingContext dc, Packet p, double y, double wall)
        {
            var t = p.HitAge / 0.55;
            dc.PushOpacity(1 - t);
            // Compresses against the wall while three shards fly back.
            var squeezed = p.Length * Math.Max(0, 1 - t * 3);
            if (squeezed > 1) dc.DrawRoundedRectangle(Blocked, null, new Rect(wall - squeezed - 2, y, squeezed, PacketHeight), 3, 3);
            var ease = 1 - (1 - t) * (1 - t);
            for (var i = -1; i <= 1; i++)
            {
                var size = 4 - t * 2;
                dc.DrawEllipse(Blocked, null, new Point(wall - 5 - ease * (26 - Math.Abs(i) * 6), y + PacketHeight / 2 + i * ease * 15), size / 2, size / 2);
            }
            dc.Pop();
        }

        private void DrawTravelling(DrawingContext dc, Packet p, double y, double wall, double w)
        {
            // Fade at the window edges.
            var centre = p.X + p.Length / 2;
            dc.PushOpacity(Math.Clamp(Math.Min(centre, w - centre) / 50, 0, 1) * 0.95);

            var distance = Math.Abs(centre - wall);
            var split = _openness * Math.Max(0, 1 - distance / SplitZone);
            split = split * split * (3 - 2 * split);
            var brush = IsActive ? Free : Idle;

            if (split < 0.02)
            {
                dc.DrawRoundedRectangle(brush, null, new Rect(p.X, y, p.Length, PacketHeight), 3.5, 3.5);
            }
            else
            {
                var half = p.Length / 2;
                var gap = split * 5;
                var lift = split * 7;
                dc.DrawRoundedRectangle(brush, null, new Rect(p.X - gap, y + lift, half - 1, PacketHeight), 3, 3);
                dc.DrawRoundedRectangle(brush, null, new Rect(p.X + half + gap, y - lift, half - 1, PacketHeight), 3, 3);
            }
            dc.Pop();
        }

        private static Brush Frozen(string hex)
        {
            var brush = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }
}
