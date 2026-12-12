using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using Xunit;

namespace OhMatrix.Tests.State;

public class TranslationTests {
    private sealed class Translator : ITranslator {
        public int Calls;
        public string? Answer = "译文";

        public Task<string?> Translate(string text,
            TranslationProvider provider, string target)
        {
            Calls++;
            return Task.FromResult(Answer);
        }
    }

    private sealed class Cache : ITranslationCache {
        public readonly Dictionary<(string, string), string> Kept = [];

        public Task<string?> Get(string text, string target)
        {
            return Task.FromResult(Kept.GetValueOrDefault((text, target)));
        }

        public Task Set(string text, string target, string translation)
        {
            Kept[(text, target)] = translation;
            return Task.CompletedTask;
        }
    }

    private sealed class NoAuth : IAuthEngine {
        public Task<Session> LoginWithPassword(string homeserver,
            string username, string password) =>
            throw new NotSupportedException();

        public Task<Session> Register(string homeserver, string username,
            string password, string? token) =>
            throw new NotSupportedException();

        public Task Restore(Session session) => Task.CompletedTask;
        public Task Logout() => Task.CompletedTask;
    }

    private sealed class NoSessions : ISessionStore {
        public Task<Session?> Load() => Task.FromResult<Session?>(null);
        public Task Save(Session session) => Task.CompletedTask;
        public Task Clear() => Task.CompletedTask;
    }

    private static (AppController, Translator, Cache) Make(bool provider = true)
    {
        var translator = new Translator();
        var cache = new Cache();
        var controller = new AppController(new NoAuth(), new NoSessions(),
            translator: translator, translationCache: cache);
        if (provider) {
            var p = new TranslationProvider {
                Id = "p",
                Name = "P",
                Kind = TranslationKinds.AnthropicMessages,
                ApiKey = "k",
                Model = "m",
            };
            controller.SetPreferences(x => x with {
                TranslationProviders = [p],
                TranslationProviderId = "p",
            });
        }

        return (controller, translator, cache);
    }

    [Fact]
    public async Task By_hand_it_always_asks_and_replaces_what_was_kept()
    {
        var (controller, translator, cache) = Make();
        cache.Kept[("Hello", "zh-CN")] = "old";
        Assert.Equal("译文", await controller.Translate("Hello", "zh-CN", false));
        Assert.Equal(1, translator.Calls);
        Assert.Equal("译文", cache.Kept[("Hello", "zh-CN")]);
    }

    [Fact]
    public async Task By_itself_it_reads_what_was_kept_first()
    {
        var (controller, translator, cache) = Make();
        cache.Kept[("Hello", "zh-CN")] = "kept";
        Assert.Equal("kept",
            await controller.Translate("Hello", "zh-CN", true));
        Assert.Equal(0, translator.Calls);
        // A text that was not translated is asked for once, and remembered.
        Assert.Equal("译文", await controller.Translate("Bye", "zh-CN", true));
        Assert.Equal("译文", await controller.Translate("Bye", "zh-CN", true));
        Assert.Equal(1, translator.Calls);
        // Another language is another entry.
        await controller.Translate("Bye", "fr", true);
        Assert.Equal(2, translator.Calls);
    }

    [Fact]
    public async Task A_text_in_the_target_language_is_remembered_as_such()
    {
        var (controller, translator, cache) = Make();
        translator.Answer = null;
        Assert.Null(await controller.Translate("你好", "zh-CN", false));
        Assert.Equal("你好", cache.Kept[("你好", "zh-CN")]);
        Assert.Null(await controller.Translate("你好", "zh-CN", true));
        Assert.Equal(1, translator.Calls);
    }

    [Fact]
    public async Task Without_a_provider_nothing_translates()
    {
        var (controller, translator, _) = Make(false);
        Assert.False(controller.CanTranslate);
        await Assert.ThrowsAsync<TranslationException>(() =>
            controller.Translate("Hello", "fr", false));
        Assert.Equal(0, translator.Calls);
    }
}
