using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using OhMatrix.Core.Theming;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Chat.Messages;
using Xunit;

namespace OhMatrix.Tests.Ui;

public class PinnedBubbleTests {
    [AvaloniaFact]
    public void A_pinned_message_has_a_pin_before_its_time()
    {
        var colors = Themes.Get("light")!.Colors;
        var bubble = new Bubble(colors, "Hello", "12:00", false) {
            MaxWidth = 360
        };
        var window = new Window {
            Width = 460,
            Height = 300,
            Content = bubble
        };
        ThemeScope.SetColors(window, colors);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(bubble.PinMark);

        bubble.UpdatePresentation(colors, "12:00", false, pinned: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("pin", bubble.PinMark!.Glyph);

        bubble.UpdatePresentation(colors, "12:00", false);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(bubble.PinMark);
    }
}
