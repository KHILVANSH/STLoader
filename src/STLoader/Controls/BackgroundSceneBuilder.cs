using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace STLoader.Controls;

/// <summary>
/// Constructs lightweight, transform/opacity-only 12fps WPF scenes for all P4 animated background themes.
/// All colors bind via DynamicResource tokens so Dark (#0D0D0D) and Light (#F4F7FB) palettes swap seamlessly.
/// </summary>
internal static class BackgroundSceneBuilder
{
    public sealed record BuiltScene(FrameworkElement Root, Storyboard? Storyboard);

    public static BuiltScene Build(string themeKey, bool isPreview)
    {
        return themeKey switch
        {
            "Static" => BuildStaticScene(),
            "Waves" => BuildWavesScene(),
            "Aurora" => BuildAuroraScene(),
            "Mesh" => BuildMeshScene(),
            "Starfield" => BuildStarfieldScene(),
            "Scanline" => BuildScanlineScene(),
            "RainOnGlass" => BuildRainOnGlassScene(isPreview),
            "Bokeh" => BuildBokehScene(),
            "IsometricGrid" => BuildIsometricGridScene(),
            "Topographic" => BuildTopographicScene(),
            "FilmGrain" => BuildFilmGrainScene(),
            "HexLattice" => BuildHexLatticeScene(),
            "InkBloom" => BuildInkBloomScene(),
            "VinylGroove" => BuildVinylGrooveScene(),
            _ => BuildWavesScene()
        };
    }

    private static Storyboard NewStoryboard(bool autoReverse = false, int desiredFps = 8)
    {
        var sb = new Storyboard
        {
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = autoReverse
        };
        Timeline.SetDesiredFrameRate(sb, desiredFps);
        return sb;
    }

    private static BitmapCache SoftCache(double scale = 0.5) => new() { RenderAtScale = scale };

    private static Viewbox CreateCanvasHost(out Canvas canvas, bool clip = true)
    {
        canvas = new Canvas { Width = 1200, Height = 675, ClipToBounds = clip };
        return new Viewbox
        {
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false,
            Child = canvas
        };
    }

    private static void AddTranslateAnimation(
        Storyboard sb,
        UIElement target,
        double fromX,
        double toX,
        double fromY,
        double toY,
        double secondsX,
        double secondsY = 0,
        bool ease = true,
        bool useIndexZeroGroup = false)
    {
        var easing = ease ? new SineEase { EasingMode = EasingMode.EaseInOut } : null;
        var prefix = useIndexZeroGroup ? "(UIElement.RenderTransform).(TransformGroup.Children)[0]." : "(UIElement.RenderTransform).";

        if (Math.Abs(toX - fromX) > 0.01)
        {
            var ax = new DoubleAnimation(fromX, toX, TimeSpan.FromSeconds(secondsX)) { EasingFunction = easing };
            Storyboard.SetTarget(ax, target);
            Storyboard.SetTargetProperty(ax, new PropertyPath(prefix + "(TranslateTransform.X)"));
            sb.Children.Add(ax);
        }

        if (secondsY > 0 && Math.Abs(toY - fromY) > 0.01)
        {
            var ay = new DoubleAnimation(fromY, toY, TimeSpan.FromSeconds(secondsY)) { EasingFunction = easing };
            Storyboard.SetTarget(ay, target);
            Storyboard.SetTargetProperty(ay, new PropertyPath(prefix + "(TranslateTransform.Y)"));
            sb.Children.Add(ay);
        }
    }

    private static void AddOpacityAnimation(Storyboard sb, UIElement target, double from, double to, double seconds)
    {
        var anim = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, new PropertyPath(UIElement.OpacityProperty));
        sb.Children.Add(anim);
    }

    private static void AddScaleAnimation(Storyboard sb, UIElement target, double from, double to, double seconds, int groupIndex = -1)
    {
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var prefix = groupIndex >= 0
            ? $"(UIElement.RenderTransform).(TransformGroup.Children)[{groupIndex}]."
            : "(UIElement.RenderTransform).";

        var sx = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { EasingFunction = ease };
        Storyboard.SetTarget(sx, target);
        Storyboard.SetTargetProperty(sx, new PropertyPath(prefix + "(ScaleTransform.ScaleX)"));
        sb.Children.Add(sx);

        var sy = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { EasingFunction = ease };
        Storyboard.SetTarget(sy, target);
        Storyboard.SetTargetProperty(sy, new PropertyPath(prefix + "(ScaleTransform.ScaleY)"));
        sb.Children.Add(sy);
    }

    private static BuiltScene BuildStaticScene()
    {
        var border = new Border { Opacity = 0.18, IsHitTestVisible = false };
        border.SetResourceReference(Border.BackgroundProperty, "WaveBrush1");
        return new BuiltScene(border, null);
    }

    private static BuiltScene BuildWavesScene()
    {
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true, desiredFps: 5);

        var p1 = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M -140,435 C 180,262 420,540 705,345 C 930,187 1110,315 1340,195 L 1340,720 L -140,720 Z"),
            CacheMode = SoftCache(0.45),
            RenderTransform = new TranslateTransform()
        };
        p1.SetResourceReference(Shape.FillProperty, "WaveBrush1");

        var p2 = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M -140,510 C 232,367 487,600 765,390 C 960,240 1117,382 1340,285 L 1340,720 L -140,720 Z"),
            CacheMode = SoftCache(0.45),
            RenderTransform = new TranslateTransform()
        };
        p2.SetResourceReference(Shape.FillProperty, "WaveBrush2");

        var p3 = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M -140,255 C 210,382 465,120 735,292 C 967,435 1117,195 1340,255 L 1340,390 C 1087,345 922,510 682,367 C 427,217 195,450 -140,337 Z"),
            CacheMode = SoftCache(0.45)
        };
        p3.SetResourceReference(Shape.FillProperty, "WaveBrush3");

        canvas.Children.Add(p1);
        canvas.Children.Add(p2);
        canvas.Children.Add(p3);

        AddTranslateAnimation(sb, p1, -28, 28, 0, 8, 6.0, 5.2);
        AddTranslateAnimation(sb, p2, 26, -26, 6, -6, 6.0, 5.6);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildMeshScene()
    {
        // 1. Drifting Gradient Mesh — slow hue/opacity & position drift, 8s loop.
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true, desiredFps: 5);

        var e1 = new Ellipse
        {
            Width = 680,
            Height = 420,
            Opacity = 0.72,
            CacheMode = SoftCache(0.35),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TranslateTransform()
        };
        Canvas.SetLeft(e1, -60);
        Canvas.SetTop(e1, -30);
        e1.SetResourceReference(Shape.FillProperty, "WaveBrush1");

        var e2 = new Ellipse
        {
            Width = 680,
            Height = 420,
            Opacity = 0.66,
            CacheMode = SoftCache(0.35),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TranslateTransform()
        };
        Canvas.SetLeft(e2, 480);
        Canvas.SetTop(e2, 220);
        e2.SetResourceReference(Shape.FillProperty, "WaveBrush2");

        var e3 = new Ellipse
        {
            Width = 560,
            Height = 360,
            Opacity = 0.50,
            CacheMode = SoftCache(0.35)
        };
        Canvas.SetLeft(e3, 280);
        Canvas.SetTop(e3, 150);
        e3.SetResourceReference(Shape.FillProperty, "WaveBrush3");

        canvas.Children.Add(e1);
        canvas.Children.Add(e2);
        canvas.Children.Add(e3);

        AddTranslateAnimation(sb, e1, -35, 55, -20, 32, 8.0, 8.0);
        AddTranslateAnimation(sb, e2, 40, -50, 20, -28, 8.0, 8.0);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildStarfieldScene()
    {
        // 2. Dim parallax starfield — three depth layers, continuous lateral drift.
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: false);
        var rng = new Random(4049);

        void AddLayer(int count, double size, double minAlpha, double maxAlpha, double durationSec, string brushKey)
        {
            var layer = new Canvas
            {
                Width = 2400,
                Height = 675,
                RenderTransform = new TranslateTransform()
            };
            for (var i = 0; i < count; i++)
            {
                var x = rng.NextDouble() * 1200.0;
                var y = rng.NextDouble() * 675.0;
                var op = minAlpha + rng.NextDouble() * (maxAlpha - minAlpha);
                // Place twin star at x and x+1200 for seamless lateral wrap.
                for (var dup = 0; dup < 2; dup++)
                {
                    var star = new Ellipse { Width = size, Height = size, Opacity = op };
                    star.SetResourceReference(Shape.FillProperty, brushKey);
                    Canvas.SetLeft(star, x + dup * 1200.0);
                    Canvas.SetTop(star, y);
                    layer.Children.Add(star);
                }
            }
            canvas.Children.Add(layer);
            var ax = new DoubleAnimation(0, -1200, TimeSpan.FromSeconds(durationSec))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            Storyboard.SetTarget(ax, layer);
            Storyboard.SetTargetProperty(ax, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
            sb.Children.Add(ax);
        }

        AddLayer(42, 2.0, 0.16, 0.30, 18.0, "TextMuted");
        AddLayer(26, 2.8, 0.24, 0.42, 12.0, "TextSecondary");
        AddLayer(14, 3.8, 0.28, 0.55, 6.0, "AccentBrush");

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildScanlineScene()
    {
        // 3. Scanline sweep — faint CRT scanlines + single sweep travelling top-to-bottom in 4s.
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: false);

        var stripeTile = new DrawingBrush
        {
            Viewport = new Rect(0, 0, 8, 6),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile
        };
        var stripeGroup = new DrawingGroup();
        var stripeGeom = new GeometryDrawing
        {
            Brush = new SolidColorBrush(Color.FromArgb(24, 128, 140, 160)),
            Geometry = new RectangleGeometry(new Rect(0, 0, 8, 2))
        };
        stripeGroup.Children.Add(stripeGeom);
        stripeTile.Drawing = stripeGroup;
        stripeTile.Freeze();

        canvas.Children.Add(new Rectangle { Width = 1200, Height = 675, Fill = stripeTile, Opacity = 0.55 });

        var beam = new Rectangle
        {
            Width = 1200,
            Height = 84,
            Opacity = 0.28,
            RenderTransform = new TranslateTransform()
        };
        beam.SetResourceReference(Shape.FillProperty, "WaveBrush1");
        canvas.Children.Add(beam);

        var ay = new DoubleAnimation(-90, 685, TimeSpan.FromSeconds(4.0))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        Storyboard.SetTarget(ay, beam);
        Storyboard.SetTargetProperty(ay, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));
        sb.Children.Add(ay);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildRainOnGlassScene(bool isPreview)
    {
        // 4. Rain on glass — soft frosted gradient wash + sliding glass streaks & droplet merges (no CPU blur shaders).
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: false);

        var wash = new Rectangle { Width = 1200, Height = 675, Opacity = 0.24 };
        wash.SetResourceReference(Shape.FillProperty, "WaveBrush3");
        canvas.Children.Add(wash);

        var rng = new Random(7721);
        var dropCount = isPreview ? 10 : 18;
        for (var i = 0; i < dropCount; i++)
        {
            var x = 40 + (i * (1120.0 / dropCount)) + rng.Next(-20, 20);
            var h = 65 + rng.Next(45, 95);
            var w = 4 + rng.Next(2, 5);
            var dur = 3.2 + rng.NextDouble() * 1.4;
            var begin = TimeSpan.FromSeconds(rng.NextDouble() * 2.5);

            var streak = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(w / 2.0),
                Opacity = 0.28 + rng.NextDouble() * 0.22,
                RenderTransform = new TranslateTransform()
            };
            streak.SetResourceReference(Border.BackgroundProperty, i % 2 == 0 ? "AccentBrush" : "WaveBrush2");
            Canvas.SetLeft(streak, x);
            Canvas.SetTop(streak, 0);
            canvas.Children.Add(streak);

            var slide = new DoubleAnimation(-110, 720, TimeSpan.FromSeconds(dur))
            {
                BeginTime = begin,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(slide, streak);
            Storyboard.SetTargetProperty(slide, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));
            sb.Children.Add(slide);
        }

        // Single prominent slow glass bead slide to anchor depth
        var heroBead = new Ellipse
        {
            Width = 14,
            Height = 20,
            Opacity = 0.45,
            RenderTransform = new TranslateTransform()
        };
        heroBead.SetResourceReference(Shape.FillProperty, "InkBloomBrush");
        Canvas.SetLeft(heroBead, 580);
        canvas.Children.Add(heroBead);
        var heroSlide = new DoubleAnimation(-40, 700, TimeSpan.FromSeconds(4.5))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(heroSlide, heroBead);
        Storyboard.SetTargetProperty(heroSlide, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));
        sb.Children.Add(heroSlide);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildBokehScene()
    {
        // 5. Bokeh dust motes — 12 particles with gentle sinusoidal float (4-6s loop).
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true);
        var rng = new Random(1212);

        for (var i = 0; i < 12; i++)
        {
            var size = 28 + rng.Next(18, 72);
            var mote = new Ellipse
            {
                Width = size,
                Height = size,
                Opacity = 0.16 + rng.NextDouble() * 0.22,
                RenderTransform = new TranslateTransform()
            };
            mote.SetResourceReference(Shape.FillProperty, i % 3 == 0 ? "InkBloomBrush" : i % 2 == 0 ? "WaveBrush1" : "WaveBrush2");
            Canvas.SetLeft(mote, 60 + rng.Next(0, 1040));
            Canvas.SetTop(mote, 40 + rng.Next(0, 560));
            canvas.Children.Add(mote);

            var dx = (rng.NextDouble() - 0.5) * 70.0;
            var dy = (rng.NextDouble() - 0.5) * 60.0;
            var dur = 4.2 + rng.NextDouble() * 1.8;
            AddTranslateAnimation(sb, mote, 0, dx, 0, dy, dur, dur);
            AddOpacityAnimation(sb, mote, 0.14, 0.36, dur);
        }

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildIsometricGridScene()
    {
        // 6. Isometric grid pulse — diamond lattice + single diagonal highlight wave crossing in 4.5s.
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: false);

        var isoTile = new DrawingBrush
        {
            Viewport = new Rect(0, 0, 80, 46),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile
        };
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(46, 120, 160, 210)), 1.0);
        pen.Freeze();
        var geom = new GeometryGroup
        {
            Children =
            [
                new LineGeometry(new Point(0, 23), new Point(40, 0)),
                new LineGeometry(new Point(40, 0), new Point(80, 23)),
                new LineGeometry(new Point(80, 23), new Point(40, 46)),
                new LineGeometry(new Point(40, 46), new Point(0, 23))
            ]
        };
        geom.Freeze();
        isoTile.Drawing = new GeometryDrawing(null, pen, geom);
        isoTile.Freeze();

        canvas.Children.Add(new Rectangle { Width = 1200, Height = 675, Fill = isoTile, Opacity = 0.72 });

        var pulseWave = new Rectangle
        {
            Width = 220,
            Height = 960,
            Opacity = 0.28,
            RenderTransform = new TransformGroup
            {
                Children =
                [
                    new TranslateTransform(),
                    new RotateTransform(28)
                ]
            }
        };
        Canvas.SetTop(pulseWave, -150);
        pulseWave.SetResourceReference(Shape.FillProperty, "WaveBrush1");
        canvas.Children.Add(pulseWave);

        var anim = new DoubleAnimation(-320, 1460, TimeSpan.FromSeconds(4.5));
        Storyboard.SetTarget(anim, pulseWave);
        Storyboard.SetTargetProperty(anim, new PropertyPath("(UIElement.RenderTransform).(TransformGroup.Children)[0].(TranslateTransform.X)"));
        sb.Children.Add(anim);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildAuroraScene()
    {
        // 7. Aurora bands — two soft ribbons performing slow vertical shear & drift (6s loop).
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true, desiredFps: 6);

        var band1 = new Rectangle
        {
            Width = 1480,
            Height = 320,
            RadiusX = 160,
            RadiusY = 160,
            Opacity = 0.65,
            CacheMode = SoftCache(0.4),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup
            {
                Children = [new TranslateTransform(), new SkewTransform(0, -6)]
            }
        };
        Canvas.SetLeft(band1, -140);
        Canvas.SetTop(band1, 70);
        band1.SetResourceReference(Shape.FillProperty, "WaveBrush1");

        var band2 = new Rectangle
        {
            Width = 1480,
            Height = 300,
            RadiusX = 150,
            RadiusY = 150,
            Opacity = 0.58,
            CacheMode = SoftCache(0.4),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup
            {
                Children = [new TranslateTransform(), new SkewTransform(0, 7)]
            }
        };
        Canvas.SetLeft(band2, -140);
        Canvas.SetTop(band2, 260);
        band2.SetResourceReference(Shape.FillProperty, "WaveBrush2");

        canvas.Children.Add(band1);
        canvas.Children.Add(band2);

        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };

        var y1 = new DoubleAnimation(-26, 36, TimeSpan.FromSeconds(6.0)) { EasingFunction = ease };
        Storyboard.SetTarget(y1, band1);
        Storyboard.SetTargetProperty(y1, new PropertyPath("(UIElement.RenderTransform).(TransformGroup.Children)[0].(TranslateTransform.Y)"));
        sb.Children.Add(y1);

        var skew1 = new DoubleAnimation(-8, 6, TimeSpan.FromSeconds(6.0)) { EasingFunction = ease };
        Storyboard.SetTarget(skew1, band1);
        Storyboard.SetTargetProperty(skew1, new PropertyPath("(UIElement.RenderTransform).(TransformGroup.Children)[1].(SkewTransform.AngleY)"));
        sb.Children.Add(skew1);

        var y2 = new DoubleAnimation(30, -28, TimeSpan.FromSeconds(6.0)) { EasingFunction = ease };
        Storyboard.SetTarget(y2, band2);
        Storyboard.SetTargetProperty(y2, new PropertyPath("(UIElement.RenderTransform).(TransformGroup.Children)[0].(TranslateTransform.Y)"));
        sb.Children.Add(y2);

        var skew2 = new DoubleAnimation(8, -6, TimeSpan.FromSeconds(6.0)) { EasingFunction = ease };
        Storyboard.SetTarget(skew2, band2);
        Storyboard.SetTargetProperty(skew2, new PropertyPath("(UIElement.RenderTransform).(TransformGroup.Children)[1].(SkewTransform.AngleY)"));
        sb.Children.Add(skew2);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildTopographicScene()
    {
        // 8. Topographic contours — elevation rings breathe outward from center over 5.5s.
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true, desiredFps: 6);

        var contourGroup = new Grid
        {
            Width = 1200,
            Height = 675,
            CacheMode = SoftCache(0.75),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };

        double[] radii = [160, 270, 380, 490, 610, 740];
        for (var i = 0; i < radii.Length; i++)
        {
            var r = radii[i];
            var ring = new Ellipse
            {
                Width = r * 1.45,
                Height = r,
                StrokeThickness = 1.4,
                Opacity = 0.34 - (i * 0.03),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            ring.SetResourceReference(Shape.StrokeProperty, i % 2 == 0 ? "AccentBrush" : "NeonGreenBrush");
            contourGroup.Children.Add(ring);
        }

        canvas.Children.Add(contourGroup);
        AddScaleAnimation(sb, contourGroup, 0.96, 1.09, 5.5);
        AddOpacityAnimation(sb, contourGroup, 0.48, 0.96, 5.5);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildFilmGrainScene()
    {
        // 9. Film grain + vignette breathing — static fine grain texture + 6s vignette pulse.
        var host = new Grid { IsHitTestVisible = false };
        var sb = NewStoryboard(autoReverse: true, desiredFps: 4);

        var grainTile = new DrawingBrush
        {
            Viewport = new Rect(0, 0, 24, 24),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile
        };
        var rng = new Random(909);
        var dots = new GeometryGroup();
        for (var i = 0; i < 28; i++)
            dots.Children.Add(new RectangleGeometry(new Rect(rng.Next(0, 23), rng.Next(0, 23), 1, 1)));
        dots.Freeze();
        var dotBrush = new SolidColorBrush(Color.FromArgb(24, 140, 148, 160));
        dotBrush.Freeze();
        grainTile.Drawing = new GeometryDrawing(dotBrush, null, dots);
        grainTile.Freeze();

        host.Children.Add(new Border { Background = grainTile, Opacity = 0.72, CacheMode = SoftCache(0.75) });

        var vignette = new Border { Opacity = 0.55, CacheMode = SoftCache(0.25) };
        vignette.SetResourceReference(Border.BackgroundProperty, "VignetteBrush");
        host.Children.Add(vignette);

        AddOpacityAnimation(sb, vignette, 0.42, 0.88, 6.0);
        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildHexLatticeScene()
    {
        // 10. Hex lattice travel — hexagonal mesh with one soft highlight hex walking vertex-to-vertex (5s).
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: false);

        var hexTile = new DrawingBrush
        {
            Viewport = new Rect(0, 0, 60, 52),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile
        };
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(44, 120, 165, 220)), 1.0);
        pen.Freeze();
        var hexGeom = Geometry.Parse("M 15,0 L 45,0 L 60,26 L 45,52 L 15,52 L 0,26 Z");
        hexGeom.Freeze();
        hexTile.Drawing = new GeometryDrawing(null, pen, hexGeom);
        hexTile.Freeze();

        canvas.Children.Add(new Rectangle { Width = 1200, Height = 675, Fill = hexTile, Opacity = 0.65 });

        var walker = new Polygon
        {
            Points = [new(15, 0), new(45, 0), new(60, 26), new(45, 52), new(15, 52), new(0, 26)],
            Opacity = 0.52,
            RenderTransform = new TranslateTransform()
        };
        walker.SetResourceReference(Shape.FillProperty, "AccentBrush");
        canvas.Children.Add(walker);

        var kx = new DoubleAnimationUsingKeyFrames();
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(240, KeyTime.FromPercent(0.0)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(300, KeyTime.FromPercent(0.2)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(360, KeyTime.FromPercent(0.4)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(420, KeyTime.FromPercent(0.6)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(480, KeyTime.FromPercent(0.8)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(240, KeyTime.FromPercent(1.0)));
        kx.Duration = TimeSpan.FromSeconds(5.0);
        Storyboard.SetTarget(kx, walker);
        Storyboard.SetTargetProperty(kx, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));

        var ky = new DoubleAnimationUsingKeyFrames();
        ky.KeyFrames.Add(new LinearDoubleKeyFrame(156, KeyTime.FromPercent(0.0)));
        ky.KeyFrames.Add(new LinearDoubleKeyFrame(208, KeyTime.FromPercent(0.2)));
        ky.KeyFrames.Add(new LinearDoubleKeyFrame(156, KeyTime.FromPercent(0.4)));
        ky.KeyFrames.Add(new LinearDoubleKeyFrame(260, KeyTime.FromPercent(0.6)));
        ky.KeyFrames.Add(new LinearDoubleKeyFrame(312, KeyTime.FromPercent(0.8)));
        ky.KeyFrames.Add(new LinearDoubleKeyFrame(156, KeyTime.FromPercent(1.0)));
        ky.Duration = TimeSpan.FromSeconds(5.0);
        Storyboard.SetTarget(ky, walker);
        Storyboard.SetTargetProperty(ky, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));

        sb.Children.Add(kx);
        sb.Children.Add(ky);
        AddOpacityAnimation(sb, walker, 0.25, 0.65, 2.5);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildInkBloomScene()
    {
        // 11. Ink bloom — radial ink bleed ripple, 5s loop, high contrast in Light theme via InkBloomBrush.
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true, desiredFps: 6);

        var bloomPrimary = new Ellipse
        {
            Width = 680,
            Height = 680,
            Opacity = 0.72,
            CacheMode = SoftCache(0.45),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        bloomPrimary.SetResourceReference(Shape.FillProperty, "InkBloomBrush");
        Canvas.SetLeft(bloomPrimary, 260);
        Canvas.SetTop(bloomPrimary, -4);

        var bloomAccent = new Ellipse
        {
            Width = 460,
            Height = 460,
            Opacity = 0.54,
            CacheMode = SoftCache(0.45),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        bloomAccent.SetResourceReference(Shape.FillProperty, "InkBloomBrush");
        Canvas.SetLeft(bloomAccent, 640);
        Canvas.SetTop(bloomAccent, 220);

        canvas.Children.Add(bloomPrimary);
        canvas.Children.Add(bloomAccent);

        AddScaleAnimation(sb, bloomPrimary, 0.78, 1.24, 5.0);
        AddOpacityAnimation(sb, bloomPrimary, 0.48, 0.88, 5.0);

        AddScaleAnimation(sb, bloomAccent, 1.15, 0.80, 5.0);
        AddOpacityAnimation(sb, bloomAccent, 0.32, 0.68, 5.0);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildVinylGrooveScene()
    {
        // 12. Vinyl groove rotation — 33.3 RPM (1.8s/rev) edge-cropped concentric disc + rotating specular sweep.
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: false, desiredFps: 10);

        var platter = new Grid
        {
            Width = 720,
            Height = 720,
            Clip = new EllipseGeometry(new Point(360, 360), 356, 356)
        };
        Canvas.SetLeft(platter, 620);
        Canvas.SetTop(platter, 120);

        var ringsLayer = new Grid { CacheMode = SoftCache(0.75) };
        for (var r = 160; r <= 700; r += 26)
        {
            var ring = new Ellipse
            {
                Width = r,
                Height = r,
                StrokeThickness = r % 52 == 0 ? 1.2 : 0.8,
                Opacity = 0.24
            };
            ring.SetResourceReference(Shape.StrokeProperty, r % 104 == 0 ? "AccentBrush" : "BorderDefault");
            ringsLayer.Children.Add(ring);
        }
        platter.Children.Add(ringsLayer);

        // Only the subtle diagonal sheen bar needs per-frame rotation (33.3 RPM = 1.8s/turn).
        var sheen = new Rectangle
        {
            Width = 700,
            Height = 52,
            Opacity = 0.22,
            RadiusX = 26,
            RadiusY = 26,
            CacheMode = SoftCache(0.5),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(0)
        };
        sheen.SetResourceReference(Shape.FillProperty, "WaveBrush1");
        platter.Children.Add(sheen);

        canvas.Children.Add(platter);

        var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.8));
        Storyboard.SetTarget(spin, sheen);
        Storyboard.SetTargetProperty(spin, new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));
        sb.Children.Add(spin);

        return new BuiltScene(host, sb);
    }
}
