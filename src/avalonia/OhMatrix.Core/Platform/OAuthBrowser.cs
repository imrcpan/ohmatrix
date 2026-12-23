using System.Net;
using System.Net.Sockets;
using System.Text;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Infra.Logging;

namespace OhMatrix.Core.Platform;

/// <summary>
/// A browser sign-in with a loopback callback (RFC 8252): a listener on 127.0.0.1 at a free port is the redirect URI, and the system browser
/// opens at the authorization page. The page the browser lands on after the sign-in is answered here with a short "return to the app".
/// </summary>
public sealed class OAuthBrowser : IOAuthBrowser, IDisposable {
    private static readonly Logger logger = Logger.GetDefault();

    private const string CallbackPath = "/oauth/callback";

    private const string Page = """
                                <!doctype html>
                                <html lang="en">
                                <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
                                <title>OhMatrix</title>
                                <style>
                                body { margin: 0; min-height: 100vh; display: grid; place-items: center; font: 16px system-ui, sans-serif;
                                       background: #f4f4f5; color: #18181b; }
                                @media (prefers-color-scheme: dark) { body { background: #141414; color: #f4f4f5; } }
                                </style></head>
                                <body><p>Return to OhMatrix to finish signing in.</p></body>
                                </html>
                                """;

    private readonly TcpListener listener;
    private readonly Action<string> open;
    private readonly string origin;

    /// <param name="open">Opens an address in the browser; the system browser when not given (tests give their own).</param>
    public OAuthBrowser(Action<string>? open = null)
    {
        this.open = open ?? OpenInSystemBrowser;
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        origin = $"http://127.0.0.1:{port}";
        RedirectUri = origin + CallbackPath;
    }

    public string RedirectUri { get; }

    public async Task<string> Authorize(Func<Task<string>> start,
        CancellationToken cancel)
    {
        var url = await start();
        try {
            open(url);
        } catch (EngineException) {
            throw;
        } catch (Exception e) {
            logger.Exception("OAuthBrowser", e);
            throw new EngineException(EngineErrorCode.Unknown,
                "The browser could not be opened.", e);
        }

        return await WaitForCallback(cancel);
    }

    private static void OpenInSystemBrowser(string url)
    {
        using var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo(url) {
                UseShellExecute = true
            });
    }

    private async Task<string> WaitForCallback(CancellationToken cancel)
    {
        while (true) {
            using var connection = await listener.AcceptTcpClientAsync(cancel);
            var stream = connection.GetStream();
            try {
                var target = await ReadTarget(stream, cancel);
                if (target == null)
                    continue;
                var uri = new Uri(origin + target);
                if (uri.AbsolutePath != CallbackPath) {
                    await Respond(stream, "404 Not Found", "Not found",
                        cancel);
                    continue;
                }

                await Respond(stream, "200 OK", Page, cancel);
                return origin + target;
            } catch (IOException e) {
                // The browser closed the connection before asking in full (a preconnect, a cancelled page): not the callback.
                logger.Exception("OAuthBrowser", e);
            } catch (OperationCanceledException) {
                throw;
            }
        }
    }

    private static async Task<string?> ReadTarget(Stream stream,
        CancellationToken cancel)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, false,
            1024, leaveOpen: true);
        var line = await reader.ReadLineAsync(cancel);
        if (line == null)
            return null;
        var parts = line.Split(' ');
        return parts.Length >= 2 && parts[1].StartsWith('/') ? parts[1] : null;
    }

    private static async Task Respond(Stream stream, string status,
        string body, CancellationToken cancel)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {bytes.Length}\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(head, cancel);
        await stream.WriteAsync(bytes, cancel);
        await stream.FlushAsync(cancel);
    }

    public void Dispose()
    {
        listener.Stop();
    }
}
