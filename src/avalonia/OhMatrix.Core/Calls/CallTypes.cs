using System.Text.Json.Nodes;

namespace OhMatrix.Core.Calls;

public sealed record IceServer(
    IReadOnlyList<string> Urls,
    string? Username = null,
    string? Credential = null);

/// <summary>An SDP offer or answer; <see cref="Type"/> is "offer" or "answer".</summary>
public sealed record SessionDescription(string Type, string Sdp);

public sealed record IceCandidate(
    string Candidate,
    string? SdpMid,
    int? SdpMLineIndex);

public enum PeerState {
    Connected,
    Disconnected,
    Failed,
}

/// <summary>What the conversation needs of a WebRTC peer connection (<c>Peer</c> of the TypeScript signalling).</summary>
public interface IPeer {
    Task<SessionDescription> CreateOffer();

    Task<SessionDescription> CreateAnswer();

    Task SetLocalDescription(SessionDescription description);

    Task SetRemoteDescription(SessionDescription description);

    Task AddIceCandidate(IceCandidate candidate);

    void Close();

    /// <summary>A candidate this side found; null when it has found them all.</summary>
    event Action<IceCandidate?>? Candidate;

    /// <summary>The connection is up or has gone down.</summary>
    event Action<PeerState>? Connection;

    /// <summary>What the media could not do (a relay server refused, a stream that cannot be decoded), for the call to show.</summary>
    event Action<string>? Problem;
}

/// <summary>The microphone and camera, and what the other side sends.</summary>
/// <summary>A microphone or a camera of the machine; <see cref="Id"/> is what <see cref="ICallMedia.UseDevice"/> takes.</summary>
public sealed record CallDevice(string Id, string Label, bool Current);

public sealed record CallDevices(
    IReadOnlyList<CallDevice> Microphones,
    IReadOnlyList<CallDevice> Cameras
);

public interface ICallMedia {
    /// <summary>The microphones and cameras there are, with the ones in use marked.</summary>
    CallDevices Devices();

    /// <summary>Changes the microphone (or the camera) for this call and the next ones; takes effect at once when a call is on.</summary>
    void UseDevice(bool camera, string id);

    /// <summary>Starts the microphone (and the camera, for video) and puts them on <paramref name="peer"/>; throws when they cannot be had.</summary>
    Task Start(IPeer peer, bool video);

    void SetMuted(bool muted);

    void SetCameraOff(bool off);

    /// <summary>The id of the local stream, by which the other side's SDP names it.</summary>
    string? StreamId { get; }

    void Stop();
}

public interface ICallTransport {
    /// <summary>Sends a call event into the room; <paramref name="content"/> is its JSON.</summary>
    Task Send(string roomId, string type, JsonObject content);

    IPeer NewPeer(IReadOnlyList<IceServer> servers);

    /// <summary>The TURN servers the homeserver offers (empty when it offers none).</summary>
    Task<IReadOnlyList<IceServer>> IceServers();

    ICallMedia Media { get; }

    DateTimeOffset Now { get; }

    /// <summary>Calls <paramref name="action"/> once after <paramref name="delay"/>; the result cancels it.</summary>
    Action Later(Action action, TimeSpan delay);

    string NewId();
}

public enum EndReason {
    Hangup,
    Rejected,
    Cancelled,
    Busy,
    Unanswered,
    Failed,
    NoMedia,
}

public enum CallPhase {
    Ringing,
    Connecting,
    Connected,
    Ended,
}

/// <summary>What asking the homeserver for relay (TURN) servers came to: without one a call behind a strict network may not connect.</summary>
public enum TurnState {
    /// <summary>Not asked yet (the answer is on its way).</summary>
    Unknown,

    /// <summary>The homeserver gave relay servers.</summary>
    Ok,

    /// <summary>The homeserver offers none.</summary>
    None,

    /// <summary>The question itself failed.</summary>
    Failed,
}

/// <summary>A failure that worked against the call: what was being done and what was said. None is dropped.</summary>
public sealed record CallIssue(DateTimeOffset At, string Where, string Message);

/// <summary>The call as the screen shows it (<c>CallState</c> of the TypeScript core).</summary>
public sealed record CallInfo {
    public required string CallId { get; init; }
    public required string RoomId { get; init; }

    /// <summary>The other person's user id.</summary>
    public required string Peer { get; init; }

    public bool Video { get; init; }
    public bool Incoming { get; init; }
    public CallPhase Phase { get; init; } = CallPhase.Ringing;
    public EndReason? EndReason { get; init; }
    public DateTimeOffset? ConnectedAt { get; init; }
    public bool Muted { get; init; }
    public bool CameraOff { get; init; }

    /// <summary>The other side's video camera is explicitly off (its picture is not expected).</summary>
    public bool RemoteCameraOff { get; init; }

    /// <summary>The connection dropped and has not come back.</summary>
    public bool Poor { get; init; }

    /// <summary>The newest failure of this call, and how many there have been (the same one repeating counts every time).</summary>
    public CallIssue? LastIssue { get; init; }

    public int Issues { get; init; }

    public TurnState Turn { get; init; }
}

/// <summary>An event of the call kind, as the SDK's subscription delivers it.</summary>
public sealed record CallEvent(
    string RoomId,
    string Type,
    string Sender,
    string EventId,
    long AgeMs,
    JsonObject Content
);
