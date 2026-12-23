using System.Net;
using OhMatrix.Core.Model;
using OhMatrix.Core.Platform;
using Xunit;

namespace OhMatrix.Tests.Platform;

public class OAuthBrowserTests {
    [Fact]
    public async Task
        The_callback_reaches_the_app_and_returns_the_url_with_its_code()
    {
        var opened = new TaskCompletionSource<string>();
        string? redirect = null;
        using var browser = new OAuthBrowser(url => {
            opened.TrySetResult(url);
            _ = Task.Run(async () => {
                using var http = new HttpClient();
                using var _ = await http.GetAsync(
                    redirect + "?code=abc&state=s1");
            });
        });
        redirect = browser.RedirectUri;
        Assert.Matches(@"^http://127\.0\.0\.1:\d+/oauth/callback$",
            browser.RedirectUri);

        var callback = await browser.Authorize(
            () => Task.FromResult("https://auth.example/authorize"),
            CancellationToken.None);
        Assert.Equal("https://auth.example/authorize", await opened.Task);
        Assert.Equal(redirect + "?code=abc&state=s1", callback);
    }

    [Fact]
    public async Task
        Other_requests_are_answered_not_found_and_waiting_goes_on()
    {
        string? redirect = null;
        using var browser = new OAuthBrowser(url => {
            _ = Task.Run(async () => {
                using var http = new HttpClient();
                using var other =
                    await http.GetAsync(redirect + "/favicon.ico");
                Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
                using var res = await http.GetAsync(
                    redirect + "?code=c&state=s");
            });
        });
        redirect = browser.RedirectUri;
        var callback = await browser.Authorize(
            () => Task.FromResult("https://auth.example/authorize"),
            CancellationToken.None);
        Assert.Equal(redirect + "?code=c&state=s", callback);
    }

    [Fact]
    public async Task Cancelling_stops_waiting_for_the_callback()
    {
        using var browser = new OAuthBrowser(url => {
        });
        using var cancel = new CancellationTokenSource();
        var wait = browser.Authorize(
            () => Task.FromResult("https://auth.example/authorize"),
            cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Fact]
    public async Task A_browser_that_cannot_open_says_so()
    {
        using var browser = new OAuthBrowser(url => throw new Exception("no"));
        var e = await Assert.ThrowsAsync<EngineException>(() =>
            browser.Authorize(() => Task.FromResult("https://auth.example/a"),
                CancellationToken.None));
        Assert.Equal(EngineErrorCode.Unknown, e.Code);
    }
}
