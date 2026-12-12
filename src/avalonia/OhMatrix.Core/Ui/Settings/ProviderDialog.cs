using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Core.Theming;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Overlays;
using OhMatrix.Core.Ui.Support;
using OhMatrix.Core.Ui.Widgets;
using Menu = OhMatrix.Core.Ui.Overlays.Menu;
using MenuItem = OhMatrix.Core.Ui.Overlays.MenuItem;

namespace OhMatrix.Core.Ui.Settings;

/// <summary>
/// The form that adds or changes a translation provider (<c>ProviderDialog</c> of the React Native app): its type, a name, the API key, the
/// model and, if wanted, the address of the API. Save is ready when the name, the key and the model are filled.
/// </summary>
public sealed class ProviderDialog : IOverlay {
    private readonly AppController controller;
    private readonly Dialog dialog = new();
    private readonly Menu kindMenu = new();
    private readonly TextField name = new();
    private readonly TextField key = new();
    private readonly TextField model = new();
    private readonly TextField baseUrl = new();
    private readonly CapsuleButton save = new(true);
    private readonly CapsuleButton cancel = new(false);
    private readonly Border kindField = new();

    private readonly StackPanel actions = new() {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        HorizontalAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(0, 6, 0, 4),
    };

    private readonly TextBlock kindText = new();

    private readonly Icon kindArrow = new() {
        Glyph = "chevronDown",
        Size = 16,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private string kind = TranslationKinds.OpenAiChat;
    private string? editing;

    private Action<TranslationProvider> onSave = _ => {
    };

    public ProviderDialog(AppController controller)
    {
        this.controller = controller;
        kindMenu.AlignRight = true;
        kindField.Height = 44;
        kindField.CornerRadius = new CornerRadius(Radius.Control);
        kindField.Padding = new Thickness(12, 0);
        kindField.Cursor = new Cursor(StandardCursorType.Hand);
        kindText.FontSize = 16;
        kindText.VerticalAlignment = VerticalAlignment.Center;
        kindText.TextTrimming = TextTrimming.CharacterEllipsis;
        var line = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        Grid.SetColumn(kindArrow, 1);
        line.Children.Add(kindText);
        line.Children.Add(kindArrow);
        kindField.Child = line;
        kindField.PointerPressed += (_, e) => {
            e.Handled = true;
            OpenKinds();
        };
        foreach (var field in new[] {
                     name, key, model, baseUrl
                 }) {
            field.OnCard = true;
            field.TextChanged += (_, _) => Refresh();
            field.Submit += (_, _) => Confirm();
        }

        save.Click += (_, _) => Confirm();
        cancel.Click += (_, _) => Close();
    }

    public Dialog Dialog => dialog;
    public Menu KindMenu => kindMenu;
    public Control KindField => kindField;
    public TextField NameField => name;
    public TextField KeyField => key;
    public TextField ModelField => model;
    public TextField BaseUrlField => baseUrl;
    public CapsuleButton SaveButton => save;

    /// <summary>The type chosen now.</summary>
    public string Kind => kind;

    /// <summary>
    /// Opens the form in <paramref name="window"/>: empty for a new provider, filled with <paramref name="initial"/> to change one.
    /// <paramref name="saved"/> gets the provider when Save is pressed.
    /// </summary>
    public void Show(TopLevel window, ColorTokens colors,
        TranslationProvider? initial, Action<TranslationProvider> saved)
    {
        onSave = saved;
        editing = initial?.Id;
        kind = initial?.Kind ?? TranslationKinds.OpenAiChat;
        name.Text = initial?.Name ?? "";
        key.Text = initial?.ApiKey ?? "";
        model.Text = initial?.Model ?? "";
        baseUrl.Text = initial?.BaseUrl ?? "";
        name.Label = controller.T("translation.provider.name");
        name.Glyph = "user";
        key.Label = controller.T("translation.provider.key");
        key.Glyph = "key";
        key.Reveal = (controller.T("password.show"),
            controller.T("password.hide"));
        model.Label = controller.T("translation.provider.model");
        model.Glyph = "chat";
        baseUrl.Label = controller.T("translation.provider.baseurl");
        baseUrl.Glyph = "globe";
        save.Title = controller.T("save");
        cancel.Title = controller.T("cancel");
        foreach (Control c in new Control[] {
                     name, key, model, baseUrl, save, cancel
                 })
            ThemeScope.SetColors(c, colors);
        kindField.Background = new SolidColorBrush(colors.Hover);
        kindText.Foreground = new SolidColorBrush(colors.Text);
        kindArrow.Color = new SolidColorBrush(colors.TextSecondary);
        ShowKind();
        Refresh();
        // The buttons are kept in their row from one showing to the next, so the row is emptied before they are put in it again.
        actions.Children.Clear();
        actions.Children.Add(save);
        actions.Children.Add(cancel);
        dialog.Show(window, colors,
            controller.T(initial == null
                ? "translation.providers.add"
                : "translation.provider.edit"),
            null, kindField, name, key, model, baseUrl, actions);
        name.FocusBox();
    }

    /// <summary>The name of a type, as the list shows it.</summary>
    public static string KindLabel(AppController controller, string kind)
    {
        return controller.T("translation.type." + kind);
    }

    private void ShowKind()
    {
        kindText.Text = KindLabel(controller, kind);
        Avalonia.Automation.AutomationProperties.SetName(kindField,
            controller.T("translation.provider.type") + ": " + kindText.Text);
    }

    private void OpenKinds()
    {
        var window = TopLevel.GetTopLevel(kindField);
        if (window == null)
            return;
        kindMenu.Show(kindField, window, [
            .. TranslationKinds.All.Select(k => new MenuItem(
                KindLabel(controller, k),
                () => {
                    kind = k;
                    ShowKind();
                },
                Checked: k == kind)),
        ]);
    }

    private bool Ready()
    {
        return name.Text.Trim().Length > 0 && key.Text.Trim().Length > 0 &&
               model.Text.Trim().Length > 0;
    }

    private void Refresh()
    {
        save.Disabled = !Ready();
    }

    /// <summary>Hands the provider over and closes, when the form is ready.</summary>
    public void Confirm()
    {
        if (!Ready())
            return;
        var address = baseUrl.Text.Trim();
        onSave(new TranslationProvider {
            Id = editing ?? Guid.NewGuid().ToString("N"),
            Name = name.Text.Trim(),
            Kind = kind,
            ApiKey = key.Text.Trim(),
            Model = model.Text.Trim(),
            BaseUrl = address.Length == 0 ? null : address,
        });
        Close();
    }

    public void Close()
    {
        kindMenu.Close();
        dialog.Close();
    }

    /// <summary>Closes it for good: it is not shown again.</summary>
    public void Retire()
    {
        kindMenu.Retire();
        dialog.Retire();
    }
}
