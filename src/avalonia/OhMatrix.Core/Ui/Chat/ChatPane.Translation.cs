using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OhMatrix.Core.I18n;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Overlays;
using OhMatrix.Core.Ui.Widgets;

namespace OhMatrix.Core.Ui.Chat;

/// <summary>Translating a message (<c>MessageRow</c> of the React Native app): by hand from the menu of the message, or by itself for what is on the screen.</summary>
public sealed partial class ChatPane {
    // What is known of the translation of one message. It outlives the row (a row is made again when it comes back into view), and is
    // dropped when the text of the message changes.
    private sealed class Translated {
        public required string Body;
        public required string Target;
        public bool Auto;
        public bool Loading;

        public string? Text;

        // A failure keeps its reason in Text while the page is shown, but it is not a translation: it is never asked for again once the
        // attempts of this page are used up, and it is forgotten when the page is loaded again.
        public bool Failed;
        public int Attempts;
    }

    /// <summary>The attempts one message gets on a page before a failure is left alone until the page is loaded again.</summary>
    private const int TranslationAttempts = 2;

    private readonly Dictionary<string, Translated> translations = [];

    private readonly Dialog languageDialog = new();

    /// <summary>The dialog that asks for the language to translate into.</summary>
    public Dialog LanguageDialog => languageDialog;

    /// <summary>The settings that decide automatic translation, as one value: when it changes the rows on the screen look again.</summary>
    private static string TranslationKey(Preferences prefs)
    {
        var on = prefs.TranslationAutoTranslate;
        return
            $"{on}|{prefs.TranslationProviderId}|{prefs.TranslationTargetLanguage}";
    }

    private static bool Translatable(TimelineItem item)
    {
        return item.Kind == TimelineKind.Message && item.Image == null &&
               item.File == null && item.Body.Length > 0 && !item.Sending &&
               !item.Failed && item.Body != TimelineItem.Undecryptable;
    }

    // Puts what is known of the translation of the message into its bubble, if it has one on the screen.
    private void ShowTranslation(MessageEntry entry)
    {
        var bubble = entry.View?.Bubble;
        if (bubble == null)
            return;
        if (!translations.TryGetValue(entry.Item.Id, out var state) ||
            state.Body != entry.Item.Body) {
            if (bubble.HasTranslation)
                bubble.SetTranslation(null, null);
            return;
        }

        var label = controller.T("translation.label");
        // While it is fetched the old translation gives way to the dots.
        if (state.Loading)
            bubble.SetTranslation(label, null);
        else if (state.Text != null)
            bubble.SetTranslation(label, state.Text);
        else
            bubble.SetTranslation(null, null);
    }

    // Translates what is on the screen when automatic translation is on, once for each text and language.
    private void AutoTranslate(MessageEntry entry)
    {
        var prefs = controller.Store.Value.Prefs;
        var target = prefs.TranslationTargetLanguage;
        var item = entry.Item;
        if (!prefs.TranslationAutoTranslate || target == null ||
            !controller.CanTranslate || !Translatable(item))
            return;
        if (AlreadyThere(entry, target))
            return;
        if (translations.TryGetValue(item.Id, out var known) &&
            known.Body == item.Body && (!known.Auto || known.Target == target))
            return;
        _ = Translate(entry, target, true);
    }

    // A message already written in the target language: nothing is asked for, no wait is shown, and a translation it had is gone.
    // It is asked of the message every time a translation is, and never kept.
    private bool AlreadyThere(MessageEntry entry, string target)
    {
        if (!MessageLanguage.IsIn(entry.Item.Body, target))
            return false;
        if (translations.Remove(entry.Item.Id))
            ShowTranslation(entry);
        return true;
    }

    // The menu entry: always asks the provider; a language not chosen yet is asked for first.
    private void TranslateByHand(TopLevel window, TimelineItem item)
    {
        if (controller.Store.Value.Prefs.TranslationTargetLanguage != null)
            _ = TranslateMessage(item);
        else
            AskTargetLanguage(window, item);
    }

    /// <summary>Translates a message into the chosen language, as the entry of its menu does; it is done when the text is in the bubble.</summary>
    public Task TranslateMessage(TimelineItem item)
    {
        var target = controller.Store.Value.Prefs.TranslationTargetLanguage;
        return target == null
            ? Task.CompletedTask
            : Translate(EntryOf(item), target, false);
    }

    private MessageEntry EntryOf(TimelineItem item)
    {
        return messagesById.TryGetValue(item.Id, out var entry)
            ? entry
            : new MessageEntry(item);
    }

    private async Task Translate(MessageEntry entry, string target, bool auto)
    {
        var item = entry.Item;
        if (AlreadyThere(entry, target)) {
            if (!auto)
                controller.ShowNotice(controller.T("translation.same"));
            return;
        }

        var known = translations.GetValueOrDefault(item.Id);
        var same = known != null && known.Body == item.Body;
        // A failure is shown while the page is loaded, but it is not a translation: the next attempt does not show it.
        var kept = same && !known!.Failed;
        var state = new Translated {
            Body = item.Body,
            Target = target,
            Auto = auto,
            Loading = true,
            Text = kept ? known!.Text : null,
            Attempts = same ? known!.Attempts + 1 : 1,
        };
        translations[item.Id] = state;
        ShowTranslation(entry);
        try {
            var result = await controller.Translate(item.Body, target, auto);
            state.Text = result;
            if (result == null && !auto)
                controller.ShowNotice(controller.T("translation.same"));
        } catch (TranslationException e) {
            // By itself it puts the reason where the translation would be; asked for, it is a notice. Either way it is not kept as a
            // translation, and it is not written to the cache.
            if (auto) {
                state.Text = e.Message;
                state.Failed = true;
            } else {
                controller.ShowNotice(e.Message, NoticeKind.Error);
            }
        } finally {
            state.Loading = false;
            ShowTranslation(entry);
        }

        // One more attempt by itself; after that the failure is left alone until the page is loaded again. The page may have changed
        // while the request was out: the message is then tried with the entry the page has now, or forgotten when it is not there.
        if (!state.Failed || translations.GetValueOrDefault(item.Id) != state ||
            state.Attempts >= TranslationAttempts)
            return;
        var current = messagesById.GetValueOrDefault(item.Id);
        if (current == null || current.Item.Body != item.Body)
            translations.Remove(item.Id);
        else
            _ = Translate(current, target, true);
    }

    // Drops the failures of the page that is left: the messages are tried again at once when the page is loaded again.
    private void ForgetFailures()
    {
        List<string>? gone = null;
        foreach (var (id, state) in translations) {
            if (!state.Failed)
                continue;
            gone ??= [];
            gone.Add(id);
        }

        if (gone == null)
            return;
        foreach (var id in gone)
            translations.Remove(id);
    }

    // Asks for the language to translate into: every language by its own name; the one chosen is kept and the message is translated at once.
    private void AskTargetLanguage(TopLevel window, TimelineItem item)
    {
        var c = ThemeScope.GetColors(this);
        var list = new StackPanel();
        foreach (var language in Strings.Languages) {
            var id = language.Id;
            var row = new Border {
                Height = 40,
                Padding = new Thickness(14, 0),
                CornerRadius = new CornerRadius(10),
                Background = Brushes.Transparent,
                Cursor =
                    new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType
                        .Hand),
                Child = new TextBlock {
                    Text = language.Label,
                    FontSize = 15,
                    Foreground = new SolidColorBrush(c.Text),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var over = new SolidColorBrush(c.Hover);
            row.PointerEntered += (_, _) => row.Background = over;
            row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
            row.PointerPressed += (_, e) => {
                e.Handled = true;
                languageDialog.Close();
                controller.SetPreferences(p => p with {
                    TranslationTargetLanguage = id
                });
                _ = Translate(EntryOf(item), id, false);
            };
            Avalonia.Automation.AutomationProperties.SetName(row,
                language.Label);
            list.Children.Add(row);
        }

        var cancel = new TextButton {
            Title = controller.T("cancel")
        };
        ThemeScope.SetColors(cancel, c);
        cancel.Click += (_, _) => languageDialog.Close();
        languageDialog.Show(window, c, controller.T("translation.target"),
            null, new ScrollViewer {
                MaxHeight = 300,
                Content = list
            }, cancel);
    }
}
