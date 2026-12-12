using OhMatrix.Core.Model;

namespace OhMatrix.Core.State;

/// <summary>Translates a text with a provider the person set up (<c>translateMessage</c> of the React Native app).</summary>
public interface ITranslator {
    /// <summary>
    /// The text in <paramref name="target"/> (a language id or name); null when it is already written in that language. Fails with a
    /// <see cref="TranslationException"/> that says in a few words what went wrong.
    /// </summary>
    Task<string?> Translate(string text, TranslationProvider provider,
        string target);
}

/// <summary>Remembers what was translated, so that it is asked for once: the key is the text and the language it went into.</summary>
public interface ITranslationCache {
    Task<string?> Get(string text, string target);
    Task Set(string text, string target, string translation);
}

/// <summary>A translation that could not be made; the message is short enough to show, the log has the rest.</summary>
public sealed class TranslationException(
    string message,
    Exception? inner = null) : Exception(message, inner);
