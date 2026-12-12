using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using OhMatrix.Core.Engine;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using Xunit;

namespace OhMatrix.Tests.Engine;

public class HttpTranslatorTests {
    private sealed class Handler(HttpStatusCode status, string answer)
        : HttpMessageHandler {
        public HttpRequestMessage? Seen;
        public string Body = "";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Seen = request;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) {
                Content = new StringContent(answer, Encoding.UTF8,
                    "application/json")
            };
        }
    }

    private static TranslationProvider Provider(string kind,
        string? baseUrl = null)
    {
        return new TranslationProvider {
            Id = "p",
            Name = "P",
            Kind = kind,
            ApiKey = "key",
            Model = "m",
            BaseUrl = baseUrl,
        };
    }

    [Theory]
    [InlineData("token.xdm.one", "https://token.xdm.one")]
    [InlineData("https://host/", "https://host")]
    [InlineData("http://host/v1/", "http://host")]
    [InlineData("  ", "https://fallback")]
    [InlineData(null, "https://fallback")]
    public void A_base_address_is_made_whole(string? typed, string expected)
    {
        Assert.Equal(expected,
            HttpTranslator.NormalizeBase(typed, "https://fallback"));
    }

    [Fact]
    public async Task Anthropic_gets_the_key_the_model_and_the_instruction()
    {
        var handler = new Handler(HttpStatusCode.OK,
            """{"content":[{"type":"text","text":" 你好 "}]}""");
        var result = await new HttpTranslator(new HttpClient(handler))
            .Translate("Hello", Provider(TranslationKinds.AnthropicMessages,
                "token.xdm.one"), "zh-CN");
        Assert.Equal("你好", result);
        Assert.Equal("https://token.xdm.one/v1/messages",
            handler.Seen!.RequestUri!.ToString());
        Assert.Equal("key",
            handler.Seen.Headers.GetValues("x-api-key").Single());
        var sent = JsonNode.Parse(handler.Body)!;
        Assert.Equal("m", sent["model"]!.GetValue<string>());
        Assert.Equal(HttpTranslator.System("zh-CN"),
            sent["system"]!.GetValue<string>());
        Assert.Equal("Hello",
            sent["messages"]![0]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Chat_completions_and_responses_are_read()
    {
        var chat = new Handler(HttpStatusCode.OK,
            """{"choices":[{"message":{"content":"Bonjour"}}]}""");
        Assert.Equal("Bonjour",
            await new HttpTranslator(new HttpClient(chat)).Translate("Hello",
                Provider(TranslationKinds.OpenAiChat), "fr"));
        Assert.Equal("https://api.openai.com/v1/chat/completions",
            chat.Seen!.RequestUri!.ToString());
        Assert.Equal("Bearer key", chat.Seen.Headers.Authorization!.ToString());

        var responses = new Handler(HttpStatusCode.OK,
            """{"output":[{"type":"reasoning"},{"type":"message","content":[{"type":"output_text","text":"Bonjour"}]}]}""");
        Assert.Equal("Bonjour",
            await new HttpTranslator(new HttpClient(responses)).Translate(
                "Hello", Provider(TranslationKinds.OpenAiResponses), "fr"));
        Assert.Equal("/v1/responses", responses.Seen!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task A_text_already_in_the_language_gives_nothing()
    {
        var marker = new Handler(HttpStatusCode.OK,
            $$"""{"content":[{"type":"text","text":"{{HttpTranslator.Same}}"}]}""");
        var provider = Provider(TranslationKinds.AnthropicMessages);
        Assert.Null(await new HttpTranslator(new HttpClient(marker))
            .Translate("你好", provider, "zh-CN"));
        var echo = new Handler(HttpStatusCode.OK,
            """{"content":[{"type":"text","text":"你好"}]}""");
        Assert.Null(await new HttpTranslator(new HttpClient(echo))
            .Translate("你好", provider, "zh-CN"));
    }

    [Fact]
    public async Task A_failure_says_what_it_was_in_a_few_words()
    {
        var provider = Provider(TranslationKinds.AnthropicMessages);
        var missing = new HttpTranslator(new HttpClient(
            new Handler(HttpStatusCode.NotFound, "no")));
        var e = await Assert.ThrowsAsync<TranslationException>(() =>
            missing.Translate("Hello", provider, "fr"));
        Assert.Equal("Anthropic: HTTP 404", e.Message);
        var empty = new HttpTranslator(new HttpClient(
            new Handler(HttpStatusCode.OK, """{"content":[]}""")));
        e = await Assert.ThrowsAsync<TranslationException>(() =>
            empty.Translate("Hello", provider, "fr"));
        Assert.Equal("Anthropic: empty answer", e.Message);
    }
}
