using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OhMatrix.Core.I18n;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Overlays;
using OhMatrix.Core.Ui.Support;
using OhMatrix.Core.Ui.Widgets;
using Menu = OhMatrix.Core.Ui.Overlays.Menu;
using MenuItem = OhMatrix.Core.Ui.Overlays.MenuItem;

namespace OhMatrix.Core.Ui.Settings;

/// <summary>
/// The translation settings (the Translation group of <c>SettingsPage</c> and <c>TranslationPage</c> of the React Native app): the service that
/// translates, the language it translates into, whether messages are translated by themselves, and the providers the person added. On a phone
/// the providers are a page of their own; here they are in the same pane.
/// </summary>
public sealed class TranslationPage : Grid {
    private readonly AppController controller;
    private readonly Border bar = new();
    private readonly StackPanel content = new();
    private readonly Toggle autoToggle = new();
    private readonly Menu serviceMenu = new();
    private readonly Menu targetMenu = new();
    private readonly Menu rowMenu = new();
    private readonly ProviderDialog form;

    private readonly Dialog confirm = new() {
        Warning = true
    };

    private Control serviceField = new Border();
    private Control targetField = new Border();
    private readonly List<Control> providerRows = [];

    // Registered once for the type: a handler made in the constructor
    // stays in the property's observers for good and runs once for each
    // control that was ever made.
    static TranslationPage()
    {
        ThemeScope.ColorsProperty.Changed
            .AddClassHandler<TranslationPage>((p, _) => p.Apply());
    }

    public TranslationPage(AppController controller)
    {
        this.controller = controller;
        form = new ProviderDialog(controller);
        serviceMenu.AlignRight = true;
        targetMenu.AlignRight = true;
        targetMenu.Up = false;
        RowDefinitions = new RowDefinitions("Auto,*");
        Children.Add(bar);
        var scroller = new ScrollViewer {
            Content = content,
            HorizontalScrollBarVisibility =
                Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(scroller, 1);
        Children.Add(scroller);
        autoToggle.Changed += on => controller.SetPreferences(p => p with {
            TranslationAutoTranslate = on
        });
        Lifetime.OwnAll(this, serviceMenu, targetMenu, rowMenu, form, confirm);
        Lifetime.Watch(this, controller, _ => Apply());
        Apply();
    }

    public Menu ServiceMenu => serviceMenu;
    public Menu TargetMenu => targetMenu;
    public Menu RowMenu => rowMenu;
    public ProviderDialog Form => form;
    public Dialog DeleteDialog => confirm;
    public Toggle AutoToggle => autoToggle;
    public Control ServiceField => serviceField;
    public Control TargetField => targetField;

    /// <summary>The rows of the providers, in order.</summary>
    public IReadOnlyList<Control> ProviderRows => providerRows;

    /// <summary>The row that adds a provider.</summary>
    public Control? AddRow { get; private set; }

    private void Apply()
    {
        var c = ThemeScope.GetColors(this);
        var prefs = controller.Store.Value.Prefs;
        Background = new SolidColorBrush(c.Bg);
        PageBar.Title(bar, c, controller.T("translation"));
        content.Children.Clear();
        providerRows.Clear();

        var active = controller.ActiveTranslationProvider;
        var serviceRow = SettingsRows.Dropdown(c, "chat",
            controller.T("translation.service"), OpenService,
            active?.Name ?? controller.T("translation.service.none"),
            out var service);
        serviceField = service;
        content.Children.Add(serviceRow);

        var language = prefs.TranslationTargetLanguage;
        var targetRow = SettingsRows.Dropdown(c, "globe",
            controller.T("translation.target"), OpenTarget,
            language == null
                ? controller.T("translation.target.none")
                : Strings.Languages.FirstOrDefault(l => l.Id == language)
                    ?.Label ?? language,
            out var target);
        targetField = target;
        content.Children.Add(targetRow);

        autoToggle.IsOn = prefs.TranslationAutoTranslate;
        Avalonia.Automation.AutomationProperties.SetName(autoToggle,
            controller.T("translation.auto"));
        content.Children.Add(SettingsRows.Switch(c, "globe",
            controller.T("translation.auto"), autoToggle));

        content.Children.Add(SettingsRows.Caption(c,
            controller.T("translation.providers")));
        if (prefs.TranslationProviders.Count == 0)
            content.Children.Add(SettingsRows.Note(c,
                controller.T("translation.providers.empty")));
        foreach (var provider in prefs.TranslationProviders) {
            var row = SettingsRows.Option(c, "key", provider.Name, null,
                ProviderDialog.KindLabel(controller, provider.Kind));
            var shown = provider;
            row.Cursor =
                new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType
                    .Hand);
            row.PointerPressed += (_, e) => {
                e.Handled = true;
                OpenRow(row, shown);
            };
            providerRows.Add(row);
            content.Children.Add(row);
        }

        AddRow = SettingsRows.Option(c, "plus",
            controller.T("translation.providers.add"), AddProvider, null,
            false);
        content.Children.Add(AddRow);
        content.Children.Add(new Border {
            Height = 24
        });
    }

    private void OpenService()
    {
        var window = TopLevel.GetTopLevel(this);
        if (window == null)
            return;
        var prefs = controller.Store.Value.Prefs;
        serviceMenu.Show(serviceField, window, [
            new MenuItem(controller.T("translation.service.none"),
                () => controller.SetPreferences(p => p with {
                    TranslationProviderId = null
                }), Checked: prefs.TranslationProviderId == null),
            .. prefs.TranslationProviders.Select(provider => new MenuItem(
                provider.Name,
                () => controller.SetPreferences(p => p with {
                    TranslationProviderId = provider.Id
                }), Checked: provider.Id == prefs.TranslationProviderId)),
        ]);
    }

    private void OpenTarget()
    {
        var window = TopLevel.GetTopLevel(this);
        if (window == null)
            return;
        var chosen = controller.Store.Value.Prefs.TranslationTargetLanguage;
        targetMenu.Show(targetField, window, [
            new MenuItem(controller.T("translation.target.none"),
                () => controller.SetPreferences(p => p with {
                    TranslationTargetLanguage = null
                }), Checked: chosen == null),
            .. Strings.Languages.Select(language => new MenuItem(
                language.Label,
                () => controller.SetPreferences(p => p with {
                    TranslationTargetLanguage = language.Id
                }), Checked: language.Id == chosen)),
        ]);
    }

    private void AddProvider()
    {
        var window = TopLevel.GetTopLevel(this);
        if (window == null)
            return;
        form.Show(window, ThemeScope.GetColors(this), null, Save);
    }

    private void OpenRow(Control row, TranslationProvider provider)
    {
        var window = TopLevel.GetTopLevel(this);
        if (window == null)
            return;
        rowMenu.Show(row, window, [
            new MenuItem(controller.T("translation.provider.edit"),
                () => form.Show(window, ThemeScope.GetColors(this), provider,
                    Save), Icon: "edit"),
            new MenuItem(controller.T("translation.provider.delete"),
                () => AskDelete(window, provider), Icon: "trash",
                Danger: true),
        ]);
    }

    private void Save(TranslationProvider provider)
    {
        controller.SetPreferences(p => {
            var list = p.TranslationProviders;
            var next = list.Any(x => x.Id == provider.Id)
                ? list.Select(x => x.Id == provider.Id ? provider : x)
                : list.Append(provider);
            return p with {
                TranslationProviders = [.. next]
            };
        });
    }

    private void AskDelete(TopLevel window, TranslationProvider provider)
    {
        var c = ThemeScope.GetColors(this);
        var yes = new PrimaryButton {
            Title = controller.T("delete")
        };
        var no = new TextButton {
            Title = controller.T("cancel")
        };
        yes.Click += (_, _) => {
            confirm.Close();
            controller.SetPreferences(p => p with {
                TranslationProviders = [
                    .. p.TranslationProviders.Where(x => x.Id != provider.Id)
                ],
                TranslationProviderId = p.TranslationProviderId == provider.Id
                    ? null
                    : p.TranslationProviderId,
            });
        };
        no.Click += (_, _) => confirm.Close();
        ThemeScope.SetColors(yes, c);
        ThemeScope.SetColors(no, c);
        confirm.Show(window, c, provider.Name,
            controller.T("translation.provider.delete.body"), yes, no);
    }
}
