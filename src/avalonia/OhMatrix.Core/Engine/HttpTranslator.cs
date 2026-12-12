using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Infra.Logging;

namespace OhMatrix.Core.Engine;

/// <summary>
/// Translation with an LLM API (<c>translateMessage.ts</c> of the React Native app): OpenAI Chat Completions, OpenAI Responses or Anthropic
/// Messages, asked the same thing in the same words.
/// </summary>
public sealed partial class HttpTranslator(HttpClient? http = null)
    : ITranslator {
    private static readonly Logger logger = Logger.GetDefault();

    /// <summary>What the model answers when the message needs no translation.</summary>
    public const string Same = "[[SAME]]";

    private readonly HttpClient web = http ?? new HttpClient();

    public async Task<string?> Translate(string text,
        TranslationProvider provider, string target)
    {
        var answer = provider.Kind switch {
            TranslationKinds.OpenAiChat => await OpenAiChat(text, provider,
                target),
            TranslationKinds.OpenAiResponses => await OpenAiResponses(text,
                provider, target),
            TranslationKinds.AnthropicMessages => await Anthropic(text,
                provider, target),
            _ => throw new TranslationException(
                $"Unknown provider type: {provider.Kind}"),
        };
        // Null: the message is already in the target language, so there is no translation to show.
        return answer.Contains(Same, StringComparison.Ordinal) ||
               answer.Trim() == text.Trim()
            ? null
            : answer;
    }

    /// <summary>The instruction given to the model: translate, say nothing else, leave the markup alone.</summary>
    public static string System(string target)
    {
        return $"Translate the following message to {target}. " +
               $"If the message is already written in that language, output exactly {Same} and nothing else. " +
               "Otherwise output only the translated text, with no introduction, explanation, or quotation marks around it. " +
               "Preserve markdown formatting (bold, italic, code spans, code blocks), URLs, " +
               "and Matrix user mentions such as @alice:matrix.org exactly as they appear in the input.";
    }

    /// <summary>A base address as people type it: <c>token.xdm.one</c>, <c>https://host/</c> and <c>https://host/v1</c> all become <c>https://host</c>.</summary>
    public static string NormalizeBase(string? raw, string fallback)
    {
        var b = (raw ?? "").Trim();
        if (b.Length == 0)
            return fallback;
        if (!Scheme().IsMatch(b))
            b = "https://" + b;
        b = b.TrimEnd('/');
        return b.EndsWith("/v1", StringComparison.Ordinal) ? b[..^3] : b;
    }

    [GeneratedRegex("^https?://", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();

    private Task<string> OpenAiChat(string text, TranslationProvider p,
        string target)
    {
        var body = new JsonObject {
            ["model"] = p.Model is { Length: > 0 } ? p.Model : "gpt-4o-mini",
            ["messages"] = new JsonArray(
                new JsonObject {
                    ["role"] = "system",
                    ["content"] = System(target)
                },
                new JsonObject {
                    ["role"] = "user",
                    ["content"] = text
                }),
            ["max_tokens"] = 2048,
        };
        return Post("OpenAI Chat", p, "https://api.openai.com",
            "/v1/chat/completions", body,
            r => r["choices"]?[0]?["message"]?["content"]?.GetValue<string>());
    }

    private Task<string> OpenAiResponses(string text, TranslationProvider p,
        string target)
    {
        var body = new JsonObject {
            ["model"] = p.Model is { Length: > 0 } ? p.Model : "gpt-4o-mini",
            ["instructions"] = System(target),
            ["input"] = text,
            ["max_output_tokens"] = 2048,
        };
        return Post("OpenAI Responses", p, "https://api.openai.com",
            "/v1/responses", body, r => {
                var output = r["output"] as JsonArray;
                var message = output?.FirstOrDefault(o =>
                    o?["type"]?.GetValue<string>() == "message");
                var part =
                    (message?["content"] as JsonArray)?.FirstOrDefault(c =>
                        c?["type"]?.GetValue<string>() == "output_text");
                return part?["text"]?.GetValue<string>();
            });
    }

    private Task<string> Anthropic(string text, TranslationProvider p,
        string target)
    {
        var body = new JsonObject {
            ["model"] = p.Model is { Length: > 0 }
                ? p.Model
                : "claude-haiku-5-5",
            ["max_tokens"] = 2048,
            ["system"] = System(target),
            ["messages"] = new JsonArray(new JsonObject {
                ["role"] = "user",
                ["content"] = text
            }),
        };
        return Post("Anthropic", p, "https://api.anthropic.com",
            "/v1/messages", body, r => {
                var content = r["content"] as JsonArray;
                var part = content?.FirstOrDefault(c =>
                    c?["type"]?.GetValue<string>() == "text");
                return part?["text"]?.GetValue<string>();
            });
    }

    // One request. A failure is logged with what the server said (no stack: it is an expected failure) and thrown as a short reason.
    private async Task<string> Post(string name, TranslationProvider p,
        string fallback, string path, JsonObject body,
        Func<JsonNode, string?> pick)
    {
        var url = NormalizeBase(p.BaseUrl, fallback) + path;
        using var request = new HttpRequestMessage(HttpMethod.Post, url) {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8,
                "application/json"),
        };
        if (p.Kind == TranslationKinds.AnthropicMessages) {
            request.Headers.Add("x-api-key", p.ApiKey);
            request.Headers.Add("anthropic-version", "2023-06-01");
        } else
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
                    p.ApiKey);

        HttpResponseMessage response;
        try {
            response = await web.SendAsync(request);
        } catch (HttpRequestException e) {
            logger.Exception("Translation",
                new TranslationException(
                    $"{name} POST {url} did not reach the server: {e.Message}",
                    e));
            throw new TranslationException(
                $"{name}: cannot reach {Host(url)}", e);
        }

        using (response) {
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) {
                logger.Exception("Translation",
                    new TranslationException(
                        $"{name} POST {url} -> {(int)response.StatusCode} {response.ReasonPhrase}; body: {Cut(text)}"));
                throw new TranslationException(
                    $"{name}: HTTP {(int)response.StatusCode}");
            }

            string? answer;
            try {
                var root = JsonNode.Parse(text);
                answer = root == null ? null : pick(root);
            } catch (Exception e) when (e is JsonException
                                            or InvalidOperationException) {
                answer = null;
            }

            if (string.IsNullOrWhiteSpace(answer)) {
                logger.Exception("Translation",
                    new TranslationException(
                        $"{name} POST {url} -> an answer with no text; body: {Cut(text)}"));
                throw new TranslationException($"{name}: empty answer");
            }

            return answer.Trim();
        }
    }

    private static string Cut(string text)
    {
        return text.Length <= 500 ? text : text[..500];
    }

    private static string Host(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.Host
            : url;
    }
}
