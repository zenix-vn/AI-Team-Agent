using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AiTeam.Office;

public static class Effects
{
    // Màu nét viền hoạt hình và bảng màu dùng chung (đóng băng để tái sử dụng)
    static readonly SolidColorBrush Outline = FreezeBrush("#3B2A4A");
    static readonly SolidColorBrush White = FreezeBrush("#FFFFFF");
    static readonly SolidColorBrush FoldFill = FreezeBrush("#ECE7F3");
    static readonly SolidColorBrush Green = FreezeBrush("#22C55E");
    static readonly SolidColorBrush Red = FreezeBrush("#EF4444");
    static readonly SolidColorBrush CoffeeFill = FreezeBrush("#D97706");
    static readonly SolidColorBrush SteamBrush = FreezeBrush("#8B7B99");
    static readonly SolidColorBrush MergeBlue = FreezeBrush("#3B82F6");
    static readonly SolidColorBrush MergePurple = FreezeBrush("#8B5CF6");

    static readonly SolidColorBrush[] Palette =
    [
        FreezeBrush("#FF5C8A"),
        FreezeBrush("#FFD166"),
        FreezeBrush("#06D6A0"),
        FreezeBrush("#38BDF8"),
        FreezeBrush("#A78BFA"),
        FreezeBrush("#FB923C"),
    ];

    static readonly IEasingFunction EaseOut = Freeze(new QuadraticEase { EasingMode = EasingMode.EaseOut });
    static readonly IEasingFunction EaseIn = Freeze(new QuadraticEase { EasingMode = EasingMode.EaseIn });
    static readonly IEasingFunction Sine = Freeze(new SineEase { EasingMode = EasingMode.EaseInOut });
    static readonly IEasingFunction PopEase = Freeze(new BackEase { Amplitude = 0.55, EasingMode = EasingMode.EaseOut });

    static readonly Geometry PageGeo = ParseGeo("M 2,4 Q 2,2 4,2 L 30,2 L 42,14 L 42,50 Q 42,52 40,52 L 4,52 Q 2,52 2,50 Z");
    static readonly Geometry FoldGeo = ParseGeo("M 30,2 L 30,12 Q 30,14 32,14 L 42,14 Z");
    static readonly Geometry ThinkHookGeo = ParseGeo("M 16.5,17 C 16.5,12.5 27.5,12.5 27.5,17.5 C 27.5,21 22,21.5 22,25");
    static readonly Geometry TickGeo = ParseGeo("M 13.5,22.5 L 19.5,28.5 L 31,15.5");
    static readonly Geometry AlertBarGeo = ParseGeo("M 22,12.5 L 22,24.5");
    static readonly Geometry MugGeo = ParseGeo("M 13.5,20.5 L 27.5,20.5 L 26,31.5 C 25.7,33 24.5,33.5 23,33.5 L 18,33.5 C 16.5,33.5 15.3,33 15,31.5 Z");
    static readonly Geometry MugHandleGeo = ParseGeo("M 27.5,22.5 C 32,22.5 32,29.5 26.8,29.5");
    static readonly Geometry Steam1Geo = ParseGeo("M 18,18 C 16.5,15.5 19.5,13.5 18,11");
    static readonly Geometry Steam2Geo = ParseGeo("M 23,18 C 21.5,15.5 24.5,13.5 23,11");
    static readonly Geometry MergeArc1Geo = ParseGeo("M 15.5,16.5 A 9,9 0 0 1 29.5,18.5 M 26.5,18.5 L 30,19 L 29.5,15.5");
    static readonly Geometry MergeArc2Geo = ParseGeo("M 28.5,27.5 A 9,9 0 0 1 14.5,25.5 M 17.5,25.5 L 14,25 L 14.5,28.5");

    public static bool Calm => !SystemParameters.ClientAreaAnimation;

    public static void Confetti(Canvas layer, Point at, int pieces = 30)
    {
        if (Calm || pieces <= 0) return;

        var host = MakeCanvas(0, 0);
        Canvas.SetLeft(host, at.X);
        Canvas.SetTop(host, at.Y);
        layer.Children.Add(host);

        var rng = Random.Shared;
        for (int i = 0; i < pieces; i++)
        {
            var fill = Palette[rng.Next(Palette.Length)];
            Shape piece = (i & 1) == 0
                ? new Rectangle { Width = 9, Height = 6, RadiusX = 1.5, RadiusY = 1.5, Fill = fill, Stroke = Outline, StrokeThickness = 1.3, IsHitTestVisible = false }
                : new Ellipse { Width = 7, Height = 7, Fill = fill, Stroke = Outline, StrokeThickness = 1.3, IsHitTestVisible = false };

            Canvas.SetLeft(piece, -piece.Width / 2);
            Canvas.SetTop(piece, -piece.Height / 2);
            piece.RenderTransformOrigin = new Point(0.5, 0.5);

            var rot = new RotateTransform(rng.Next(360));
            var tr = new TranslateTransform();
            piece.RenderTransform = new TransformGroup { Children = [rot, tr] };
            host.Children.Add(piece);

            double dx = (rng.NextDouble() * 2 - 1) * 95;
            double peakY = -(55 + rng.NextDouble() * 75);
            double endY = 45 + rng.NextDouble() * 90;
            double peakS = 0.28 + rng.NextDouble() * 0.16;
            double endS = 1.35 + rng.NextDouble() * 0.45;
            double spin = (rng.Next(2) == 0 ? 1 : -1) * (220 + rng.NextDouble() * 320);

            tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dx, TimeSpan.FromSeconds(endS)) { EasingFunction = EaseOut });

            var yAnim = new DoubleAnimationUsingKeyFrames();
            yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(peakY, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(peakS)), EaseOut));
            yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(endY, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(endS)), EaseIn));
            tr.BeginAnimation(TranslateTransform.YProperty, yAnim);

            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(rot.Angle, rot.Angle + spin, TimeSpan.FromSeconds(endS)));

            var fade = new DoubleAnimationUsingKeyFrames();
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(endS * 0.62))));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(endS))));
            piece.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        // Tự gỡ khỏi layer sau ~1.8s
        var life = new DoubleAnimationUsingKeyFrames();
        life.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1760))));
        life.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1800))));
        life.Completed += (_, _) => layer.Children.Remove(host);
        host.BeginAnimation(UIElement.OpacityProperty, life);
    }

    public static void Paper(Canvas layer, Point from, Point to, Color color, Action? landed = null)
    {
        if (Calm)
        {
            landed?.Invoke();
            return;
        }

        var lineBrush = FreezeBrush(color);
        var doc = MakeCanvas(44, 54);
        doc.RenderTransformOrigin = new Point(0.5, 0.5);

        doc.Children.Add(MakePath(PageGeo, White, Outline, 2.8));
        doc.Children.Add(MakePath(FoldGeo, FoldFill, Outline, 2.4));

        // Ba dòng chữ màu trên tờ giấy
        double[] widths = [24, 24, 16];
        for (int i = 0; i < widths.Length; i++)
        {
            var bar = new Rectangle
            {
                Width = widths[i],
                Height = 3.6,
                RadiusX = 1.8,
                RadiusY = 1.8,
                Fill = lineBrush,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(bar, 10);
            Canvas.SetTop(bar, 21 + i * 9);
            doc.Children.Add(bar);
        }

        var scale = new ScaleTransform(1, 1);
        var rot = new RotateTransform();
        var tr = new TranslateTransform();
        doc.RenderTransform = new TransformGroup { Children = [scale, rot, tr] };

        Canvas.SetLeft(doc, from.X - 22);
        Canvas.SetTop(doc, from.Y - 27);
        layer.Children.Add(doc);

        double dx = to.X - from.X;
        double dy = to.Y - from.Y;
        double arcH = Math.Clamp(Math.Sqrt(dx * dx + dy * dy) * 0.35, 65, 180);
        var arc = new PathGeometry([
            new PathFigure(new Point(0, 0), [new QuadraticBezierSegment(new Point(dx / 2, Math.Min(0, dy) - arcH), new Point(dx, dy), true)], false),
        ]);
        arc.Freeze();

        var flyTime = TimeSpan.FromMilliseconds(1100);
        tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimationUsingPath
        {
            PathGeometry = arc,
            Duration = flyTime,
            Source = PathAnimationSource.X,
            AccelerationRatio = 0.35,
            DecelerationRatio = 0.35,
        });
        tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimationUsingPath
        {
            PathGeometry = arc,
            Duration = flyTime,
            Source = PathAnimationSource.Y,
            AccelerationRatio = 0.35,
            DecelerationRatio = 0.35,
        });

        double dir = dx >= 0 ? 1 : -1;
        var tilt = new DoubleAnimationUsingKeyFrames();
        tilt.KeyFrames.Add(new EasingDoubleKeyFrame(-10 * dir, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), EaseOut));
        tilt.KeyFrames.Add(new EasingDoubleKeyFrame(9 * dir, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(850)), Sine));
        tilt.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(flyTime), EaseOut));
        rot.BeginAnimation(RotateTransform.AngleProperty, tilt);

        // Nảy nhẹ rồi biến mất khi đáp
        var pop = new DoubleAnimationUsingKeyFrames();
        pop.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(flyTime)));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.22, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1200)), EaseOut));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(0.85, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300)), EaseIn));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1160))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300))));
        fade.Completed += (_, _) =>
        {
            layer.Children.Remove(doc);
            landed?.Invoke();
        };
        doc.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public static void Pop(FrameworkElement e)
    {
        e.RenderTransformOrigin = new Point(0.5, 1);
        var scale = EnsureScaleTransform(e);

        if (Calm)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            e.BeginAnimation(UIElement.OpacityProperty, null);
            e.Opacity = 1;
            return;
        }

        var anim = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(350)) { EasingFunction = PopEase };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
    }

    public static FrameworkElement Emote(string kind)
    {
        var root = MakeCanvas(44, 44);
        string key = kind?.Trim().ToLowerInvariant() ?? "";
        if (key is not ("typing" or "think" or "done" or "alert" or "coffee" or "merge"))
            return root;

        root.Children.Add(new Ellipse
        {
            Width = 44,
            Height = 44,
            Fill = White,
            Stroke = Outline,
            StrokeThickness = 3,
            IsHitTestVisible = false,
        });

        var starts = new List<Action>();
        var stops = new List<Action>();

        switch (key)
        {
            case "typing":
                for (int i = 0; i < 3; i++)
                {
                    var dot = new Ellipse { Width = 5.5, Height = 5.5, Fill = Outline, IsHitTestVisible = false };
                    Canvas.SetLeft(dot, 11.5 + i * 7.75);
                    Canvas.SetTop(dot, 20);
                    var tr = new TranslateTransform();
                    dot.RenderTransform = tr;
                    root.Children.Add(dot);

                    int delayMs = i * 150;
                    starts.Add(() =>
                    {
                        var bounce = new DoubleAnimationUsingKeyFrames
                        {
                            BeginTime = TimeSpan.FromMilliseconds(delayMs),
                            RepeatBehavior = RepeatBehavior.Forever,
                        };
                        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(-5.5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220)), EaseOut));
                        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(460)), EaseIn));
                        bounce.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(900))));
                        tr.BeginAnimation(TranslateTransform.YProperty, bounce);
                    });
                    stops.Add(() => tr.BeginAnimation(TranslateTransform.YProperty, null));
                }
                break;

            case "think":
            {
                var g = MakeCanvas(44, 44);
                g.RenderTransformOrigin = new Point(0.5, 0.5);
                var rot = new RotateTransform();
                g.RenderTransform = rot;
                g.Children.Add(MakePath(ThinkHookGeo, null, Outline, 3.2));
                var dot = new Ellipse { Width = 4, Height = 4, Fill = Outline, IsHitTestVisible = false };
                Canvas.SetLeft(dot, 20);
                Canvas.SetTop(dot, 28.5);
                g.Children.Add(dot);
                root.Children.Add(g);

                starts.Add(() => rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-10, 10, TimeSpan.FromMilliseconds(700))
                {
                    AutoReverse = true,
                    EasingFunction = Sine,
                    RepeatBehavior = RepeatBehavior.Forever,
                }));
                stops.Add(() => rot.BeginAnimation(RotateTransform.AngleProperty, null));
                break;
            }

            case "done":
            {
                var g = MakeCanvas(44, 44);
                g.RenderTransformOrigin = new Point(0.5, 0.5);
                var sc = new ScaleTransform(1, 1);
                g.RenderTransform = sc;
                g.Children.Add(MakePath(TickGeo, null, Green, 4.2));
                root.Children.Add(g);

                starts.Add(() =>
                {
                    var pulse = new DoubleAnimation(0.9, 1.14, TimeSpan.FromMilliseconds(650))
                    {
                        AutoReverse = true,
                        EasingFunction = Sine,
                        RepeatBehavior = RepeatBehavior.Forever,
                    };
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
                });
                stops.Add(() =>
                {
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                });
                break;
            }

            case "alert":
            {
                var g = MakeCanvas(44, 44);
                g.RenderTransformOrigin = new Point(0.5, 0.5);
                var rot = new RotateTransform();
                g.RenderTransform = rot;
                g.Children.Add(MakePath(AlertBarGeo, null, Red, 4.2));
                var dot = new Ellipse { Width = 4.5, Height = 4.5, Fill = Red, IsHitTestVisible = false };
                Canvas.SetLeft(dot, 19.75);
                Canvas.SetTop(dot, 28.2);
                g.Children.Add(dot);
                root.Children.Add(g);

                starts.Add(() =>
                {
                    var shake = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                    shake.KeyFrames.Add(new LinearDoubleKeyFrame(-11, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70))));
                    shake.KeyFrames.Add(new LinearDoubleKeyFrame(11, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150))));
                    shake.KeyFrames.Add(new LinearDoubleKeyFrame(-8, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230))));
                    shake.KeyFrames.Add(new LinearDoubleKeyFrame(8, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310))));
                    shake.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(390))));
                    shake.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100))));
                    rot.BeginAnimation(RotateTransform.AngleProperty, shake);
                });
                stops.Add(() => rot.BeginAnimation(RotateTransform.AngleProperty, null));
                break;
            }

            case "coffee":
            {
                root.Children.Add(MakePath(MugHandleGeo, null, Outline, 2.2));
                root.Children.Add(MakePath(MugGeo, CoffeeFill, Outline, 2.2));

                Geometry[] steams = [Steam1Geo, Steam2Geo];
                for (int i = 0; i < steams.Length; i++)
                {
                    var wisp = MakePath(steams[i], null, SteamBrush, 1.8);
                    var tr = new TranslateTransform();
                    wisp.RenderTransform = tr;
                    root.Children.Add(wisp);

                    int delayMs = i * 600;
                    starts.Add(() =>
                    {
                        var begin = TimeSpan.FromMilliseconds(delayMs);
                        tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(2, -5.5, TimeSpan.FromMilliseconds(1200))
                        {
                            BeginTime = begin,
                            RepeatBehavior = RepeatBehavior.Forever,
                        });
                        var op = new DoubleAnimationUsingKeyFrames { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever };
                        op.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                        op.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(350))));
                        op.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1200))));
                        wisp.BeginAnimation(UIElement.OpacityProperty, op);
                    });
                    stops.Add(() =>
                    {
                        tr.BeginAnimation(TranslateTransform.YProperty, null);
                        wisp.BeginAnimation(UIElement.OpacityProperty, null);
                    });
                }
                break;
            }

            case "merge":
            {
                var g = MakeCanvas(44, 44);
                g.RenderTransformOrigin = new Point(0.5, 0.5);
                var rot = new RotateTransform();
                g.RenderTransform = rot;
                g.Children.Add(MakePath(MergeArc1Geo, null, MergeBlue, 2.6));
                g.Children.Add(MakePath(MergeArc2Geo, null, MergePurple, 2.6));
                root.Children.Add(g);

                starts.Add(() => rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(2200))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                }));
                stops.Add(() => rot.BeginAnimation(RotateTransform.AngleProperty, null));
                break;
            }
        }

        // Bắt đầu lặp khi gắn vào cây giao diện và dừng hẳn khi gỡ để tránh rò rỉ bộ nhớ
        root.Loaded += (_, _) =>
        {
            if (Calm) return;
            foreach (var start in starts) start();
        };
        root.Unloaded += (_, _) =>
        {
            foreach (var stop in stops) stop();
        };

        return root;
    }

    static ScaleTransform EnsureScaleTransform(FrameworkElement e)
    {
        switch (e.RenderTransform)
        {
            case ScaleTransform st:
                if (st.IsFrozen)
                {
                    st = st.Clone();
                    e.RenderTransform = st;
                }
                return st;

            case TransformGroup tg:
                if (tg.IsFrozen)
                {
                    tg = tg.Clone();
                    e.RenderTransform = tg;
                }
                for (int i = 0; i < tg.Children.Count; i++)
                {
                    if (tg.Children[i] is ScaleTransform existing)
                    {
                        if (existing.IsFrozen)
                        {
                            existing = existing.Clone();
                            tg.Children[i] = existing;
                        }
                        return existing;
                    }
                }
                var added = new ScaleTransform(1, 1);
                tg.Children.Add(added);
                return added;

            case Transform other when other != Transform.Identity:
                var scale = new ScaleTransform(1, 1);
                e.RenderTransform = new TransformGroup { Children = [other, scale] };
                return scale;

            default:
                var fresh = new ScaleTransform(1, 1);
                e.RenderTransform = fresh;
                return fresh;
        }
    }

    static Canvas MakeCanvas(double w, double h) => new()
    {
        Width = w,
        Height = h,
        IsHitTestVisible = false,
    };

    static Path MakePath(Geometry data, Brush? fill, Brush stroke, double thickness) => new()
    {
        Data = data,
        Fill = fill,
        Stroke = stroke,
        StrokeThickness = thickness,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        IsHitTestVisible = false,
    };

    static SolidColorBrush FreezeBrush(string hex) => FreezeBrush((Color)ColorConverter.ConvertFromString(hex));

    static SolidColorBrush FreezeBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    static Geometry ParseGeo(string data)
    {
        var g = Geometry.Parse(data);
        if (g.CanFreeze) g.Freeze();
        return g;
    }

    static T Freeze<T>(T value) where T : Freezable
    {
        if (value.CanFreeze) value.Freeze();
        return value;
    }
}
