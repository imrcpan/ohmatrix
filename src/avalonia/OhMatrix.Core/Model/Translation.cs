namespace OhMatrix.Core.Model;

/// <summary>The kinds of translation provider (<c>TranslationProviderKind</c> of the TypeScript core, with the same names).</summary>
public static class TranslationKinds {
    public const string OpenAiChat = "openai-chat";
    public const string OpenAiResponses = "openai-responses";
    public const string AnthropicMessages = "anthropic-messages";

    /// <summary>Every kind, in the order the type list shows them.</summary>
    public static readonly IReadOnlyList<string> All = [
        OpenAiChat,
        OpenAiResponses,
        AnthropicMessages,
    ];
}

/// <summary>A translation service the person added: an LLM API with its key (<c>TranslationProvider</c> of the TypeScript core).</summary>
public sealed record TranslationProvider {
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>One of <see cref="TranslationKinds"/>.</summary>
    public required string Kind { get; init; }

    public required string ApiKey { get; init; }

    /// <summary>The model to ask for; null uses the default of the kind.</summary>
    public string? Model { get; init; }

    /// <summary>The address of the API, as the person typed it; null or empty is the vendor's own.</summary>
    public string? BaseUrl { get; init; }
}
