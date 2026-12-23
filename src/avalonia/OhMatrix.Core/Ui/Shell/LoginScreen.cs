using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OhMatrix.Core.I18n;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Overlays;
using OhMatrix.Core.Ui.Settings;
using OhMatrix.Core.Ui.Support;
using OhMatrix.Core.Ui.Widgets;
using Menu = OhMatrix.Core.Ui.Overlays.Menu;
using MenuItem = OhMatrix.Core.Ui.Overlays.MenuItem;

namespace OhMatrix.Core.Ui.Shell;

/// <summary>
/// The sign-in and account creation page (<c>LoginScreen</c> of the React Native app): the logo with the name and what the page is for, the
/// homeserver, username and password fields (with the confirmation and the registration token when creating), the error in the words of the language,
/// the language menu at the bottom right and the zoom menu at the bottom left.
/// </summary>
public sealed class LoginScreen : Grid {
    private readonly AppController controller;
    private readonly (string Label, Action OnPress)? back;
    private readonly TimeProvider time;

    private readonly Logo logo = new(84);

    private readonly TextBlock title = new() {
        FontSize = 28,
        FontWeight = Fonts.Bold,
    };

    private readonly TextBlock subtitle = new() {
        FontSize = 18,
        FontWeight = Fonts.Bold,
    };

    private readonly TextField homeserver = new() {
        Glyph = "globe"
    };

    private readonly TextField username = new() {
        Glyph = "user"
    };

    private readonly TextField password = new() {
        Glyph = "lock"
    };

    private readonly TextField confirm = new() {
        Glyph = "lock"
    };

    private readonly TextField token = new() {
        Glyph = "key"
    };

    private readonly TextBlock mismatchText = MakeNote();
    private readonly TextBlock errorText = MakeNote();

    private readonly TextBlock oauthWaitingText = MakeNote(
        TextAlignment.Center);

    private readonly PrimaryButton submitButton = new();
    private readonly TextButton toggleButton = new();
    private readonly TextButton oauthButton = new();


    private readonly Grid leaveSlot = new() {
        Height = 40
    };

    private readonly TextButton cancelButton = new();
    private readonly TextButton backButton = new();

    // Sign-in sits lower than account creation, which is long and keeps
    // the room at the bottom it always had.
    private readonly Border page = new();

    // The buttons with no background under the form: no gap between them,
    // and no tint under the pointer.
    private readonly StackPanel plainButtons = new() {
        Spacing = 0
    };

    private readonly CornerButton languageButton = new();

    private readonly CornerButton zoomButton = new() {
        Glyph = "zoomIn"
    };

    private readonly Menu languageMenu = new() {
        Up = true,
        AlignRight = true
    };

    private readonly ZoomPicker zoom;

    private bool creating;
    private string? revealLocale;
    private CancellationTokenSource? oauthCheck;

    // Registered once for the type: a handler made in the constructor
    // stays in the property's observers for good and runs once for each
    // control that was ever made.
    static LoginScreen()
    {
        ThemeScope.ColorsProperty.Changed.AddClassHandler<LoginScreen>((s, _) =>
            s.Apply());
    }

    /// <param name="defaultHomeserver">What the homeserver field holds when none was used before.</param>
    /// <param name="back">Another account to go to, with the label of its button; null when there is none.</param>
    public LoginScreen(
        AppController controller,
        string defaultHomeserver,
        (string Label, Action OnPress)? back = null,
        TimeProvider? time = null
    )
    {
        this.controller = controller;
        this.back = back;
        this.time = time ?? TimeProvider.System;
        homeserver.Text = controller.Store.Value.Prefs.LastHomeserver is
            { Length: > 0 } last
            ? last
            : defaultHomeserver;
        Build();
        foreach (var f in new[] {
                     homeserver, username, password, confirm, token
                 })
            f.TextChanged += (_, _) => Apply();
        homeserver.TextChanged += (_, _) => ScheduleOAuthCheck();
        password.Submit += (_, _) => {
            if (!creating)
                Submit();
        };
        confirm.Submit += (_, _) => Submit();
        token.Submit += (_, _) => Submit();
        submitButton.Click += (_, _) => Submit();
        toggleButton.Click += (_, _) => Toggle();
        oauthButton.Click += (_, _) => {
            if (controller.Store.Value.OAuthWaiting || Busy)
                return;
            if (controller.Store.Value.OAuthAvailable)
                _ = controller.OAuthLogin(homeserver.Text.Trim(), creating);
            else
                homeserver.Text = "matrix.org";
        };
        cancelButton.Click += (_, _) => controller.CancelOAuth();
        backButton.Click += (_, _) => this.back?.OnPress();
        languageButton.Click += (_, _) => OpenLanguages();
        zoom = new ZoomPicker(controller, this, true, time);
        Lifetime.Own(this, zoom);
        zoomButton.Click += (_, _) => zoom.Open(zoomButton);
        Lifetime.OwnAll(this, languageMenu);
        Lifetime.Watch(this, controller, OnStateChanged);
        Apply();
        ScheduleOAuthCheck();
    }

    public TextField HomeserverField => homeserver;
    public TextField UsernameField => username;
    public TextField PasswordField => password;
    public TextField ConfirmField => confirm;
    public TextField TokenField => token;
    public PrimaryButton SubmitButton => submitButton;
    public TextButton ToggleButton => toggleButton;
    public TextButton OAuthButton => oauthButton;
    public TextButton CancelButton => cancelButton;
    public TextBlock OAuthWaitingText => oauthWaitingText;
    public CornerButton LanguageButton => languageButton;
    public CornerButton ZoomButton => zoomButton;
    public Menu LanguageMenu => languageMenu;
    public Menu ZoomMenu => zoom.Menu;
    public Dialog ZoomDialog => zoom.Dialog;
    public bool Creating => creating;

    /// <summary>The error as the screen words it, or null.</summary>
    public string? ErrorMessage => errorText.IsVisible ? errorText.Text : null;

    public bool Mismatch => mismatchText.IsVisible;

    private static TextBlock MakeNote(
        TextAlignment alignment = TextAlignment.Center)
    {
        return new TextBlock {
            FontSize = 14,
            TextAlignment = alignment,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
    }

    private void Build()
    {
        var head = new Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(0, 0, 0, 28),
        };
        var words = new StackPanel {
            Spacing = 4,
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        words.Children.Add(title);
        words.Children.Add(subtitle);
        Grid.SetColumn(words, 1);
        head.Children.Add(logo);
        head.Children.Add(words);

        submitButton.Margin = new Thickness(0, 4, 0, 0);
        toggleButton.Plain = oauthButton.Plain = true;
        cancelButton.Plain = backButton.Plain = true;
        foreach (var c in new Control[] {
                     toggleButton, oauthWaitingText, oauthButton, leaveSlot
                 })
            plainButtons.Children.Add(c);
        leaveSlot.Children.Add(backButton);
        leaveSlot.Children.Add(cancelButton);
        var form = new StackPanel {
            Spacing = 16,
            MaxWidth = 380,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        foreach (var c in new Control[] {
                     head, homeserver, username, password, confirm, token,
                     mismatchText, errorText, submitButton, plainButtons,
                 })
            form.Children.Add(c);

        page.Child = form;
        var scroller = new ScrollViewer {
            Content = page,
            HorizontalScrollBarVisibility =
                Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        form.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(scroller);

        languageButton.HorizontalAlignment = HorizontalAlignment.Right;
        languageButton.VerticalAlignment = VerticalAlignment.Bottom;
        languageButton.Margin = new Thickness(0, 0, 16, 16);
        zoomButton.HorizontalAlignment = HorizontalAlignment.Left;
        zoomButton.VerticalAlignment = VerticalAlignment.Bottom;
        zoomButton.Margin = new Thickness(16, 0, 0, 16);
        Children.Add(languageButton);
        Children.Add(zoomButton);
    }


    private bool Busy => controller.Store.Value.Auth == AuthStatus.SigningIn;

    /// <summary>matrix.org has its own sign-in page (in the browser): no account fields here, and the button goes there.</summary>
    private bool AtMatrixOrg =>
        controller.OAuthPossible && IsMatrixOrg(homeserver.Text);

    private static bool IsMatrixOrg(string typed)
    {
        var server = typed.Trim().ToLowerInvariant();
        var scheme = server.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
            server = server[(scheme + 3)..];
        var cut = server.IndexOfAny(['/', '?', '#']);
        if (cut >= 0)
            server = server[..cut];
        return server == "matrix.org";
    }

    private bool Mismatched => !AtMatrixOrg && creating &&
                               confirm.Text.Length > 0 &&
                               confirm.Text != password.Text;

    private bool Ready =>
        homeserver.Text.Trim().Length > 0 && (AtMatrixOrg ||
                                              (username.Text.Trim().Length >
                                               0 && password.Text.Length > 0 &&
                                               (!creating ||
                                                (confirm.Text.Length > 0 &&
                                                 !Mismatched))));


    /// <summary>The words for what went wrong, in the language of the person; the network stack's own text is never shown for a network error.</summary>
    private string? WordedError()
    {
        var s = controller.Store.Value;
        if (string.IsNullOrEmpty(s.AuthError))
            return null;
        var code = s.AuthErrorCode;
        if (code == EngineErrorCode.Network)
            return controller.T("login.network",
                ("server", homeserver.Text.Trim()));
        if (creating) {
            return code switch {
                EngineErrorCode.TokenRequired => controller.T(
                    "register.tokenNeeded"),
                EngineErrorCode.TokenInvalid => controller.T(
                    "register.tokenWrong"),
                EngineErrorCode.Conflict => controller.T("register.taken"),
                EngineErrorCode.Forbidden => controller.T("register.closed"),
                EngineErrorCode.Unsupported => controller.T(
                    "register.unsupported"),
                _ => s.AuthError,
            };
        }

        return code switch {
            EngineErrorCode.Forbidden or EngineErrorCode.Unauthorized =>
                controller.T(
                    "login.rejected"),
            EngineErrorCode.Conflict => controller.T("login.exists"),
            _ => s.AuthError,
        };
    }

    private void Submit()
    {
        if (!Ready || Busy)
            return;
        var server = homeserver.Text.Trim();
        if (AtMatrixOrg) {
            _ = controller.OAuthLogin(server, creating);
            return;
        }

        var name = username.Text.Trim();
        if (creating) {
            var t = token.Text.Trim();
            _ = controller.Register(server, name, password.Text,
                t.Length > 0 ? t : null);
        } else
            _ = controller.Login(server, name, password.Text);
    }

    private void Toggle()
    {
        creating = !creating;
        confirm.Text = "";
        token.Text = "";
        Apply();
    }

    // Whether the server offers browser sign-in is asked when the address is typed (and a pause after the last key).
    private void ScheduleOAuthCheck()
    {
        _ = CheckOAuthSoon();
    }

    private async Task CheckOAuthSoon()
    {
        oauthCheck?.Cancel();
        var cts = new CancellationTokenSource();
        oauthCheck = cts;
        try {
            await Task.Delay(400, cts.Token);
        } catch (OperationCanceledException) {
            return;
        }

        if (cts != oauthCheck)
            return;
        await controller.CheckOAuth(homeserver.Text);
    }

    private void OnStateChanged(AppState state)
    {
        Apply();
    }

    private void OpenLanguages()
    {
        var window = TopLevel.GetTopLevel(this);
        if (window == null)
            return;
        var locale = controller.Store.Value.Locale;
        var items = Strings.Languages
            .Select(l => new MenuItem(
                l.Label,
                () => controller.SetPreferences(p => p with {
                    Locale = l.Id
                }),
                Checked: l.Id == locale
            ))
            .ToList();
        languageMenu.Show(languageButton, window, items);
    }

    /// <summary>Sets texts, colours and what is visible from the state and the fields.</summary>
    private void Apply()
    {
        var c = ThemeScope.GetColors(this);
        var s = controller.Store.Value;
        Background = new SolidColorBrush(c.Bg);
        title.Foreground = new SolidColorBrush(c.Text);
        subtitle.Foreground = new SolidColorBrush(c.Text);
        mismatchText.Foreground = new SolidColorBrush(c.Danger);
        errorText.Foreground = new SolidColorBrush(c.Danger);
        oauthWaitingText.Foreground = new SolidColorBrush(c.TextSecondary);

        title.Text = controller.T("welcome.title");
        subtitle.Text = creating
            ? controller.T("register.title")
            : controller.T("welcome.subtitle");
        homeserver.Label = controller.T("homeserver");
        username.Label = controller.T("username");
        password.Label = controller.T("password");
        confirm.Label = controller.T("register.confirm");
        // Setting the reveal button hides the text again, so only when its labels change.
        if (revealLocale != s.Locale) {
            revealLocale = s.Locale;
            password.Reveal = (controller.T("password.show"),
                controller.T("password.hide"));
            confirm.Reveal = (controller.T("password.show"),
                controller.T("password.hide"));
        }

        token.Label = controller.T("register.token");
        var atMatrixOrg = AtMatrixOrg;
        username.IsVisible = !atMatrixOrg;
        password.IsVisible = !atMatrixOrg;
        confirm.IsVisible = creating && !atMatrixOrg;
        token.IsVisible = creating && !atMatrixOrg;

        mismatchText.Text = controller.T("register.mismatch");
        mismatchText.IsVisible = Mismatched;
        errorText.Text = WordedError();
        errorText.IsVisible = !string.IsNullOrEmpty(errorText.Text);

        page.Padding = creating
            ? new Thickness(24, 24, 24, 24 + 104)
            : new Thickness(24, 24 + 56, 24, 24 + 56);
        submitButton.Title = atMatrixOrg
            ? controller.T("login.goMatrixOrg")
            : creating
                ? controller.T("register.submit")
                : controller.T("signIn");
        submitButton.Loading = Busy;
        submitButton.Disabled = !Ready;
        var waiting = s.OAuthWaiting;
        toggleButton.Title =
            creating
                ? controller.T("register.back")
                : controller.T("register.toggle");
        toggleButton.IsVisible = !waiting;
        oauthWaitingText.Text = controller.T("login.oauthWaiting");
        oauthWaitingText.Height = 40;
        oauthWaitingText.VerticalAlignment = VerticalAlignment.Center;
        oauthWaitingText.IsVisible = waiting;
        cancelButton.Title = controller.T("cancel");
        cancelButton.IsVisible = waiting;
        // One row for what leaves the page: the way back to another account,
        // or Cancel while the browser is waited for. It is there for the
        // browser sign-in too (empty), so the page, which is centered, does
        // not change height when Cancel shows.
        leaveSlot.IsVisible = controller.OAuthPossible || back != null;
        oauthButton.Title = s.OAuthAvailable
            ? (creating
                ? controller.T("login.oauthCreate")
                : controller.T("login.oauth"))
            : controller.T("login.useMatrixOrg");
        oauthButton.IsVisible = controller.OAuthPossible;
        backButton.IsVisible = back != null && !Busy;
        backButton.Title = back?.Label ?? "";

        var language = Strings.Languages.FirstOrDefault(l => l.Id == s.Locale)
                       ?? Strings.Languages[0];
        languageButton.Text = language.Label;
        languageButton.Description = controller.T("language");
        zoomButton.Text = $"{Math.Round(s.Prefs.UiScale * 100)}%";
        zoomButton.Description = controller.T("zoom");
    }
}
