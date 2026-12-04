using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace STLoader.Controls;

/// <summary>
/// Builds transform and opacity animated background scenes for all Appearance presets.
/// Colors bind via DynamicResource tokens so Dark and Light themes update live.
/// </summary>
internal static class BackgroundSceneBuilder
{
    public sealed record BuiltScene(FrameworkElement Root, Storyboard? Storyboard);

    public static BuiltScene Build(string themeKey, bool isPreview, int targetFps = 90)
    {
        var clampedFps = Math.Clamp(targetFps, 30, 90);
        var built = themeKey switch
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

        if (built.Storyboard is not null)
            Timeline.SetDesiredFrameRate(built.Storyboard, clampedFps);

        return built;
    }

    private static Storyboard NewStoryboard(bool autoReverse = false)
    {
        var sb = new Storyboard
        {
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = autoReverse
        };
        Timeline.SetDesiredFrameRate(sb, 90);
        return sb;
    }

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
        var sb = NewStoryboard(autoReverse: true);

        var p1 = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M -140,420 C 180,295 440,510 740,365 C 940,265 1120,350 1340,260 L 1340,470 C 1100,410 920,485 710,430 C 420,550 180,380 -140,490 Z"),
            RenderTransform = new TranslateTransform()
        };
        p1.SetResourceReference(Shape.FillProperty, "WaveBrush1");

        var p2 = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M -140,520 C 232,390 487,600 765,420 C 960,290 1117,400 1340,320 L 1340,720 L -140,720 Z")
        };
        p2.SetResourceReference(Shape.FillProperty, "WaveBrush2");

        var p3 = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M -140,255 C 210,382 465,120 735,292 C 967,435 1117,195 1340,255 L 1340,370 C 1087,325 922,490 682,347 C 427,205 195,430 -140,325 Z")
        };
        p3.SetResourceReference(Shape.FillProperty, "WaveBrush3");

        canvas.Children.Add(p3);
        canvas.Children.Add(p2);
        canvas.Children.Add(p1);

        // Animate the bounded wave ribbon over static layers for smooth high-FPS compositing.
        AddTranslateAnimation(sb, p1, -32, 32, -8, 10, 6.0, 5.2);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildMeshScene()
    {
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true);

        var e1 = new Ellipse
        {
            Width = 440,
            Height = 290,
            Opacity = 0.72,
            RenderTransform = new TranslateTransform()
        };
        Canvas.SetLeft(e1, 40);
        Canvas.SetTop(e1, 30);
        e1.SetResourceReference(Shape.FillProperty, "WaveBrush1");

        var e2 = new Ellipse
        {
            Width = 440,
            Height = 290,
            Opacity = 0.66,
            RenderTransform = new TranslateTransform()
        };
        Canvas.SetLeft(e2, 680);
        Canvas.SetTop(e2, 310);
        e2.SetResourceReference(Shape.FillProperty, "WaveBrush2");

        var e3 = new Ellipse
        {
            Width = 480,
            Height = 300,
            Opacity = 0.42
        };
        Canvas.SetLeft(e3, 350);
        Canvas.SetTop(e3, 180);
        e3.SetResourceReference(Shape.FillProperty, "WaveBrush3");

        canvas.Children.Add(e3);
        canvas.Children.Add(e1);
        canvas.Children.Add(e2);

        AddTranslateAnimation(sb, e1, -30, 48, -16, 26, 8.0, 8.0);
        AddTranslateAnimation(sb, e2, 35, -45, 16, -24, 8.0, 8.0);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildStarfieldScene()
    {
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: false);
        var rng = new Random(4049);

        void AddDepthDots(int count, double size, double minAlpha, double maxAlpha, double durationSec, string brushKey)
        {
            for (var i = 0; i < count; i++)
            {
                var y = 20 + rng.NextDouble() * 635.0;
                var op = minAlpha + rng.NextDouble() * (maxAlpha - minAlpha);
                var star = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Opacity = op,
                    RenderTransform = new TranslateTransform()
                };
                star.SetResourceReference(Shape.FillProperty, brushKey);
                Canvas.SetTop(star, y);
                canvas.Children.Add(star);

                var ax = new DoubleAnimation(1220, -20, TimeSpan.FromSeconds(durationSec))
                {
                    BeginTime = TimeSpan.FromSeconds(rng.NextDouble() * durationSec),
                    RepeatBehavior = RepeatBehavior.Forever
                };
                Storyboard.SetTarget(ax, star);
                Storyboard.SetTargetProperty(ax, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
                sb.Children.Add(ax);
            }
        }

        AddDepthDots(10, 2.2, 0.18, 0.34, 14.0, "TextMuted");
        AddDepthDots(8, 3.0, 0.26, 0.46, 9.5, "TextSecondary");
        AddDepthDots(6, 4.0, 0.34, 0.62, 6.0, "AccentBrush");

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
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true);

        var bandStatic = new Rectangle
        {
            Width = 960,
            Height = 190,
            RadiusX = 95,
            RadiusY = 95,
            Opacity = 0.42
        };
        Canvas.SetLeft(bandStatic, 200);
        Canvas.SetTop(bandStatic, 340);
        bandStatic.SetResourceReference(Shape.FillProperty, "WaveBrush2");

        var band1 = new Rectangle
        {
            Width = 680,
            Height = 155,
            RadiusX = 78,
            RadiusY = 78,
            Opacity = 0.62,
            RenderTransform = new TranslateTransform()
        };
        Canvas.SetLeft(band1, 140);
        Canvas.SetTop(band1, 110);
        band1.SetResourceReference(Shape.FillProperty, "WaveBrush1");

        canvas.Children.Add(bandStatic);
        canvas.Children.Add(band1);

        AddTranslateAnimation(sb, band1, -45, 55, -22, 26, 6.0, 5.2);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildTopographicScene()
    {
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true);

        var contourGroup = new Grid
        {
            Width = 680,
            Height = 460,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        Canvas.SetLeft(contourGroup, 260);
        Canvas.SetTop(contourGroup, 107.5);

        double[] radii = [120, 210, 310, 420];
        for (var i = 0; i < radii.Length; i++)
        {
            var r = radii[i];
            var ring = new Ellipse
            {
                Width = r * 1.45,
                Height = r,
                StrokeThickness = 1.4,
                Opacity = 0.34 - (i * 0.04),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            ring.SetResourceReference(Shape.StrokeProperty, i % 2 == 0 ? "AccentBrush" : "NeonGreenBrush");
            contourGroup.Children.Add(ring);
        }

        canvas.Children.Add(contourGroup);
        AddScaleAnimation(sb, contourGroup, 0.94, 1.12, 5.5);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildFilmGrainScene()
    {
        var host = new Grid { IsHitTestVisible = false };
        var sb = NewStoryboard(autoReverse: true);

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

        host.Children.Add(new Border { Background = grainTile, Opacity = 0.72 });

        // Animate vignette breathing on a perimeter-only band so center pixels remain untouched.
        var topBar = new Border { VerticalAlignment = VerticalAlignment.Top, Height = 96, Opacity = 0.45 };
        topBar.SetResourceReference(Border.BackgroundProperty, "WaveBrush4");
        var bottomBar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = 110, Opacity = 0.45 };
        bottomBar.SetResourceReference(Border.BackgroundProperty, "WaveBrush4");
        host.Children.Add(topBar);
        host.Children.Add(bottomBar);

        AddOpacityAnimation(sb, topBar, 0.16, 0.55, 6.0);
        AddOpacityAnimation(sb, bottomBar, 0.16, 0.55, 6.0);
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
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: true);

        var bloomPrimary = new Ellipse
        {
            Width = 380,
            Height = 380,
            Opacity = 0.72,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        bloomPrimary.SetResourceReference(Shape.FillProperty, "InkBloomBrush");
        Canvas.SetLeft(bloomPrimary, 360);
        Canvas.SetTop(bloomPrimary, 110);

        var bloomAccent = new Ellipse
        {
            Width = 280,
            Height = 280,
            Opacity = 0.54,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        bloomAccent.SetResourceReference(Shape.FillProperty, "InkBloomBrush");
        Canvas.SetLeft(bloomAccent, 680);
        Canvas.SetTop(bloomAccent, 290);

        canvas.Children.Add(bloomPrimary);
        canvas.Children.Add(bloomAccent);

        AddScaleAnimation(sb, bloomPrimary, 0.82, 1.24, 5.0);
        AddScaleAnimation(sb, bloomAccent, 1.16, 0.82, 5.0);

        return new BuiltScene(host, sb);
    }

    private static BuiltScene BuildVinylGrooveScene()
    {
        var host = CreateCanvasHost(out var canvas);
        var sb = NewStoryboard(autoReverse: false);

        var platter = new Grid
        {
            Width = 540,
            Height = 540
        };
        Canvas.SetLeft(platter, 720);
        Canvas.SetTop(platter, 180);

        for (var r = 130; r <= 520; r += 32)
        {
            var ring = new Ellipse
            {
                Width = r,
                Height = r,
                StrokeThickness = r % 64 == 0 ? 1.2 : 0.8,
                Opacity = 0.24
            };
            ring.SetResourceReference(Shape.StrokeProperty, r % 128 == 0 ? "AccentBrush" : "BorderDefault");
            platter.Children.Add(ring);
        }

        var sheen = new Rectangle
        {
            Width = 510,
            Height = 36,
            Opacity = 0.24,
            RadiusX = 18,
            RadiusY = 18,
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
