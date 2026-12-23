using OhMatrix.Core.Model;

namespace OhMatrix.Core.State;

/// <summary>The part of an engine that signs in and out (<c>AuthApi</c> of the TypeScript core). Failures are <see cref="EngineException"/>.</summary>
public interface IAuthEngine {
    Task<Session> LoginWithPassword(string homeserver, string username,
        string password);

    /// <summary>
    /// Creates an account with a username and a password and signs in as it. Only servers that need nothing more can be registered on: any other
    /// is <see cref="EngineErrorCode.Unsupported"/>, one with registration closed is <see cref="EngineErrorCode.Forbidden"/>, a taken name is
    /// <see cref="EngineErrorCode.Conflict"/>, and a server that wants a registration token says <see cref="EngineErrorCode.TokenRequired"/> or
    /// <see cref="EngineErrorCode.TokenInvalid"/>.
    /// </summary>
    Task<Session> Register(string homeserver, string username, string password,
        string? token);

    /// <summary>Whether the homeserver offers sign-in through an OAuth authorization server (MSC2961).</summary>
    Task<bool> OAuthAvailable(string homeserver) => Task.FromResult(false);

    /// <summary>
    /// Starts a browser sign-in: registers the app with the server's authorization server (by dynamic client registration, with the app's
    /// website) and gives the page to open. The sign-in stays pending on the engine until <see cref="OAuthComplete"/> finishes it or
    /// <see cref="OAuthAbort"/> gives it up. <paramref name="create"/> opens account creation on the authorization server.
    /// </summary>
    Task<string> OAuthStart(string homeserver, string redirectUri,
        bool create) => Task.FromException<string>(Unsupported);

    /// <summary>Finishes the pending browser sign-in with the URL the authorization server sent the browser back to, and signs in with it.</summary>
    Task<Session> OAuthComplete(string callbackUrl) =>
        Task.FromException<Session>(Unsupported);

    /// <summary>Gives up the pending browser sign-in, if there is one.</summary>
    Task OAuthAbort() => Task.CompletedTask;

    private static EngineException Unsupported => new(
        EngineErrorCode.Unsupported,
        "Browser sign-in is not available here."
    );

    Task Restore(Session session);
    Task Logout();
}
