using OhMatrix.Core.I18n;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using Xunit;

namespace OhMatrix.Tests.State;

// The cases of state.test.ts of the TypeScript state package that are about signing in and out.
public class AppControllerTests {
    private sealed class FakeEngine : IAuthEngine {
        public Func<string, string, Task<Session>>? OnRegister;
        public Func<Session, Task>? OnRestore;
        public int Logouts;

        public Task<Session> LoginWithPassword(string homeserver,
            string username, string password)
        {
            return Task.FromResult(Make(homeserver, username));
        }

        public Task<Session> Register(string homeserver, string username,
            string password,
            string? token)
        {
            return OnRegister == null
                ? Task.FromResult(Make(homeserver, username))
                : OnRegister(homeserver, username);
        }

        public Task Restore(Session session)
        {
            return OnRestore?.Invoke(session) ?? Task.CompletedTask;
        }

        public Task Logout()
        {
            Logouts++;
            return Task.CompletedTask;
        }

        private static Session Make(string homeserver, string username)
        {
            var host = homeserver.Trim();
            return new Session(host, $"@{username}:{host}", "DEVICE", "token");
        }
    }

    private sealed class MemorySessions(Session? first = null) : ISessionStore {
        public Session? Saved = first;

        public Task<Session?> Load()
        {
            return Task.FromResult(Saved);
        }

        public Task Save(Session session)
        {
            Saved = session;
            return Task.CompletedTask;
        }

        public Task Clear()
        {
            Saved = null;
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryPreferences : IPreferencesStore {
        public Preferences? Saved;
        public int Saves;

        public Task<Preferences> Load()
        {
            return Task.FromResult(Saved ?? new Preferences());
        }

        public Task Save(Preferences preferences)
        {
            Saved = preferences;
            Saves++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task
        Bootstrap_without_a_session_is_signed_out_and_login_signs_in_and_keeps_the_session()
    {
        var sessions = new MemorySessions();
        var app = new AppController(new FakeEngine(), sessions);
        await app.Bootstrap();
        Assert.Equal(AuthStatus.SignedOut, app.Store.Value.Auth);
        await app.Login("http://localhost:8008", "test", "123456");
        Assert.Equal(AuthStatus.SignedIn, app.Store.Value.Auth);
        Assert.Equal("@test:http://localhost:8008", app.Store.Value.UserId);
        Assert.Equal("@test:http://localhost:8008", sessions.Saved!.UserId);
    }

    [Fact]
    public async Task
        The_server_signed_in_to_is_remembered_and_only_saved_when_it_changes()
    {
        var prefs = new MemoryPreferences();
        var app =
            new AppController(new FakeEngine(), new MemorySessions(), prefs);
        await app.Bootstrap();
        Assert.Null(app.Store.Value.Prefs.LastHomeserver);
        await app.Login(" chat.example.org ", "test", "123456");
        Assert.Equal("chat.example.org", app.Store.Value.Prefs.LastHomeserver);
        await app.Logout();
        // It outlives the session.
        Assert.Equal("chat.example.org", app.Store.Value.Prefs.LastHomeserver);
        await app.Register("chat.example.org", "newbie", "123456");
        Assert.Equal(AuthStatus.SignedIn, app.Store.Value.Auth);
        Assert.Equal("@newbie:chat.example.org", app.Store.Value.UserId);
        Assert.Equal(1, prefs.Saves);
        await app.Logout();
        await app.Register("other.example.org", "newbie", "123456");
        Assert.Equal("other.example.org", prefs.Saved!.LastHomeserver);
    }

    [Fact]
    public async Task
        A_failed_registration_stays_signed_out_with_the_reason_and_forgets_nothing()
    {
        var engine = new FakeEngine {
            OnRegister = (_, _) => throw new EngineException(
                EngineErrorCode.Forbidden, "Registration has been disabled"),
        };
        var app = new AppController(engine, new MemorySessions());
        await app.Bootstrap();
        await app.Register("closed.example.org", "x", "123456");
        var s = app.Store.Value;
        Assert.Equal(AuthStatus.SignedOut, s.Auth);
        Assert.Equal(EngineErrorCode.Forbidden, s.AuthErrorCode);
        Assert.Equal("Registration has been disabled", s.AuthError);
        Assert.Null(s.Prefs.LastHomeserver);
    }

    [Fact]
    public async Task
        The_sign_in_goes_through_signing_in_and_clears_the_last_error()
    {
        var seen = new List<AuthStatus>();
        var engine = new FakeEngine();
        var app = new AppController(engine, new MemorySessions());
        app.Store.Changed += s => seen.Add(s.Auth);
        engine.OnRegister = (_, _) =>
            throw new EngineException(EngineErrorCode.Conflict, "taken");
        await app.Register("a.org", "x", "1");
        Assert.Equal(EngineErrorCode.Conflict, app.Store.Value.AuthErrorCode);
        await app.Login("a.org", "x", "1");
        Assert.Null(app.Store.Value.AuthError);
        Assert.Null(app.Store.Value.AuthErrorCode);
        Assert.Equal(
            [
                AuthStatus.SigningIn,
                AuthStatus.SignedOut,
                AuthStatus.SigningIn,
                AuthStatus.SignedIn,
                AuthStatus.SignedIn,
            ],
            seen
        );
    }

    [Fact]
    public async Task Bootstrap_restores_a_saved_session()
    {
        var session = new Session("a.org", "@x:a.org", "D", "t");
        var app =
            new AppController(new FakeEngine(), new MemorySessions(session));
        await app.Bootstrap();
        Assert.Equal(AuthStatus.SignedIn, app.Store.Value.Auth);
        Assert.Equal("@x:a.org", app.Store.Value.UserId);
    }

    [Fact]
    public async Task A_dead_token_clears_the_session_and_shows_no_error()
    {
        var sessions =
            new MemorySessions(new Session("a.org", "@x:a.org", "D", "t"));
        var engine = new FakeEngine {
            OnRestore = _ =>
                throw new EngineException(EngineErrorCode.Unauthorized,
                    "M_UNKNOWN_TOKEN"),
        };
        var app = new AppController(engine, sessions);
        await app.Bootstrap();
        Assert.Equal(AuthStatus.SignedOut, app.Store.Value.Auth);
        Assert.Null(app.Store.Value.AuthError);
        Assert.Null(sessions.Saved);
    }

    [Fact]
    public async Task Lost_keys_clear_the_session_and_say_why()
    {
        var sessions =
            new MemorySessions(new Session("a.org", "@x:a.org", "D", "t"));
        var engine = new FakeEngine {
            OnRestore = _ =>
                throw new EngineException(EngineErrorCode.KeysLost,
                    "keys lost"),
        };
        var app = new AppController(engine, sessions);
        await app.Bootstrap();
        Assert.Null(sessions.Saved);
        Assert.Equal(EngineErrorCode.KeysLost, app.Store.Value.AuthErrorCode);
        Assert.Equal("keys lost", app.Store.Value.AuthError);
    }

    [Fact]
    public async Task A_network_failure_while_restoring_keeps_the_session()
    {
        var sessions =
            new MemorySessions(new Session("a.org", "@x:a.org", "D", "t"));
        var engine = new FakeEngine {
            OnRestore = _ =>
                throw new EngineException(EngineErrorCode.Network, "offline"),
        };
        var app = new AppController(engine, sessions);
        await app.Bootstrap();
        Assert.NotNull(sessions.Saved);
        Assert.Equal(AuthStatus.SignedOut, app.Store.Value.Auth);
    }

    [Fact]
    public async Task Logout_clears_the_session_even_when_the_engine_fails()
    {
        var sessions = new MemorySessions();
        var app = new AppController(new FailingLogoutEngine(), sessions);
        await app.Login("a.org", "x", "1");
        await Assert.ThrowsAsync<InvalidOperationException>(app.Logout);
        Assert.Null(sessions.Saved);
        Assert.Equal(AuthStatus.SignedOut, app.Store.Value.Auth);
    }

    private sealed class FailingLogoutEngine : IAuthEngine {
        public Task<Session> LoginWithPassword(string homeserver,
            string username, string password)
        {
            return Task.FromResult(new Session(homeserver,
                $"@{username}:{homeserver}", "D", "t"));
        }

        public Task<Session> Register(string h, string u, string p, string? t)
        {
            return LoginWithPassword(h, u, p);
        }

        public Task Restore(Session session)
        {
            return Task.CompletedTask;
        }

        public Task Logout()
        {
            throw new InvalidOperationException("network");
        }
    }

    // The zoom trial of state.test.ts: not a preference, undone by itself, kept only when kept.
    [Fact]
    public async Task
        A_zoom_being_tried_is_never_saved_is_undone_by_itself_and_kept_only_when_kept()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var prefs = new MemoryPreferences();
        var app = new AppController(new FakeEngine(), new MemorySessions(),
            prefs, clock);
        await app.Bootstrap();

        app.TryZoom(2);
        Assert.Equal(1, app.Store.Value.ZoomTrial!.From);
        Assert.Equal(2, app.Store.Value.ZoomTrial!.To);
        // What is kept is untouched.
        Assert.Equal(1, app.Store.Value.Prefs.UiScale);

        // Anything else saved meanwhile does not carry the trial with it.
        app.SetPreferences(p => p with {
            Locale = "zh-CN"
        });
        Assert.Equal(1, prefs.Saved!.UiScale);

        // Not kept: it goes back by itself when the time is up, and nothing more was written.
        var saves = prefs.Saves;
        clock.Advance(AppController.ZoomTrialTime +
                      TimeSpan.FromMilliseconds(10));
        Assert.Null(app.Store.Value.ZoomTrial);
        Assert.Equal(saves, prefs.Saves);

        // Kept: saved, and the timer no longer ends anything.
        app.TryZoom(1.5);
        app.KeepZoom();
        Assert.Null(app.Store.Value.ZoomTrial);
        Assert.Equal(1.5, app.Store.Value.Prefs.UiScale);
        Assert.Equal(1.5, prefs.Saved!.UiScale);

        // Choosing the size that is kept ends a trial; going back does too.
        app.TryZoom(2);
        app.TryZoom(1.5);
        Assert.Null(app.Store.Value.ZoomTrial);
        app.TryZoom(2);
        app.RevertZoom();
        Assert.Null(app.Store.Value.ZoomTrial);
        Assert.Equal(1.5, app.Store.Value.Prefs.UiScale);
    }

    [Fact]
    public async Task A_new_trial_replaces_the_one_before_and_its_timer()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var app = new AppController(new FakeEngine(), new MemorySessions(),
            null, clock);
        await app.Bootstrap();
        app.TryZoom(2);
        clock.Advance(TimeSpan.FromSeconds(10));
        app.TryZoom(1.25);
        // The first timer would end the second trial at 15 s from the first start; the second has its own 15 s.
        clock.Advance(TimeSpan.FromSeconds(7));
        Assert.Equal(1.25, app.Store.Value.ZoomTrial!.To);
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Null(app.Store.Value.ZoomTrial);
    }

    [Fact]
    public void
        An_opened_chat_gives_its_row_the_newest_message_when_the_engine_had_none()
    {
        IReadOnlyList<RoomSummary> rooms = [
            new RoomSummary {
                Id = "!a",
                Name = "A",
                LastActivityTs = 5,
                LastMessage = "kept"
            },
            new RoomSummary {
                Id = "!b",
                Name = "B"
            },
        ];
        IReadOnlyList<TimelineItem> items = [
            new TimelineItem {
                Id = "1",
                Body = "old",
                SenderName = "Ann",
                Ts = 100
            },
            new TimelineItem {
                Id = "d",
                Kind = TimelineKind.Date,
                Ts = 200
            },
            new TimelineItem {
                Id = "2",
                Body = "newest",
                SenderName = "Ann",
                Ts = 300
            },
        ];
        var done = AppController.WithPreview(rooms, "!b", items);
        Assert.Equal("!b", done[0].Id);
        Assert.Equal(("newest", "Ann", 300L),
            (done[0].LastMessage, done[0].LastSender, done[0].LastActivityTs));
        Assert.Equal("kept",
            AppController.WithPreview(rooms, "!a", items)[0].LastMessage);
        Assert.Same(rooms, AppController.WithPreview(rooms, "!b", []));
        var joined = AppController.WithPreview(rooms, "!b", [
            new TimelineItem {
                Id = "s",
                Kind = TimelineKind.Service,
                Body = "Ann joined",
                Ts = 400
            },
        ]);
        Assert.Equal(("Ann joined", true),
            (joined[0].LastMessage, joined[0].LastIsLine));
    }

    [Fact]
    public void A_room_is_read_at_once_and_a_room_with_nothing_unread_is_kept()
    {
        var rooms = new List<RoomSummary> {
            new() {
                Id = "!a",
                UnreadCount = 3,
                HighlightCount = 1,
                MarkedUnread = true,
            },
            new() {
                Id = "!b",
            },
        };
        var read = AppController.WithRead(rooms, "!a");
        Assert.Equal((0, 0, false), (read[0].UnreadCount,
            read[0].HighlightCount, read[0].MarkedUnread));
        Assert.Equal("!b", read[1].Id);
        Assert.Same(rooms, AppController.WithRead(rooms, "!b"));
        Assert.Same(rooms, AppController.WithRead(rooms, "!missing"));
    }

    [Fact]
    public void The_locale_follows_the_preferences_it_is_kept_with()
    {
        var state = new AppState();
        Assert.True(Strings.IsLocale(state.Locale));
        var chosen = state with {
            Prefs = new Preferences {
                Locale = "de"
            }
        };
        Assert.Equal("de", chosen.Locale);
        // A change of something else keeps it; an unknown one falls back.
        Assert.Equal("de", (chosen with {
            UserId = "@a:s"
        }).Locale);
        var unknown = chosen with {
            Prefs = new Preferences {
                Locale = "xx"
            }
        };
        Assert.True(Strings.IsLocale(unknown.Locale));
        Assert.NotEqual("xx", unknown.Locale);
    }

    private sealed class OAuthEngine : IAuthEngine {
        public Func<string, bool> Available = _ => true;
        public bool? StartedCreate;
        public int Starts;
        public int Aborts;
        public Func<string, Task<Session>>? OnComplete;

        public Task<Session> LoginWithPassword(string homeserver,
            string username, string password)
        {
            return Task.FromException<Session>(new Exception("not here"));
        }

        public Task<Session> Register(string homeserver, string username,
            string password, string? token)
        {
            return Task.FromException<Session>(new Exception("not here"));
        }

        public Task<bool> OAuthAvailable(string homeserver)
        {
            return Task.FromResult(Available(homeserver));
        }

        public Task<string> OAuthStart(string homeserver, string redirectUri,
            bool create)
        {
            Starts++;
            StartedCreate = create;
            return Task.FromResult("https://auth.example/authorize");
        }

        public Task<Session> OAuthComplete(string callbackUrl)
        {
            return OnComplete != null
                ? OnComplete(callbackUrl)
                : Task.FromResult(new Session("https://m.example",
                    "@me:m.example", "DEV", "tok", "{}"));
        }

        public Task OAuthAbort()
        {
            Aborts++;
            return Task.CompletedTask;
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

    private sealed class FakeBrowser : IOAuthBrowser {
        public string RedirectUri => "http://127.0.0.1:4321/oauth/callback";
        public readonly List<bool> Cancelled = [];

        public Func<Func<Task<string>>, CancellationToken, Task<string>> Run =
            async (start, _) =>
                await start() + "?code=c&state=s1&redirect=" +
                Uri.EscapeDataString("http://127.0.0.1:4321/oauth/callback");

        public Task<string> Authorize(Func<Task<string>> start,
            CancellationToken cancel)
        {
            return Run(start, cancel);
        }
    }

    [Fact]
    public async Task
        Browser_sign_in_checks_the_server_and_signs_in_with_the_callback()
    {
        var engine = new OAuthEngine {
            Available = h => h == "m.example"
        };
        var browser = new FakeBrowser();
        var sessions = new MemorySessions();
        var prefs = new MemoryPreferences();
        var app = new AppController(engine, sessions, prefs,
            oauthBrowser: browser);
        await app.Bootstrap();
        await app.CheckOAuth("m.example");
        Assert.True(app.Store.Value.OAuthAvailable);
        await app.CheckOAuth("other.example");
        Assert.False(app.Store.Value.OAuthAvailable);

        await app.OAuthLogin(" m.example ");
        Assert.Equal(AuthStatus.SignedIn, app.Store.Value.Auth);
        Assert.Equal("@me:m.example", app.Store.Value.UserId);
        Assert.False(app.Store.Value.OAuthWaiting);
        Assert.Equal(1, engine.Starts);
        Assert.False(engine.StartedCreate);
        Assert.Equal("@me:m.example", sessions.Saved!.UserId);
        Assert.Equal("m.example", prefs.Saved!.LastHomeserver);

        await app.Logout();
        await app.OAuthLogin("m.example", true);
        Assert.True(engine.StartedCreate);
        Assert.Equal(AuthStatus.SignedIn, app.Store.Value.Auth);
    }

    [Fact]
    public async Task Browser_sign_in_can_be_cancelled_silently()
    {
        var engine = new OAuthEngine();
        var waiting = new TaskCompletionSource<string>();
        var browser = new FakeBrowser {
            Run = (start, cancel) => {
                _ = start();
                cancel.Register(() =>
                    waiting.TrySetCanceled(cancel));
                return waiting.Task;
            },
        };
        var app = new AppController(engine, new MemorySessions(),
            oauthBrowser: browser);
        await app.Bootstrap();
        var login = app.OAuthLogin("m.example");
        Assert.Equal(AuthStatus.SigningIn, app.Store.Value.Auth);
        Assert.True(app.Store.Value.OAuthWaiting);
        app.CancelOAuth();
        await login;
        Assert.Equal(AuthStatus.SignedOut, app.Store.Value.Auth);
        Assert.Null(app.Store.Value.AuthError);
        Assert.False(app.Store.Value.OAuthWaiting);
        Assert.Equal(1, engine.Aborts);
    }

    [Fact]
    public async Task
        A_failed_browser_sign_in_says_why_and_tells_the_engine_to_give_it_up()
    {
        var engine = new OAuthEngine {
            OnComplete = _ => Task.FromException<Session>(
                new EngineException(EngineErrorCode.Forbidden,
                    "Account creation is disabled")),
        };
        var app = new AppController(engine, new MemorySessions(),
            oauthBrowser: new FakeBrowser());
        await app.Bootstrap();
        await app.OAuthLogin("m.example", true);
        Assert.Equal(AuthStatus.SignedOut, app.Store.Value.Auth);
        Assert.Equal("Account creation is disabled", app.Store.Value.AuthError);
        Assert.Equal(EngineErrorCode.Forbidden,
            app.Store.Value.AuthErrorCode);
        Assert.False(app.Store.Value.OAuthWaiting);
        Assert.Equal(1, engine.Aborts);
        Assert.Null(app.Store.Value.Prefs.LastHomeserver);
    }

    [Fact]
    public async Task Without_a_browser_there_is_no_browser_sign_in_to_offer()
    {
        var engine = new OAuthEngine();
        var app = new AppController(engine, new MemorySessions());
        await app.Bootstrap();
        await app.CheckOAuth("m.example");
        Assert.False(app.Store.Value.OAuthAvailable);
        await app.OAuthLogin("m.example");
        Assert.Equal(0, engine.Starts);
    }
}
