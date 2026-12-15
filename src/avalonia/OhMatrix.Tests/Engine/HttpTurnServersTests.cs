using System.Net;
using System.Text;
using OhMatrix.Core.Engine;
using OhMatrix.Core.Model;
using Xunit;

namespace OhMatrix.Tests.Engine;

public class HttpTurnServersTests {
    private sealed class Handler((HttpStatusCode, string) answer)
        : HttpMessageHandler {
        public readonly List<string> Seen = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Seen.Add(request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer tok",
                request.Headers.Authorization!.ToString());
            return Task.FromResult(new HttpResponseMessage(answer.Item1) {
                Content = new StringContent(answer.Item2, Encoding.UTF8,
                    "application/json")
            });
        }
    }

    private static readonly Session Me = new("https://hs.example/", "@me:hs",
        "D1", "tok");

    private static HttpTurnServers Make(Handler handler)
    {
        return new HttpTurnServers(() => Me, new HttpClient(handler));
    }

    [Fact]
    public async Task The_relay_servers_of_the_homeserver_are_read()
    {
        var servers = await Make(new Handler((HttpStatusCode.OK, """
            {"username":"u","password":"p",
             "uris":["turn:turn.example:3478?transport=udp"]}
            """))).Get();
        var server = Assert.Single(servers);
        Assert.Equal(["turn:turn.example:3478?transport=udp"], server.Urls);
        Assert.Equal(("u", "p"), (server.Username, server.Credential));
    }

    [Fact]
    public async Task A_homeserver_that_offers_none_is_no_failure()
    {
        var handler = new Handler((HttpStatusCode.OK, """{"uris":[]}"""));
        Assert.Empty(await Make(handler).Get());
        Assert.Equal("/_matrix/client/v3/voip/turnServer",
            Assert.Single(handler.Seen));
    }

    [Fact]
    public async Task A_question_that_is_refused_is_a_failure()
    {
        var servers = Make(new Handler((HttpStatusCode.Forbidden,
            """{"errcode":"M_FORBIDDEN"}""")));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            servers.Get());
        Assert.Equal(
            "the homeserver's TURN servers could not be asked: HTTP 403",
            e.Message);
    }

    [Fact]
    public async Task An_answer_that_cannot_be_read_is_a_failure()
    {
        var servers = Make(new Handler((HttpStatusCode.OK, "not json")));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            servers.Get());
        Assert.StartsWith(
            "the homeserver's TURN servers could not be asked: ",
            e.Message);
    }

    private sealed class Silent : HttpMessageHandler {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            // A homeserver that has the request and does not answer.
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task
        A_homeserver_that_does_not_answer_is_a_failure_at_the_deadline()
    {
        var servers = new HttpTurnServers(() => Me,
            new HttpClient(new Silent()), TimeSpan.FromMilliseconds(100));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            servers.Get());
        Assert.StartsWith(
            "the homeserver's TURN servers could not be asked: no answer",
            e.Message);
    }

    [Fact]
    public async Task No_session_asks_nothing()
    {
        var handler = new Handler((HttpStatusCode.OK, "{}"));
        var servers = new HttpTurnServers(() => null,
            new HttpClient(handler));
        Assert.Empty(await servers.Get());
        Assert.Empty(handler.Seen);
    }
}
