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
    /// How long sending the invitation may take. The library's own requests are given days, so a room that does not take it must not
    /// leave a call dialling with the microphone on.
    /// </summary>
    private static readonly TimeSpan InviteSendTimeout =
        TimeSpan.FromSeconds(15);

    private static readonly TimeSpan CandidateBatch =
        TimeSpan.FromMilliseconds(150);

    /// <summary>A batch of candidates that did not go out is tried again after this long, twice as long each time, up to the most.</summary>
    private static readonly TimeSpan CandidateRetry =
        TimeSpan.FromSeconds(2);

    private static readonly TimeSpan CandidateRetryMax =
        TimeSpan.FromSeconds(30);

    private sealed class Live {
        public required CallInfo Info { get; set; }
        public IPeer? Peer;
        public required string Party;
        public string? RemoteParty;
        public readonly List<IceCandidate> PendingRemote = [];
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

    /// <summary>Sends one event; false when it could not be sent (the failure is in the state and the log).</summary>
    private async Task<bool> Send(Live c, string type, JsonObject? extra = null)
    {
        logger.Debug(() => $"CallSignalling send: {type} {c.Info.RoomId} " +
                           c.Info.CallId);
        try {
            await transport.Send(c.Info.RoomId, type, Content(c, extra ?? []));
            return true;
        } catch (Exception e) {
            // A hangup or a candidate that cannot be sent leaves nothing to do but say so: the call goes on, or ends by the other
            // side's timeout, and the log and the state hold the failure.
            Fail(c, $"send {type}", e);
            return false;
        }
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
        var sending = Send(c, "m.call.invite", extra);
        if (await Task.WhenAny(sending, Timeout(InviteSendTimeout)) !=
            sending) {
            // The room has not taken it, and the library's own requests are given days: the call ends here with the failure on
            // the screen (the devices stop in End). If it does go out later, it is followed by a hangup, or the other side rings
            // for a call that is over.
            Fail(c, "send m.call.invite",
                new TimeoutException("no answer after 15 s"));
            End(c, EndReason.Failed, true);
            _ = sending.ContinueWith(t => {
                    _ = t.Exception;
                    if (t.Result && !Alive(c)) {
                        _ = Send(c, "m.call.hangup", new JsonObject {
                            ["reason"] = "user_hangup"
                        });
                    }
                }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return;
        }

        var sent = await sending;
        if (!Alive(c)) {
            // The invitation went out after the call was hung up here: the room is told, or the other side would ring for a call
            // that is already over (the hangup it saw before the invitation found no call to end).
            if (sent) {
                _ = Send(c, "m.call.hangup", new JsonObject {
                    ["reason"] = "user_hangup"
                });
            }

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
            c.Info.Phase != CallPhase.Ringing || c.Offer == null)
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

        try {
            await peer.SetRemoteDescription(c.Offer);
            if (!Alive(c))
                return;
            c.RemoteSet = true;
            foreach (var x in c.PendingRemote.ToList()) {
                try {
                    await peer.AddIceCandidate(x);
                } catch (Exception e) {
                    // A candidate that does not fit is skipped; the others may.
                    Fail(c, "candidate", e);
                }

                if (!Alive(c))
                    return;
            }

            c.PendingRemote.Clear();
            var answer = await peer.CreateAnswer();
            if (!Alive(c))
                return;
            await peer.SetLocalDescription(answer);
            if (!Alive(c))
                return;
            var extra = StreamMetadata(c);
            extra["answer"] = Describe(answer);
            var sent = await Send(c, "m.call.answer", extra);
            if (!sent) {
                // The other side never learns the call was picked up: it is ended here, with the failure on the screen.
                if (Alive(c))
                    End(c, EndReason.Failed, true);
                return;
            }
        } catch (Exception e) {
            // An answer that cannot be made or sent is no call: the other side is told and the screen says it failed.
            Fail(c, "the answer", e);
            if (Alive(c)) {
                _ = Send(c, "m.call.hangup", new JsonObject {
                    ["reason"] = "user_media_failed"
                });
                End(c, EndReason.Failed, true);
            }

            return;
        }

        // The candidates found while the answer was being made go now.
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

    private static bool CameraOnIn(JsonObject content)
    {
        return content["org.matrix.msc3077.sdp_stream_metadata"] is JsonObject
                   meta
               && meta.Any(m => m.Value is JsonObject o &&
                                Text(o, "purpose") == "m.usermedia"
                                && o["video_muted"] is JsonValue v &&
                                v.TryGetValue<bool>(out var muted) &&
                                !muted);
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
            var lifetime = Lifetime(e.Content);
            // Found by a sync after the call was over: nobody is rung for it.
            if (TimeSpan.FromMilliseconds(e.AgeMs) >=
                (lifetime < InviteLifetime ? lifetime : InviteLifetime))
                return;
            if (c is { Info.Phase: CallPhase.Ended })
                call = null;
            if (call != null && call.Info.CallId != callId) {
                try {
                    await transport.Send(e.RoomId, "m.call.reject",
                        new JsonObject {
                            ["call_id"] = callId,
                            ["party_id"] = transport.NewId(),
                            ["version"] = Version,
                            ["reason"] = "user_busy",
                        });
                } catch (Exception ex) {
                    Fail(null, "reject a second call", ex);
                    // The caller learns by the timeout.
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
            next.RemoteParty = Text(e.Content, "party_id");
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
                // Only the session that was picked is in the call: the candidates of another session of the same person (two
                // devices answered) are not for this connection.
                var from = Text(e.Content, "party_id");
                if (c.RemoteParty != null && from != null &&
                    from != c.RemoteParty)
                    return;
                var list = e.Content["candidates"] as JsonArray;
                if (list == null) {
                    logger.Warn(
                        "CallSignalling Error: candidates that cannot " +
                        $"be read {e.EventId}");
                    return;
                }

                foreach (var node in list) {
                    if (node is not JsonObject o)
                        continue;
                    var text = Text(o, "candidate");
                    if (string.IsNullOrEmpty(text))
                        continue;
                    var cand = new IceCandidate(
                        text,
                        Text(o, "sdpMid"),
                        Number(o, "sdpMLineIndex")
                    );
                    if (c.RemoteSet && c.Peer != null) {
                        try {
                            await c.Peer.AddIceCandidate(cand);
                        } catch (Exception ex) {
                            // Skipped: another candidate may connect.
                            Fail(c, "candidate", ex);
                        }

                        if (!Alive(c))
                            return;
                    } else
                        c.PendingRemote.Add(cand);
                }

                break;
            case "m.call.select_answer":
                if (mine)
                    return;
                // Two sessions of the other person answered, and the caller took one: this one is not in the call any more, and
                // its microphone and camera must not stay on behind a call that looks connected.
                var picked = Text(e.Content, "selected_party_id");
                if (picked != null && picked != c.Party) {
                    logger.Info("CallSignalling call not selected: " +
                                $"{c.Info.CallId}");
                    End(c, EndReason.Cancelled, true);
                }

                break;
            case "m.call.hangup" or "m.call.reject":
                if (mine) {
                    if (c.Info.Incoming && c.Info.Phase == CallPhase.Ringing)
                        End(c, EndReason.Cancelled, true);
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

    private Task Timeout(TimeSpan delay)
    {
        var done = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Later(() => done.TrySetResult(), delay);
        return done.Task;
    }

    /// <summary>
    /// The other side offers again (<c>m.call.negotiate</c> with an offer). Ignoring it would leave the two sides describing different
    /// media, so it is answered; a negotiation that does not finish is logged and kept in the state, and the call goes on as it was.
    /// </summary>
    private async Task Negotiated(Live c, CallEvent e, bool mine)
    {
        var party = Text(e.Content, "party_id");
        if (mine || (c.RemoteParty != null && party != c.RemoteParty) ||
            c.Info.Phase != CallPhase.Connected)
            return;
        // A negotiation that was found by a sync long after it was sent describes media that no longer is: applying it would
        // overwrite the description in force with an old one.
        var lifetime = Lifetime(e.Content);
        if (TimeSpan.FromMilliseconds(e.AgeMs) >=
            (lifetime < InviteLifetime ? lifetime : InviteLifetime)) {
            logger.Info($"CallSignalling stale negotiation ignored: " +
                        $"{e.EventId}");
            return;
        }

        var description = ReadDescription(e.Content["description"]);
        if (description == null) {
            Fail(c, "negotiation",
                new InvalidOperationException(
                    "the description cannot be read"));
            return;
        }

        // The other side answering an offer of mine; nothing here offers again yet, so there is nothing to set.
        if (description.Type != "offer")
            return;
        if (c.Peer == null) {
            Fail(c, "negotiation",
                new InvalidOperationException("there is no connection"));
            return;
        }

        // One description at a time: a second offer must not change the peer while the one before it is still being applied (the
        // native calls cannot be cancelled, and overlapping them loses offers and corrupts the state).
        if (c.Processing) {
            Fail(c, "negotiation",
                new InvalidOperationException(
                    "another one is still being applied"));
            return;
        }

        c.Processing = true;
        // A negotiation that timed out is stale: its late steps must not touch the peer or send an answer that is no longer wanted.
        // The token is what makes it stale, and what each step of Negotiate checks.
        var work = Negotiate(c, c.Peer, description, ++c.Negotiation);
        try {
            if (await Task.WhenAny(work, Timeout(NegotiateTimeout)) != work) {
                c.Negotiation++;
                // The native call cannot be cancelled: the gate stays closed until it really ends, so no second description
                // changes the peer while it is still running; what comes meanwhile is refused with the reason, not silently.
                _ = work.ContinueWith(t => {
                        _ = t.Exception;
                        c.Processing = false;
                    }, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                throw new TimeoutException("no end to it after 8 s");
            }

            await work;
            c.Processing = false;
        } catch (Exception ex) {
            Fail(c, "negotiation", ex);
            // Cleared here only when the work really ended: a timeout leaves it running, and its continuation clears the gate.
            if (work.IsCompleted)
                c.Processing = false;
        }
    }

    /// <summary>Whether that negotiation is still the one to finish (the call may have ended or the negotiation timed out).</summary>
    private bool IsCurrent(Live c, int token)
    {
        return Alive(c) && c.Negotiation == token;
    }

    private async Task Negotiate(Live c, IPeer peer,
        SessionDescription description, int token)
    {
        await peer.SetRemoteDescription(description);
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

    private async Task Answered(Live c, CallEvent e, bool mine)
    {
        if (mine) {
            // My other session picked up the call that rings here too.
            if (c.Info.Incoming && c.Info.Phase == CallPhase.Ringing
                                && Text(e.Content, "party_id") != c.Party)
                End(c, EndReason.Cancelled, true);
            return;
        }

        // An answer to a call I did not place, or a second answer: the first one stands.
        if (c.Info.Incoming || c.RemoteParty != null)
            return;
        c.RemoteParty = Text(e.Content, "party_id") ?? "unknown";
        c.StopTimer?.Invoke();
        c.StopTimer = null;
        c.Info = c.Info with {
            Phase = CallPhase.Connecting
        };
        var answer = ReadDescription(e.Content["answer"]);
        if (answer == null || c.Peer == null) {
            Fail(c, "the other side's answer",
                new InvalidOperationException("the answer cannot be read"));
            End(c, EndReason.Failed, true);
            return;
        }

        if (c.Processing) {
            // One description at a time: the peer must not change while another answer or negotiation is still being applied.
            Fail(c, "the other side's answer",
                new InvalidOperationException(
                    "another one is still being applied"));
            return;
        }

        c.Processing = true;
        try {
            await c.Peer.SetRemoteDescription(answer);
            if (!Alive(c))
                return;
            c.RemoteSet = true;
            foreach (var x in c.PendingRemote.ToList()) {
                try {
                    await c.Peer.AddIceCandidate(x);
                } catch (Exception ex) {
                    Fail(c, "candidate", ex);
                }

                if (!Alive(c))
                    return;
            }

            c.PendingRemote.Clear();
        } catch (Exception ex) {
            Fail(c, "the other side's answer", ex);
            if (Alive(c))
                End(c, EndReason.Failed, true);
            return;
        } finally {
            c.Processing = false;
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
