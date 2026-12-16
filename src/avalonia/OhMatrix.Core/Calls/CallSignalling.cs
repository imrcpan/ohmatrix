using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OhMatrix.Infra.Logging;

namespace OhMatrix.Core.Calls;

/// <summary>
/// One-to-one calls over Matrix VoIP (<c>m.call.*</c>, version 1), the part the SDK leaves to the app (<c>CallSignalling</c> of the TypeScript
/// engine): who invites, who answers, which candidates go where, and when it is over. The SDK sends and receives the events, the media goes through
/// a peer connection; both are handed in. Everything here runs on one thread (the UI thread). A failure of any step is kept in the call's state and
/// logged (see <see cref="Fail"/>), never dropped. Left out, as in the React Native version: offering again in the middle of a call (an offer of the
/// other side is answered), changing the kind of a call, screen sharing and hold.
/// </summary>
public sealed partial class CallSignalling {
    private static readonly Logger logger = Logger.GetDefault();

    private const string Version = "1";

    /// <summary>How long an invitation lasts: after this the one called no longer rings, and the caller gives up.</summary>
    public static readonly TimeSpan InviteLifetime = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a call event may take to send. The library's own requests are
    /// given days, so a room that does not take it must not hold the call.
    /// </summary>
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan CandidateBatch =
        TimeSpan.FromMilliseconds(150);

    /// <summary>A batch of candidates that did not go out is tried again after this long, twice as long each time, up to the most.</summary>
    private static readonly TimeSpan CandidateRetry =
        TimeSpan.FromSeconds(2);

    private static readonly TimeSpan CandidateRetryMax =
        TimeSpan.FromSeconds(30);

    private sealed class DescriptionRequest(
        Func<TaskCompletionSource<bool>, Task> run) {
        public Func<TaskCompletionSource<bool>, Task> Run { get; } = run;

        public readonly TaskCompletionSource<bool> Done = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Live {
        public required CallInfo Info { get; set; }
        public IPeer? Peer;
        public required string Party;
        public string? RemoteParty;

        public readonly List<(string Party, IceCandidate Candidate)>
            PendingRemote = [];

        public readonly Queue<DescriptionRequest> DescriptionQueue = new();
        public DescriptionRequest? ActiveDescription;

        public readonly HashSet<string> RemoteUfrags =
            new(StringComparer.Ordinal);

        public bool RemoteSet;
        public readonly List<IceCandidate> Outgoing = [];
        public Action? StopBatch;

        /// <summary>The wait before a batch of candidates that did not go out is tried again (zero until one fails).</summary>
        public TimeSpan CandidateRetry;

        /// <summary>The retry that waits out the backoff; separate from the batch, so candidates found meanwhile still go soon.</summary>
        public Action? StopRetry;

        public Action? StopTimer;
        public SessionDescription? Offer;
        public string? LastLogged;
        public DateTimeOffset LastLoggedAt;

        /// <summary>The call is over: a step that awaited stops before it starts media, touches the peer or sends a late event.</summary>
        public bool Alive = true;

        /// <summary>Which negotiation is the one to finish: a timed-out one is stale, so its late steps are dropped.</summary>
        public int Negotiation;

        /// <summary>An answer or a negotiation of the other side is being applied: a second one waits for it to finish.</summary>
        public bool Processing;
    }

    /// <summary>The same failure, repeating (a candidate that keeps being refused), is written once and then once every this long.</summary>
    private static readonly TimeSpan RepeatLog = TimeSpan.FromSeconds(10);

    private readonly ICallTransport transport;
    private readonly Func<string> me;
    private readonly Action<CallInfo?> onChange;
    private Live? call;

    public CallSignalling(ICallTransport transport, Func<string> me,
        Action<CallInfo?> onChange)
    {
        this.transport = transport;
        this.me = me;
        this.onChange = onChange;
    }

    public CallInfo? Current => call?.Info;

    private void Emit()
    {
        onChange(call?.Info);
    }

    private JsonObject Content(Live c, JsonObject extra)
    {
        var content = new JsonObject {
            ["call_id"] = c.Info.CallId,
            ["party_id"] = c.Party,
            ["version"] = Version,
        };
        foreach (var (key, value) in extra.ToList()) {
            extra.Remove(key);
            content[key] = value;
        }

        return content;
    }

    /// <summary>
    /// One failure, kept and logged: what was being done, what it said, and how many there have
    /// been. The same failure repeating is written once and then once more every
    /// <see cref="RepeatLog"/>, so the log shows it without a line a second; the count in the
    /// state goes up with every one of them.
    /// </summary>
    private void Fail(Live? c, string where, Exception e)
    {
        var message = e.Message;
        if (c == null) {
            if (Expected(e))
                logger.Warn($"CallSignalling Error: {where}: {message}");
            else
                logger.Unexpected("CallSignalling",
                    new InvalidOperationException($"{where}: {message}", e));
            return;
        }

        if (!Alive(c))
            return;

        c.Info = c.Info with {
            Issues = c.Info.Issues + 1,
            LastIssue = new CallIssue(transport.Now, where, message),
        };
        Emit();
        var key = where + ": " + message;
        // The time of the last line written changes only when a line is written, so a failure that keeps repeating is written
        // again every RepeatLog instead of never.
        if (c.LastLogged == key &&
            transport.Now - c.LastLoggedAt < RepeatLog)
            return;
        c.LastLogged = key;
        c.LastLoggedAt = transport.Now;
        if (Expected(e))
            logger.Warn($"CallSignalling Error: {where}: {e.GetType().Name}: " +
                        $"{message} (failure {c.Info.Issues})");
        else
            logger.Unexpected("CallSignalling",
                new InvalidOperationException(
                    $"{where}: {message} (failure {c.Info.Issues})", e));
    }

    /// <summary>A failure the network or a device is expected to give now and then, whose stack says nothing new.</summary>
    private static bool Expected(Exception e)
    {
        return e is InvalidOperationException or TimeoutException
            or OperationCanceledException or IOException
            or HttpRequestException or System.Text.Json.JsonException;
    }

    /// <summary>Whether this call is still the one on the screen and not over: every step that awaited asks before it goes on.</summary>
    private bool Alive(Live c)
    {
        return call == c && c.Alive;
    }

    /// <summary>Sends one event; false when it could not be sent in time.</summary>
    private Task<bool> Send(Live c, string type, JsonObject? extra = null)
    {
        return SendContent(c, c.Info.RoomId, type, Content(c, extra ?? []));
    }

    private async Task<bool> SendContent(Live? c, string roomId,
        string type, JsonObject content)
    {
        var callId = Text(content, "call_id") ?? "unknown";
        logger.Debug(() => $"CallSignalling send: {type} {roomId} {callId}");
        try {
            var sending = transport.Send(roomId, type, content);
            if (!await Before(sending, SendTimeout)) {
                Fail(c, $"send {type}", new TimeoutException(
                    $"no answer after {(int)SendTimeout.TotalSeconds} s"));
                ObserveLateSend(c, type, sending);
                return false;
            }

            await sending;
            return true;
        } catch (Exception e) {
            Fail(c, $"send {type}", e);
            return false;
        }
    }

    private void ObserveLateSend(Live? c, string type, Task sending)
    {
        _ = sending.ContinueWith(t => {
                if (t.IsFaulted) {
                    var error = t.Exception?.GetBaseException();
                    if (error != null)
                        logger.Exception("CallSignalling",
                            new InvalidOperationException(
                                $"late send {type}", error));
                    return;
                }

                if (t.IsCanceled)
                    return;
                if (c == null || (type != "m.call.invite" &&
                                  type != "m.call.answer"))
                    return;
                transport.Later(() => {
                    _ = Send(c, "m.call.hangup", new JsonObject {
                        ["reason"] = "user_hangup"
                    });
                }, TimeSpan.Zero);
            }, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task<bool> Before(Task task, TimeSpan delay)
    {
        var expired = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = transport.Later(() => expired.TrySetResult(true), delay);
        var winner = await Task.WhenAny(task, expired.Task);
        stop();
        return winner == task;
    }

    private Task QueueDescription(Live c,
        Func<TaskCompletionSource<bool>, Task> run)
    {
        var request = new DescriptionRequest(run);
        if (!Alive(c)) {
            request.Done.TrySetResult(false);
            return request.Done.Task;
        }

        c.DescriptionQueue.Enqueue(request);
        if (!c.Processing)
            _ = ProcessDescriptionQueue(c);
        return request.Done.Task;
    }

    private async Task ProcessDescriptionQueue(Live c)
    {
        if (c.Processing)
            return;
        c.Processing = true;
        try {
            while (Alive(c) && c.DescriptionQueue.Count > 0) {
                var request = c.DescriptionQueue.Dequeue();
                c.ActiveDescription = request;
                try {
                    await request.Run(request.Done);
                    request.Done.TrySetResult(true);
                } catch (Exception e) {
                    if (Alive(c))
                        Fail(c, "description operation", e);
                    else if (Expected(e))
                        logger.Exception("CallSignalling", e);
                    else
                        logger.Unexpected("CallSignalling", e);
                    request.Done.TrySetResult(false);
                } finally {
                    if (c.ActiveDescription == request)
                        c.ActiveDescription = null;
                }
            }
        } finally {
            c.Processing = false;
            if (Alive(c) && c.DescriptionQueue.Count > 0)
                _ = ProcessDescriptionQueue(c);
            else
                ClearDescriptionQueue(c);
        }
    }

    private static void ClearDescriptionQueue(Live c)
    {
        while (c.DescriptionQueue.Count > 0)
            c.DescriptionQueue.Dequeue().Done.TrySetResult(false);
    }

    /// <summary>The TURN servers, or none, with what asking for them said kept in the state and told to whoever shows it.</summary>
    private async Task<IReadOnlyList<IceServer>> IceServers(Live c)
    {
        try {
            var servers = await transport.IceServers();
            if (!Alive(c))
                return servers;
            c.Info = c.Info with {
                Turn = servers.Count > 0 ? TurnState.Ok : TurnState.None
            };
            Emit();
            return servers;
        } catch (Exception e) {
            if (!Alive(c))
                return [];
            c.Info = c.Info with {
                Turn = TurnState.Failed
            };
            Fail(c, "turn servers", e);
            return [];
        }
    }

    private static JsonNode Describe(SessionDescription d)
    {
        return new JsonObject {
            ["type"] = d.Type,
            ["sdp"] = d.Sdp
        };
    }

    private void Wire(Live c, IPeer peer)
    {
        c.Peer = peer;
        peer.Problem += message => {
            // What the media could not do is kept on the call, so the screen shows a call that connected but is not working.
            if (!Alive(c))
                return;
            Fail(c, "the media", new InvalidOperationException(message));
        };
        peer.Candidate += cand => {
            if (cand == null) {
                FlushCandidates(c);
                return;
            }

            c.Outgoing.Add(cand);
            c.StopBatch ??=
                transport.Later(() => FlushCandidates(c), CandidateBatch);
        };
        peer.Connection += state => {
            if (call != c || c.Info.Phase == CallPhase.Ended)
                return;
            logger.Info($"CallSignalling connection: {state} {c.Info.CallId}");
            switch (state) {
                case PeerState.Connected:
                    c.Info = c.Info with {
                        Poor = false
                    };
                    if (c.Info.Phase != CallPhase.Connected) {
                        c.Info = c.Info with {
                            Phase = CallPhase.Connected,
                            ConnectedAt = transport.Now
                        };
                        c.StopTimer?.Invoke();
                        c.StopTimer = null;
                    }

                    break;
                case PeerState.Disconnected:
                    c.Info = c.Info with {
                        Poor = true
                    };
                    break;
                default:
                    End(c, EndReason.Failed, true);
                    break;
            }

            Emit();
        };
    }

    private void FlushCandidates(Live c)
    {
        c.StopBatch?.Invoke();
        c.StopBatch = null;
        c.StopRetry?.Invoke();
        c.StopRetry = null;
        if (!Alive(c))
            return;
        // Sent once the other side's session is known (an answer for a call I placed): until then they wait, so none is lost.
        if (c.Outgoing.Count == 0 ||
            (!c.Info.Incoming && c.RemoteParty == null))
            return;
        var batch = c.Outgoing.ToList();
        var list = new JsonArray();
        foreach (var x in batch) {
            list.Add((JsonNode)new JsonObject {
                ["candidate"] = x.Candidate,
                ["sdpMid"] = x.SdpMid ?? "",
                ["sdpMLineIndex"] = x.SdpMLineIndex ?? 0,
            });
        }

        c.Outgoing.Clear();
        _ = SendCandidates(c, batch, list);
    }

    private async Task SendCandidates(Live c, List<IceCandidate> batch,
        JsonArray list)
    {
        var sent = await Send(c, "m.call.candidates", new JsonObject {
            ["candidates"] = list
        });
        if (!Alive(c))
            return;
        if (sent) {
            c.CandidateRetry = TimeSpan.Zero;
            return;
        }

        // A batch that could not be sent is put back, and tried again on its own after a wait that
        // grows: candidates are never silently dropped, and a room that is briefly away does not take
        // the rest of the call's candidates with it. The retry has a timer of its own: a candidate
        // found while it waits still goes with the next batch, not only at the end of the wait.
        c.Outgoing.InsertRange(0, batch);
        c.CandidateRetry = c.CandidateRetry == TimeSpan.Zero
            ? CandidateRetry
            : TimeSpan.FromTicks(Math.Min(c.CandidateRetry.Ticks * 2,
                CandidateRetryMax.Ticks));
        c.StopRetry =
            transport.Later(() => FlushCandidates(c), c.CandidateRetry);
    }

    private Live Make(string roomId, string peerUser, bool video, bool incoming,
        string? callId = null)
    {
        return new Live {
            Info = new CallInfo {
                CallId = callId ?? transport.NewId(),
                RoomId = roomId,
                Peer = peerUser,
                Video = video,
                Incoming = incoming,
                CameraOff = !video,
                RemoteCameraOff = !video,
            },
            Party = transport.NewId(),
        };
    }

    private JsonObject StreamMetadata(Live c)
    {
        // What the other client needs to tell my streams apart (MSC3077); without it matrix-js-sdk shows neither picture nor sound.
        var id = transport.Media.StreamId;
        if (id == null)
            return [];
        return new JsonObject {
            ["org.matrix.msc3077.sdp_stream_metadata"] = new JsonObject {
                [id] = new JsonObject {
                    ["purpose"] = "m.usermedia",
                    ["audio_muted"] = c.Info.Muted,
                    ["video_muted"] = c.Info.CameraOff,
                },
            },
        };
    }

    /// <summary>Calls the other person of a one-to-one room. Throws "busy" when a call is on and "no_media" when the devices are refused.</summary>
    public async Task Place(string roomId, string peerUser, bool video)
    {
        if (call != null)
            throw new InvalidOperationException("busy");
        var c = Make(roomId, peerUser, video, false);
        call = c;
        Emit();
        IPeer peer;
        try {
            peer = transport.NewPeer(await IceServers(c));
        } catch (Exception e) {
            Fail(c, "the connection", e);
            if (Alive(c))
                End(c, EndReason.Failed, true);
            throw;
        }

        // Hung up while the relay servers were asked: the connection that was just made is closed here, since end never saw it.
        if (!Alive(c)) {
            Close(peer);
            return;
        }

        Wire(c, peer);
        try {
            await transport.Media.Start(peer, video);
        } catch (Exception e) {
            // Hung up while the devices were starting: what arrives late is stopped, and nothing is reported of a call that is over.
            if (!Alive(c)) {
                MediaStop();
                return;
            }

            // The device (or the person) refused: said in the log and the state before the call goes, since the screen is the only
            // place the person can see why it did not start.
            Fail(c, "microphone and camera", e);
            End(c, EndReason.NoMedia, false);
            throw new InvalidOperationException("no_media");
        }

        // Hung up while the devices started: tracks that arrived after end ran are stopped here, and no invitation goes out.
        if (!Alive(c)) {
            MediaStop();
            return;
        }

        SessionDescription offer;
        try {
            offer = await peer.CreateOffer();
            if (!Alive(c))
                return;
            await peer.SetLocalDescription(offer);
        } catch (Exception e) {
            if (!Alive(c))
                return;
            // No offer, no call: it is ended here rather than left ringing on the screen.
            Fail(c, "the offer", e);
            End(c, EndReason.Failed, true);
            throw;
        }

        if (!Alive(c))
            return;
        var extra = StreamMetadata(c);
        extra["lifetime"] = (long)InviteLifetime.TotalMilliseconds;
        extra["offer"] = Describe(offer);
        extra["invitee"] = peerUser;
        // Nobody picking up is counted from the moment the call was placed, not from when the room took the invitation.
        c.StopTimer = transport.Later(() => {
            if (call == c && c.Info.Phase == CallPhase.Ringing) {
                _ = Send(c, "m.call.hangup", new JsonObject {
                    ["reason"] = "invite_timeout"
                });
                End(c, EndReason.Unanswered, true);
            }
        }, InviteLifetime);
        var sent = await Send(c, "m.call.invite", extra);
        if (!Alive(c)) {
            if (sent)
                _ = Send(c, "m.call.hangup", new JsonObject {
                    ["reason"] = "user_hangup"
                });
            return;
        }

        if (!sent) {
            // An invitation that did not go out leaves nobody to ring: the call is ended here, with the failure on the screen.
            End(c, EndReason.Failed, true);
            throw new InvalidOperationException(
                "the invitation could not be sent");
        }
    }

    /// <summary>Picks up the call that is ringing.</summary>
    public async Task Answer(bool video)
    {
        var c = call;
        if (c == null || !c.Info.Incoming ||
            c.Info.Phase != CallPhase.Ringing)
            return;
        var offer = c.Offer;
        if (offer == null)
            return;
        c.StopTimer?.Invoke();
        c.StopTimer = null;
        c.Info = c.Info with {
            Phase = CallPhase.Connecting
        };
        Emit();
        IPeer peer;
        try {
            peer = transport.NewPeer(await IceServers(c));
        } catch (Exception e) {
            Fail(c, "the connection", e);
            if (Alive(c))
                End(c, EndReason.Failed, true);
            return;
        }

        // Hung up while the relay servers were asked: the connection that was just made is closed here.
        if (!Alive(c)) {
            Close(peer);
            return;
        }

        Wire(c, peer);
        try {
            await transport.Media.Start(peer, video && c.Info.Video);
        } catch (Exception e) {
            // Hung up while the devices were starting: what arrives late is stopped, and nothing is reported of a call that is over.
            if (!Alive(c)) {
                MediaStop();
                return;
            }

            Fail(c, "microphone and camera", e);
            _ = Send(c, "m.call.hangup", new JsonObject {
                ["reason"] = "user_media_failed"
            });
            End(c, EndReason.NoMedia, false);
            return;
        }

        // Hung up while the devices started: tracks that arrived after end ran are stopped here.
        if (!Alive(c)) {
            MediaStop();
            return;
        }

        await QueueDescription(c, async _done => {
            try {
                await peer.SetRemoteDescription(offer);
                if (!Alive(c))
                    return;
                SetRemoteUfrags(c, offer.Sdp);
                c.RemoteSet = true;
                await DrainPendingRemote(c, peer);
                if (!Alive(c))
                    return;
                var answer = await peer.CreateAnswer();
                if (!Alive(c))
                    return;
                await peer.SetLocalDescription(answer);
                if (!Alive(c))
                    return;
                var extra = StreamMetadata(c);
                extra["answer"] = Describe(answer);
                var sent = await Send(c, "m.call.answer", extra);
                if (!Alive(c)) {
                    if (sent)
                        _ = Send(c, "m.call.hangup", new JsonObject {
                            ["reason"] = "user_hangup"
                        });
                    return;
                }

                if (!sent)
                    End(c, EndReason.Failed, true);
            } catch (Exception e) {
                Fail(c, "the answer", e);
                if (Alive(c)) {
                    _ = Send(c, "m.call.hangup", new JsonObject {
                        ["reason"] = "user_media_failed"
                    });
                    End(c, EndReason.Failed, true);
                }
            }
        });

        if (Alive(c))
            FlushCandidates(c);
    }

    /// <summary>Puts the phone down, or turns a ringing call away.</summary>
    public async Task Hangup()
    {
        var c = call;
        if (c == null || c.Info.Phase == CallPhase.Ended)
            return;
        var ringingIn = c.Info.Incoming && c.Info.Phase == CallPhase.Ringing;
        // The call ends here first — the devices are stopped now, not when the server has taken the event — and the event goes
        // after it, on its own: a slow or lost room must never keep the microphone on.
        var sending = Send(c, ringingIn ? "m.call.reject" : "m.call.hangup",
            ringingIn
                ? []
                : new JsonObject {
                    ["reason"] = "user_hangup"
                });
        End(c, EndReason.Hangup, true);
        await sending;
    }

    public void SetMuted(bool muted)
    {
        var c = call;
        if (c == null)
            return;
        c.Info = c.Info with {
            Muted = muted
        };
        try {
            transport.Media.SetMuted(muted);
        } catch (Exception e) {
            // The button has to do something even when the device is gone: the state says the microphone is muted, the failure is kept.
            Fail(c, "the microphone", e);
        }

        Emit();
    }

    public void SetCameraOff(bool off)
    {
        var c = call;
        if (c == null || !c.Info.Video)
            return;
        c.Info = c.Info with {
            CameraOff = off
        };
        try {
            transport.Media.SetCameraOff(off);
        } catch (Exception e) {
            Fail(c, "the camera", e);
        }

        Emit();
    }

    /// <summary>
    /// Ends the call here without telling the room: the account is going away, and what is left of the call must not keep the devices.
    /// </summary>
    public void Abandon()
    {
        var c = call;
        if (c == null)
            return;
        End(c, EndReason.Hangup, false);
    }

    /// <summary>Takes an ended call off the screen.</summary>
    public void Dismiss()
    {
        if (call?.Info.Phase == CallPhase.Ended) {
            call.Alive = false;
            call = null;
            Emit();
        }
    }

    private void End(Live c, EndReason reason, bool keep)
    {
        if (c.Info.Phase == CallPhase.Ended)
            return;
        // Every step of this call that is still waiting sees this and stops before it starts media or sends a late event.
        c.Alive = false;
        c.ActiveDescription?.Done.TrySetResult(false);
        ClearDescriptionQueue(c);
        var issues = c.Info.LastIssue == null
            ? "no failure"
            : $"{c.Info.Issues} failure(s), last: {c.Info.LastIssue.Where}: " +
              c.Info.LastIssue.Message;
        logger.Info($"CallSignalling call ended: {reason}, {issues}");
        c.Info = c.Info with {
            Phase = CallPhase.Ended,
            EndReason = reason
        };
        c.StopTimer?.Invoke();
        c.StopBatch?.Invoke();
        c.StopRetry?.Invoke();
        Close(c);
        // The connection is let go of here, so no step that finishes late can touch a closed peer.
        c.Peer = null;
        MediaStop();

        if (call == c) {
            if (!keep)
                call = null;
            Emit();
        }
    }

    /// <summary>Closes the peer connection; a failure while tearing it down leaves the call over all the same.</summary>
    private void Close(Live c)
    {
        if (c.Peer == null)
            return;
        Close(c.Peer);
    }

    private static void Close(IPeer peer)
    {
        try {
            peer.Close();
        } catch (Exception e) {
            Logger.GetDefault().Unexpected("CallSignalling", e);
        }
    }

    /// <summary>Stops the devices; a failure here leaves the call over all the same.</summary>
    private void MediaStop()
    {
        try {
            transport.Media.Stop();
        } catch (Exception e) {
            logger.Unexpected("CallSignalling", e);
        }
    }

    private static bool? CameraOnIn(JsonObject content)
    {
        var meta =
            content["org.matrix.msc3077.sdp_stream_metadata"] as JsonObject;
        if (meta == null)
            return null;
        var cameraStreams = meta.Select(m => m.Value)
            .OfType<JsonObject>()
            .Where(o => Text(o, "purpose") == "m.usermedia")
            .ToList();
        if (cameraStreams.Count == 0)
            return null;
        var muted = cameraStreams.Select(o => o["video_muted"] is JsonValue v &&
                                              v.TryGetValue<bool>(out var value)
                ? (bool?)value
                : null)
            .ToList();
        if (muted.Any(value => value == null))
            return null;
        return muted.Any(value => value == false);
    }

    /// <summary>A text of a JSON object; null when the key is absent or holds something else (a number, an object), never a throw.</summary>
    private static string? Text(JsonNode? node, string key)
    {
        return node is JsonObject o && o[key] is JsonValue v &&
               v.TryGetValue<string>(out var text)
            ? text
            : null;
    }

    private static int? Number(JsonNode? node, string key)
    {
        return node is JsonObject o && o[key] is JsonValue v &&
               v.TryGetValue<int>(out var number)
            ? number
            : null;
    }

    /// <summary>How long an event of the call kind is good for (its <c>lifetime</c>, in milliseconds), or the invitation's own.</summary>
    private static TimeSpan Lifetime(JsonObject content)
    {
        return Number(content, "lifetime") is int ms && ms > 0
            ? TimeSpan.FromMilliseconds(ms)
            : InviteLifetime;
    }

    private static SessionDescription? ReadDescription(JsonNode? node)
    {
        if (node is not JsonObject)
            return null;
        var sdp = Text(node, "sdp");
        var type = Text(node, "type");
        if (sdp == null || type == null)
            return null;
        return new SessionDescription(type, sdp);
    }

    [GeneratedRegex("m=video")]
    private static partial Regex VideoLine();

    /// <summary>A call event arrived (from anyone, in any room).</summary>
    public async Task Receive(CallEvent e)
    {
        var mine = e.Sender == me();
        logger.Debug(() =>
            $"CallSignalling receive: {e.Type} {e.RoomId} " +
            $"age={e.AgeMs}ms{(mine ? " (mine)" : "")}");
        if (Text(e.Content, "call_id") is not { Length: > 0 } callId)
            return;
        var c = call;

        if (e.Type == "m.call.invite") {
            // An invitation of my own other session (or my echo) is not for me.
            if (mine)
                return;
            var invitee = Text(e.Content, "invitee");
            if (invitee != null && invitee != me())
                return;
            var inviteParty = Text(e.Content, "party_id");
            if (string.IsNullOrWhiteSpace(inviteParty)) {
                logger.Warn("CallSignalling Error: invitation without a " +
                            $"party id {e.EventId}");
                return;
            }

            var lifetime = Lifetime(e.Content);
            // Found by a sync after the call was over: nobody is rung for it.
            if (TimeSpan.FromMilliseconds(e.AgeMs) >=
                (lifetime < InviteLifetime ? lifetime : InviteLifetime))
                return;
            if (c is { Info.Phase: CallPhase.Ended })
                call = null;
            if (call != null && call.Info.CallId != callId) {
                try {
                    await SendContent(null, e.RoomId, "m.call.reject",
                        new JsonObject {
                            ["call_id"] = callId,
                            ["party_id"] = transport.NewId(),
                            ["version"] = Version,
                            ["reason"] = "user_busy",
                        });
                } catch (Exception ex) {
                    Fail(null, "reject a second call", ex);
                }

                return;
            }

            // The same invitation again.
            if (call != null)
                return;
            var offer = ReadDescription(e.Content["offer"]);
            if (offer == null) {
                // An invitation of the call kind without an offer to answer: said, and nobody is rung for it.
                logger.Warn("CallSignalling Error: an invitation without an " +
                            $"offer {e.EventId}");
                return;
            }

            var next = Make(e.RoomId, e.Sender, VideoLine().IsMatch(offer.Sdp),
                true, callId);
            next.Offer = offer;
            next.Info = next.Info with {
                RemoteCameraOff = !(CameraOnIn(e.Content) ?? next.Info.Video)
            };
            next.RemoteParty = inviteParty;
            call = next;
            var left = lifetime - TimeSpan.FromMilliseconds(e.AgeMs);
            next.StopTimer = transport.Later(() => {
                if (call == next && next.Info.Phase == CallPhase.Ringing)
                    End(next, EndReason.Cancelled, true);
            }, left < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : left);
            Emit();
            return;
        }

        if (c == null || c.Info.CallId != callId)
            return;
        // A call that is over has let its connection go: a late event for it must not touch the peer or bring it back to a phase
        // that is not ended.
        if (c.Info.Phase == CallPhase.Ended)
            return;
        // An event of a call is only of its room and its two people: another member of a room that saw the call id must not move
        // the call, and an event of the same call id in another room is not this call.
        if (e.RoomId != c.Info.RoomId || (!mine && e.Sender != c.Info.Peer)) {
            logger.Warn("CallSignalling Error: an event of another room or " +
                        $"person ignored {e.Type} {e.EventId}");
            return;
        }

        switch (e.Type) {
            case "m.call.answer":
                await Answered(c, e, mine);
                break;
            case "m.call.negotiate":
                await Negotiated(c, e, mine);
                break;
            case "m.call.candidates":
                if (mine)
                    return;
                var from = Text(e.Content, "party_id");
                if (string.IsNullOrWhiteSpace(from) ||
                    (c.Info.Incoming && from != c.RemoteParty) ||
                    (c.RemoteParty != null && from != c.RemoteParty)) {
                    logger.Warn("CallSignalling Error: candidates with an " +
                                $"invalid party id ignored {e.EventId}");
                    return;
                }

                var list = e.Content["candidates"] as JsonArray;
                if (list == null) {
                    logger.Warn(
                        "CallSignalling Error: candidates that cannot " +
                        $"be read {e.EventId}");
                    return;
                }

                var candidates = new List<IceCandidate>();
                foreach (var node in list) {
                    if (node is not JsonObject o)
                        continue;
                    var text = Text(o, "candidate");
                    if (string.IsNullOrEmpty(text))
                        continue;
                    candidates.Add(new IceCandidate(
                        text,
                        Text(o, "sdpMid"),
                        Number(o, "sdpMLineIndex")
                    ));
                }

                if (c.RemoteSet)
                    await QueueDescription(c, _ =>
                        AddRemoteCandidates(c, from, candidates));
                else {
                    var available = Math.Max(0, 512 - c.PendingRemote.Count);
                    c.PendingRemote.AddRange(candidates.Take(available)
                        .Select(x =>
                            (from, x)));
                    if (available < candidates.Count)
                        logger.Warn(
                            "CallSignalling Error: too many pending ICE candidates");
                }

                break;
            case "m.call.select_answer":
                if (mine || !c.Info.Incoming)
                    return;
                var selector = Text(e.Content, "party_id");
                var picked = Text(e.Content, "selected_party_id");
                if (string.IsNullOrWhiteSpace(selector) ||
                    selector != c.RemoteParty ||
                    string.IsNullOrWhiteSpace(picked))
                    return;
                if (picked != c.Party) {
                    logger.Info("CallSignalling call not selected: " +
                                $"{c.Info.CallId}");
                    End(c, EndReason.Cancelled, true);
                }

                break;
            case "m.call.hangup" or "m.call.reject":
                var party = Text(e.Content, "party_id");
                if (string.IsNullOrWhiteSpace(party)) {
                    logger.Warn("CallSignalling Error: terminal event " +
                                $"without a party id {e.EventId}");
                    return;
                }

                if (mine) {
                    if (c.Info.Incoming &&
                        c.Info.Phase == CallPhase.Ringing &&
                        party != c.Party)
                        End(c, EndReason.Cancelled, true);
                    return;
                }

                if (c.RemoteParty != null && party != c.RemoteParty) {
                    logger.Warn("CallSignalling Error: terminal event " +
                                $"from another party ignored {e.EventId}");
                    return;
                }

                var reason = Text(e.Content, "reason");
                var wasRinging = c.Info.Phase == CallPhase.Ringing;
                End(c, reason switch {
                    "user_busy" => EndReason.Busy,
                    "invite_timeout" => EndReason.Unanswered,
                    _ when wasRinging => c.Info.Incoming
                        ? EndReason.Cancelled
                        : EndReason.Rejected,
                    _ => EndReason.Hangup,
                }, true);
                break;
        }
    }

    /// <summary>How long a negotiation of the other side may take before it counts as failed; the call itself goes on.</summary>
    private static readonly TimeSpan NegotiateTimeout = TimeSpan.FromSeconds(8);

    /// <summary>
    /// The other side offers again (<c>m.call.negotiate</c> with an offer).
    /// Events queue behind any description still being applied.
    /// </summary>
    private Task Negotiated(Live c, CallEvent e, bool mine)
    {
        var party = Text(e.Content, "party_id");
        if (mine || string.IsNullOrWhiteSpace(party) ||
            party != c.RemoteParty ||
            c.Info.Phase != CallPhase.Connected)
            return Task.CompletedTask;
        var lifetime = Lifetime(e.Content);
        if (TimeSpan.FromMilliseconds(e.AgeMs) >=
            (lifetime < InviteLifetime ? lifetime : InviteLifetime)) {
            logger.Info($"CallSignalling stale negotiation ignored: " +
                        $"{e.EventId}");
            return Task.CompletedTask;
        }

        var description = ReadDescription(e.Content["description"]);
        if (description == null) {
            Fail(c, "negotiation",
                new InvalidOperationException(
                    "the description cannot be read"));
            return Task.CompletedTask;
        }

        if (description.Type != "offer")
            return Task.CompletedTask;
        var cameraOn = CameraOnIn(e.Content);
        if (cameraOn != null) {
            c.Info = c.Info with {
                RemoteCameraOff = !cameraOn.Value
            };
            Emit();
        }

        return QueueDescription(c, done =>
            ApplyNegotiation(c, party, description, done));
    }

    private async Task ApplyNegotiation(Live c, string party,
        SessionDescription description, TaskCompletionSource<bool> done)
    {
        if (!Alive(c) || c.Info.Phase != CallPhase.Connected ||
            c.RemoteParty != party)
            return;
        var peer = c.Peer;
        if (peer == null) {
            Fail(c, "negotiation",
                new InvalidOperationException("there is no connection"));
            return;
        }

        var work = Negotiate(c, peer, description, ++c.Negotiation);
        if (!await Before(work, NegotiateTimeout)) {
            c.Negotiation++;
            Fail(c, "negotiation",
                new TimeoutException("no end to it after 8 s"));
            done.TrySetResult(true);
            try {
                await work;
            } catch (Exception e) {
                if (Alive(c))
                    Fail(c, "negotiation", e);
                else if (Expected(e))
                    logger.Exception("CallSignalling", e);
                else
                    logger.Unexpected("CallSignalling", e);
            }

            return;
        }

        try {
            await work;
        } catch (Exception e) {
            Fail(c, "negotiation", e);
        }
    }

    /// <summary>Whether that negotiation is still the one to finish (the call may have ended or the negotiation timed out).</summary>
    private static void SetRemoteUfrags(Live c, string sdp)
    {
        c.RemoteUfrags.Clear();
        foreach (var line in sdp.Split('\n')) {
            const string prefix = "a=ice-ufrag:";
            var value = line.TrimEnd('\r');
            if (!value.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var ufrag = value[prefix.Length..].Trim();
            if (ufrag.Length > 0)
                c.RemoteUfrags.Add(ufrag);
        }
    }

    private static string? CandidateUfrag(string candidate)
    {
        var parts = candidate.Split(' ',
            StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < parts.Length; i++) {
            if (string.Equals(parts[i], "ufrag",
                    StringComparison.OrdinalIgnoreCase))
                return parts[i + 1];
        }

        return null;
    }

    private static bool MatchesRemoteGeneration(Live c,
        IceCandidate candidate)
    {
        var ufrag = CandidateUfrag(candidate.Candidate);
        // Older candidates have no ufrag extension, so their ICE generation
        // cannot be distinguished from the active remote description.
        return string.IsNullOrEmpty(ufrag) || c.RemoteUfrags.Count == 0 ||
               c.RemoteUfrags.Contains(ufrag);
    }

    private async Task DrainPendingRemote(Live c, IPeer peer)
    {
        var party = c.RemoteParty;
        var pending = c.PendingRemote.ToList();
        c.PendingRemote.Clear();
        foreach (var item in pending) {
            if (party == null || item.Party != party)
                continue;
            if (!MatchesRemoteGeneration(c, item.Candidate)) {
                // This may be a candidate for the next remote ICE restart whose offer arrived after it. Keep it for that description.
                if (c.PendingRemote.Count < 512)
                    c.PendingRemote.Add(item);
                continue;
            }

            try {
                await peer.AddIceCandidate(item.Candidate);
            } catch (Exception e) {
                Fail(c, "candidate", e);
            }

            if (!Alive(c))
                return;
        }
    }

    private async Task AddRemoteCandidates(Live c, string party,
        IReadOnlyList<IceCandidate> candidates)
    {
        var peer = c.Peer;
        if (!Alive(c) || peer == null || !c.RemoteSet ||
            party != c.RemoteParty)
            return;
        foreach (var candidate in candidates) {
            if (!MatchesRemoteGeneration(c, candidate)) {
                // It may be for a restart offer not applied yet; keep its party until the next remote SDP arrives.
                if (c.PendingRemote.Count < 512)
                    c.PendingRemote.Add((party, candidate));
                continue;
            }

            try {
                await peer.AddIceCandidate(candidate);
            } catch (Exception e) {
                Fail(c, "candidate", e);
            }

            if (!Alive(c))
                return;
        }
    }

    private bool IsCurrent(Live c, int token)
    {
        return Alive(c) && c.Negotiation == token;
    }

    private async Task Negotiate(Live c, IPeer peer,
        SessionDescription description, int token)
    {
        await peer.SetRemoteDescription(description);
        if (Alive(c))
            SetRemoteUfrags(c, description.Sdp);
        if (!IsCurrent(c, token))
            return;
        await DrainPendingRemote(c, peer);
        if (!IsCurrent(c, token))
            return;
        var answer = await peer.CreateAnswer();
        if (!IsCurrent(c, token))
            return;
        await peer.SetLocalDescription(answer);
        if (!IsCurrent(c, token))
            return;
        var extra = StreamMetadata(c);
        extra["description"] = Describe(answer);
        extra["lifetime"] = (long)InviteLifetime.TotalMilliseconds;
        await Send(c, "m.call.negotiate", extra);
        if (IsCurrent(c, token))
            FlushCandidates(c);
    }

    private Task Answered(Live c, CallEvent e, bool mine)
    {
        var party = Text(e.Content, "party_id");
        if (mine) {
            if (c.Info.Incoming && c.Info.Phase == CallPhase.Ringing &&
                !string.IsNullOrWhiteSpace(party) && party != c.Party)
                End(c, EndReason.Cancelled, true);
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(party)) {
            logger.Warn("CallSignalling Error: answer without a party " +
                        $"id {e.EventId}");
            return Task.CompletedTask;
        }

        if (c.Info.Incoming || c.RemoteParty != null)
            return Task.CompletedTask;
        return QueueDescription(c, done =>
            ApplyAnswer(c, e, party, done));
    }

    private async Task ApplyAnswer(Live c, CallEvent e, string party,
        TaskCompletionSource<bool> done)
    {
        if (!Alive(c) || c.Info.Incoming || c.RemoteParty != null ||
            c.Info.Phase != CallPhase.Ringing)
            return;
        var answer = ReadDescription(e.Content["answer"]);
        var peer = c.Peer;
        if (answer == null || peer == null) {
            Fail(c, "the other side's answer",
                new InvalidOperationException("the answer cannot be read"));
            if (Alive(c))
                End(c, EndReason.Failed, true);
            return;
        }

        c.RemoteParty = party;
        c.StopTimer?.Invoke();
        c.StopTimer = null;
        c.Info = c.Info with {
            Phase = CallPhase.Connecting,
            RemoteCameraOff = !(CameraOnIn(e.Content) ?? c.Info.Video)
        };
        Emit();
        try {
            await peer.SetRemoteDescription(answer);
            if (!Alive(c))
                return;
            SetRemoteUfrags(c, answer.Sdp);
            c.RemoteSet = true;
            await DrainPendingRemote(c, peer);
        } catch (Exception ex) {
            Fail(c, "the other side's answer", ex);
            if (Alive(c))
                End(c, EndReason.Failed, true);
            return;
        }

        if (!Alive(c))
            return;
        await Send(c, "m.call.select_answer", new JsonObject {
            ["selected_party_id"] = c.RemoteParty
        });
        FlushCandidates(c);
        Emit();
    }
}
