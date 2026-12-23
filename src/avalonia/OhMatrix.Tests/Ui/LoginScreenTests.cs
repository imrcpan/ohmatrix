using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.Time.Testing;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Core.Theming;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Shell;
using Xunit;

namespace OhMatrix.Tests.Ui;

public class LoginScreenTests {
    private sealed class ScriptedEngine : IAuthEngine {
        public EngineErrorCode? Fail;
        public bool HasOAuth;
        public int OAuthAborts;
        public readonly List<string> Calls = [];

        public Task<bool> OAuthAvailable(string homeserver)
        {
            return Task.FromResult(HasOAuth);
        }

        public Task<string> OAuthStart(string homeserver, string redirectUri,
            bool create)
        {
            Calls.Add($"oauth-start {homeserver} {redirectUri} {create}");
            return Task.FromResult("https://auth.example/authorize");
        }

        public Task<Session> OAuthComplete(string callbackUrl)
        {
            Calls.Add($"oauth-complete {callbackUrl}");
            return Task.FromResult(new Session("https://m.example",
                "@me:m.example", "D", "T"));
        }

        public Task OAuthAbort()
        {
            OAuthAborts++;
            return Task.CompletedTask;
        }

        public Task<Session> LoginWithPassword(string homeserver,
            string username, string password)
        {
            Calls.Add($"login {homeserver} {username} {password}");
            return Fail != null
                ? Task.FromException<Session>(
                    new EngineException(Fail.Value, "raw " + Fail.Value))
                : Task.FromResult(new Session(homeserver, "@" + username, "D",
                    "T"));
        }

        public Task<Session> Register(string homeserver, string username,
            string password,
            string? token)
        {
            Calls.Add($"register {homeserver} {username} {password} {token}");
            return Fail != null
                ? Task.FromException<Session>(
                    new EngineException(Fail.Value, "raw " + Fail.Value))
                : Task.FromResult(new Session(homeserver, "@" + username, "D",
                    "T"));
        }

        public Task Restore(Session session)
        {
            return Task.CompletedTask;
        }

        public Task Logout()
        {
            return Task.CompletedTask;
        }
    }

    private sealed class NoSessions : ISessionStore {
        public Task<Session?> Load()
        {
            return Task.FromResult<Session?>(null);
        }

        public Task Save(Session session)
        {
            return Task.CompletedTask;
        }

        public Task Clear()
        {
            return Task.CompletedTask;
        }
    }

    private sealed class FakeBrowser : IOAuthBrowser {
        public string RedirectUri => "http://127.0.0.1:4321/oauth/callback";
        public TaskCompletionSource<string>? Waiting;
        public Func<Func<Task<string>>, Task<string>>? Run;

        public Task<string> Authorize(Func<Task<string>> start,
            CancellationToken cancel)
        {
            if (Run != null)
                return Run(start);
            _ = start();
            var waiting = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Waiting = waiting;
            cancel.Register(() => waiting.TrySetCanceled(cancel));
            return waiting.Task;
        }
    }

    private static (Window Window, LoginScreen Screen, AppController Controller,
        ScriptedEngine
        Engine,
        FakeTimeProvider Time) Open(string theme = "light",
            string locale = "en", IOAuthBrowser? browser = null)
    {
        var engine = new ScriptedEngine();
        var time = new FakeTimeProvider();
        var controller =
            new AppController(engine, new NoSessions(), null, time,
                oauthBrowser: browser);
        controller.SetPreferences(p => p with {
            Locale = locale
        });
        var screen = new LoginScreen(controller, "matrix.org", null, time);
        var window = new Window {
            Content = screen,
            Width = 420,
            Height = 760
        };
        ThemeScope.SetColors(window, Themes.Get(theme)!.Colors);
        window.Show();
        window.UpdateLayout();
        return (window, screen, controller, engine, time);
    }

    private static void Settle()
    {
        Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window window, string name)
    {
        var path = Environment.GetEnvironmentVariable("OHMATRIX_LOGIN_SHEET");
        if (string.IsNullOrEmpty(path))
            return;
        window.UpdateLayout();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(path.Replace(".png", $"-{name}.png"),
            new PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Starts_with_the_default_server_and_a_disabled_button()
    {
        var (window, screen, _, _, _) = Open();
        Assert.Equal("matrix.org", screen.HomeserverField.Text);
        Assert.True(screen.SubmitButton.Disabled);
        Assert.False(screen.ConfirmField.IsVisible);
        Assert.Equal("Sign in", screen.SubmitButton.Title);
        Save(window, "light");
    }

    [AvaloniaFact]
    public void Offers_the_server_used_last()
    {
        var engine = new ScriptedEngine();
        var controller = new AppController(engine, new NoSessions());
        controller.SetPreferences(p => p with {
            LastHomeserver = "example.org"
        });
        Assert.Equal("example.org",
            new LoginScreen(controller, "matrix.org").HomeserverField.Text);
    }

    [AvaloniaFact]
    public void Dark_theme_renders()
    {
        var (window, screen, _, _, _) = Open("dark");
        screen.UsernameField.Text = "alice";
        screen.PasswordField.Text = "secret";
        Save(window, "dark");
    }

    [AvaloniaFact]
    public void Signs_in_with_trimmed_values()
    {
        var (_, screen, _, engine, _) = Open();
        screen.HomeserverField.Text = " matrix.org ";
        screen.UsernameField.Text = " alice ";
        screen.PasswordField.Text = " secret";
        Assert.False(screen.SubmitButton.Disabled);
        screen.PasswordField.RaiseSubmit();
        Settle();
        Assert.Equal(["login matrix.org alice  secret"], engine.Calls);
    }

    [AvaloniaFact]
    public void Creating_asks_for_confirmation_and_checks_it()
    {
        var (window, screen, _, engine, _) = Open();
        screen.ToggleButton.RaiseClick();
        Assert.True(screen.Creating);
        Assert.True(screen.ConfirmField.IsVisible);
        Assert.True(screen.TokenField.IsVisible);
        screen.UsernameField.Text = "alice";
        screen.PasswordField.Text = "secret";
        Assert.True(screen.SubmitButton.Disabled);
        screen.ConfirmField.Text = "other";
        Assert.True(screen.Mismatch);
        Assert.True(screen.SubmitButton.Disabled);
        Save(window, "mismatch");
        screen.ConfirmField.Text = "secret";
        Assert.False(screen.Mismatch);
        Assert.False(screen.SubmitButton.Disabled);
        screen.TokenField.Text = " tok ";
        screen.ConfirmField.RaiseSubmit();
        Settle();
        Assert.Equal(["register matrix.org alice secret tok"], engine.Calls);
        Save(window, "creating");
    }

    [AvaloniaTheory]
    [InlineData(EngineErrorCode.Network, false,
        "Cannot reach matrix.org. Check how the address is spelled and your network connection.")]
    [InlineData(EngineErrorCode.Unauthorized, false,
        "Wrong username or password.")]
    [InlineData(EngineErrorCode.Forbidden, false,
        "Wrong username or password.")]
    [InlineData(EngineErrorCode.Conflict, false,
        "This account has already been added.")]
    [InlineData(EngineErrorCode.Unknown, false, "raw Unknown")]
    [InlineData(EngineErrorCode.Conflict, true,
        "That username is taken. Choose another.")]
    [InlineData(EngineErrorCode.Forbidden, true,
        "This server does not allow new accounts to be created here.")]
    [InlineData(EngineErrorCode.TokenRequired, true,
        "This server creates accounts only with a registration token. Enter it below.")]
    [InlineData(EngineErrorCode.TokenInvalid, true,
        "That registration token is not valid, or has been used up.")]
    public void Words_the_error(EngineErrorCode code, bool creating,
        string expected)
    {
        var (window, screen, controller, engine, _) = Open();
        if (creating)
            screen.ToggleButton.RaiseClick();
        engine.Fail = code;
        _ = creating
            ? controller.Register("matrix.org", "alice", "secret", null)
            : controller.Login("matrix.org", "alice", "secret");
        Settle();
        Assert.Equal(expected, screen.ErrorMessage);
        Save(window, "error-" + code + creating);
    }

    [AvaloniaFact]
    public void Language_menu_lists_languages_and_switches()
    {
        var (window, screen, controller, _, _) = Open();
        screen.LanguageButton.RaiseClick();
        Assert.True(screen.LanguageMenu.IsOpen);
        var labels = screen.LanguageMenu.Rows.Count;
        Assert.True(labels > 10);
        Save(window, "languages");
        screen.LanguageMenu.Close();
        controller.SetPreferences(p => p with {
            Locale = "zh-CN"
        });
        Assert.Equal("简体中文", screen.LanguageButton.Text);
        Assert.NotEqual("Sign in", screen.SubmitButton.Title);
        Save(window, "chinese");
    }

    [AvaloniaFact]
    public void Zoom_menu_tries_a_size_and_the_dialog_counts_down()
    {
        var (window, screen, controller, _, time) = Open();
        Assert.Equal("100%", screen.ZoomButton.Text);
        screen.ZoomButton.RaiseClick();
        Assert.True(screen.ZoomMenu.IsOpen);
        Save(window, "zoom-menu");
        controller.TryZoom(1.5);
        Assert.True(screen.ZoomDialog.IsOpen);
        Save(window, "zoom-dialog");
        controller.KeepZoom();
        Assert.False(screen.ZoomDialog.IsOpen);
        Assert.Equal("150%", screen.ZoomButton.Text);
        controller.TryZoom(1);
        Assert.True(screen.ZoomDialog.IsOpen);
        time.Advance(AppController.ZoomTrialTime + TimeSpan.FromSeconds(1));
        Settle();
        Assert.False(screen.ZoomDialog.IsOpen);
        Assert.Equal("150%", screen.ZoomButton.Text);
    }

    [AvaloniaFact]
    public void
        Offers_browser_sign_in_when_the_server_has_it_and_can_cancel_it()
    {
        var browser = new FakeBrowser();
        var (_, screen, controller, engine, _) = Open(browser: browser);
        Assert.True(screen.OAuthButton.IsVisible);
        Assert.Equal("Use matrix.org", screen.OAuthButton.Title);
        Assert.False(screen.OAuthWaitingText.IsVisible);
        Assert.False(screen.CancelButton.IsVisible);
        engine.HasOAuth = true;
        _ = controller.CheckOAuth("matrix.org");
        Settle();
        Assert.True(screen.OAuthButton.IsVisible);
        Assert.Equal("Sign in with browser", screen.OAuthButton.Title);
        Assert.False(screen.OAuthWaitingText.IsVisible);
        Assert.False(screen.CancelButton.IsVisible);

        screen.ToggleButton.RaiseClick();
        Settle();
        Assert.Equal("Create an account with browser",
            screen.OAuthButton.Title);
        screen.ToggleButton.RaiseClick();
        Settle();

        screen.OAuthButton.RaiseClick();
        Settle();
        Assert.True(screen.OAuthWaitingText.IsVisible);
        Assert.Equal(
            "Finish signing in in your browser, then come back here.",
            screen.OAuthWaitingText.Text);
        Assert.True(screen.CancelButton.IsVisible);
        Assert.Equal("Cancel", screen.CancelButton.Title);
        Assert.True(screen.OAuthButton.IsVisible);
        Assert.Equal("Sign in with browser", screen.OAuthButton.Title);
        Assert.False(screen.ToggleButton.IsVisible);
        Assert.Equal(
            [
                "oauth-start matrix.org http://127.0.0.1:4321/oauth/callback False"
            ],
            engine.Calls);

        screen.CancelButton.RaiseClick();
        Settle();
        Assert.Equal(AuthStatus.SignedOut, controller.Store.Value.Auth);
        Assert.Null(controller.Store.Value.AuthError);
        Assert.False(screen.OAuthWaitingText.IsVisible);
        Assert.True(screen.ToggleButton.IsVisible);
        Assert.True(screen.OAuthButton.IsVisible);
        Assert.Equal("Sign in with browser", screen.OAuthButton.Title);
        Assert.Equal(1, engine.OAuthAborts);
    }

    [AvaloniaFact]
    public void
        Falls_back_to_matrix_org_when_the_server_has_no_browser_sign_in()
    {
        var browser = new FakeBrowser();
        var (window, screen, controller, engine, _) = Open(browser: browser);
        Assert.True(screen.OAuthButton.IsVisible);
        Assert.Equal("Use matrix.org", screen.OAuthButton.Title);

        screen.HomeserverField.Text = "example.org";
        Settle();
        Assert.Equal("Use matrix.org", screen.OAuthButton.Title);
        screen.OAuthButton.RaiseClick();
        Settle();
        Assert.Equal("matrix.org", screen.HomeserverField.Text);
        Assert.Equal("Use matrix.org", screen.OAuthButton.Title);

        engine.HasOAuth = true;
        _ = controller.CheckOAuth("matrix.org");
        Settle();
        Assert.Equal("Sign in with browser", screen.OAuthButton.Title);
        screen.ToggleButton.RaiseClick();
        Settle();
        Assert.Equal("Create an account with browser",
            screen.OAuthButton.Title);
        window.Close();
    }

    [AvaloniaFact]
    public void Waiting_for_the_browser_does_not_move_the_form()
    {
        var browser = new FakeBrowser();
        var (window, screen, controller, engine, _) = Open(browser: browser);
        engine.HasOAuth = true;
        screen.HomeserverField.Text = "example.org";
        _ = controller.CheckOAuth("example.org");
        Settle();
        window.UpdateLayout();
        var before =
            screen.HomeserverField.TranslatePoint(new Point(0, 0), window);
        var buttonBefore =
            screen.OAuthButton.TranslatePoint(new Point(0, 0), window);
        Assert.NotNull(before);

        screen.OAuthButton.RaiseClick();
        Settle();
        window.UpdateLayout();
        Assert.True(screen.CancelButton.IsVisible);
        Assert.Equal(before.Value.Y,
            screen.HomeserverField.TranslatePoint(new Point(0, 0), window)!
                .Value.Y);
        Assert.Equal(buttonBefore!.Value.Y,
            screen.OAuthButton.TranslatePoint(new Point(0, 0), window)!
                .Value.Y);
        window.Close();
    }

    [AvaloniaFact]
    public void
        At_matrix_org_only_the_server_is_asked_and_the_button_goes_there()
    {
        var browser = new FakeBrowser();
        var (window, screen, _, engine, _) = Open(browser: browser);
        Assert.False(screen.UsernameField.IsVisible);
        Assert.False(screen.PasswordField.IsVisible);
        Assert.Equal("Go to matrix.org", screen.SubmitButton.Title);
        Assert.False(screen.SubmitButton.Disabled);

        screen.SubmitButton.RaiseClick();
        Settle();
        Assert.Equal(
            [
                "oauth-start matrix.org http://127.0.0.1:4321/oauth/callback False"
            ],
            engine.Calls);

        screen.HomeserverField.Text = "example.org";
        Settle();
        Assert.True(screen.UsernameField.IsVisible);
        Assert.True(screen.PasswordField.IsVisible);
        Assert.Equal("Sign in", screen.SubmitButton.Title);
        Assert.True(screen.SubmitButton.Disabled);
        window.Close();
    }

    [AvaloniaFact]
    public void Offers_no_sign_in_button_without_a_browser()
    {
        var (_, screen, _, _, _) = Open();
        screen.HomeserverField.Text = "localhost:8008";
        Settle();
        Assert.False(screen.OAuthButton.IsVisible);
    }

    [AvaloniaFact]
    public async Task A_browser_sign_in_that_finishes_signs_in()
    {
        var browser = new FakeBrowser();
        browser.Run = async start => {
            await start();
            return browser.RedirectUri + "?code=c&state=s1";
        };
        var (_, screen, controller, engine, _) = Open(browser: browser);
        engine.HasOAuth = true;
        _ = controller.CheckOAuth("matrix.org");
        Settle();
        screen.OAuthButton.RaiseClick();
        await Task.Yield();
        Settle();
        Assert.Equal(AuthStatus.SignedIn, controller.Store.Value.Auth);
        Assert.Equal("@me:m.example", controller.Store.Value.UserId);
        Assert.Equal(
            "oauth-complete http://127.0.0.1:4321/oauth/callback?code=c&state=s1",
            engine.Calls.Last());
    }
}
