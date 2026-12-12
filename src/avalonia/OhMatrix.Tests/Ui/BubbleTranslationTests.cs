using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OhMatrix.Core.Theming;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Chat.Messages;
using Xunit;

namespace OhMatrix.Tests.Ui;

public class BubbleTranslationTests {
    private static Bubble Show()
    {
        var bubble = new Bubble(Themes.Get("light")!.Colors, "Hello",
            "12:00", false) {
            MaxWidth = 360
        };
        var window = new Window {
            Width = 460,
            Height = 640,
            Content = new StackPanel {
                Margin = new Thickness(16),
                Children = {
                    bubble
                }
            },
        };
        ThemeScope.SetColors(window, Themes.Get("light")!.Colors);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return bubble;
    }

    [AvaloniaFact]
    public void The_translation_comes_under_the_text_with_the_time_at_its_end()
    {
        var bubble = Show();
        var texts = bubble.GetVisualDescendants()
            .OfType<SelectableTextBlock>().ToList();
        Assert.Single(texts);
        var before = texts[0].Inlines!.Count;

        bubble.SetTranslation("Translation", "你好");
        Dispatcher.UIThread.RunJobs();
        texts = [
            .. bubble.GetVisualDescendants().OfType<SelectableTextBlock>()
        ];
        Assert.Equal(2, texts.Count);
        // The room for the time left the original and went to the translation.
        Assert.Equal(before - 1, texts[0].Inlines!.Count);
        Assert.Equal("你好",
            texts[1].Inlines!.OfType<Avalonia.Controls.Documents.Run>().First()
                .Text);
        Assert.Contains(bubble.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == "Translation");

        bubble.SetTranslation(null, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(bubble.GetVisualDescendants()
            .OfType<SelectableTextBlock>());
        Assert.Equal(before, texts[0].Inlines.Count);
    }

    [AvaloniaFact]
    public void While_it_is_fetched_the_label_shows_with_blinking_dots()
    {
        var bubble = Show();
        bubble.SetTranslation("Translation", null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(bubble.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == "Translation");
        Assert.Equal(3, bubble.Loading!.Dots.Count);
        Assert.Single(bubble.GetVisualDescendants()
            .OfType<SelectableTextBlock>());
    }
}
