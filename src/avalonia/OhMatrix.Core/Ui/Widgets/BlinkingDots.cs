using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace OhMatrix.Core.Ui.Widgets;

/// <summary>
/// Three dots in a row that light up one after another: something is on its way (<c>BlinkingDots</c> of the React Native app). Like the ring
/// and the pulse of the skeletons, it is a loop that says that something is going on, so it goes on when motion is off.
/// </summary>
public sealed class BlinkingDots : StackPanel {
    private const double Dim = 0.25;
    private static readonly TimeSpan Cycle = TimeSpan.FromMilliseconds(1200);

    private readonly List<Border> dots = [];
    private CancellationTokenSource? running;

    public BlinkingDots(IBrush color)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 5;
        Height = 21;
        for (var i = 0; i < 3; i++) {
            var dot = new Border {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = color,
                Opacity = Dim,
                VerticalAlignment = VerticalAlignment.Center,
            };
            dots.Add(dot);
            Children.Add(dot);
        }
    }

    /// <summary>The dots, left to right.</summary>
    public IReadOnlyList<Border> Dots => dots;

    protected override void OnAttachedToVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        running = new CancellationTokenSource();
        for (var i = 0; i < dots.Count; i++)
            _ = Blink(dots[i], i, running.Token);
    }

    protected override void OnDetachedFromVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        running?.Cancel();
        running?.Dispose();
        running = null;
    }

    // Each dot is bright for a third of the cycle, a sixth of it later than the one before.
    private static Task Blink(Border dot, int index, CancellationToken stop)
    {
        var start = index / 6.0;
        var animation = new Animation {
            Duration = Cycle,
            IterationCount = IterationCount.Infinite,
        };
        animation.Children.Add(Frame(0, Dim));
        if (start > 0)
            animation.Children.Add(Frame(start, Dim));
        animation.Children.Add(Frame(start + 0.17, 1));
        animation.Children.Add(Frame(start + 0.34, Dim));
        animation.Children.Add(Frame(1, Dim));
        return animation.RunAsync(dot, stop);
    }

    private static KeyFrame Frame(double cue, double opacity)
    {
        return new KeyFrame {
            Cue = new Cue(cue),
            Setters = {
                new Setter(OpacityProperty, opacity)
            },
        };
    }
}
