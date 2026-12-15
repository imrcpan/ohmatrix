using System.Text.Json.Nodes;
using OhMatrix.Core.Calls;
using Xunit;

namespace OhMatrix.Tests.Calls;

public class CallSignallingTests {
    private sealed class Clock {
        public DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

        private readonly List<(DateTimeOffset At, Action Run, bool[] Cancelled)>
            timers = [];

        public Action Later(Action run, TimeSpan delay)
        {
            var cancelled = new[] {
                false
            };
            timers.Add((Now + delay, run, cancelled));
            return () => cancelled[0] = true;
        }

        public void Advance(TimeSpan by)
        {
            Now += by;
            foreach (var t in timers.Where(t => t.At <= Now && !t.Cancelled[0])
                         .ToList()) {
                t.Cancelled[0] = true;
                t.Run();
            }
        }
    }

    private sealed class FakePeer : IPeer {
        public readonly List<string> Calls = [];
        public readonly List<IceCandidate> Added = [];
        public IReadOnlyList<IceServer> Servers = [];
        public bool Closed;
        public bool RefuseRemote;

        /// <summary>When set, an answer waits for it: a negotiation that never finishes in time.</summary>
        public TaskCompletionSource? AnswerGate;

        private bool local, remote;
        private static int counter;

        public event Action<IceCandidate?>? Candidate;
        public event Action<PeerState>? Connection;
        public event Action<string>? Problem;

        public Task<SessionDescription> CreateOffer() =>
            Task.FromResult(new SessionDescription("offer",
                "v=0\nm=audio\n" + (Video ? "m=video\n" : "")));

        public async Task<SessionDescription> CreateAnswer()
        {
            if (AnswerGate != null)
                await AnswerGate.Task;
            return new SessionDescription("answer", "v=0\nm=audio\n");
        }

        public bool Video;

        public Task SetLocalDescription(SessionDescription d)
        {
            Calls.Add("local " + d.Type);
            local = true;
            Candidate?.Invoke(
                new IceCandidate("candidate:" + ++counter, "0", 0));
            Candidate?.Invoke(null);
            Check();
            return Task.CompletedTask;
        }

        public Task SetRemoteDescription(SessionDescription d)
        {
            if (RefuseRemote)
                throw new InvalidOperationException(
                    "the description is refused");
            Calls.Add("remote " + d.Type);
            remote = true;
            Check();
            return Task.CompletedTask;
        }

        public Task AddIceCandidate(IceCandidate c)
        {
            Added.Add(c);
            return Task.CompletedTask;
        }

        private void Check()
        {
            if (local && remote)
                Connection?.Invoke(PeerState.Connected);
        }

        public void Drop(PeerState state) => Connection?.Invoke(state);

        /// <summary>A candidate this side found.</summary>
        public void Found(string candidate) =>
            Candidate?.Invoke(new IceCandidate(candidate, "0", 0));

        /// <summary>What the media could not do (the way the element reports it).</summary>
        public void ProblemNow(string why) => Problem?.Invoke(why);

        public void Close() => Closed = true;
    }

    private sealed class Media : ICallMedia {
        public readonly List<string> Log = [];
        public bool Refuse;

        /// <summary>When set, the devices take their time to start, so a hangup can come while they do.</summary>
        public TaskCompletionSource? Gate;

        public string? StreamId => "stream-1";

        public CallDevices Devices() => new([], []);

        public void UseDevice(bool camera, string id) =>
            Log.Add($"use {camera} {id}");

        public async Task Start(IPeer peer, bool video)
        {
            if (Refuse)
                throw new InvalidOperationException("denied");
            if (Gate != null)
                await Gate.Task;
            Log.Add("start " + video);
        }

        public void SetMuted(bool muted) => Log.Add("muted " + muted);

        public void SetCameraOff(bool off) => Log.Add("camera " + off);

        public void Stop() => Log.Add("stop");
    }

    private sealed class Side : ICallTransport {
        public readonly string User;
        public readonly Clock Clock;
        public readonly Media MediaFake = new();
        public readonly List<FakePeer> Peers = [];
        public readonly List<(string Type, JsonObject Content)> Sent = [];
        public readonly List<CallInfo?> Changes = [];
        public CallSignalling Signalling = null!;
        public Side? Other;
        public bool VideoOffer;
        public IReadOnlyList<IceServer> Relay = [];
        public bool TurnFails;
        public bool PeerFails;
        public readonly HashSet<string> RefuseSend = [];

        /// <summary>When set, the invitation waits for it: a slow room that takes it after the call was hung up.</summary>
        public TaskCompletionSource? InviteGate;

        /// <summary>Whether the invitation has been handed to the room (and is waiting for it, if it is slow).</summary>
        public bool InviteStarted;

        private int ids;

        public Side(string user, Clock clock)
        {
            User = user;
            Clock = clock;
            Signalling = new CallSignalling(this, () => User, Changes.Add);
        }

        public ICallMedia Media => MediaFake;
        public DateTimeOffset Now => Clock.Now;

        public async Task Send(string roomId, string type, JsonObject content)
        {
            if (type == "m.call.invite" && InviteGate != null) {
                InviteStarted = true;
                await InviteGate.Task;
            }

            if (RefuseSend.Contains(type))
                throw new InvalidOperationException("the room refused it");
            Sent.Add((type,
                JsonNode.Parse(content.ToJsonString())!.AsObject()));
            if (Other != null)
                await Other.Signalling.Receive(new CallEvent(roomId, type, User,
                    "$" + Sent.Count,
                    0,
                    JsonNode.Parse(content.ToJsonString())!.AsObject()));
        }

        public IPeer NewPeer(IReadOnlyList<IceServer> servers)
        {
            if (PeerFails)
                throw new InvalidOperationException(
                    "no connection could be made");
            var peer = new FakePeer {
                Video = VideoOffer,
                Servers = servers,
            };
            Peers.Add(peer);
            return peer;
        }

        public Task<IReadOnlyList<IceServer>> IceServers() =>
            TurnFails
                ? Task.FromException<IReadOnlyList<IceServer>>(
                    new InvalidOperationException("the server said no"))
                : Task.FromResult(Relay);

        public Action Later(Action action, TimeSpan delay) =>
            Clock.Later(action, delay);

        public string NewId() => User + "-" + ++ids;
    }

    private static (Side Caller, Side Callee, Clock Clock) Pair()
    {
        var clock = new Clock();
        var caller = new Side("@a:s", clock);
        var callee = new Side("@b:s", clock);
        caller.Other = callee;
        callee.Other = caller;
        return (caller, callee, clock);
    }

    [Fact]
    public async Task A_call_rings_is_answered_connects_and_is_hung_up()
    {
        var (caller, callee, clock) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        Assert.Equal(CallPhase.Ringing, caller.Signalling.Current!.Phase);
        Assert.False(caller.Signalling.Current.Incoming);
        var ringing = callee.Signalling.Current!;
        Assert.Equal((CallPhase.Ringing, true, "@a:s"),
            (ringing.Phase, ringing.Incoming, ringing.Peer));
        Assert.Equal("m.call.invite", caller.Sent[0].Type);
        Assert.Equal("@b:s", (string?)caller.Sent[0].Content["invitee"]);
        Assert.Equal("1", (string?)caller.Sent[0].Content["version"]);

        await callee.Signalling.Answer(false);
        Assert.Equal(CallPhase.Connected, callee.Signalling.Current!.Phase);
        Assert.Equal(CallPhase.Connected, caller.Signalling.Current!.Phase);
        Assert.Equal(clock.Now, caller.Signalling.Current.ConnectedAt);
        Assert.Contains(caller.Sent, s => s.Type == "m.call.select_answer");

        await caller.Signalling.Hangup();
        Assert.Equal(EndReason.Hangup, caller.Signalling.Current!.EndReason);
        Assert.Equal(CallPhase.Ended, callee.Signalling.Current!.Phase);
        Assert.Contains("stop", caller.MediaFake.Log);
        Assert.True(caller.Peers[0].Closed);
        caller.Signalling.Dismiss();
        Assert.Null(caller.Signalling.Current);
    }

    [Fact]
    public async Task Candidates_go_in_one_event_and_wait_for_the_answer()
    {
        var (caller, callee, clock) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        // The caller found its candidates, but the other session is not known yet: nothing is sent.
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.DoesNotContain(caller.Sent, s => s.Type == "m.call.candidates");
        await callee.Signalling.Answer(false);
        var batch = caller.Sent.Single(s => s.Type == "m.call.candidates");
        Assert.Single(batch.Content["candidates"]!.AsArray());
        Assert.Single(callee.Peers[0].Added);
    }

    [Fact]
    public async Task Candidates_that_come_before_the_answer_are_kept_for_it()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Receive(new CallEvent("!r", "m.call.candidates",
            "@a:s", "$c", 0,
            new JsonObject {
                ["call_id"] = caller.Signalling.Current!.CallId,
                ["party_id"] =
                    caller.Sent[0].Content["party_id"]!.GetValue<string>(),
                ["candidates"] = new JsonArray(new JsonObject {
                    ["candidate"] = "candidate:early",
                    ["sdpMid"] = "0",
                    ["sdpMLineIndex"] = 0
                }),
            }));
        Assert.Empty(callee.Peers);
        await callee.Signalling.Answer(false);
        Assert.Contains(callee.Peers[0].Added,
            c => c.Candidate == "candidate:early");
    }

    [Fact]
    public async Task Turning_a_ringing_call_away_rejects_it()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Hangup();
        Assert.Equal("m.call.reject", callee.Sent[0].Type);
        Assert.Equal(EndReason.Rejected, caller.Signalling.Current!.EndReason);
    }

    [Fact]
    public async Task
        Nobody_answering_ends_the_call_after_the_invitation_lifetime()
    {
        var (caller, callee, clock) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(EndReason.Unanswered,
            caller.Signalling.Current!.EndReason);
        Assert.Equal("invite_timeout",
            (string?)caller.Sent.Last().Content["reason"]);
        // The one called stops ringing too: by its own timer or by the hangup, whichever comes first.
        Assert.Equal(CallPhase.Ended, callee.Signalling.Current!.Phase);
    }

    [Fact]
    public async Task A_second_invitation_is_told_the_line_is_busy()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Receive(new CallEvent("!x", "m.call.invite",
            "@c:s", "$i", 0,
            new JsonObject {
                ["call_id"] = "other",
                ["party_id"] = "other-party",
                ["lifetime"] = 60000,
                ["offer"] = new JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0"
                },
            }));
        var reject = callee.Sent.Single(s => s.Type == "m.call.reject");
        Assert.Equal("user_busy", (string?)reject.Content["reason"]);
        Assert.Equal(caller.Signalling.Current!.CallId,
            callee.Signalling.Current!.CallId);
    }

    [Fact]
    public async Task An_invitation_found_late_is_not_rung_for()
    {
        var (_, callee, _) = Pair();
        await callee.Signalling.Receive(new CallEvent("!r", "m.call.invite",
            "@a:s", "$i", 61_000,
            new JsonObject {
                ["call_id"] = "old",
                ["lifetime"] = 60000,
                ["offer"] = new JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0"
                },
            }));
        Assert.Null(callee.Signalling.Current);
    }

    [Fact]
    public async Task
        A_video_offer_is_a_video_call_and_the_camera_can_be_turned_off()
    {
        var (caller, callee, _) = Pair();
        caller.VideoOffer = true;
        await caller.Signalling.Place("!r", "@b:s", true);
        Assert.True(callee.Signalling.Current!.Video);
        await callee.Signalling.Answer(true);
        Assert.Contains("start True", callee.MediaFake.Log);
        callee.Signalling.SetCameraOff(true);
        callee.Signalling.SetMuted(true);
        Assert.Contains("camera True", callee.MediaFake.Log);
        Assert.Contains("muted True", callee.MediaFake.Log);
        Assert.True(callee.Signalling.Current!.Muted);
    }

    [Fact]
    public async Task Refused_devices_end_the_call_without_a_trace()
    {
        var (caller, _, _) = Pair();
        caller.MediaFake.Refuse = true;
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caller.Signalling.Place("!r", "@b:s", false));
        Assert.Equal("no_media", e.Message);
        Assert.Null(caller.Signalling.Current);
    }

    [Fact]
    public async Task
        A_dropped_connection_is_poor_until_it_returns_and_a_failed_one_ends()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        caller.Peers[0].Drop(PeerState.Disconnected);
        Assert.True(caller.Signalling.Current!.Poor);
        caller.Peers[0].Drop(PeerState.Connected);
        Assert.False(caller.Signalling.Current!.Poor);
        caller.Peers[0].Drop(PeerState.Failed);
        Assert.Equal(EndReason.Failed, caller.Signalling.Current!.EndReason);
    }

    [Fact]
    public async Task A_call_placed_twice_is_busy()
    {
        var (caller, _, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caller.Signalling.Place("!r", "@b:s", false));
        Assert.Equal("busy", e.Message);
    }

    [Fact]
    public async Task
        An_answer_that_cannot_be_sent_ends_the_call_with_the_failure()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        callee.RefuseSend.Add("m.call.answer");
        await callee.Signalling.Answer(false);
        var info = callee.Signalling.Current!;
        Assert.Equal(CallPhase.Ended, info.Phase);
        Assert.Equal(EndReason.Failed, info.EndReason);
        Assert.Equal("send m.call.answer", info.LastIssue!.Where);
        Assert.Contains("stop", callee.MediaFake.Log);
        Assert.True(callee.Peers[0].Closed);
    }

    [Fact]
    public async Task An_invitation_that_cannot_be_sent_ends_the_call()
    {
        var (caller, _, _) = Pair();
        caller.RefuseSend.Add("m.call.invite");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caller.Signalling.Place("!r", "@b:s", false));
        Assert.Equal("the invitation could not be sent", e.Message);
        var info = caller.Signalling.Current!;
        Assert.Equal(CallPhase.Ended, info.Phase);
        Assert.Equal(EndReason.Failed, info.EndReason);
        Assert.Equal("send m.call.invite", info.LastIssue!.Where);
        Assert.Contains("stop", caller.MediaFake.Log);
        Assert.True(caller.Peers[0].Closed);
    }

    [Fact]
    public async Task A_connection_that_cannot_be_made_ends_the_call()
    {
        var (caller, _, _) = Pair();
        caller.PeerFails = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caller.Signalling.Place("!r", "@b:s", false));
        var info = caller.Signalling.Current!;
        Assert.Equal(CallPhase.Ended, info.Phase);
        Assert.Equal("the connection", info.LastIssue!.Where);
        Assert.DoesNotContain("start false", caller.MediaFake.Log);
    }

    [Fact]
    public async Task Hanging_up_while_the_devices_start_sends_no_invitation()
    {
        var (caller, _, clock) = Pair();
        caller.MediaFake.Gate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var placing = caller.Signalling.Place("!r", "@b:s", false);
        await Task.Yield();
        await caller.Signalling.Hangup();
        caller.MediaFake.Gate.SetResult();
        await placing;
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.DoesNotContain(caller.Sent, s => s.Type == "m.call.invite");
        Assert.Equal(CallPhase.Ended, caller.Signalling.Current!.Phase);
        Assert.Contains("stop", caller.MediaFake.Log);
    }

    [Fact]
    public async Task
        An_invitation_that_goes_out_after_the_hangup_is_followed_by_one()
    {
        var clock = new Clock();
        var caller = new Side("@a:s", clock);
        caller.InviteGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var placing = caller.Signalling.Place("!r", "@b:s", false);
        while (!caller.InviteStarted)
            await Task.Yield();
        // Hung up while the room has the invitation and has not taken it yet.
        await caller.Signalling.Hangup();
        caller.InviteGate.SetResult();
        await placing;
        var hangups = caller.Sent
            .Where(s => s.Type == "m.call.hangup").ToList();
        // One from the hangup, and one that stops the ringing the invitation would have started.
        Assert.Equal(2, hangups.Count);
        Assert.Equal("user_hangup", (string?)hangups[1].Content["reason"]);
        Assert.Equal(CallPhase.Ended, caller.Signalling.Current!.Phase);
        Assert.Contains("stop", caller.MediaFake.Log);
    }

    [Fact]
    public async Task Events_for_a_call_that_is_over_do_not_touch_it()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        await caller.Signalling.Hangup();
        var peer = caller.Peers[0];
        var calls = peer.Calls.Count;
        var added = peer.Added.Count;
        var info = caller.Signalling.Current!;
        var issues = info.Issues;
        var callId = info.CallId;
        // A late negotiation, candidates and a hangup of the other side: all for a call that has let its connection go.
        await caller.Signalling.Receive(new CallEvent("!r", "m.call.negotiate",
            "@b:s", "$n", 0, new JsonObject {
                ["call_id"] = callId,
                ["party_id"] = "theirs",
                ["description"] = new JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0\nm=audio\n",
                },
            }));
        await caller.Signalling.Receive(new CallEvent("!r",
            "m.call.candidates", "@b:s", "$c", 0, new JsonObject {
                ["call_id"] = callId,
                ["candidates"] = new JsonArray(new JsonObject {
                    ["candidate"] = "candidate:late",
                    ["sdpMid"] = "0",
                    ["sdpMLineIndex"] = 0
                }),
            }));
        await caller.Signalling.Receive(new CallEvent("!r", "m.call.hangup",
            "@b:s", "$h", 0, new JsonObject {
                ["call_id"] = callId,
                ["reason"] = "user_hangup"
            }));
        var now = caller.Signalling.Current!;
        Assert.Equal(CallPhase.Ended, now.Phase);
        Assert.Equal(EndReason.Hangup, now.EndReason);
        Assert.Equal(issues, now.Issues);
        Assert.Equal(calls, peer.Calls.Count);
        Assert.Equal(added, peer.Added.Count);
    }

    [Fact]
    public async Task
        Candidates_that_cannot_be_sent_are_tried_again_on_their_own()
    {
        var (caller, callee, clock) = Pair();
        caller.RefuseSend.Add("m.call.candidates");
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        await Task.Yield();
        Assert.DoesNotContain(caller.Sent,
            s => s.Type == "m.call.candidates");
        var issues = caller.Signalling.Current!.Issues;
        Assert.Equal(1, issues);
        // The room takes it again; the retry does not wait for another candidate to come.
        caller.RefuseSend.Remove("m.call.candidates");
        clock.Advance(TimeSpan.FromSeconds(2));
        await Task.Yield();
        Assert.Contains(caller.Sent, s => s.Type == "m.call.candidates");
        Assert.Equal(issues, caller.Signalling.Current.Issues);
    }

    [Fact]
    public async Task
        Candidates_that_cannot_be_sent_are_kept_for_the_next_batch()
    {
        var (caller, callee, clock) = Pair();
        caller.RefuseSend.Add("m.call.candidates");
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, caller.Signalling.Current!.Issues);
        Assert.Equal("send m.call.candidates",
            caller.Signalling.Current.LastIssue!.Where);
        Assert.DoesNotContain(caller.Sent,
            s => s.Type == "m.call.candidates");
        // The batch that failed is kept, and the next one carries it too.
        caller.RefuseSend.Remove("m.call.candidates");
        caller.Peers[0].Found("mine");
        clock.Advance(TimeSpan.FromSeconds(1));
        var batch = caller.Sent.Single(s => s.Type == "m.call.candidates");
        var sent = batch.Content["candidates"]!.AsArray()
            .Select(c => (string?)c!["candidate"]).ToList();
        Assert.Equal(2, sent.Count);
        Assert.Contains("mine", sent);
    }

    [Fact]
    public async Task The_relay_state_is_unknown_until_the_homeserver_answers()
    {
        var (caller, _, _) = Pair();
        var placing = caller.Signalling.Place("!r", "@b:s", false);
        Assert.Equal(TurnState.Unknown,
            caller.Changes.First(c => c != null)!.Turn);
        await placing;
        Assert.Equal(TurnState.None, caller.Signalling.Current!.Turn);
    }

    [Fact]
    public async Task The_last_failure_stays_on_the_ended_call()
    {
        var (caller, _, _) = Pair();
        caller.TurnFails = true;
        await caller.Signalling.Place("!r", "@b:s", false);
        await caller.Signalling.Hangup();
        var info = caller.Signalling.Current!;
        Assert.Equal(CallPhase.Ended, info.Phase);
        Assert.Equal("turn servers", info.LastIssue!.Where);
    }

    [Fact]
    public async Task A_negotiation_that_times_out_sends_no_late_answer()
    {
        var (caller, callee, clock) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        var party = (string?)callee.Sent
            .Single(s => s.Type == "m.call.answer").Content["party_id"];
        caller.Peers[0].AnswerGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handling = caller.Signalling.Receive(new CallEvent("!r",
            "m.call.negotiate", "@b:s", "$n", 0, new JsonObject {
                ["call_id"] = caller.Signalling.Current!.CallId,
                ["party_id"] = party,
                ["description"] = new JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0\nm=video\n",
                },
            }));
        await Task.Yield();
        clock.Advance(TimeSpan.FromSeconds(8));
        await handling;
        Assert.Equal("negotiation",
            caller.Signalling.Current!.LastIssue!.Where);
        Assert.DoesNotContain(caller.Sent,
            s => s.Type == "m.call.negotiate");
        // The work that was waiting finishes late; it must not answer any more.
        caller.Peers[0].AnswerGate.SetResult();
        await Task.Delay(10);
        Assert.DoesNotContain(caller.Sent,
            s => s.Type == "m.call.negotiate");
    }

    [Fact]
    public async Task
        Relay_servers_that_cannot_be_asked_are_a_failure_in_the_state()
    {
        var (caller, _, _) = Pair();
        caller.TurnFails = true;
        await caller.Signalling.Place("!r", "@b:s", false);
        var info = caller.Signalling.Current!;
        Assert.Equal(TurnState.Failed, info.Turn);
        Assert.Equal("turn servers", info.LastIssue!.Where);
        Assert.Equal("the server said no", info.LastIssue.Message);
        Assert.Equal(CallPhase.Ringing, info.Phase);
    }

    [Fact]
    public async Task A_homeserver_with_no_relay_servers_is_not_a_failure()
    {
        var (caller, _, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        Assert.Equal(TurnState.None, caller.Signalling.Current!.Turn);
        Assert.Equal(0, caller.Signalling.Current.Issues);
        Assert.Null(caller.Signalling.Current.LastIssue);
    }

    [Fact]
    public async Task Relay_servers_from_the_homeserver_reach_the_connection()
    {
        var (caller, _, _) = Pair();
        caller.Relay = [new IceServer(["turn:example.org"], "u", "p")];
        await caller.Signalling.Place("!r", "@b:s", false);
        Assert.Equal(TurnState.Ok, caller.Signalling.Current!.Turn);
        Assert.Equal(caller.Relay, caller.Peers[0].Servers);
    }

    [Fact]
    public async Task
        Refused_devices_are_kept_in_the_state_before_the_call_goes()
    {
        var (caller, _, _) = Pair();
        caller.MediaFake.Refuse = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caller.Signalling.Place("!r", "@b:s", false));
        var before = caller.Changes.Last(c => c != null)!;
        Assert.Equal("microphone and camera", before.LastIssue!.Where);
        Assert.Equal("denied", before.LastIssue.Message);
        Assert.Null(caller.Signalling.Current);
    }

    [Fact]
    public async Task An_offer_to_negotiate_again_is_answered()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        var party = (string?)callee.Sent
            .Single(s => s.Type == "m.call.answer").Content["party_id"];
        await caller.Signalling.Receive(new CallEvent("!r",
            "m.call.negotiate", "@b:s", "$n", 0, new JsonObject {
                ["call_id"] = caller.Signalling.Current!.CallId,
                ["party_id"] = party,
                ["description"] = new JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0\nm=video\n",
                },
            }));
        var reply = caller.Sent.Single(s => s.Type == "m.call.negotiate");
        Assert.Equal("answer",
            (string?)reply.Content["description"]!.AsObject()["type"]);
        Assert.Contains("remote offer", caller.Peers[0].Calls);
        Assert.Contains("local answer", caller.Peers[0].Calls);
    }

    [Fact]
    public async Task A_negotiation_that_fails_is_kept_and_the_call_goes_on()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        caller.Peers[0].RefuseRemote = true;
        var party = (string?)callee.Sent
            .Single(s => s.Type == "m.call.answer").Content["party_id"];
        await caller.Signalling.Receive(new CallEvent("!r",
            "m.call.negotiate", "@b:s", "$n", 0, new JsonObject {
                ["call_id"] = caller.Signalling.Current!.CallId,
                ["party_id"] = party,
                ["description"] = new JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0\nm=video\n",
                },
            }));
        var info = caller.Signalling.Current!;
        Assert.Equal(CallPhase.Connected, info.Phase);
        Assert.Equal("negotiation", info.LastIssue!.Where);
        Assert.Equal("the description is refused", info.LastIssue.Message);
        Assert.DoesNotContain(caller.Sent,
            s => s.Type == "m.call.negotiate");
    }

    [Fact]
    public async Task A_media_problem_is_kept_on_the_call()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        // The element says what it could not do: the call goes on, and the screen shows why it is silent.
        caller.Peers[0].ProblemNow("the incoming audio cannot be decoded");
        var info = caller.Signalling.Current!;
        Assert.Equal(CallPhase.Connected, info.Phase);
        Assert.Equal("the media", info.LastIssue!.Where);
        Assert.Equal("the incoming audio cannot be decoded",
            info.LastIssue.Message);
    }

    [Fact]
    public async Task A_session_that_was_not_picked_lets_the_call_go()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        Assert.Equal(CallPhase.Connected, callee.Signalling.Current!.Phase);
        // Two sessions of @b answered, and the caller took the other one: this one is not in the call any more.
        await callee.Signalling.Receive(new CallEvent("!r",
            "m.call.select_answer", "@a:s", "$s", 0, new JsonObject {
                ["call_id"] = callee.Signalling.Current!.CallId,
                ["party_id"] = caller.Sent[0].Content["party_id"]!
                    .GetValue<string>(),
                ["selected_party_id"] = "another-session",
            }));
        var info = callee.Signalling.Current!;
        Assert.Equal(CallPhase.Ended, info.Phase);
        Assert.Equal(EndReason.Cancelled, info.EndReason);
        Assert.Contains("stop", callee.MediaFake.Log);
        Assert.True(callee.Peers[0].Closed);
    }

    [Fact]
    public async Task
        Candidates_of_another_session_are_not_put_on_the_connection()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        var callId = caller.Signalling.Current!.CallId;
        var party = (string?)callee.Sent
            .Single(s => s.Type == "m.call.answer").Content["party_id"];
        await caller.Signalling.Receive(Candidates("@b:s", "$c1", callId,
            party!, "one"));
        // Another session of the same person: not this connection.
        await caller.Signalling.Receive(Candidates("@b:s", "$c2", callId,
            "another-session", "two"));
        Assert.Contains(caller.Peers[0].Added, c => c.Candidate == "one");
        Assert.DoesNotContain(caller.Peers[0].Added, c => c.Candidate == "two");
    }

    private static CallEvent Candidates(string sender, string eventId,
        string callId, string party, string candidate)
    {
        return new CallEvent("!r", "m.call.candidates", sender, eventId, 0,
            new JsonObject {
                ["call_id"] = callId,
                ["party_id"] = party,
                ["candidates"] = new JsonArray(new JsonObject {
                    ["candidate"] = candidate,
                    ["sdpMid"] = "0",
                    ["sdpMLineIndex"] = 0
                }),
            });
    }

    [Fact]
    public async Task
        An_event_of_another_room_or_person_does_not_move_the_call()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        var callId = caller.Signalling.Current!.CallId;
        // The same call id in another room: not this call.
        await caller.Signalling.Receive(new CallEvent("!other", "m.call.hangup",
            "@b:s", "$h", 0, new JsonObject {
                ["call_id"] = callId,
                ["reason"] = "user_hangup"
            }));
        Assert.Equal(CallPhase.Connected, caller.Signalling.Current!.Phase);
        // Someone else in the room: the call id is not theirs to end.
        await caller.Signalling.Receive(new CallEvent("!r", "m.call.hangup",
            "@evil:s", "$h2", 0, new JsonObject {
                ["call_id"] = callId,
                ["reason"] = "user_hangup"
            }));
        Assert.Equal(CallPhase.Connected, caller.Signalling.Current!.Phase);
    }

    [Fact]
    public async Task
        An_invitation_the_room_never_takes_ends_the_call_at_the_deadline()
    {
        var clock = new Clock();
        var caller = new Side("@a:s", clock);
        caller.InviteGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var placing = caller.Signalling.Place("!r", "@b:s", false);
        while (!caller.InviteStarted)
            await Task.Yield();
        // The room has had the invitation for fifteen seconds and has not taken it.
        clock.Advance(TimeSpan.FromSeconds(15));
        await Assert.ThrowsAsync<InvalidOperationException>(() => placing);
        var info = caller.Signalling.Current!;
        Assert.Equal(CallPhase.Ended, info.Phase);
        Assert.Equal(EndReason.Failed, info.EndReason);
        Assert.Equal("send m.call.invite", info.LastIssue!.Where);
        Assert.Contains("stop", caller.MediaFake.Log);
        // The invitation goes out afterwards: it is followed by a hangup, or the other side rings for a call that is over.
        caller.InviteGate.SetResult();
        await Task.Delay(20);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("m.call.hangup", caller.Sent[^1].Type);
    }

    [Fact]
    public async Task
        A_negotiation_that_times_out_lets_the_next_one_wait_its_turn()
    {
        var (caller, callee, clock) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        var party = (string?)callee.Sent
            .Single(s => s.Type == "m.call.answer").Content["party_id"];
        caller.Peers[0].AnswerGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var first = caller.Signalling.Receive(Negotiate(caller, party));
        await Task.Yield();
        clock.Advance(TimeSpan.FromSeconds(8));
        await first;
        Assert.Equal("negotiation",
            caller.Signalling.Current!.LastIssue!.Where);
        // The native work is still running: the next offer waits, and the peer is not changed meanwhile.
        var second = caller.Signalling.Receive(Negotiate(caller, party));
        await Task.Yield();
        Assert.Single(caller.Peers[0].Calls.Where(x => x == "remote offer"));
        // When it really ends, the one that waited is applied; the timed-out one answers nothing.
        caller.Peers[0].AnswerGate.SetResult();
        await second;
        await Task.Delay(20);
        Assert.Equal(2, caller.Peers[0].Calls.Count(x => x == "remote offer"));
        Assert.Single(caller.Sent, s => s.Type == "m.call.negotiate");
    }

    private static CallEvent Negotiate(Side side, string? party)
    {
        return new CallEvent("!r", "m.call.negotiate", "@b:s", "$n", 0,
            new JsonObject {
                ["call_id"] = side.Signalling.Current!.CallId,
                ["party_id"] = party,
                ["lifetime"] = 60_000,
                ["description"] = new JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0\nm=video\n",
                },
            });
    }

    [Fact]
    public async Task A_negotiation_found_too_late_is_not_applied()
    {
        var (caller, callee, _) = Pair();
        await caller.Signalling.Place("!r", "@b:s", false);
        await callee.Signalling.Answer(false);
        var party = (string?)callee.Sent
            .Single(s => s.Type == "m.call.answer").Content["party_id"];
        var issues = caller.Signalling.Current!.Issues;
        var late = new CallEvent("!r", "m.call.negotiate", "@b:s", "$n", 5_000,
            new JsonObject {
                ["call_id"] = caller.Signalling.Current.CallId,
                ["party_id"] = party,
                ["lifetime"] = 1_000,
                ["description"] = new JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0\nm=video\n",
                },
            });
        await caller.Signalling.Receive(late);
        Assert.Equal(issues, caller.Signalling.Current.Issues);
        Assert.DoesNotContain(caller.Peers[0].Calls,
            c => c == "remote offer");
        Assert.DoesNotContain(caller.Sent,
            s => s.Type == "m.call.negotiate");
    }
}
