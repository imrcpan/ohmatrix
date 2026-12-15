using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using OhMatrix.Core.Calls;
using OhMatrix.Core.Model;

namespace OhMatrix.Core.Engine;

/// <summary>
/// The TURN servers the homeserver offers for calls (<c>/voip/turnServer</c>): none when it offers none, and a failure when it cannot be
/// asked, so the call can say that a network that needs a relay may not connect (<c>HttpTurnServers</c> of the TypeScript engine).
/// </summary>
public sealed class HttpTurnServers(
    Func<Session?> session,
    HttpClient? http = null,
    TimeSpan? deadline = null) {
    private readonly HttpClient web = http ?? new HttpClient();

    /// <summary>A homeserver that does not answer must not leave a call at "connecting" for ever: asking has a deadline.</summary>
    private readonly TimeSpan limit = deadline ?? TimeSpan.FromSeconds(10);

    public async Task<IReadOnlyList<IceServer>> Get()
    {
        var account = session();
        if (account == null)
            return [];
        using var deadline = new CancellationTokenSource(limit);
        try {
            var request = new HttpRequestMessage(
                HttpMethod.Get,
                account.Homeserver.TrimEnd('/') +
                "/_matrix/client/v3/voip/turnServer"
            );
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", account.AccessToken);
            using var response =
                await web.SendAsync(request, deadline.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    "the homeserver's TURN servers could not be asked: " +
                    $"HTTP {(int)response.StatusCode}");
            if (JsonNode.Parse(await response.Content.ReadAsStringAsync(
                    deadline.Token)) is not JsonObject body
                || body["uris"] is not JsonArray uris)
                throw new InvalidOperationException(
                    "the homeserver's TURN servers cannot be read");
            var urls = uris.Select(u => (string?)u)
                .Where(u => !string.IsNullOrEmpty(u))
                .Select(u => u!).ToList();
            if (urls.Count == 0)
                return [];
            return [
                new IceServer(urls, (string?)body["username"],
                    (string?)body["password"])
            ];
        } catch (OperationCanceledException e) when (deadline
                                                         .IsCancellationRequested) {
            throw new InvalidOperationException(
                "the homeserver's TURN servers could not be asked: " +
                $"no answer after {limit.TotalSeconds:0} s", e);
        } catch (Exception e) when (e is HttpRequestException
                                        or System.Text.Json.JsonException) {
            throw new InvalidOperationException(
                "the homeserver's TURN servers could not be asked: " +
                e.Message, e);
        }
    }
}
