using OhMatrix.Core.Model;

namespace OhMatrix.Core.State;

/// <summary>Keeps the session of the account across runs (<c>SessionStore</c> of the TypeScript core).</summary>
public interface ISessionStore {
    Task<Session?> Load();
    Task Save(Session session);
    Task Clear();
}

/// <summary>Keeps the preferences across runs (<c>PreferencesStore</c> of the TypeScript core).</summary>
public interface IPreferencesStore {
    Task<Preferences> Load();
    Task Save(Preferences preferences);
}

/// <summary>
/// Signing in with the browser through the server's OAuth authorization server (<c>PlatformServices.oauth</c> of the TypeScript core): opens
/// the page in the system browser and gives back the URL the authorization server sends it to.
/// </summary>
public interface IOAuthBrowser {
    /// <summary>The URI the authorization server sends the browser back to (a loopback address of this app).</summary>
    string RedirectUri { get; }

    /// <summary>
    /// Opens the sign-in page in the browser and resolves with the callback URL. <paramref name="start"/> gives the address once the app is
    /// registered with the server; <paramref name="cancel"/> stops waiting when the person gives up.
    /// </summary>
    Task<string> Authorize(Func<Task<string>> start, CancellationToken cancel);
}
