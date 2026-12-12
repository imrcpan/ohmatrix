using OhMatrix.Core.Model;

namespace OhMatrix.Core.State;

/// <summary>An open chat: its lines, oldest first, as they change, and what can be done in it. Events come on any thread.</summary>
public interface IChatSession : IDisposable {
    event Action<IReadOnlyList<TimelineItem>>? Changed;

    /// <summary>The lines now; what <see cref="Changed"/> last told.</summary>
    IReadOnlyList<TimelineItem> Items { get; }

    /// <summary>Names of the people typing in the chat (never me), as they change.</summary>
    event Action<IReadOnlyList<string>>? TypingChanged;

    /// <summary>Tells the room that I am typing, or that I stopped.</summary>
    Task SetTyping(bool typing);

    /// <summary>Sends a text message; with <paramref name="replyToEventId"/>, as the answer to that message.</summary>
    Task Send(string text, string? replyToEventId = null,
        IReadOnlyList<string>? mentions = null);

    /// <summary>
    /// Sends one of my stickers to the chat, as a message is sent: it is a line of the chat at once, being sent, and the room has it after.
    /// </summary>
    Task SendSticker(Sticker picture);

    /// <summary>
    /// Sends a file from disk as a message: a picture when <paramref name="mimeType"/> is an image (with its size when known), otherwise a file.
    /// </summary>
    Task SendAttachment(string path, string mimeType, int? width, int? height);

    /// <summary>
    /// Sends a recording as a voice message, with the loudness of it (0 to 1) for drawing its waveform. An engine with no voice messages
    /// sends it as a file.
    /// </summary>
    Task SendVoice(string path, string mimeType, TimeSpan duration,
        IReadOnlyList<float> waveform) =>
        SendAttachment(path, mimeType, null, null);

    /// <summary>Pins or unpins a message of the chat.</summary>
    Task SetPinned(string itemId, bool pinned);

    /// <summary>
    /// The message with this event id, when it is not among the lines loaded
    /// (a pin from long ago); null when the server does not have it.
    /// </summary>
    Task<TimelineItem?> FetchEvent(string eventId);

    /// <summary>Replaces the text of one of my messages.</summary>
    Task Edit(string itemId, string text);

    /// <summary>Removes one of my messages for everyone in the chat.</summary>
    Task Delete(string itemId);

    /// <summary>Tries again to send the messages that could not be sent.</summary>
    Task Resend(string itemId);

    /// <summary>Drops a message that could not be sent.</summary>
    Task Discard(string itemId);

    /// <summary>Adds my reaction to a line, or takes it away if it is there.</summary>
    Task ToggleReaction(string itemId, string key);

    /// <summary>Loads older messages; false when there are no more.</summary>
    Task<bool> LoadOlder();

    /// <summary>Tells the server that everything shown has been read.</summary>
    Task MarkRead();
}

/// <summary>The part of an engine that opens a chat (<c>timeline</c> of the TypeScript core).</summary>
public interface IChatEngine {
    Task<IChatSession> Open(string roomId);

    /// <summary>
    /// The ids pinned in a room as the server has them now, oldest first;
    /// null when this engine cannot tell (the chat list is then used).
    /// </summary>
    Task<IReadOnlyList<string>?> PinnedEvents(string roomId) =>
        Task.FromResult<IReadOnlyList<string>?>(null);

    /// <summary>Sends the content of an <c>m.room.message</c> to a room (a forwarded message).</summary>
    Task SendMessageContent(string roomId,
        System.Text.Json.Nodes.JsonObject content);

    /// <summary>
    /// A page of the media of one kind in a room's whole history (not only what an open chat has loaded), newest first, starting at
    /// <paramref name="offset"/> of the matches; the history is asked for as far as the page needs.
    /// </summary>
    Task<SharedMediaPage> SharedMedia(string roomId, MediaKind kind, int offset,
        int want);
}
