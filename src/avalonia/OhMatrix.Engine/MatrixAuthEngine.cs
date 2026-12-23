#if OHMATRIX_NATIVE_SDK
using System.Text;
using System.Text.Json.Nodes;
using OhMatrix.Core.Engine;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Infra.Logging;
using uniffi.matrix_sdk_ffi;
using JsonValue = System.Text.Json.Nodes.JsonValue;
using Session = OhMatrix.Core.Model.Session;
using SdkSession = uniffi.matrix_sdk_ffi.Session;

namespace OhMatrix.Engine;

/// <summary>The sign-in part of the engine over the Matrix SDK (<c>auth</c> of <c>RustEngineCore</c>): the client it makes is kept for the rest of the engine.</summary>
public sealed class MatrixAuthEngine(
    string dataDirectory,
    HttpClient? http = null) : IAuthEngine {
    private static readonly Logger logger = Logger.GetDefault();

    private const string DeviceName = "OhMatrix Desktop";

    /// <summary>The name an OAuth authorization server shows for the app (dynamic client registration's <c>client_name</c>).</summary>
    private const string OAuthClientName = "OhMatrix";

    /// <summary>The app's website, the <c>client_uri</c> of its OAuth client registration.</summary>
    private const string OAuthClientUri = "https://ohmatrix.org";

    private readonly HttpClient web = http ?? new HttpClient();

    // The browser sign-in waiting for its callback: the SDK keeps the login on its client until it is finished or given up.
    private Client? oauthClient;
    private uniffi.matrix_sdk.OAuthAuthorizationData? oauthAuth;

    /// <summary>The signed-in client, or null.</summary>
    public Client? Client { get; private set; }

    /// <summary>
    /// Raised whenever <see cref="Client"/> is set or cleared, after the change:
    /// what was made for the old client is released by whoever keeps it.
    /// </summary>
    public event System.Action? ClientChanged;

    private void SetClient(Client? client)
    {
        Client = client;
        ClientChanged?.Invoke();
    }

    /// <summary>The session of the client now (its token may have been renewed), or null when signed out.</summary>
    public Session? CurrentSession =>
        Client != null ? ToSession(Client.Session()) : null;

    public async Task<Session> LoginWithPassword(string homeserver,
        string username,
        string password)
    {
        try {
            var url = await HomeserverAddress.Resolve(homeserver, web);
            DropStore();
            return await WithFreshStoreOnMismatch(async () => {
                var client = await MakeClient(url);
                await client.Login(username, password, DeviceName, null);
                SetClient(client);
                return ToSession(client.Session());
            });
        } catch (Exception e) when (e is not EngineException) {
            throw Translate(e);
        }
    }

    public async Task<Session> Register(string homeserver, string username,
        string password,
        string? token)
    {
        try {
            var url = await HomeserverAddress.Resolve(homeserver, web);
            var transport = new HttpRegisterTransport(web, url);
            var res = await Registration.Run(
                transport,
                new JsonObject {
                    ["username"] = username,
                    ["password"] = password,
                    ["initial_device_display_name"] = DeviceName,
                },
                token
            );
            var userId = Text(res.Body, "user_id");
            var deviceId = Text(res.Body, "device_id");
            var accessToken = Text(res.Body, "access_token");
            if (userId == null || deviceId == null || accessToken == null) {
                throw new EngineException(
                    EngineErrorCode.Unknown,
                    "The server did not sign the new account in."
                );
            }

            var session = new Session(url, userId, deviceId, accessToken);
            DropStore();
            await Restore(session);
            return session;
        } catch (Exception e) when (e is not EngineException) {
            throw Translate(e);
        }
    }

    /// <summary>Whether the homeserver offers sign-in through an OAuth authorization server (MSC2961).</summary>
    public async Task<bool> OAuthAvailable(string homeserver)
    {
        try {
            var url = await HomeserverAddress.Resolve(homeserver, web);
            using var res = await web.GetAsync(
                url.TrimEnd('/') + "/_matrix/client/v1/auth_metadata");
            if (!res.IsSuccessStatusCode)
                return false;
            var meta = JsonNode.Parse(
                await res.Content.ReadAsStringAsync()) as JsonObject;
            return meta != null && Text(meta, "issuer") != null &&
                   Text(meta, "authorization_endpoint") != null;
        } catch (Exception e) {
            logger.Exception("MatrixAuthEngine", e);
            return false;
        }
    }

    public async Task<string> OAuthStart(string homeserver, string redirectUri,
        bool create)
    {
        try {
            var url = await HomeserverAddress.Resolve(homeserver, web);
            await AbortPendingOAuth();
            DropStore();
            var client = await MakeClient(url);
            try {
                // Dynamic registration: the app's name and website are all the server needs to know of it.
                var auth = await client.UrlForOauth(
                    new OAuthConfiguration(
                        OAuthClientName,
                        redirectUri,
                        OAuthClientUri,
                        null,
                        null,
                        null,
                        new Dictionary<string, string>()
                    ),
                    create ? new OAuthPrompt.Create() : null,
                    null,
                    null,
                    null
                );
                oauthClient = client;
                oauthAuth = auth;
                return auth.LoginUrl();
            } catch {
                client.Dispose();
                throw;
            }
        } catch (Exception e) when (e is not EngineException) {
            throw Translate(e);
        }
    }

    public async Task<Session> OAuthComplete(string callbackUrl)
    {
        try {
            var client = oauthClient;
            var auth = oauthAuth;
            oauthClient = null;
            oauthAuth = null;
            if (client == null || auth == null)
                throw new EngineException(EngineErrorCode.Unknown,
                    "No browser sign-in is in progress.");
            try {
                await client.LoginWithOauthCallback(callbackUrl);
            } catch {
                try {
                    await client.AbortOauthAuth(auth);
                } catch (Exception abortError) {
                    logger.Exception("MatrixAuthEngine", abortError);
                }

                auth.Dispose();
                client.Dispose();
                throw;
            }

            auth.Dispose();
            SetClient(client);
            return ToSession(client.Session());
        } catch (Exception e) when (e is not EngineException) {
            throw Translate(e);
        }
    }

    public Task OAuthAbort()
    {
        return AbortPendingOAuth();
    }

    private async Task AbortPendingOAuth()
    {
        var client = oauthClient;
        var auth = oauthAuth;
        oauthClient = null;
        oauthAuth = null;
        if (auth != null && client != null) {
            try {
                await client.AbortOauthAuth(auth);
            } catch (Exception e) {
                logger.Exception("MatrixAuthEngine", e);
            }
        }

        auth?.Dispose();
        client?.Dispose();
    }

    public async Task Restore(Session session)
    {
        try {
            await WithFreshStoreOnMismatch(async () => {
                var client = await MakeClient(session.Homeserver);
                await client.RestoreSession(FromSession(session));
                SetClient(client);
                return true;
            });
        } catch (Exception e) when (e is not EngineException) {
            throw Translate(e);
        }
    }

    // The store of the SDK can hold the keys of another device than the one
    // that is being signed in or restored ("the account in the store doesn't
    // match the account in the constructor"). The person cannot do anything
    // about that, so it is not shown: it is logged, the store is cleared and
    // the work is done again on a new one.
    private async Task<T> WithFreshStoreOnMismatch<T>(Func<Task<T>> work)
    {
        try {
            return await work();
        } catch (Exception e) when (IsStoreMismatch(e)) {
            logger.Warn(
                $"The crypto store belongs to another device, it is cleared: {e.Message}");
            DropStore();
            return await work();
        }
    }

    internal static bool IsStoreMismatch(Exception e)
    {
        var text = e.ToString();
        return text.Contains("MismatchedAccount",
                   StringComparison.Ordinal) ||
               text.Contains(
                   "doesn't match the account in the constructor",
                   StringComparison.Ordinal);
    }

    public async Task Logout()
    {
        var client = Client;
        SetClient(null);
        if (client == null)
            return;
        try {
            await client.Logout();
        } catch (Exception e) {
            // The device is forgotten here either way; a server that cannot be asked keeps it until the person removes it.
            if (e is not (ClientException or ClientBuildException))
                throw;
        } finally {
            client.Dispose();
        }
    }

    // A new sign-in is a new device, and the store of the SDK keeps the
    // keys of the device it was made for: of one that was signed out, or
    // whose sign-in did not end, it refuses the new one ("the account in
    // the store doesn't match the account in the constructor"). What is
    // there belongs to no session that is kept, so it goes. A restore needs
    // the store and does not come here.
    private void DropStore()
    {
        Client?.Dispose();
        SetClient(null);
        var folder = Path.Combine(dataDirectory, "sdk");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
    }

    private async Task<Client> MakeClient(string homeserverUrl)
    {
        // A big room on another server makes the homeserver do the join over
        // there first, which can take well over the 30 seconds a request is
        // given: it answers the app only when it is done, and an app that gave
        // up before would see a failure for a room it did join. The app waits
        // as long as it takes, as the Rust engine does.
        const ulong timeout = 7UL * 24 * 3600 * 1000;
        return await new ClientBuilder()
            .HomeserverUrl(homeserverUrl)
            .RequestConfig(new RequestConfig(null, timeout, null, null))
            .SlidingSyncVersionBuilder(SlidingSyncVersionBuilder.DiscoverNative)
            .SessionPaths(
                Path.Combine(dataDirectory, "sdk", "data"),
                Path.Combine(dataDirectory, "sdk", "cache")
            )
            .Build();
    }

    // Everything the SDK needs to restore the session that our own fields do not hold (the refresh token of a password session, and
    // of an OAuth one also the client and token data) is kept in Session.Native, as JSON. A session saved before that (a plain
    // refresh token) is still read.
    private static Session ToSession(SdkSession s)
    {
        var extra = new JsonObject();
        if (s.RefreshToken != null)
            extra["refreshToken"] = s.RefreshToken;
        if (s.OauthData != null)
            extra["oauthData"] = s.OauthData;
        return new Session(s.HomeserverUrl, s.UserId, s.DeviceId, s.AccessToken,
            extra.ToJsonString());
    }

    private static SdkSession FromSession(Session s)
    {
        string? refreshToken = null;
        string? oauthData = null;
        if (s.Native != null) {
            JsonObject? extra = null;
            try {
                extra = JsonNode.Parse(s.Native) as JsonObject;
            } catch (System.Text.Json.JsonException e) {
                logger.Exception("MatrixAuthEngine", e);
            }

            if (extra != null) {
                refreshToken = Text(extra, "refreshToken");
                oauthData = Text(extra, "oauthData");
            } else {
                refreshToken =
                    s.Native; // saved by an earlier version: the refresh token itself
            }
        }

        return new SdkSession(
            s.AccessToken,
            refreshToken,
            s.UserId,
            s.DeviceId,
            s.Homeserver,
            oauthData,
            SlidingSyncVersion.Native
        );
    }

    private static string? Text(JsonObject body, string key)
    {
        return body[key] is JsonValue v && v.TryGetValue<string>(out var s)
            ? s
            : null;
    }

    // Failures that happen in the ordinary run and are dealt with by their
    // callers: they are logged on one line, without the stack.
    private static bool IsExpected(Exception e)
    {
        var said = e.Message;
        return said.Contains("M_FORBIDDEN") ||
               said.Contains("Cannot find any thumbnails") ||
               said.Contains("Failed retrieving user identity");
    }

    /// <summary>What the SDK threw, as the one error type of an engine.</summary>
    public static EngineException Translate(Exception e)
    {
        if (IsExpected(e))
            logger.Warn($"Engine error: {e.GetType().Name}: {e.Message}");
        else
            logger.Error($"Engine error: {e}");
        switch (e) {
            case ClientException.MatrixApi api: {
                var kind = api.kind switch {
                    ErrorKind.UnknownToken => "UnknownToken",
                    ErrorKind.MissingToken => "MissingToken",
                    ErrorKind.Forbidden => "Forbidden",
                    ErrorKind.LimitExceeded => "LimitExceeded",
                    ErrorKind.NotFound => "NotFound",
                    ErrorKind.UserInUse => "UserInUse",
                    ErrorKind.RoomInUse => "RoomInUse",
                    ErrorKind.Unrecognized => "Unrecognized",
                    _ => null,
                };
                return new EngineException(
                    ErrorMapping.Map(kind, api.code, true, api.msg),
                    api.msg,
                    e
                );
            }
            case ClientException.Generic generic:
                return new EngineException(
                    ErrorMapping.Map(null, null, false,
                        $"{generic.msg} {generic.details}"),
                    generic.msg,
                    e
                );
            default:
                return new EngineException(
                    ErrorMapping.Map(null, null, false, e.Message),
                    e.Message,
                    e
                );
        }
    }

    private sealed class HttpRegisterTransport(
        HttpClient http,
        string homeserver)
        : IRegisterTransport {
        public async Task<RegisterReply> Post(JsonObject body)
        {
            try {
                using var content = new StringContent(
                    body.ToJsonString(),
                    Encoding.UTF8,
                    "application/json"
                );
                using var res = await http.PostAsync(
                    homeserver.TrimEnd('/') + "/_matrix/client/v3/register",
                    content
                );
                JsonObject json;
                try {
                    json =
                        JsonNode.Parse(await res.Content.ReadAsStringAsync()) as
                            JsonObject
                        ?? new JsonObject();
                } catch (System.Text.Json.JsonException e) {
                    logger.Exception("MatrixAuthEngine", e);
                    json = new JsonObject();
                }

                return new RegisterReply((int)res.StatusCode, json);
            } catch (HttpRequestException e) {
                throw new EngineException(EngineErrorCode.Network, e.Message,
                    e);
            } catch (TaskCanceledException e) {
                throw new EngineException(EngineErrorCode.Network, e.Message,
                    e);
            }
        }
    }
}
#endif
