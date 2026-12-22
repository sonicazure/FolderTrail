using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal readonly record struct GestureColors(Color Tail, Color Mid, Color Head, Color Rim);

internal static class GestureSkins
{
    internal static readonly (string Key, string LabelKey)[] Styles =
    [
        ("OrbitalArc", "gesture.style.OrbitalArc"),
        ("GlassDew", "gesture.style.GlassDew"),
        ("HollowHalo", "gesture.style.HollowHalo"),
        ("TidalBow", "gesture.style.TidalBow")
    ];

    internal static readonly (string Key, string LabelKey)[] Tones =
    [
        ("Aqua", "gesture.tone.Aqua"),
        ("Amber", "gesture.tone.Amber"),
        ("Mist", "gesture.tone.Mist")
    ];

    internal static string[] StyleLabels() => System.Array.ConvertAll(Styles, s => I18n.T(s.LabelKey));
    internal static string[] ToneLabels() => System.Array.ConvertAll(Tones, t => I18n.T(t.LabelKey));

    internal static GestureColors ResolveColors(string tone, bool dark) => (tone, dark) switch
    {
        ("Amber", false) => new(Color.FromRgb(246, 206, 136), Color.FromRgb(224, 152, 58), Color.FromRgb(198, 118, 28), Color.FromRgb(255, 248, 234)),
        ("Amber", true) => new(Color.FromRgb(248, 214, 152), Color.FromRgb(236, 174, 86), Color.FromRgb(224, 148, 56), Color.FromRgb(255, 250, 238)),
        ("Mist", false) => new(Color.FromRgb(192, 200, 212), Color.FromRgb(132, 144, 162), Color.FromRgb(88, 102, 122), Color.FromRgb(255, 255, 255)),
        ("Mist", true) => new(Color.FromRgb(204, 212, 224), Color.FromRgb(222, 230, 240), Color.FromRgb(242, 246, 252), Color.FromRgb(255, 255, 255)),
        (_, false) => new(Color.FromRgb(152, 218, 250), Color.FromRgb(78, 168, 232), Color.FromRgb(44, 126, 214), Color.FromRgb(238, 250, 255)),
        (_, true) => new(Color.FromRgb(176, 230, 255), Color.FromRgb(108, 192, 246), Color.FromRgb(84, 166, 238), Color.FromRgb(242, 252, 255))
    };

    internal static Color WithAlpha(Color color, double alpha)
        => Color.FromArgb((byte)System.Math.Clamp((int)System.Math.Round(alpha * 255), 0, 255), color.R, color.G, color.B);

    internal static T Frozen<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }
}

internal sealed class GestureVisualCanvas : FrameworkElement
{
    private static readonly double[] CardinalAngles = [0.0, System.Math.PI / 2.0, System.Math.PI, -System.Math.PI / 2.0];
    private readonly DrawingVisual _frame = new();

    private string _styleKey;
    private string _toneKey;
    private bool _darkOverride;
    private bool _useDarkOverride;
    private bool _running;
    private bool _demoMode;
    private bool _showFolderEmblem;
    private double _demoStartMs;
    private double _anchorRadius = 26;
    private Point? _drawingCenter;
    // Reusable scratch buffers to eliminate per-frame array allocations at 120-240 Hz.
    private readonly Point[] _arcPts = new Point[37];
    private readonly double[] _arcHaloW = new double[37];
    private readonly double[] _arcCoreW = new double[37];
    private readonly Point[] _ribbonOuter = new Point[64];
    private readonly Point[] _ribbonInner = new Point[64];
    private readonly Point[] _haloPts = new Point[64];

    // Continuous unified morph targets: presence (0..1), morph (0 = hold-ready around icon, 1 = full directional gesture)
    private double _targetPresence = 1.0;
    private double _targetMorph;
    private double _targetX, _targetY;
    private double? _targetAngle;
    private ExpandDirection? _lastDir;

    // Three-stage damped spring physics + jelly/bow-string wobble
    private double _presence;
    private double _morph, _vMorph;
    private double _hx, _hy, _hvx, _hvy;
    private double _mx, _my, _mvx, _mvy;
    private double _tx, _ty, _tvx, _tvy;
    private double _angle, _vAngle;
    private bool _angleReady;
    private double _wobble, _vWobble;
    private TimeSpan? _lastFrameTime;

    internal GestureVisualCanvas(string styleKey = "OrbitalArc", string toneKey = "Aqua", bool demoMode = false, bool showFolderEmblem = false)
    {
        _styleKey = styleKey;
        _toneKey = toneKey;
        _demoMode = demoMode;
        _showFolderEmblem = showFolderEmblem || demoMode;
        _demoStartMs = MotionEngine.NowMilliseconds;
        IsHitTestVisible = false;
        AddVisualChild(_frame);
        Unloaded += (_, _) => StopLoop();
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index)
        => index == 0 ? _frame : throw new ArgumentOutOfRangeException(nameof(index));

    internal void SetSkin(string styleKey, string toneKey)
    {
        _styleKey = styleKey;
        _toneKey = toneKey;
        if (!_running) InvalidateVisual();
    }

    internal void SetDarkOverride(bool dark)
    {
        _useDarkOverride = true;
        _darkOverride = dark;
        if (!_running) InvalidateVisual();
    }

    internal void SetAnchorRadius(double radius)
    {
        _anchorRadius = System.Math.Clamp(radius, 18, 48);
    }

    internal Point DrawingCenter => _drawingCenter ?? new Point(
        (ActualWidth > 0 ? ActualWidth : Width) / 2,
        (ActualHeight > 0 ? ActualHeight : Height) / 2);

    internal void SetDrawingCenter(Point center)
    {
        if (_drawingCenter == center) return;
        _drawingCenter = center;
        if (!_running) InvalidateVisual();
    }

    internal void ResetForFadeIn()
    {
        _presence = 0.0;
        _targetPresence = 1.0;
        _morph = 0.0;
        _targetMorph = 0.0;
        _vMorph = 0.0;
        _hx = _hy = _mx = _my = _tx = _ty = 0.0;
        _hvx = _hvy = _mvx = _mvy = _tvx = _tvy = 0.0;
        _targetX = _targetY = 0.0;
        _angle = _vAngle = 0.0;
        _targetAngle = null;
        _angleReady = false;
        _lastDir = null;
        _wobble = _vWobble = 0.0;
        _lastFrameTime = null;
    }

    internal void SetUnifiedTarget(double targetX, double targetY, double targetMorph, double? targetAngle, ExpandDirection? direction, bool snap = false)
    {
        if (direction != null && _lastDir != null && direction != _lastDir)
            _vWobble += 0.85;
        if (direction != null) _lastDir = direction;

        _targetPresence = 1.0;
        _targetX = targetX;
        _targetY = targetY;
        _targetMorph = System.Math.Clamp(targetMorph, 0.0, 1.12);
        _targetAngle = targetAngle;

        if (snap)
        {
            _presence = 1.0;
            _morph = _targetMorph;
            _vMorph = 0;
            _hx = _mx = _tx = _targetX;
            _hy = _my = _ty = _targetY;
            _hvx = _hvy = _mvx = _mvy = _tvx = _tvy = 0;
            _wobble = _vWobble = 0;
            if (targetAngle is { } a) { _angle = a; _vAngle = 0; _angleReady = true; }
            else _angleReady = false;
        }
        if (!_running) InvalidateVisual();
    }

    internal void StartLoop()
    {
        if (_running) return;
        _running = true;
        _lastFrameTime = null;
        InvalidateVisual();
        CompositionTarget.Rendering += OnRenderTick;
    }

    internal void StopLoop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRenderTick;
        using (_frame.RenderOpen()) { }
        InvalidateVisual();
    }

    private void OnRenderTick(object? sender, EventArgs args)
    {
        if (args is not RenderingEventArgs frame || _lastFrameTime == frame.RenderingTime) return;
        double dt = _lastFrameTime is { } previous
            ? Math.Clamp((frame.RenderingTime - previous).TotalSeconds * 60, 0.08, 2.5)
            : 1;
        _lastFrameTime = frame.RenderingTime;

        if (_demoMode) UpdateDemoTarget(MotionEngine.NowMilliseconds);

        _presence += (_targetPresence - _presence) * System.Math.Min(1.0, 0.34 * dt);

        double vmK = 0.24 * dt, vmD = System.Math.Pow(0.68, dt);
        _vMorph = (_vMorph + (_targetMorph - _morph) * vmK) * vmD;
        _morph = System.Math.Clamp(_morph + _vMorph * dt, 0.0, 1.12);

        double hk = 0.24 * dt, hd = System.Math.Pow(0.66, dt);
        _hvx = (_hvx + (_targetX - _hx) * hk) * hd;
        _hvy = (_hvy + (_targetY - _hy) * hk) * hd;
        _hx += _hvx * dt;
        _hy += _hvy * dt;

        double mk = 0.11 * dt, md = System.Math.Pow(0.66, dt);
        _mvx = (_mvx + (_hx - _mx) * mk) * md;
        _mvy = (_mvy + (_hy - _my) * mk) * md;
        _mx += _mvx * dt;
        _my += _mvy * dt;

        double tk = 0.08 * dt, td = System.Math.Pow(0.64, dt);
        _tvx = (_tvx + (_mx - _tx) * tk) * td;
        _tvy = (_tvy + (_my - _ty) * tk) * td;
        _tx += _tvx * dt;
        _ty += _tvy * dt;

        if (_targetAngle is { } desiredAng)
        {
            if (!_angleReady) { _angle = desiredAng; _vAngle = 0; _angleReady = true; }
            double diff = desiredAng - _angle;
            while (diff > System.Math.PI) diff -= System.Math.PI * 2;
            while (diff < -System.Math.PI) diff += System.Math.PI * 2;
            _vAngle = (_vAngle + diff * 0.21 * dt) * System.Math.Pow(0.66, dt);
            _angle += _vAngle * dt;
        }
        else if (_presence < 0.04)
        {
            _angleReady = false;
        }

        _vWobble = (_vWobble - _wobble * 0.24 * dt) * System.Math.Pow(0.74, dt);
        _wobble += _vWobble * dt;

        // The overlay's layout stays fixed while only its drawing changes.
        using var drawing = _frame.RenderOpen();
        DrawFrame(drawing);
    }

    private void UpdateDemoTarget(double now)
    {
        const double cycle = 7400.0;
        double t = ((now - _demoStartMs) % cycle) / cycle;
        if (t < 0.24)
        {
            _targetPresence = System.Math.Min(1.0, t / 0.06);
            _targetMorph = 0.0;
            _targetX = _targetY = 0.0;
            _targetAngle = null;
        }
        else if (t < 0.38)
        {
            double p = (t - 0.24) / 0.14;
            double m = 1.0 - System.Math.Pow(1.0 - p, 3);
            _targetPresence = 1.0;
            _targetMorph = m;
            _targetAngle = 0.0;
            double reach = m * (_anchorRadius + 14.0);
            _targetX = reach;
            _targetY = 0.0;
        }
        else if (t < 0.76)
        {
            double p = (t - 0.38) / 0.38;
            int idx = System.Math.Min(3, (int)(p * 4));
            double ang = CardinalAngles[idx];
            var dir = idx switch { 0 => ExpandDirection.Right, 1 => ExpandDirection.Down, 2 => ExpandDirection.Left, _ => ExpandDirection.Up };
            if (_lastDir != null && _lastDir != dir) _vWobble += 0.8;
            _lastDir = dir;
            _targetPresence = 1.0;
            _targetMorph = 0.92;
            _targetAngle = ang;
            double reach = 0.92 * (_anchorRadius + 14.0);
            _targetX = System.Math.Cos(ang) * reach;
            _targetY = System.Math.Sin(ang) * reach;
        }
        else if (t < 0.92)
        {
            double p = (t - 0.76) / 0.16;
            double m = System.Math.Max(0.0, 0.92 * (1.0 - p));
            _targetPresence = 1.0;
            _targetMorph = m;
            double ang = CardinalAngles[3];
            _targetAngle = ang;
            double reach = m * (_anchorRadius + 14.0);
            _targetX = System.Math.Cos(ang) * reach;
            _targetY = System.Math.Sin(ang) * reach;
        }
        else
        {
            _targetPresence = System.Math.Max(0.0, 1.0 - (t - 0.92) / 0.08);
            _targetMorph = 0.0;
            _targetX = _targetY = 0.0;
            _targetAngle = null;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_running) DrawFrame(dc);
    }

    private void DrawFrame(DrawingContext dc)
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        if (double.IsNaN(w) || double.IsNaN(h) || w <= 2 || h <= 2) return;

        Point center = DrawingCenter;
        double cx = center.X, cy = center.Y;
        bool dark = _useDarkOverride ? _darkOverride : Palette.Dark;
        var colors = GestureSkins.ResolveColors(_toneKey, dark);

        if (_showFolderEmblem)
            DrawDemoFolderEmblem(dc, cx, cy, colors, dark);

        if (_presence <= 0.01) return;

        double m = System.Math.Clamp(_morph, 0.0, 1.0);
        double now = MotionEngine.NowMilliseconds;

        dc.PushOpacity(System.Math.Clamp(_presence, 0.0, 1.0));
        switch (_styleKey)
        {
            case "GlassDew":
                DrawUnifiedGlassDew(dc, cx, cy, m, colors, now);
                break;
            case "HollowHalo":
                DrawUnifiedHollowHalo(dc, cx, cy, m, colors, now);
                break;
            case "TidalBow":
                DrawUnifiedTidalBow(dc, cx, cy, m, colors, now);
                break;
            default:
                DrawUnifiedOrbitalArc(dc, cx, cy, m, colors, now);
                break;
        }
        dc.Pop();
    }

    private static void DrawDemoFolderEmblem(DrawingContext dc, double cx, double cy, GestureColors colors, bool dark)
    {
        var boxBrush = GestureSkins.Frozen(new SolidColorBrush(GestureSkins.WithAlpha(colors.Tail, dark ? 0.08 : 0.11)));
        var boxPen = GestureSkins.Frozen(new Pen(GestureSkins.Frozen(new SolidColorBrush(GestureSkins.WithAlpha(colors.Mid, 0.24))), 1));
        dc.DrawRoundedRectangle(boxBrush, boxPen, new Rect(cx - 21, cy - 21, 42, 42), 8, 8);

        var back = GestureSkins.Frozen(new SolidColorBrush(dark ? Color.FromRgb(198, 138, 50) : Color.FromRgb(216, 155, 60)));
        var front = GestureSkins.Frozen(new SolidColorBrush(dark ? Color.FromRgb(226, 174, 84) : Color.FromRgb(242, 195, 107)));
        dc.DrawRoundedRectangle(back, null, new Rect(cx - 12, cy - 11, 10, 5), 2, 2);
        dc.DrawRoundedRectangle(back, null, new Rect(cx - 12, cy - 8, 24, 16), 3, 3);
        dc.DrawRoundedRectangle(front, null, new Rect(cx - 12, cy - 4, 24, 12), 3, 3);
    }

    private StreamGeometry BuildTaperedRibbon(Point[] centers, double[] halfWidths, int n = -1)
    {
        if (n < 0) n = centers.Length;
        var outer = n <= _ribbonOuter.Length ? _ribbonOuter : new Point[n];
        var inner = n <= _ribbonInner.Length ? _ribbonInner : new Point[n];
        for (int i = 0; i < n; i++)
        {
            var prev = centers[System.Math.Max(0, i - 1)];
            var next = centers[System.Math.Min(n - 1, i + 1)];
            double tx = next.X - prev.X, ty = next.Y - prev.Y;
            double len = System.Math.Sqrt(tx * tx + ty * ty);
            if (len < 0.0001) { tx = 0; ty = 1; len = 1; }
            double nx = -ty / len, ny = tx / len;
            double hw = halfWidths[i];
            outer[i] = new Point(centers[i].X + nx * hw, centers[i].Y + ny * hw);
            inner[i] = new Point(centers[i].X - nx * hw, centers[i].Y - ny * hw);
        }

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(outer[0], true, true);
            for (int i = 1; i < n; i++) ctx.LineTo(outer[i], true, true);
            for (int i = n - 1; i >= 0; i--) ctx.LineTo(inner[i], true, true);
        }
        geom.Freeze();
        return geom;
    }

    private static LinearGradientBrush SymmetricFade(Point start, Point end, Color tipColor, Color midColor, Color coreColor, double midAlpha, double coreAlpha)
    {
        return GestureSkins.Frozen(new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = start,
            EndPoint = end,
            GradientStops =
            [
                new GradientStop(GestureSkins.WithAlpha(tipColor, 0.0), 0.0),
                new GradientStop(GestureSkins.WithAlpha(midColor, midAlpha), 0.24),
                new GradientStop(GestureSkins.WithAlpha(coreColor, coreAlpha), 0.50),
                new GradientStop(GestureSkins.WithAlpha(midColor, midAlpha), 0.76),
                new GradientStop(GestureSkins.WithAlpha(tipColor, 0.0), 1.0)
            ]
        });
    }

    private static double LerpAngle(double a, double b, double t)
    {
        double d = b - a;
        while (d > System.Math.PI) d -= System.Math.PI * 2;
        while (d < -System.Math.PI) d += System.Math.PI * 2;
        return a + d * t;
    }

    // -------------------------------------------------------------------------
    // 1. 星轨弦弧（默认）：双瓣星弧公转 + 四向菱星 -> 双弧旋汇合璧成月牙弦弧
    // -------------------------------------------------------------------------
    private void DrawUnifiedOrbitalArc(DrawingContext dc, double cx, double cy, double m, GestureColors colors, double now)
    {
        double orbitSpin = now * 0.0015;
        double baseR = _anchorRadius + 4.0 + m * 10.0;
        double bulgeMax = m * 7.2;
        double easeM = System.Math.Pow(m, 0.72);
        double wingSpan = 0.86 + m * 0.10;

        dc.PushTransform(GestureSkins.Frozen(new TranslateTransform(cx, cy)));

        void DrawArcWing(double centerAngle, double alphaScale, double bulge)
        {
            const int n = 37;
            var pts = _arcPts;
            var haloW = _arcHaloW;
            var coreW = _arcCoreW;
            for (int i = 0; i < n; i++)
            {
                double u = -1.0 + (2.0 * i) / (n - 1);
                double a = centerAngle + u * wingSpan;
                double cos = System.Math.Max(0.0, System.Math.Cos(u * System.Math.PI * 0.5));
                double w = System.Math.Pow(cos, 1.45);
                double r = baseR + System.Math.Pow(cos, 2.1) * bulge;
                pts[i] = new Point(System.Math.Cos(a) * r, System.Math.Sin(a) * r);
                haloW[i] = (2.6 + m * 2.1) * w;
                coreW[i] = (1.15 + m * 0.48) * w;
            }
            var haloBrush = SymmetricFade(pts[0], pts[n - 1], colors.Tail, colors.Tail, colors.Mid, 0.14 * alphaScale, (0.28 + m * 0.16) * alphaScale);
            var coreBrush = SymmetricFade(pts[0], pts[n - 1], colors.Tail, colors.Mid, colors.Head, (0.34 + m * 0.16) * alphaScale, (0.60 + m * 0.34) * alphaScale);
            dc.DrawGeometry(haloBrush, null, BuildTaperedRibbon(pts, haloW, n));
            dc.DrawGeometry(coreBrush, null, BuildTaperedRibbon(pts, coreW, n));
        }

        double a1 = LerpAngle(orbitSpin, _angle, easeM);
        double a2 = LerpAngle(orbitSpin + System.Math.PI, _angle, easeM);
        DrawArcWing(a1, 1.0, bulgeMax);
        if (m < 0.92)
            DrawArcWing(a2, System.Math.Max(0.0, 1.0 - m * 0.86), bulgeMax * 0.45);

        // 四颗菱星标记展开方向。
        foreach (double ca in CardinalAngles)
        {
            double fade = System.Math.Max(0.0, 1.0 - m * 2.0);
            if (fade <= 0.02) continue;
            double sr = baseR + 5.2 + System.Math.Sin(now * 0.005 + ca) * 1.1;
            var starPos = new Point(System.Math.Cos(ca) * sr, System.Math.Sin(ca) * sr);
            dc.PushTransform(GestureSkins.Frozen(new TranslateTransform(starPos.X, starPos.Y)));
            dc.PushTransform(GestureSkins.Frozen(new RotateTransform(ca * 180.0 / System.Math.PI)));
            var diamond = new StreamGeometry();
            using (var ctx = diamond.Open())
            {
                ctx.BeginFigure(new Point(3.4, 0), true, true);
                ctx.LineTo(new Point(0, 1.5), true, true);
                ctx.LineTo(new Point(-2.3, 0), true, true);
                ctx.LineTo(new Point(0, -1.5), true, true);
            }
            diamond.Freeze();
            dc.DrawGeometry(GestureSkins.Frozen(new SolidColorBrush(GestureSkins.WithAlpha(colors.Head, 0.72 * fade))), null, diamond);
            dc.Pop();
            dc.Pop();
        }

        // 弧顶破壳而出的清透微箭
        double chevA = System.Math.Clamp((m - 0.14) / 0.42, 0.0, 1.0);
        if (chevA > 0.02)
        {
            double tipR = baseR + bulgeMax + 3.5 + chevA * 5.2;
            DrawCleanChevron(dc, System.Math.Cos(_angle) * tipR, System.Math.Sin(_angle) * tipR, _angle * 180.0 / System.Math.PI, 4.9, chevA * 0.96, colors.Head, 1.9);
        }

        dc.Pop();
    }

    // -------------------------------------------------------------------------
    // 2. 晨露琉璃：无外框！四颗微小露珠绕图标轻舞 -> 表面张力汇流成甩尾水滴
    // -------------------------------------------------------------------------
    private void DrawUnifiedGlassDew(DrawingContext dc, double cx, double cy, double m, GestureColors colors, double now)
    {
        var head = new Point(cx + _hx, cy + _hy);
        var mid = new Point(cx + _mx * 0.62, cy + _my * 0.62);

        // 四颗露珠绕图标游动。
        double baseOrbit = _anchorRadius + 3.0;
        (double A, double R, double Size, double Spd, double Ph)[] seeds =
        [
            (-0.78, baseOrbit,       3.9, 0.0024, 0.0),
            ( 0.72, baseOrbit + 1.5, 3.2, 0.0031, 1.7),
            ( 2.35, baseOrbit - 1.0, 3.5, 0.0021, 3.1),
            (-2.30, baseOrbit + 2.5, 2.7, 0.0028, 4.5)
        ];
        double merge = System.Math.Pow(m, 0.75);

        for (int i = 0; i < seeds.Length; i++)
        {
            var s = seeds[i];
            double ia = s.A + System.Math.Sin(now * s.Spd + s.Ph) * 0.22;
            double ir = s.R + System.Math.Cos(now * s.Spd * 1.3 + s.Ph) * 2.2;
            double ix = cx + System.Math.Cos(ia) * ir;
            double iy = cy + System.Math.Sin(ia) * ir;

            double px, py, pr, pa;
            if (i == 0 && m > 0.1)
            {
                double trailX = cx + _tx * 0.34, trailY = cy + _ty * 0.34;
                px = ix * (1.0 - merge) + trailX * merge;
                py = iy * (1.0 - merge) + trailY * merge;
                pr = s.Size * (1.0 - merge * 0.42);
                pa = 0.72 - merge * 0.32;
            }
            else
            {
                px = ix * (1.0 - merge) + head.X * merge;
                py = iy * (1.0 - merge) + head.Y * merge;
                pr = s.Size * (1.0 - merge * 0.55);
                pa = 0.72 * System.Math.Max(0.0, 1.0 - merge * 1.15);
            }
            if (pa > 0.02 && pr > 0.5)
            {
                var dg = GestureSkins.Frozen(new RadialGradientBrush
                {
                    GradientOrigin = new Point(0.35, 0.35),
                    Center = new Point(0.5, 0.5),
                    GradientStops =
                    [
                        new GradientStop(GestureSkins.WithAlpha(colors.Tail, pa * 0.55), 0.0),
                        new GradientStop(GestureSkins.WithAlpha(colors.Mid, pa * 0.84), 0.65),
                        new GradientStop(GestureSkins.WithAlpha(colors.Head, pa), 1.0)
                    ]
                });
                dc.DrawEllipse(dg, null, new Point(px, py), pr, pr);
            }
        }

        // 中心柔光水核（起手态轻柔点亮）
        if (m < 0.72)
        {
            double coreA = System.Math.Max(0.0, 1.0 - m / 0.72);
            double cr = 11.5 + System.Math.Sin(now * 0.005) * 1.6;
            var cg = GestureSkins.Frozen(new RadialGradientBrush
            {
                GradientStops =
                [
                    new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.24 * coreA), 0.0),
                    new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.0), 1.0)
                ]
            });
            dc.DrawEllipse(cg, null, new Point(cx, cy), cr, cr);
        }

        // 汇流生长出的切线连续琉璃水滴（零多余亮斑）
        double dist = System.Math.Sqrt(_hx * _hx + _hy * _hy);
        if (m > 0.04 && dist > 2.2)
        {
            double grow = System.Math.Min(1.0, m / 0.45);
            double headR = 5.4 + grow * 4.4 + m * 1.6;
            double tailShift = System.Math.Min(0.24, m * 0.20);
            var tail = new Point(cx + _mx * tailShift, cy + _my * tailShift);
            var (geometry, ux, uy, angleRad) = BuildCurvedDropGeometry(tail, mid, head, headR, 0.85);
            var gradEnd = new Point(head.X + ux * headR * 1.15, head.Y + uy * headR * 1.15);

            var fill = GestureSkins.Frozen(new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = tail,
                EndPoint = gradEnd,
                GradientStops =
                [
                    new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.0), 0.0),
                    new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.16 * grow), 0.28),
                    new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.52 * grow), 0.68),
                    new GradientStop(GestureSkins.WithAlpha(colors.Head, 0.78 * grow), 1.0)
                ]
            });
            var rim = GestureSkins.Frozen(new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = tail,
                EndPoint = gradEnd,
                GradientStops =
                [
                    new GradientStop(GestureSkins.WithAlpha(colors.Rim, 0.0), 0.0),
                    new GradientStop(GestureSkins.WithAlpha(colors.Rim, 0.24 * grow), 0.58),
                    new GradientStop(GestureSkins.WithAlpha(colors.Rim, 0.64 * grow), 1.0)
                ]
            });
            dc.DrawGeometry(fill, GestureSkins.Frozen(new Pen(rim, 0.95)), geometry);

            double chevA = System.Math.Clamp((m - 0.18) / 0.40, 0.0, 1.0);
            if (chevA > 0.02)
                DrawCleanChevron(dc, head.X + ux * 0.6, head.Y + uy * 0.6, angleRad * 180.0 / System.Math.PI, 4.4, chevA * 0.95, Colors.White, 1.75);
        }
    }

    // -------------------------------------------------------------------------
    // 3. 空心水膜（严格对称贴边游走）：紧贴方形文件夹四边的呼吸圆角水膜 -> 沿目标边对称鼓出空心水滴泡
    // -------------------------------------------------------------------------
    private void DrawUnifiedHollowHalo(DrawingContext dc, double cx, double cy, double m, GestureColors colors, double now)
    {
        double ang = _angle;
        double ux = System.Math.Cos(ang), uy = System.Math.Sin(ang);
        double breathe = (1.0 - m) * System.Math.Sin(now * 0.0046) * 1.25;
        double edgeHalf = _anchorRadius + 2.5 + breathe;
        // 精准贴边距离：水滴泡后缘贴在文件夹边缘，圆润头部紧贴目标边外侧舒展
        double edgeHug = SquareEdgeRadius(edgeHalf, ang);
        double rDrop = 10.4 + m * 1.4;
        double dropCenterDist = edgeHug + 2.0 + m * 5.0;
        double tailLen = edgeHalf * 1.05 + 8.0;
        double ease = m * m * (3.0 - 2.0 * m);

        const int n = 64;
        var pts = _haloPts;
        double minProj = double.PositiveInfinity, maxProj = double.NegativeInfinity;
        Point tailPt = new(cx, cy), tipPt = new(cx, cy);

        for (int i = 0; i < n; i++)
        {
            double theta = (i / (double)n) * System.Math.PI * 2.0; // 严格以拖动方向 ang 为对称轴 (0=正前方, PI=正后方)
            double ct = System.Math.Cos(theta), st = System.Math.Sin(theta);

            // 对称有机水膜微纹（Cos 偶函数保证绝对上下/左右对称，绝不歪斜！）+ 转向果冻弹动
            double symWave = (1.0 - m * 0.78) * (System.Math.Cos(theta * 2) * System.Math.Sin(now * 0.0036) * 1.35 + System.Math.Cos(theta * 4) * System.Math.Cos(now * 0.0028) * 0.75)
                + System.Math.Cos(theta * 2) * _wobble * 2.0;

            // 形态 A（m=0）：贴合文件夹图标四边的圆角水膜
            double sqR = RoundedSquareRadius(edgeHalf, ang + theta, cornerSoftness: 0.44);
            double ax = System.Math.Cos(ang + theta) * (sqR + symWave);
            double ay = System.Math.Sin(ang + theta) * (sqR + symWave);

            // 形态 B（m=1）：紧贴文件夹目标边缘外侧的完全对称空心水滴泡
            double localX, localY;
            if (ct >= 0)
            {
                double rx = rDrop * 1.18 + symWave * 0.28;
                double ry = rDrop * 0.98 + symWave * 0.28;
                localX = dropCenterDist + ct * rx;
                localY = st * ry;
            }
            else
            {
                double backT = -ct; // 0..1
                localX = dropCenterDist - backT * tailLen;
                localY = (st >= 0 ? 1.0 : -1.0) * System.Math.Pow(System.Math.Max(0.0, 1.0 - backT), 1.55) * rDrop * System.Math.Abs(st);
            }
            double bx = ux * localX - uy * localY;
            double by = uy * localX + ux * localY;

            double px = cx + ax * (1.0 - ease) + bx * ease;
            double py = cy + ay * (1.0 - ease) + by * ease;
            pts[i] = new Point(px, py);

            double proj = (px - cx) * ux + (py - cy) * uy;
            if (proj < minProj) { minProj = proj; tailPt = pts[i]; }
            if (proj > maxProj) { maxProj = proj; tipPt = pts[i]; }
        }

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            for (int i = 1; i < n; i++) ctx.LineTo(pts[i], true, true);
        }
        geom.Freeze();

        var mist = GestureSkins.Frozen(new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = tailPt,
            EndPoint = tipPt,
            GradientStops =
            [
                new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.04 * (1.0 - m)), 0.0),
                new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.07 + m * 0.03), 0.50),
                new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.13 + m * 0.13), 1.0)
            ]
        });
        var stroke = GestureSkins.Frozen(new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = tailPt,
            EndPoint = tipPt,
            GradientStops =
            [
                new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.44 * (1.0 - m)), 0.0),
                new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.46 * (1.0 - m) + 0.30 * m), 0.36),
                new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.50 + 0.32 * m), 0.74),
                new GradientStop(GestureSkins.WithAlpha(colors.Head, 0.56 + 0.42 * m), 1.0)
            ]
        });
        dc.DrawGeometry(mist, GestureSkins.Frozen(new Pen(stroke, 1.55 + m * 0.38) { LineJoin = PenLineJoin.Round }), geom);

        // 严格居中于空心水滴泡对称轴上的纤巧微箭
        double chevA = System.Math.Clamp((m - 0.18) / 0.38, 0.0, 1.0);
        if (chevA > 0.02)
        {
            double arrowDist = dropCenterDist * ease + edgeHalf * (1.0 - ease);
            DrawCleanChevron(dc, cx + ux * arrowDist, cy + uy * arrowDist, ang * 180.0 / System.Math.PI, 4.4, chevA * 0.96, colors.Head, 1.8);
        }
    }

    // 圆角方形边界半径（让空心水膜贴着方形文件夹四边游走）
    private static double SquareEdgeRadius(double halfSide, double angle)
    {
        double c = System.Math.Abs(System.Math.Cos(angle));
        double s = System.Math.Abs(System.Math.Sin(angle));
        double maxComp = System.Math.Max(c, s);
        return maxComp > 0.001 ? halfSide / maxComp : halfSide;
    }

    private static double RoundedSquareRadius(double halfSide, double angle, double cornerSoftness)
    {
        // Superellipse (p ~ 3.4) blends smoothly between square edges and soft rounded corners
        double p = 2.0 + (1.0 - cornerSoftness) * 3.0;
        double c = System.Math.Pow(System.Math.Abs(System.Math.Cos(angle)), p);
        double s = System.Math.Pow(System.Math.Abs(System.Math.Sin(angle)), p);
        return halfSide / System.Math.Pow(c + s, 1.0 / p);
    }

    // -------------------------------------------------------------------------
    // 4. 潮汐光弓（全新光汇聚渐变大光镞！）：四隅渐隐光角 -> 双角合弦张弓 + 能量汇聚光箭
    // -------------------------------------------------------------------------
    private void DrawUnifiedTidalBow(DrawingContext dc, double cx, double cy, double m, GestureColors colors, double now)
    {
        double breathe = (1.0 - m) * System.Math.Sin(now * 0.005) * 1.3;
        double boxHalf = _anchorRadius + 2.5 + breathe;

        dc.PushTransform(GestureSkins.Frozen(new TranslateTransform(cx, cy)));

        // 1. 内部完全无硬线的柔和径向扩散薄雾（m=0 居中轻润，m->1 移向弓背蓄力）
        double mistShift = m * (boxHalf * 0.92);
        var mistCenter = new Point(System.Math.Cos(_angle) * mistShift, System.Math.Sin(_angle) * mistShift);
        var softMist = GestureSkins.Frozen(new RadialGradientBrush
        {
            GradientStops =
            [
                new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.12 + m * 0.18), 0.0),
                new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.06 + m * 0.07), 0.54),
                new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.0), 1.0)
            ]
        });
        dc.DrawEllipse(softMist, null, mistCenter, 36, 36);

        // 2. 起手态：沿图标四角绘制渐隐光弧。
        if (m < 0.72)
        {
            double fadeAll = System.Math.Pow(System.Math.Max(0.0, 1.0 - m / 0.72), 1.35);
            (double Sx, double Sy, double Ca)[] corners =
            [
                ( 1, -1, -System.Math.PI / 4.0),
                ( 1,  1,  System.Math.PI / 4.0),
                (-1,  1,  3.0 * System.Math.PI / 4.0),
                (-1, -1, -3.0 * System.Math.PI / 4.0)
            ];
            double arm = 9.5 + m * 4.2;
            foreach (var c in corners)
            {
                    double angDiff = System.Math.Abs(System.Math.Atan2(System.Math.Sin(c.Ca - _angle), System.Math.Cos(c.Ca - _angle)));
                    bool isFront = m > 0.04 && angDiff < System.Math.PI * 0.5;
                    double alpha = isFront ? fadeAll : fadeAll * System.Math.Max(0.0, 1.0 - m * 2.4);
                    if (alpha <= 0.02) continue;

                    var corner = new Point(c.Sx * boxHalf, c.Sy * boxHalf);
                    var pA = new Point(corner.X - c.Sx * arm, corner.Y);
                    var pB = new Point(corner.X, corner.Y - c.Sy * arm);
                    var g = GestureSkins.Frozen(new LinearGradientBrush
                    {
                        MappingMode = BrushMappingMode.Absolute,
                        StartPoint = pA,
                        EndPoint = pB,
                        GradientStops =
                        [
                            new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.0), 0.0),
                            new GradientStop(GestureSkins.WithAlpha(colors.Head, 0.84 * alpha), 0.50),
                            new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.0), 1.0)
                        ]
                    });
                    var cornerGeom = new StreamGeometry();
                    using (var ctx = cornerGeom.Open())
                    {
                        ctx.BeginFigure(pA, false, false);
                        ctx.QuadraticBezierTo(corner, pB, true, false);
                    }
                    cornerGeom.Freeze();
                    dc.DrawGeometry(null, GestureSkins.Frozen(new Pen(g, 2.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }), cornerGeom);
            }
        }

        // 3. 目标侧双角合弦张满的弹性流光长弓 + 光汇聚大号渐变光镞（彻底告别廉价实心折线箭头！）
        if (m > 0.04)
        {
            dc.PushTransform(GestureSkins.Frozen(new RotateTransform(_angle * 180.0 / System.Math.PI)));
            double bowA = System.Math.Clamp((m - 0.04) / 0.28, 0.0, 1.0);
            double edgeDist = boxHalf + 1.5;
            double halfSpan = (boxHalf * 0.96) * (1.0 - m * 0.08) + m * 6.5;
            double archOut = m * 14.5 + _wobble * 2.0;
            double tipTuck = m * 4.5;

            const int samples = 41;
            var bowCenters = new Point[samples];
            var glowWidths = new double[samples];
            var bowWidths = new double[samples];
            for (int i = 0; i < samples; i++)
            {
                double u = -1.0 + (2.0 * i) / (samples - 1);
                double cos = System.Math.Max(0.0, System.Math.Cos(u * System.Math.PI * 0.5));
                double y = u * halfSpan;
                double x = edgeDist - tipTuck * (u * u) + System.Math.Pow(cos, 1.85) * archOut;
                bowCenters[i] = new Point(x, y);
                double w = System.Math.Pow(cos, 1.35);
                glowWidths[i] = 4.8 * w;
                bowWidths[i] = 1.65 * w;
            }
            var glowBrush = SymmetricFade(bowCenters[0], bowCenters[^1], colors.Tail, colors.Tail, colors.Mid, 0.14 * m, (0.34 + m * 0.14) * bowA);
            var bowBrush = SymmetricFade(bowCenters[0], bowCenters[^1], colors.Tail, colors.Mid, colors.Head, (0.38 + m * 0.18) * bowA, (0.64 + m * 0.34) * bowA);
            dc.DrawGeometry(glowBrush, null, BuildTaperedRibbon(bowCenters, glowWidths));
            dc.DrawGeometry(bowBrush, null, BuildTaperedRibbon(bowCenters, bowWidths));

            // 4. 光汇聚大号渐变光镞（柔和渐显流光光束 + 宽柔光晕翼 + 澄澈展翼光箭簇）
            double spearGrow = System.Math.Clamp((m - 0.08) / 0.40, 0.0, 1.0);
            if (spearGrow > 0.02)
            {
                double beamStart = edgeDist - 14.0 - m * 5.0;
                double spearBase = edgeDist + archOut + 2.0 + spearGrow * 2.0;
                double spearLen = 11.0 + spearGrow * 9.5; // 大号灵动光镞（约 20 DIP 长）
                double spearTip = spearBase + spearLen;
                double wingHalf = 5.2 + spearGrow * 4.4;  // 舒展双翼（宽约 19 DIP）

                // (a) 穿弓而出的纺锤流光光柱（从中心雾气 0% 全透明汇聚变亮，注入箭簇）
                const int bSteps = 15;
                var bPts = new Point[bSteps];
                var bHalfW = new double[bSteps];
                for (int i = 0; i < bSteps; i++)
                {
                    double u = i / (double)(bSteps - 1);
                    bPts[i] = new Point(beamStart + (spearBase + spearLen * 0.36 - beamStart) * u, 0);
                    bHalfW[i] = 0.25 + System.Math.Sin(u * System.Math.PI) * (1.55 * spearGrow);
                }
                var beamBrush = GestureSkins.Frozen(new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new Point(beamStart, 0),
                    EndPoint = new Point(spearBase + spearLen * 0.38, 0),
                    GradientStops =
                    [
                        new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.0), 0.0),
                        new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.36 * spearGrow), 0.56),
                        new GradientStop(GestureSkins.WithAlpha(colors.Head, 0.72 * spearGrow), 1.0)
                    ]
                });
                dc.DrawGeometry(beamBrush, null, BuildTaperedRibbon(bPts, bHalfW));

                // (b) 柔美展翼的光汇聚箭簇（外层柔和扩散光羽 + 内层清透凝聚光镞）
                StreamGeometry BuildLuminousSpearhead(double baseX, double tipX, double halfY, double notchDepth)
                {
                    double len = tipX - baseX;
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        // 箭锋尖端 -> 右舒展内凹光翼 -> 后凹尾槽 -> 左舒展内凹光翼 -> 回箭锋
                        ctx.BeginFigure(new Point(tipX, 0), true, true);
                        ctx.BezierTo(
                            new Point(tipX - len * 0.38, halfY * 0.26),
                            new Point(baseX + len * 0.22, halfY * 0.94),
                            new Point(baseX - notchDepth * 0.35, halfY),
                            true, true);
                        ctx.QuadraticBezierTo(
                            new Point(baseX + notchDepth * 1.15, halfY * 0.34),
                            new Point(baseX + notchDepth * 1.45, 0),
                            true, true);
                        ctx.QuadraticBezierTo(
                            new Point(baseX + notchDepth * 1.15, -halfY * 0.34),
                            new Point(baseX - notchDepth * 0.35, -halfY),
                            true, true);
                        ctx.BezierTo(
                            new Point(baseX + len * 0.22, -halfY * 0.94),
                            new Point(tipX - len * 0.38, -halfY * 0.26),
                            new Point(tipX, 0),
                            true, true);
                    }
                    g.Freeze();
                    return g;
                }

                // 外层宽柔光晕翼影（极淡羽化，营造光芒汇聚感）
                var auraGeom = BuildLuminousSpearhead(spearBase - 2.2, spearTip + 2.5, wingHalf * 1.32, 3.2);
                var auraBrush = GestureSkins.Frozen(new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new Point(spearBase - 3.5, 0),
                    EndPoint = new Point(spearTip + 2.5, 0),
                    GradientStops =
                    [
                        new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.0), 0.0),
                        new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.16 * spearGrow), 0.45),
                        new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.30 * spearGrow), 1.0)
                    ]
                });
                dc.DrawGeometry(auraBrush, null, auraGeom);

                // 内层澄澈光汇聚箭簇（尾翼全透明渐入 -> 翼腹清透 -> 箭锋晶亮凝聚）
                var coreGeom = BuildLuminousSpearhead(spearBase, spearTip, wingHalf, 3.8);
                var coreFill = GestureSkins.Frozen(new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new Point(spearBase - 1.2, 0),
                    EndPoint = new Point(spearTip, 0),
                    GradientStops =
                    [
                        new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.02), 0.0),
                        new GradientStop(GestureSkins.WithAlpha(colors.Tail, 0.28 * spearGrow), 0.28),
                        new GradientStop(GestureSkins.WithAlpha(colors.Mid, 0.68 * spearGrow), 0.68),
                        new GradientStop(GestureSkins.WithAlpha(colors.Head, 0.94 * spearGrow), 1.0)
                    ]
                });
                var coreRim = GestureSkins.Frozen(new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new Point(spearBase - 1.2, 0),
                    EndPoint = new Point(spearTip, 0),
                    GradientStops =
                    [
                        new GradientStop(GestureSkins.WithAlpha(colors.Rim, 0.0), 0.0),
                        new GradientStop(GestureSkins.WithAlpha(colors.Rim, 0.34 * spearGrow), 0.62),
                        new GradientStop(GestureSkins.WithAlpha(colors.Rim, 0.80 * spearGrow), 1.0)
                    ]
                });
                dc.DrawGeometry(coreFill, GestureSkins.Frozen(new Pen(coreRim, 0.85)), coreGeom);
            }

            dc.Pop();
        }

        dc.Pop();
    }

    private static (StreamGeometry Geometry, double Ux, double Uy, double AngleRad) BuildCurvedDropGeometry(Point tail, Point mid, Point head, double headR, double tailW)
    {
        double dx = head.X - mid.X, dy = head.Y - mid.Y;
        double len = System.Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.001) { dx = 1; dy = 0; len = 1; }
        double ux = dx / len, uy = dy / len;
        double nx = -uy, ny = ux;

        double tdx = mid.X - tail.X, tdy = mid.Y - tail.Y;
        double tlen = System.Math.Sqrt(tdx * tdx + tdy * tdy);
        if (tlen < 0.001) { tdx = ux; tdy = uy; tlen = 1; }
        double tnx = -tdy / tlen, tny = tdx / tlen;

        var tip = new Point(head.X + ux * headR * 1.15, head.Y + uy * headR * 1.15);
        var s1 = new Point(head.X - ux * headR * 0.12 + nx * headR, head.Y - uy * headR * 0.12 + ny * headR);
        var s2 = new Point(head.X - ux * headR * 0.12 - nx * headR, head.Y - uy * headR * 0.12 - ny * headR);
        double cFront = headR * 0.68;

        var e1 = new Point(tail.X + tnx * tailW, tail.Y + tny * tailW);
        var e2 = new Point(tail.X - tnx * tailW, tail.Y - tny * tailW);
        double waist = System.Math.Max(tailW * 1.1, headR * 0.25);
        var w1 = new Point(mid.X + nx * waist, mid.Y + ny * waist);
        var w2 = new Point(mid.X - nx * waist, mid.Y - ny * waist);

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(e1, true, true);
            ctx.BezierTo(w1, new Point(s1.X - ux * headR * 0.72, s1.Y - uy * headR * 0.72), s1, true, true);
            ctx.BezierTo(new Point(s1.X + ux * cFront, s1.Y + uy * cFront), new Point(tip.X + nx * cFront * 0.56, tip.Y + ny * cFront * 0.56), tip, true, true);
            ctx.BezierTo(new Point(tip.X - nx * cFront * 0.56, tip.Y - ny * cFront * 0.56), new Point(s2.X + ux * cFront, s2.Y + uy * cFront), s2, true, true);
            ctx.BezierTo(new Point(s2.X - ux * headR * 0.72, s2.Y - uy * headR * 0.72), w2, e2, true, true);
        }
        geom.Freeze();
        return (geom, ux, uy, System.Math.Atan2(uy, ux));
    }

    private static void DrawCleanChevron(DrawingContext dc, double x, double y, double angleDeg, double size, double alpha, Color color, double thickness)
    {
        dc.PushTransform(GestureSkins.Frozen(new TranslateTransform(x, y)));
        dc.PushTransform(GestureSkins.Frozen(new RotateTransform(angleDeg)));
        var pen = GestureSkins.Frozen(new Pen(GestureSkins.Frozen(new SolidColorBrush(GestureSkins.WithAlpha(color, alpha))), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        });
        var p1 = new Point(-size * 0.44, -size * 0.72);
        var tip = new Point(size * 0.46, 0);
        var p2 = new Point(-size * 0.44, size * 0.72);
        dc.DrawLine(pen, p1, tip);
        dc.DrawLine(pen, tip, p2);
        dc.Pop();
        dc.Pop();
    }
}

internal sealed class DirectionHint : Window
{
    private const double CanvasSize = 232;
    private readonly GestureVisualCanvas _visual;
    private ScreenRect? _physicalBounds;
    private ScreenRect? _vectorAnchor;
    private double _vectorScale, _vectorRadius;
    private ScreenPoint _lastOrigin, _lastPointer;
    private ExpandDirection? _lastDirection;
    private bool _disposing;
    private VectorSample? _pendingVector;
    private bool _vectorUpdateQueued;

    private readonly record struct VectorSample(ScreenRect Anchor, ScreenPoint Origin, ScreenPoint Pointer, ExpandDirection? Direction);

    internal DirectionHint(bool topmost = true, string styleKey = "OrbitalArc", string toneKey = "Aqua")
    {
        Width = CanvasSize;
        Height = CanvasSize;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = topmost;
        IsHitTestVisible = false;

        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            Native.MakePassiveOverlay(hwnd);
            if (_physicalBounds is { } pending) Native.SetWindowBoundsPhysical(hwnd, pending);
            if (_vectorAnchor is { } anchor) SetDrawingCenter(anchor.Center);
        };

        _visual = new GestureVisualCanvas(styleKey, toneKey, demoMode: false, showFolderEmblem: false)
        {
            Width = CanvasSize,
            Height = CanvasSize
        };
        Content = _visual;
        Closed += (_, _) => _visual.StopLoop();
    }

    internal UIElement ArrowVisual => _visual;

    internal ScreenRect ScreenBounds
    {
        get
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0 && Native.TryGetWindowBoundsPhysical(hwnd, out var actual)) return actual;
            return _physicalBounds ?? new(Left * Native.Scale, Top * Native.Scale, Width * Native.Scale, Height * Native.Scale);
        }
    }

    internal void SetSkin(string styleKey, string toneKey) => _visual.SetSkin(styleKey, toneKey);

    internal void WarmUp()
    {
        if (_disposing || IsLoaded) return;
        Left = -10000;
        Top = -10000;
        Opacity = 0;
        Show();
        _visual.StopLoop();
        Hide();
        Opacity = 1;
        _physicalBounds = null;
    }

    internal void BeginGesture(bool topmost, string styleKey, string toneKey, ScreenRect targetAnchor, ScreenPoint origin, ScreenPoint pointer, ExpandDirection? direction, bool snap = false)
    {
        if (_disposing) return;
        if (Topmost != topmost) Topmost = topmost;
        _visual.SetSkin(styleKey, toneKey);
        _vectorAnchor = null;
        _pendingVector = null;
        if (!snap) _visual.ResetForFadeIn();
        UpdateVector(targetAnchor, origin, pointer, direction, snap: snap);
        Opacity = 1;
        if (!IsVisible) Show();
        _visual.StartLoop();
    }

    internal void HideGesture()
    {
        if (_disposing) return;
        _pendingVector = null;
        _visual.StopLoop();
        if (IsVisible) Hide();
    }

    internal void DisposeWindow()
    {
        if (_disposing) return;
        _disposing = true;
        _visual.StopLoop();
        try { Close(); } catch { }
    }

    private void ApplyBounds(ScreenRect rect, double scale)
    {
        if (_physicalBounds is { } current
            && Math.Abs(current.X - rect.X) < 0.5
            && Math.Abs(current.Y - rect.Y) < 0.5
            && Math.Abs(current.Width - rect.Width) < 0.5
            && Math.Abs(current.Height - rect.Height) < 0.5)
        {
            return;
        }
        _physicalBounds = rect;
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0) Native.SetWindowBoundsPhysical(hwnd, rect);
        else { Left = rect.X / scale; Top = rect.Y / scale; }
    }

    internal void UpdateCentered(ScreenRect targetAnchor, ExpandDirection? direction)
    {
        UpdateVector(targetAnchor, targetAnchor.Center, targetAnchor.Center, direction, snap: false);
    }

    internal void QueueVector(ScreenRect anchor, ScreenPoint origin, ScreenPoint pointer, ExpandDirection? direction)
    {
        if (_disposing) return;
        _pendingVector = new(anchor, origin, pointer, direction);
        if (_vectorUpdateQueued) return;
        _vectorUpdateQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _vectorUpdateQueued = false;
            var sample = _pendingVector;
            _pendingVector = null;
            if (!_disposing && IsVisible && sample is { } vector)
                UpdateVector(vector.Anchor, vector.Origin, vector.Pointer, vector.Direction);
        }, DispatcherPriority.Render);
    }

    internal void UpdateVector(ScreenRect targetAnchor, ScreenPoint origin, ScreenPoint pointer, ExpandDirection? direction, bool snap = false)
    {
        bool newAnchor = _vectorAnchor != targetAnchor;
        if (newAnchor)
            UpdateAnchor(targetAnchor);
        else if (!snap && _lastOrigin == origin && _lastPointer == pointer && _lastDirection == direction)
            return;
        _lastOrigin = origin;
        _lastPointer = pointer;
        if (newAnchor || _lastDirection != direction)
        {
            _lastDirection = direction;
            System.Windows.Automation.AutomationProperties.SetName(this, direction is { } dir
                ? BrowserController.DirectionName(dir) : I18n.T("gesture.hintAccessible"));
        }

        UpdatePointerTarget(origin, pointer, direction, snap);
    }

    private void UpdateAnchor(ScreenRect targetAnchor)
    {
        ScreenPoint center = targetAnchor.Center;
        double scale = _vectorScale = Native.ScaleForPoint(center);
        double size = CanvasSize * scale;
        var bounds = new ScreenRect(
            center.X - size / 2,
            center.Y - size / 2,
            size, size);
        var work = Native.WorkArea(center);
        var clamped = new ScreenRect(
            Math.Clamp(bounds.X, work.X, Math.Max(work.X, work.Right - size)),
            Math.Clamp(bounds.Y, work.Y, Math.Max(work.Y, work.Bottom - size)),
            size, size);
        _vectorAnchor = targetAnchor;
        ApplyBounds(clamped, scale);
        // The window can hit a screen edge while the drawing must stay anchored to the source.
        SetDrawingCenter(center);
        _vectorRadius = Math.Clamp(Math.Min(targetAnchor.Width, targetAnchor.Height) / (2.0 * scale), 22, 46);
        _visual.SetAnchorRadius(_vectorRadius);
    }

    private void SetDrawingCenter(ScreenPoint center)
    {
        var actual = new WindowInteropHelper(this).Handle == 0 && _physicalBounds is { } pending ? pending : ScreenBounds;
        _visual.SetDrawingCenter(new Point((center.X - actual.X) / _vectorScale, (center.Y - actual.Y) / _vectorScale));
    }

    private void UpdatePointerTarget(ScreenPoint origin, ScreenPoint pointer, ExpandDirection? direction, bool snap)
    {
        double dx = (pointer.X - origin.X) / _vectorScale;
        double dy = (pointer.Y - origin.Y) / _vectorScale;
        double dist = Math.Sqrt(dx * dx + dy * dy);

        // Single continuous monotonic curve from 2 DIP -> 52 DIP: zero threshold jump or jerk!
        double raw = Math.Clamp((dist - 2.0) / 50.0, 0.0, 1.0);
        double morph = Math.Pow(raw, 0.85);
        if (direction != null && dist <= 1.0)
            morph = 0.88;

        double reach = morph * (_vectorRadius + 18.0);
        double? angle = null;
        double tx = 0.0, ty = 0.0;

        if (direction is { } dir)
        {
            (double vx, double vy) = dir switch
            {
                ExpandDirection.Left => (-1.0, 0.0),
                ExpandDirection.Up => (0.0, -1.0),
                ExpandDirection.Down => (0.0, 1.0),
                _ => (1.0, 0.0)
            };
            double ux = dist > 2.0 ? dx / dist : vx;
            double uy = dist > 2.0 ? dy / dist : vy;
            double axisPull = dist <= 1.0 ? 1.0 : Math.Clamp((morph - 0.14) / 0.34, 0.0, 1.0);
            double axisWeight = 0.30 + axisPull * 0.50;
            double bx = vx * axisWeight + ux * (1.0 - axisWeight);
            double by = vy * axisWeight + uy * (1.0 - axisWeight);
            double blen = Math.Sqrt(bx * bx + by * by);
            if (blen > 0.001) { bx /= blen; by /= blen; }
            else { bx = vx; by = vy; }
            tx = bx * reach;
            ty = by * reach;
            angle = Math.Atan2(by, bx);
            _visual.SetUnifiedTarget(tx, ty, morph, angle, dir, snap: snap);
        }
        else
        {
            if (dist > 2.5)
            {
                double ux = dx / dist, uy = dy / dist;
                tx = ux * reach;
                ty = uy * reach;
                angle = Math.Atan2(uy, ux);
            }
            _visual.SetUnifiedTarget(tx, ty, morph, angle, null, snap: snap);
        }
    }

    internal void Update(ScreenRect anchor, ExpandDirection? direction) => UpdateCentered(anchor, direction);

    internal async Task ExportPreviewAsync(string name)
    {
        UpdateLayout();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        double scale = Native.ScaleForWindow(new WindowInteropHelper(this).Handle);
        var surface = (FrameworkElement)Content;
        var output = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth * scale), (int)Math.Ceiling(surface.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        output.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        string directory = Path.Combine(Paths.ProjectRoot, "artifacts");
        Directory.CreateDirectory(directory);
        using var file = File.Create(Path.Combine(directory, name));
        encoder.Save(file);
    }
}
