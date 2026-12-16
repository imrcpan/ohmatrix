using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OhMatrix.Core.Calls;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Core.Theming;
using OhMatrix.Core.Ui.Account;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Chat;
using OhMatrix.Core.Ui.Chat.Composer;
using OhMatrix.Core.Ui.Chat.Messages;
using OhMatrix.Core.Ui.Media;
using OhMatrix.Core.Ui.Rooms;
using OhMatrix.Core.Ui.Settings;
using OhMatrix.Core.Ui.Shell;
using OhMatrix.Core.Ui.Support;
using OhMatrix.Core.Ui.Widgets;
using OhMatrix.Infra.Logging;
using Xunit;

namespace OhMatrix.Tests.Ui;

public partial class ChatPaneTests {
    private static readonly Logger logger = Logger.GetDefault();

    private static readonly long Now =
        new DateTimeOffset(2026, 11, 7, 12, 30, 0, TimeSpan.Zero)
            .ToUnixTimeMilliseconds();

    private sealed class FakeChat(
        IReadOnlyList<TimelineItem> first,
        IReadOnlyDictionary<string, TimelineItem>? server = null)
        : IChatSession {
        public event Action<IReadOnlyList<TimelineItem>>? Changed;
        public IReadOnlyList<TimelineItem> Items { get; private set; } = first;
        public readonly List<bool> Typed = [];

        public Task SetTyping(bool typing)
        {
            Typed.Add(typing);
            return Task.CompletedTask;
        }

        public readonly List<string> Sent = [];
        public bool Disposed;

        public event Action<IReadOnlyList<string>>? TypingChanged;
        public readonly List<string> Replies = [];
        public readonly List<string> Reacted = [];

        public void Type(params string[] names)
        {
            TypingChanged?.Invoke(names);
        }

        public readonly List<string> Attached = [];
        public readonly List<string> Stickers = [];

        public Task SendSticker(Sticker picture)
        {
            Stickers.Add(picture.Shortcode);
            return Task.CompletedTask;
        }

        public Task SendAttachment(string path, string mimeType, int? width,
            int? height)
        {
            Attached.Add(
                $"{Path.GetFileName(path)} {mimeType} {width}x{height}");
            return Task.CompletedTask;
        }

        public readonly List<string> Pins = [];

        public Task SetPinned(string itemId, bool pinned)
        {
            Pins.Add($"{itemId} {pinned}");
            return Task.CompletedTask;
        }

        // A message not in the loaded timeline: the server's (see the engine).
        public int Fetches;

        public Task<TimelineItem?> FetchEvent(string eventId)
        {
            Fetches++;
            return Task.FromResult(server != null &&
                                   server.TryGetValue(eventId, out var item)
                ? item
                : null);
        }

        public readonly List<string> Edits = [];
        public readonly List<string> Deleted = [];

        public Task Edit(string itemId, string text)
        {
            Edits.Add(itemId + ":" + text);
            return Task.CompletedTask;
        }

        public Task Delete(string itemId)
        {
            Deleted.Add(itemId);
            return Task.CompletedTask;
        }

        public readonly List<string> Retried = [];

        public Task Resend(string itemId)
        {
            Retried.Add("resend " + itemId);
            return Task.CompletedTask;
        }

        public Task Discard(string itemId)
        {
            Retried.Add("discard " + itemId);
            return Task.CompletedTask;
        }

        public Task ToggleReaction(string itemId, string key)
        {
            Reacted.Add(itemId + key);
            return Task.CompletedTask;
        }

        public readonly List<string> Mentioned = [];
        public int Reads;

        public Task Send(string text, string? replyToEventId = null,
            IReadOnlyList<string>? mentions = null)
        {
            if (replyToEventId != null)
                Replies.Add(replyToEventId);
            Sent.Add(text);
            Mentioned.AddRange(mentions ?? []);
            Items = [
                .. Items,
                new TimelineItem {
                    Id = "n" + Sent.Count,
                    Body = text,
                    IsOwn = true,
                    SenderId = "@me",
                    Ts = Now,
                    Sending = true,
                },
            ];
            Changed?.Invoke(Items);
            return Task.CompletedTask;
        }

        // When it is set, older history is not there until it is completed.
        public TaskCompletionSource<bool>? OlderGate;

        public Task<bool> LoadOlder()
        {
            return OlderGate?.Task ?? Task.FromResult(true);
        }

        public void Replace(IReadOnlyList<TimelineItem> items)
        {
            Items = items;
            Changed?.Invoke(items);
        }

        public Task MarkRead()
        {
            Reads++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }

    private sealed class Media : IMediaEngine {
        public readonly List<string> Asked = [];

        public Task<string?> Download(string source, string fileName,
            string mimeType)
        {
            Asked.Add($"download {source} {fileName} {mimeType}");
            return Task.FromResult<string?>("/tmp/" + fileName);
        }

        public Task<byte[]?> Thumbnail(string mxc, int width, int height)
        {
            Asked.Add($"{mxc} {width}x{height}");
            using var target = new Avalonia.Media.Imaging.RenderTargetBitmap(
                new Avalonia.PixelSize(width, height)
            );
            using (var ctx = target.CreateDrawingContext()) {
                ctx.DrawRectangle(
                    Avalonia.Media.Brushes.Orange,
                    null,
                    new Avalonia.Rect(0, 0, width, height)
                );
            }

            using var stream = new MemoryStream();
            target.Save(stream);
            return Task.FromResult<byte[]?>(stream.ToArray());
        }
    }

    private sealed class Devices : IDevicesEngine {
        public readonly List<string> Removed = [];
        private bool gone;

        public Task<IReadOnlyList<DeviceInfo>> ListDevices()
        {
            IReadOnlyList<DeviceInfo> all = gone
                ? [new DeviceInfo("D1", "This laptop", Now, null, true)]
                : [
                    new DeviceInfo("D1", "This laptop", Now, null, true),
                    new DeviceInfo("D2", "Phone", Now - 3 * 86_400_000L,
                        "10.0.0.7", false),
                    new DeviceInfo("D3", "Old tablet", null, null, false),
                ];
            return Task.FromResult(all);
        }

        public Task RemoveDevices(IReadOnlyList<string> ids, string password)
        {
            if (password != "pw")
                throw new EngineException(EngineErrorCode.Forbidden,
                    "Invalid password");
            Removed.AddRange(ids);
            gone = true;
            return Task.CompletedTask;
        }
    }

    private sealed class Security : ISecurityEngine {
        public SecurityState Current = SecurityState.NeedsRecovery;
        public readonly List<string> Keys = [];

        public Task<SecurityState> State() => Task.FromResult(Current);

        public Task<string> SetUp(string password)
        {
            if (password != "pw")
                throw new EngineException(EngineErrorCode.Forbidden,
                    "Wrong password");
            Current = SecurityState.Ready;
            return Task.FromResult("EsTc new key");
        }

        public Task RestoreWithRecoveryKey(string key)
        {
            if (key != "EsTc good key")
                throw new EngineException(EngineErrorCode.Forbidden,
                    "Wrong recovery key");
            Keys.Add(key);
            Current = SecurityState.Ready;
            return Task.CompletedTask;
        }
    }

    private static readonly Security Keys = new();

    private sealed class StickersFake : IStickersEngine {
        public List<Sticker> Pack = [
            new("cat", "mxc://s/cat", "image/png", 64, 64, 900),
            new("dog", "mxc://s/dog", "image/png", 64, 64, 900),
            new("owl", "mxc://s/owl", "image/png", 64, 64, 900),
        ];

        public IReadOnlyList<StickerGroup> Groups = [];
        public readonly List<string> Calls = [];

        public Task<(IReadOnlyList<Sticker> Stickers,
            IReadOnlyList<StickerGroup> Groups)> Load()
        {
            return Task
                .FromResult<(IReadOnlyList<Sticker>, IReadOnlyList<StickerGroup>
                    )>((Pack,
                    Groups));
        }

        public Task<string> Add(StickerUpload file, string? groupId)
        {
            var code =
                StickerPack.NewShortcode(file.Name,
                    Pack.Select(p => p.Shortcode).ToHashSet());
            Pack.Add(new Sticker(code, "mxc://s/" + code, file.MimeType,
                file.Width, file.Height));
            Calls.Add("add " + code);
            return Task.FromResult(code);
        }

        public Task<string> AddExisting(Sticker picture, string? groupId)
        {
            var code = StickerPack.NewShortcode(picture.Shortcode,
                Pack.Select(p => p.Shortcode).ToHashSet());
            Pack.Add(picture with {
                Shortcode = code
            });
            Calls.Add("existing " + code + " " + groupId);
            return Task.FromResult(code);
        }

        public Task<string> UploadPicture(StickerUpload file)
        {
            Calls.Add("upload " + file.Name);
            return Task.FromResult("mxc://s/" + file.Name);
        }

        public Task Remove(IReadOnlyList<string> shortcodes)
        {
            Pack.RemoveAll(p => shortcodes.Contains(p.Shortcode));
            Groups = StickerPack.Without(Groups, shortcodes);
            Calls.Add("remove " + string.Join(",", shortcodes));
            return Task.CompletedTask;
        }

        public Task SetGroups(IReadOnlyList<StickerGroup> groups)
        {
            Groups = groups;
            Calls.Add("groups " + groups.Count);
            return Task.CompletedTask;
        }

        public Task<StickerIcon> UploadGroupIcon(StickerUpload file)
        {
            return Task.FromResult(StickerIcon.OfImage("mxc://s/icon",
                file.MimeType));
        }
    }

    private static readonly StickersFake Stickers = new();
    private static readonly Verifier Verify = new();

    private sealed class CallsFake : ICallsEngine {
        public event Action<OhMatrix.Core.Calls.CallEvent>? CallEvent;

        public readonly List<(string Room, string Type,
                System.Text.Json.Nodes.JsonObject Content)>
            Sent = [];

        public Task Listen() => Task.CompletedTask;

        public Task SendCallEvent(string roomId, string type,
            System.Text.Json.Nodes.JsonObject content)
        {
            Sent.Add((roomId, type,
                System.Text.Json.Nodes.JsonNode.Parse(content.ToJsonString())!
                    .AsObject()));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OhMatrix.Core.Calls.IceServer>>
            TurnServers() =>
            Task.FromResult<IReadOnlyList<OhMatrix.Core.Calls.IceServer>>([]);

        public void Deliver(string type, string sender,
            System.Text.Json.Nodes.JsonObject content) =>
            CallEvent?.Invoke(
                new OhMatrix.Core.Calls.CallEvent("!d", type, sender, "$e", 0,
                    content));
    }

    private sealed class PlatformFake : ICallPlatform {
        public bool Available => true;
        public readonly List<string> Log = [];
        public ICallMedia Media { get; }

        public bool TakeRemoteFrame(Action<IntPtr, int, int> copy) => false;

        public bool TakeLocalFrame(Action<IntPtr, int, int> copy) => false;

        public PlatformFake() => Media = new MediaFake(Log);

        public OhMatrix.Core.Calls.IPeer NewPeer(
            IReadOnlyList<OhMatrix.Core.Calls.IceServer> servers) =>
            new PeerFake();

        private sealed class MediaFake(List<string> log) : ICallMedia {
            public string? StreamId => "s1";

            public CallDevices Devices() => new(
                [
                    new CallDevice("m1", "Built-in microphone", true),
                    new CallDevice("m2", "Headset", false)
                ],
                [new CallDevice("c1", "Webcam", true)]);

            public void UseDevice(bool camera, string id) =>
                log.Add($"use {camera} {id}");

            public Task Start(OhMatrix.Core.Calls.IPeer peer, bool video)
            {
                log.Add("start " + video);
                return Task.CompletedTask;
            }

            public void SetMuted(bool muted) => log.Add("muted " + muted);
            public void SetCameraOff(bool off) => log.Add("camera " + off);
            public void Stop() => log.Add("stop");
        }

        private sealed class PeerFake : OhMatrix.Core.Calls.IPeer {
            private bool local, remote;
            public event Action<OhMatrix.Core.Calls.IceCandidate?>? Candidate;
            public event Action<OhMatrix.Core.Calls.PeerState>? Connection;
            public event Action<string>? Problem;

            public Task<OhMatrix.Core.Calls.SessionDescription> CreateOffer() =>
                Task.FromResult(
                    new OhMatrix.Core.Calls.SessionDescription("offer",
                        "v=0\nm=audio"));

            public Task<OhMatrix.Core.Calls.SessionDescription>
                CreateAnswer() =>
                Task.FromResult(
                    new OhMatrix.Core.Calls.SessionDescription("answer",
                        "v=0\nm=audio"));

            public Task SetLocalDescription(
                OhMatrix.Core.Calls.SessionDescription d)
            {
                local = true;
                Check();
                return Task.CompletedTask;
            }

            public Task SetRemoteDescription(
                OhMatrix.Core.Calls.SessionDescription d)
            {
                remote = true;
                Check();
                return Task.CompletedTask;
            }

            public Task AddIceCandidate(OhMatrix.Core.Calls.IceCandidate c) =>
                Task.CompletedTask;

            public void Close() { }

            private void Check()
            {
                if (local && remote)
                    Connection?.Invoke(OhMatrix.Core.Calls.PeerState.Connected);
            }
        }
    }

    private sealed class SoundsFake : ICallSounds {
        public readonly List<string> Log = [];

        public void Ring(bool incoming) =>
            Log.Add(incoming ? "ring" : "ringback");

        public void Stop() => Log.Add("stop");

        public void Ended() => Log.Add("ended");
    }

    private static readonly SoundsFake CallSound = new();
    private static readonly Notes CallNotes = new();
    private static readonly CallsFake CallLine = new();
    private static readonly PlatformFake CallMedia = new();

    private sealed class Verifier : IVerificationEngine {
        public event Action<VerifyFlow>? Changed;
        public readonly List<string> Calls = [];

        public Task Listen() => Task.CompletedTask;

        public Task RequestUser(string userId) => Task.CompletedTask;

        public Task Request()
        {
            Calls.Add("request");
            return Task.CompletedTask;
        }

        public Task Accept()
        {
            Calls.Add("accept");
            return Task.CompletedTask;
        }

        public Task Confirm(bool match)
        {
            Calls.Add(match ? "match" : "mismatch");
            return Task.CompletedTask;
        }

        public Task Cancel()
        {
            Calls.Add("cancel");
            return Task.CompletedTask;
        }

        public void Tell(VerifyFlow flow) => Changed?.Invoke(flow);
    }

    private sealed class Profiles : IProfileEngine {
        public Task<Profile> Load()
        {
            return Task.FromResult(new Profile("@me", "Mia Example", null));
        }

        public readonly List<string> Names = [];
        public readonly List<string> Statuses = [];

        public Task SetStatus(string status)
        {
            if (status == "refused")
                throw new EngineException(EngineErrorCode.Unsupported, "no");
            Statuses.Add(status);
            return Task.CompletedTask;
        }

        public readonly List<string> Avatars = [];

        public Task SetAvatar(string mimeType, byte[] data)
        {
            Avatars.Add($"{mimeType} {data.Length}");
            return Task.CompletedTask;
        }

        public Task SetDisplayName(string name)
        {
            Names.Add(name);
            return Task.CompletedTask;
        }
    }

    private sealed class Engine : IAuthEngine, IRoomsEngine, IChatEngine {
        // Messages the server has that are not in the loaded timeline: a pin
        // from long ago.
        public readonly Dictionary<string, TimelineItem> Old = [];
        public int Fetches;

        public Task<TimelineItem?> FetchEvent(string eventId)
        {
            Fetches++;
            return Task.FromResult(
                Old.TryGetValue(eventId, out var item) ? item : null);
        }

        public event Action<IReadOnlyList<RoomSummary>>? RoomsChanged;
        public event Action<SyncState>? SyncChanged;
        public readonly List<FakeChat> Opened = [];

        public Task<Session> LoginWithPassword(string homeserver,
            string username, string password)
        {
            return Task.FromResult(new Session(homeserver, "@" + username, "D",
                "T"));
        }

        public Task<Session> Register(string homeserver, string username,
            string password,
            string? token)
        {
            return LoginWithPassword(homeserver, username, password);
        }

        public Task Restore(Session session)
        {
            return Task.CompletedTask;
        }

        public Task Logout()
        {
            return Task.CompletedTask;
        }

        public TaskCompletionSource<string>? JoinGate;

        public Task<string> JoinRoom(string idOrAlias)
        {
            var gate = JoinGate;
            if (gate != null)
                return gate.Task;
            return Task.FromResult("!joined");
        }

        public List<string> Created = [];

        public Task<string> CreateRoom(string? name, bool direct,
            IReadOnlyList<string> invite)
        {
            if (name == "bad")
                return Task.FromException<string>(new EngineException(
                    EngineErrorCode.Forbidden,
                    "Not allowed"));
            Created.Add($"{name}|{direct}|{string.Join(",", invite)}");
            return Task.FromResult("!made");
        }

        public List<string> Actions = [];

        public Task<RoomDetails> Details(string roomId)
        {
            return Task.FromResult(new RoomDetails(
                "We plan the demo here.",
                [
                    new RoomMemberInfo("@me", "Mia Example", null,
                        MemberRole.Admin),
                    new RoomMemberInfo("@alice:s", "Alice", null,
                        MemberRole.Moderator),
                    new RoomMemberInfo("@bob:s", "Bob", null,
                        MemberRole.Member),
                ],
                [],
                JoinRule.Invite,
                HistoryVisibility.Shared,
                new PowerThresholds(50, 50, 50, 50, 0, 50, 100),
                new RoomPermissions(true, true, true, true, true, true, true),
                false
            ));
        }

        public Task AcceptInvite(string roomId) => Log("accept " + roomId);
        public Task DeclineInvite(string roomId) => Log("decline " + roomId);

        public Task SetPinned(string roomId, bool pinned) =>
            Log($"pin {roomId} {pinned}");

        public Task SetMuted(string roomId, bool muted) =>
            Log($"mute {roomId} {muted}");

        public Task SetMarkedUnread(string roomId, bool unread) =>
            Log($"unread {roomId} {unread}");

        public Task MarkRoomRead(string roomId) => Log("read " + roomId);

        public Task SetRoomName(string roomId, string name) =>
            Log($"name {roomId} {name}");

        public Task SetRoomTopic(string roomId, string topic) =>
            Log($"topic {roomId} {topic}");

        public Task LeaveRoom(string roomId) => Log("leave " + roomId);
        public Task BlockUser(string userId) => Log("block " + userId);

        public Task<IReadOnlyList<SpaceChild>> SpaceChildren(string spaceId)
        {
            Actions.Add("space " + spaceId);
            return Task.FromResult<IReadOnlyList<SpaceChild>>([
                new SpaceChild("!d", "Alice", null, null, 2, false),
                new SpaceChild("!out", "Not joined room", "Come in", null, 40,
                    false),
                new SpaceChild("!sub", "Sub space", null, null, 5, true),
            ]);
        }

        public Task<IReadOnlyList<PublicRoom>> SearchPublicRooms(string filter,
            string? server)
        {
            Actions.Add($"explore {filter} {server}");
            IReadOnlyList<PublicRoom> all = [
                new PublicRoom("!pub1:s", "Public Chat", "Talk about anything",
                    "#pub:s", null,
                    1200),
                new PublicRoom("!pub2:s", "Rust Fans", null, null, null, 1),
            ];
            return Task.FromResult<IReadOnlyList<PublicRoom>>(
            [
                .. all.Where(r =>
                    r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            ]);
        }

        public Task SetRoomAvatar(string roomId, string mimeType,
            byte[] data) =>
            Log($"avatar {roomId} {mimeType} {data.Length}");

        public Task SetMemberRole(string roomId, string userId,
            MemberRole role) =>
            Log($"role {roomId} {userId} {role}");

        public Task SetMemberPower(string roomId, string userId, int level) =>
            Log($"power {roomId} {userId} {level}");

        public Task UnbanMember(string roomId, string userId) =>
            Log($"unban {roomId} {userId}");

        public Task RemoveMember(string roomId, string userId) =>
            Log($"remove {roomId} {userId}");

        public Task BanMember(string roomId, string userId, string? reason) =>
            Log($"ban {roomId} {userId} {reason}");

        public Task SetJoinRule(string roomId, JoinRule rule) =>
            Log($"joinRule {roomId} {rule}");

        public Task SetHistoryVisibility(string roomId,
            HistoryVisibility visibility) =>
            Log($"history {roomId} {visibility}");

        public Task<bool> IsAliasAvailable(string alias) =>
            Task.FromResult(true);

        public Task AddRoomAlias(string roomId, string alias) =>
            Log($"addAlias {roomId} {alias}");

        public Task RemoveRoomAlias(string roomId, string alias) =>
            Log($"removeAlias {roomId} {alias}");

        public Task SetMainAlias(string roomId, string? alias) =>
            Log($"mainAlias {roomId} {alias}");

        public Task SetPowerThresholds(string roomId,
            PowerThresholds thresholds) =>
            Log($"thresholds {roomId}");

        // Whether the groups have the other person; none, when false.
        public bool SharesGroups = true;

        // When set, the scan answers one group each time it is released.
        public TaskCompletionSource? Step;

        public async Task CommonRooms(string userId,
            IReadOnlyList<RoomSummary> groups,
            Action<CommonRoomsProgress> progress, CancellationToken cancel)
        {
            if (Step == null) {
                progress(new CommonRoomsProgress(groups.Count, groups.Count,
                    SharesGroups ? groups.Take(1).ToList() : []));
                return;
            }

            var found = new List<RoomSummary>();
            for (var i = 0; i < groups.Count; i++) {
                await Step.Task;
                Step = new TaskCompletionSource();
                if (SharesGroups)
                    found.Add(groups[i]);
                progress(new CommonRoomsProgress(i + 1, groups.Count,
                    [.. found]));
            }
        }

        public Task<IReadOnlyList<PersonInfo>> SearchPeople(string term)
        {
            IReadOnlyList<PersonInfo> all = [
                new PersonInfo("@ann:s", "Ann Lee", null),
                new PersonInfo("@anna:s", "Anna K", null)
            ];
            return Task.FromResult<IReadOnlyList<PersonInfo>>(
            [
                .. all.Where(p =>
                    p.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            ]);
        }

        public Task InviteToRoom(string roomId,
            IReadOnlyList<string> userIds) =>
            Log($"invite {roomId} {string.Join(",", userIds)}");

        private Task Log(string action)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }

        public Task StartSync()
        {
            SyncChanged?.Invoke(SyncState.Syncing);
            return Task.CompletedTask;
        }

        public Task StopSync()
        {
            return Task.CompletedTask;
        }

        public void Push(params RoomSummary[] rooms)
        {
            RoomsChanged?.Invoke(rooms);
        }

        public readonly List<string> Forwarded = [];

        public Task<SharedMediaPage> SharedMedia(string roomId, MediaKind kind,
            int offset,
            int want)
        {
            var all = Opened.LastOrDefault()?.Items
                .Where(i => MediaKinds.Of(i) == kind)
                .Reverse().ToList() ?? [];
            var more = all.Count > offset + want;
            return Task.FromResult(new SharedMediaPage(
                [.. all.Skip(offset).Take(want)],
                more ? offset + want : null));
        }

        public Task SendMessageContent(string roomId,
            System.Text.Json.Nodes.JsonObject content)
        {
            if (roomId == "!bad")
                throw new EngineException(EngineErrorCode.Network, "offline");
            Forwarded.Add($"{roomId} {content["msgtype"]} {content["body"]}");
            return Task.CompletedTask;
        }

        public Task<IChatSession> Open(string roomId)
        {
            var chat = new FakeChat(History(roomId), Old);
            Opened.Add(chat);
            return Task.FromResult<IChatSession>(chat);
        }

        private static IReadOnlyList<TimelineItem> History(string roomId)
        {
            if (roomId != "!g")
                return [];
            return [
                new TimelineItem {
                    Id = "d1",
                    Kind = TimelineKind.Date,
                    Ts = Now - 86400_000
                },
                new TimelineItem {
                    Id = "1",
                    Body = "Hi there",
                    SenderId = "@alice",
                    SenderName = "Alice",
                    Ts = Now - 86400_000,
                },
                new TimelineItem {
                    Id = "2",
                    EventId = "$2",
                    Body =
                        "Are we still on for the demo tomorrow? I can bring the slides and a few more details about the plan.",
                    SenderId = "@alice",
                    SenderName = "Alice",
                    Ts = Now - 86400_000 + 60_000,
                },
                new TimelineItem {
                    Id = "3",
                    EventId = "$3",
                    Reply = new ReplyQuote("Alice",
                        "Are we still on for the demo tomorrow?", "$2"),
                    Reactions = [
                        new ReactionCount("👍", 2, true),
                        new ReactionCount("❤️", 1, false)
                    ],
                    Body = "Yes!",
                    SenderId = "@me",
                    IsOwn = true,
                    Read = true,
                    Ts = Now - 86400_000 + 120_000,
                },
                new TimelineItem {
                    Id = "img",
                    Body = "Look at this",
                    SenderId = "@alice",
                    SenderName = "Alice",
                    Ts = Now - 900_000,
                    Image = new ImageAttachment("mxc://s/pic", 1600, 900,
                        "pic.jpg"),
                },
                new TimelineItem {
                    Id = "doc",
                    Body = "",
                    SenderId = "@me",
                    IsOwn = true,
                    Ts = Now - 700_000,
                    File = new FileAttachment("budget-2026.pdf", 1_450_000,
                        "mxc://s/doc",
                        "application/pdf"),
                },
                new TimelineItem {
                    Id = "voice",
                    Body = "",
                    SenderId = "@alice",
                    SenderName = "Alice",
                    Ts = Now - 650_000,
                    File = new FileAttachment("voice.ogg", 48_000,
                        "mxc://s/voice", "audio/ogg",
                        FileKind.Audio, TimeSpan.FromSeconds(75)),
                },
                new TimelineItem {
                    Id = "clip",
                    Body = "The demo",
                    SenderId = "@alice",
                    SenderName = "Alice",
                    Ts = Now - 640_000,
                    File = new FileAttachment("demo.mp4", 9_000_000,
                        "mxc://s/clip", "video/mp4",
                        FileKind.Video, TimeSpan.FromSeconds(3725)),
                },
                new TimelineItem {
                    Id = "d2",
                    Kind = TimelineKind.Date,
                    Ts = Now
                },
                new TimelineItem {
                    Id = "4",
                    Body = "Morning",
                    SenderId = "@bob",
                    SenderName = "Bob",
                    Ts = Now - 600_000,
                },
                new TimelineItem {
                    Id = "5",
                    Body = "Could not send this one",
                    SenderId = "@me",
                    IsOwn = true,
                    Ts = Now,
                    Failed = true,
                },
            ];
        }
    }

    private sealed class NoSessions : ISessionStore {
        public Task<Session?> Load()
        {
            return Task.FromResult<Session?>(null);
        }

        public Task Save(Session session)
        {
            return Task.CompletedTask;
        }

        public Task Clear()
        {
            return Task.CompletedTask;
        }
    }

    private static readonly Devices Sessions = new();

    private static async Task<(Window Window, AppController Controller, Engine
            Engine, MainScreen
            Screen)>
        Open(string theme, double width, bool withStickers = false,
            ITranslator? translator = null)
    {
        var engine = new Engine();
        var controller = new AppController(engine, new NoSessions(), null, null,
            engine, engine,
            new Media(), new Profiles(), Sessions, null, Keys, CallNotes,
            Verify, CallLine,
            CallMedia, CallSound, withStickers ? Stickers : null,
            translator: translator);
        controller.SetPreferences(p => p with {
            Locale = "en",
            Theme = theme
        });
        var screen = new MainScreen(controller);
        var window = new Window {
            Content = screen,
            Width = width,
            Height = 700
        };
        ThemeScope.SetColors(window, Themes.Get(theme)!.Colors);
        window.Show();
        await controller.Login("matrix.org", "me", "pw");
        engine.Push(
            new RoomSummary {
                Id = "!g",
                Name = "Demo team",
                MemberCount = 4,
                LastActivityTs = Now,
                PinnedEventIds = ["$2", "$3"],
            },
            new RoomSummary {
                Id = "!d",
                Name = "Alice",
                IsDirect = true,
                LastActivityTs = Now - 1000
            }
        );
        Dispatcher.UIThread.RunJobs();
        return (window, controller, engine, screen);
    }

    private static void Save(Window window, string name)
    {
        var path = Environment.GetEnvironmentVariable("OHMATRIX_CHAT_SHEET");
        if (string.IsNullOrEmpty(path))
            return;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(path.Replace(".png", $"-{name}.png"),
            new PngBitmapEncoderOptions());
    }

    // "Bob" is only the name above a message in the history of "!g".
    private static bool ShowsSender(ChatPane pane)
    {
        return pane.Messages.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.Text == "Bob" && t.IsEffectivelyVisible);
    }

    private static async Task RoomsArrive()
    {
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task A_summary_that_comes_after_the_chat_is_selected_is_used()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        engine.Push(new RoomSummary {
            Id = "!d",
            Name = "Alice",
            IsDirect = true,
            LastActivityTs = Now - 1000
        });
        Dispatcher.UIThread.RunJobs();
        controller.SelectRoom("!g");
        await RoomsArrive();
        var pane = FindPane(screen);
        Assert.False(ShowsSender(pane));

        engine.Push(new RoomSummary {
            Id = "!g",
            Name = "Demo team",
            MemberCount = 4,
            LastActivityTs = Now
        });
        await RoomsArrive();
        window.UpdateLayout();
        Assert.True(ShowsSender(pane));
    }

    [AvaloniaFact]
    public async Task A_room_that_changes_between_direct_and_group_follows()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await RoomsArrive();
        var pane = FindPane(screen);
        Assert.True(ShowsSender(pane));

        engine.Push(new RoomSummary {
            Id = "!g",
            Name = "Demo team",
            IsDirect = true,
            LastActivityTs = Now
        });
        await RoomsArrive();
        window.UpdateLayout();
        Assert.False(ShowsSender(pane));

        engine.Push(new RoomSummary {
            Id = "!g",
            Name = "Demo team",
            MemberCount = 4,
            LastActivityTs = Now
        });
        await RoomsArrive();
        window.UpdateLayout();
        Assert.True(ShowsSender(pane));
    }

    [AvaloniaFact]
    public async Task A_timeline_submitted_during_a_refresh_is_shown_after_it()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await RoomsArrive();
        var pane = FindPane(screen);
        // The pane owns the notice of a search for a message; leaving the
        // room clears it from inside the refresh for the new room.
        _ = pane.Reveal("$not-there");
        Assert.NotNull(controller.Store.Value.Notice);

        var armed = true;
        controller.Store.Changed += s => {
            if (!armed || s.Notice != null)
                return;
            armed = false;
            controller.Store.Update(x => x with {
                Timeline = [
                    .. x.Timeline,
                    new TimelineItem {
                        Id = "late",
                        Body = "Late",
                        SenderId = "@bob",
                        SenderName = "Bob",
                        Ts = Now
                    }
                ]
            });
        };
        // The store is changed directly: opening a chat would replace the
        // timeline once more, and the second one must be the last.
        controller.Store.Update(s => s with {
            SelectedRoomId = "!d",
            Timeline = [],
            TimelineReady = false
        });
        // Nothing else has run: only the refresh itself can have shown it.
        Assert.False(armed);
        Assert.True(pane.ScrollToMessage("late"));
    }

    [AvaloniaFact]
    public async Task Opening_a_chat_shows_its_messages_and_dividers()
    {
        var (window, controller, engine, _) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(11, controller.Store.Value.Timeline.Count);
        Assert.True(controller.Store.Value.TimelineReady);
        Assert.Single(engine.Opened);
        Save(window, "light");
    }

    [AvaloniaFact]
    public async Task A_message_that_comes_to_the_open_chat_is_read_at_once()
    {
        var (_, controller, engine, _) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await RoomsArrive();
        var chat = engine.Opened.Last();
        // Choosing the room marks it read.
        Assert.Equal(1, chat.Reads);

        engine.Push(new RoomSummary {
            Id = "!g",
            Name = "Demo team",
            MemberCount = 4,
            LastActivityTs = Now + 1000,
            UnreadCount = 1,
        });
        await RoomsArrive();
        var row = controller.Store.Value.Rooms.First(r => r.Id == "!g");
        Assert.Equal(0, row.UnreadCount);
        // The row was cleared and the receipt sent.
        Assert.Equal(2, chat.Reads);

        // The same message in the list again: the row is still cleared,
        // but no second receipt goes.
        engine.Push(new RoomSummary {
            Id = "!g",
            Name = "Demo team",
            MemberCount = 4,
            LastActivityTs = Now + 1000,
            UnreadCount = 1,
        });
        await RoomsArrive();
        row = controller.Store.Value.Rooms.First(r => r.Id == "!g");
        Assert.Equal(0, row.UnreadCount);
        Assert.Equal(2, chat.Reads);
    }

    [AvaloniaFact]
    public async Task Dark_rows_that_are_not_selected_have_light_titles()
    {
        var (window, controller, _, _) = await Open("dark", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var colors = ThemeScope.GetColors(window);
        var titles = window.GetVisualDescendants().OfType<RoomRow>()
            .Where(r => !r.Selected)
            .SelectMany(r => r.GetVisualDescendants().OfType<TextBlock>())
            .Where(t => t.FontWeight == Fonts.Bold && t.FontSize == 16)
            .ToList();
        Assert.NotEmpty(titles);
        Assert.All(titles,
            t => Assert.Equal(colors.Text,
                ((SolidColorBrush)t.Foreground!).Color));
        Save(window, "dark-wide");
    }

    [AvaloniaFact]
    public async Task Grey_bubbles_stand_over_a_chat_that_is_opening()
    {
        var (window, controller, _, _) = await Open("dark", 1000);
        // The chat is chosen but its messages have not come: the state says so, and after a moment the bubbles show.
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        controller.Store.Update(s => s with {
            TimelineReady = false
        });
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var pane = window.GetVisualDescendants().OfType<ChatPane>()
            .First(p => p.IsEffectivelyVisible);
        var all = pane.GetVisualDescendants().OfType<ChatSkeleton>().ToList();
        Assert.True(all.Count == 1,
            $"count {all.Count} room {controller.Store.Value.SelectedRoomId} ready {controller.Store.Value.TimelineReady}");
        Assert.True(all[0].IsEffectivelyVisible,
            "hidden: " +
            string.Join(" < ",
                all[0].GetVisualAncestors().Take(4)
                    .Select(a =>
                        a.GetType().Name + (a.IsVisible ? "" : "(off)"))) +
            " pane " +
            pane.IsEffectivelyVisible);
        Save(window, "skeleton");
        controller.Store.Update(s => s with {
            TimelineReady = true
        });
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(pane.GetVisualDescendants().OfType<ChatSkeleton>()
            .Where(k => k.IsEffectivelyVisible));
    }

    [AvaloniaFact]
    public async Task Dark_theme_and_narrow_window()
    {
        var (window, controller, _, _) = await Open("dark", 420);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Save(window, "dark-narrow");
    }

    [AvaloniaFact]
    public async Task Sending_goes_to_the_chat_and_clears_the_field()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        pane.Input.Text = "  hello world  ";
        pane.Submit();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["hello world"], engine.Opened[0].Sent);
        Assert.Equal("", pane.Input.Text);
        Assert.Equal("hello world", controller.Store.Value.Timeline[^1].Body);
        Save(window, "sent");
    }

    [AvaloniaFact]
    public async Task An_empty_message_is_not_sent()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        pane.Input.Text = "   ";
        pane.Submit();
        Assert.Empty(engine.Opened[0].Sent);
    }

    [AvaloniaFact]
    public async Task Switching_chats_closes_the_old_one()
    {
        var (_, controller, engine, _) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.SelectRoom("!d");
        await Task.Delay(50);
        Assert.True(engine.Opened[0].Disposed);
        Assert.Empty(controller.Store.Value.Timeline);
        controller.SelectRoom(null);
        Assert.True(engine.Opened[1].Disposed);
    }

    [AvaloniaFact]
    public async Task Back_in_a_narrow_window_returns_to_the_list()
    {
        var (window, controller, _, _) = await Open("light", 420);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.SelectRoom(null);
        Assert.Null(controller.Store.Value.SelectedRoomId);
        Save(window, "back");
    }

    [AvaloniaFact]
    public async Task The_settings_window_signs_out_after_asking()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Profile);
        Dispatcher.UIThread.RunJobs();
        // The profile is a dialog over the chats.
        Assert.True(screen.Profile.IsAttachedToVisualTree());
        Save(window, "profile");
        controller.OpenSidebarPage(SidebarPage.Settings);
        Dispatcher.UIThread.RunJobs();
        var shell = screen.SettingsWindowContent;
        Assert.Same(screen.SettingsScreen, shell.Pane);
        Save(window, "settings");
        // The row at the foot of the list asks first.
        shell.SignOutRow.RaiseClick();
        Assert.True(shell.Confirm.IsOpen);
        Save(window, "signout-dialog");
        var yes = shell.Confirm.Card.GetVisualDescendants()
            .OfType<PrimaryButton>().First();
        yes.RaiseClick();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(AuthStatus.SignedOut, controller.Store.Value.Auth);
        Assert.Equal(SidebarPage.Chats, controller.Store.Value.SidebarPage);
        Assert.False(shell.Confirm.IsOpen);
    }

    [AvaloniaFact]
    public async Task
        The_settings_window_has_a_list_at_the_left_and_the_options_at_the_right()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Settings);
        Dispatcher.UIThread.RunJobs();
        var shell = screen.SettingsWindowContent;
        var host = Assert.IsType<Avalonia.Controls.Window>(
            TopLevel.GetTopLevel(shell));
        host.UpdateLayout();
        Assert.Equal([
                "General", "Language", "Translation", "Theme", "Fonts",
                "Sessions",
                "Advanced", "About"
            ],
            shell.Entries.Select(e =>
                Avalonia.Automation.AutomationProperties.GetName(e)));
        Assert.Equal(SidebarPage.Settings, shell.Chosen);
        // The heading of the pane has room above it, and the first entry of
        // the list is level with it.
        var heading = shell.Pane!.GetVisualDescendants().OfType<TextBlock>()
            .First(t => t.FontSize == 22);
        Assert.Equal("General", heading.Text);
        var top = Avalonia.VisualExtensions.TranslatePoint(heading,
            new Avalonia.Point(0, 0), shell)!.Value.Y;
        Assert.True(top >= 18);
        var first = shell.Entries[0];
        var middle = Avalonia.VisualExtensions.TranslatePoint(first,
            new Avalonia.Point(0, first.Bounds.Height / 2), shell)!.Value.Y;
        Assert.InRange(middle - (top + heading.Bounds.Height / 2), -1.5, 1.5);
        // The pane stands to the right of the list, at its full height.
        var pane = Assert.IsAssignableFrom<Control>(shell.Pane);
        Assert.True(Avalonia.VisualExtensions.TranslatePoint(pane,
                        new Avalonia.Point(0, 0), shell)!.Value.X >=
                    SettingsShell.ListWidth);
        Assert.Equal(shell.Bounds.Height, pane.Bounds.Height);

        // Choosing an entry shows its pane and keeps the list.
        shell.Entries[1].RaiseClick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(SidebarPage.Language, controller.Store.Value.SidebarPage);
        Assert.Same(screen.LanguageScreen, shell.Pane);
        Assert.Equal(SidebarPage.Language, shell.Chosen);
        Assert.True(shell.IsAttachedToVisualTree());

        // The log is reached from Advanced, which stays the chosen entry.
        controller.OpenSidebarPage(SidebarPage.Logs);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(screen.LogScreen, shell.Pane);
        Assert.Equal(SidebarPage.Advanced, shell.Chosen);
        controller.OpenSidebarPage(SidebarPage.About);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(screen.AboutScreen, shell.Pane);
        Save(window, "settings-about");
    }

    [AvaloniaFact]
    public async Task The_plus_menu_joins_a_room_and_opens_it()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        screen.List.OpenAddMenu();
        Assert.True(screen.List.AddMenu.IsOpen);
        Assert.Equal(4, screen.List.AddMenu.Rows.Count);
        Save(window, "plus-menu");
        screen.List.AddMenu.Close();
        var prompt = screen.List.Prompt;
        // Press the third row: Join room.
        var row = (Border)screen.List.AddMenu.Rows[2];
        screen.List.OpenAddMenu();
        row.RaiseEvent(Release(row));
        Assert.True(prompt.Dialog.IsOpen);
        Assert.True(prompt.ConfirmButton.Disabled);
        prompt.Fields[0].Text = "#room:server";
        Assert.False(prompt.ConfirmButton.Disabled);
        Save(window, "join-dialog");
        prompt.Confirm();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("!joined", controller.Store.Value.SelectedRoomId);
        Assert.False(prompt.Dialog.IsOpen);
    }

    [AvaloniaFact]
    public async Task
        People_are_searched_and_chosen_for_a_new_chat_and_for_an_invitation()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        screen.List.OpenAddMenu();
        var row = (Border)screen.List.AddMenu.Rows[0];
        row.RaiseEvent(Release(row));
        var picker = screen.List.People;
        Assert.True(picker.Dialog.IsOpen);
        Assert.True(picker.ConfirmButton.Disabled);
        picker.Field.Text = "ann";
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["@ann:s", "@anna:s"], picker.Found);
        picker.Toggle(new PersonInfo("@ann:s", "Ann Lee", null));
        picker.Toggle(new PersonInfo("@anna:s", "Anna K", null));
        Assert.Equal(["@anna:s"], picker.Chosen);
        Save(window, "people-picker");
        picker.ConfirmButton.RaiseClick();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("!made", controller.Store.Value.SelectedRoomId);
        Assert.False(picker.Dialog.IsOpen);

        controller.OpenRoomInfo(true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .First();
        panel.AskInvite(controller.Store.Value.Rooms.First(r => r.Id == "!g"));
        panel.Invite.Field.Text = "@zed:s";
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["@zed:s"], panel.Invite.Found);
        panel.Invite.Toggle(new PersonInfo("@zed:s", "zed", null));
        panel.Invite.Toggle(new PersonInfo("@ann:s", "Ann Lee", null));
        panel.Invite.ConfirmButton.RaiseClick();
        await Task.Delay(50);
        Assert.Contains("invite !g @zed:s,@ann:s", engine.Actions);
    }

    [AvaloniaFact]
    public async Task Explore_lists_public_rooms_and_joins_one()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        screen.List.OpenAddMenu();
        var row = (Border)screen.List.AddMenu.Rows[3];
        row.RaiseEvent(Release(row));
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(SidebarPage.Explore, controller.Store.Value.SidebarPage);
        var page = screen.ExploreScreen;
        Assert.Equal(["Public Chat", "Rust Fans"], page.Names);
        Save(window, "explore");
        Assert.IsType<Avalonia.Controls.WrapPanel>(page.Rows.Children[0]);
        page.OpenFull(
            new PublicRoom("!pub1:s", "Public Chat", "Talk\n\nmore", "#pub:s",
                null, 1200), false);
        Assert.True(page.Full.IsOpen);
        Save(window, "explore-full");
        page.Full.Close();
        page.Field.Text = "rust";
        // The directory is asked after a pause in the typing.
        await Task.Delay(600);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Rust Fans"], page.Names);
        page.Field.Text = "public";
        // The directory is asked after a pause in the typing.
        await Task.Delay(600);
        Dispatcher.UIThread.RunJobs();
        page.AskJoin(new PublicRoom("!pub1:s", "Public Chat", "Talk", "#pub:s",
            null, 1200));
        Assert.True(page.JoinCard.Dialog.IsOpen);
        page.JoinCard.JoinButton!.RaiseClick();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(SidebarPage.Chats, controller.Store.Value.SidebarPage);
        Assert.Equal("!joined", controller.Store.Value.SelectedRoomId);
    }

    [AvaloniaFact]
    public async Task The_directory_is_asked_after_a_pause_in_the_typing()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Explore);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var page = screen.ExploreScreen;
        int Asked() => engine.Actions.Count(a => a.StartsWith("explore "));
        var before = Asked();

        foreach (var text in new[] {
                     "r", "ru", "rus", "rust"
                 }) {
            page.Field.Text = text;
            await Task.Delay(30);
        }

        Dispatcher.UIThread.RunJobs();
        var early = Asked() - before;
        await Task.Delay(700);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((0, 1, "explore rust "),
            (early, Asked() - before,
                engine.Actions.Last(a => a.StartsWith("explore "))));
        Assert.Equal(["Rust Fans"], page.Names);
    }

    [AvaloniaFact]
    public async Task
        A_room_being_joined_shows_in_the_list_until_the_join_ends()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Explore);
        Dispatcher.UIThread.RunJobs();
        var page = screen.ExploreScreen;
        engine.JoinGate = new TaskCompletionSource<string>();
        page.AskJoin(new PublicRoom("!pub1:s", "Public Chat", "Talk", "#pub:s",
            null, 1200));
        page.JoinCard.JoinButton!.RaiseClick();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(SidebarPage.Chats, controller.Store.Value.SidebarPage);
        Assert.Single(controller.Store.Value.Joining);
        var first = (RoomRow)screen.List.Rows.Children[0];
        Assert.Equal("Public Chat", first.Title);
        Assert.StartsWith("Joining", first.Preview);
        Save(window, "joining");
        engine.JoinGate.SetException(
            new EngineException(EngineErrorCode.Forbidden, "No access"));
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(controller.Store.Value.Joining);
        Assert.Equal("No access", controller.Store.Value.JoinError);
        controller.DismissJoinError();
        Assert.Null(controller.Store.Value.JoinError);
        engine.JoinGate = null;
    }

    [AvaloniaFact]
    public async Task Explore_asks_another_server_and_keeps_the_servers_added()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Explore);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var page = screen.ExploreScreen;
        // The homeserver is matrix.org here, so its own directory is the only one before the ones added.
        Assert.Equal(["matrix.org"], page.Servers().Select(x => x.Name));
        Assert.Null(page.Server);
        Assert.Contains("explore  ", engine.Actions);
        page.AskAddServer();
        page.AddPrompt.Fields[0].Text = "not a server!";
        page.AddPrompt.Confirm();
        await Task.Delay(50);
        Assert.Equal("That is not a server name.", page.AddPrompt.ErrorText);
        page.AddPrompt.Fields[0].Text = "https://KDE.org/rooms";
        page.AddPrompt.Confirm();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["kde.org"], controller.Store.Value.Prefs.ExploreServers);
        Assert.Equal("kde.org", page.Server);
        Assert.Contains("explore  kde.org", engine.Actions);
        Save(window, "explore-servers");
    }

    [Fact]
    public void A_server_name_is_cut_down_to_the_host()
    {
        Assert.Equal("kde.org", ServerName.Parse(" https://KDE.org/x?y "));
        Assert.Equal("matrix.org:8448", ServerName.Parse("matrix.org:8448"));
        Assert.Equal("example.com", ServerName.Parse("#room:example.com"));
        Assert.Null(ServerName.Parse("two words"));
        Assert.Null(ServerName.Parse(""));
    }

    [AvaloniaFact]
    public async Task A_group_is_made_with_its_people_and_a_refusal_is_shown()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        var prompt = screen.List.Prompt;
        screen.List.OpenAddMenu();
        var row = (Border)screen.List.AddMenu.Rows[1];
        row.RaiseEvent(Release(row));
        prompt.Fields[0].Text = "bad";
        prompt.Confirm();
        await Task.Delay(50);
        Assert.Equal("Not allowed", prompt.ErrorText);
        Assert.True(prompt.Dialog.IsOpen);
        Save(window, "group-error");
        prompt.Fields[0].Text = "Friends";
        prompt.Fields[1].Text = "@a:s, @b:s";
        prompt.Confirm();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Friends|False|@a:s,@b:s"], engine.Created);
        Assert.Equal("!made", controller.Store.Value.SelectedRoomId);
    }

    [AvaloniaFact]
    public async Task The_profile_name_replaces_the_user_id()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Mia Example",
            controller.Store.Value.Profile!.DisplayName);
        Save(window, "named");
        controller.OpenSidebarPage(SidebarPage.Profile);
        Save(window, "profile-named");
    }

    [AvaloniaFact]
    public async Task The_theme_page_lists_every_theme_and_chooses_one()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Theme);
        Dispatcher.UIThread.RunJobs();
        var cards = screen.ThemeScreen.Cards.Children;
        Assert.Equal(Themes.All().Count + 1, cards.Count);
        Save(window, "themes");
        var press = (Control)cards[3];
        var target = Themes.All()[2].Id;
        press.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(
            press,
            new Avalonia.Input.Pointer(0, Avalonia.Input.PointerType.Mouse,
                true), press,
            new Avalonia.Point(10, 10), 0,
            new Avalonia.Input.PointerPointProperties(
                Avalonia.Input.RawInputModifiers.LeftMouseButton,
                Avalonia.Input.PointerUpdateKind.LeftButtonPressed),
            Avalonia.Input.KeyModifiers.None) {
            RoutedEvent = Avalonia.Input.InputElement.PointerPressedEvent,
        });
        Assert.Equal(target, controller.Store.Value.Prefs.Theme);
    }

    [AvaloniaFact]
    public async Task The_theme_cards_are_made_again_only_for_the_theme_page()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Theme);
        Dispatcher.UIThread.RunJobs();
        var cards = screen.ThemeScreen.Cards;
        var first = cards.Children[1];
        Assert.Same(Themes.All(), Themes.All());

        controller.Store.Update(s => s with {
            Typing = ["Alice"]
        });
        controller.Store.Update(s => s with {
            Timeline = [.. s.Timeline]
        });
        Assert.Same(first, cards.Children[1]);

        // Another theme chosen is what the page shows.
        controller.SetPreferences(p => p with {
            Theme = Themes.All()[2].Id
        });
        Assert.NotSame(first, cards.Children[1]);
    }

    [AvaloniaFact]
    public async Task
        The_top_notice_keeps_its_ring_turning_and_ignores_other_changes()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        var notice = screen.Notice;
        controller.ShowNotice("Joining", NoticeKind.Progress);
        var ring = notice.GetVisualDescendants()
            .OfType<OhMatrix.Core.Ui.Widgets.Spinner>().Single();
        var label = notice.GetVisualDescendants().OfType<TextBlock>().Single();

        controller.Store.Update(s => s with {
            Typing = ["Alice"]
        });
        Assert.Same(label, notice.GetVisualDescendants().OfType<TextBlock>()
            .Single());

        // Another message of the same kind goes on with the same ring.
        controller.ShowNotice("Still joining", NoticeKind.Progress);
        Assert.Equal("Still joining", notice.Text);
        Assert.Same(ring, notice.GetVisualDescendants()
            .OfType<OhMatrix.Core.Ui.Widgets.Spinner>()
            .Single());

        // A good end puts a check in the place of the ring.
        controller.ShowNotice("Joined", NoticeKind.Success);
        Assert.Empty(notice.GetVisualDescendants()
            .OfType<OhMatrix.Core.Ui.Widgets.Spinner>());
        Assert.Equal("Joined", notice.Text);
        Assert.Single(notice.GetVisualDescendants().OfType<Icon>());
        controller.ShowNotice("Failed", NoticeKind.Error);
        Assert.Single(notice.GetVisualDescendants().OfType<Icon>());
        Assert.Equal("Failed", notice.Text);
    }

    [AvaloniaFact]
    public async Task The_main_screen_keeps_its_brushes_for_other_changes()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        var background = screen.Background;
        controller.Store.Update(s => s with {
            Typing = ["Alice"]
        });
        controller.Store.Update(s => s with {
            Timeline = [.. s.Timeline]
        });
        Assert.Same(background, screen.Background);

        // A change of what the layout is made from lays it out again.
        controller.OpenSidebarPage(SidebarPage.Theme);
        Assert.True(screen.ThemeScreen.IsAttachedToVisualTree());
        Assert.Same(background, screen.Background);
    }

    [AvaloniaFact]
    public async Task The_chat_that_is_not_on_the_screen_is_built_when_it_is()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.Wide.Messages.ItemCount > 0);
        Assert.Equal(0, screen.Narrow.Messages.ItemCount);

        // Narrow, the other one is on the screen and has the messages.
        window.Width = 420;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(screen.Narrow.Messages.ItemCount > 0);
    }

    [AvaloniaFact]
    public async Task A_search_for_old_history_goes_on_in_the_pane_now_shown()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var chat = engine.Opened.Last();
        chat.OlderGate = new TaskCompletionSource<bool>();

        // The wide pane looks for a message that is not loaded and waits for
        // the older history.
        var search = screen.Wide.Reveal("$old");
        Assert.Equal(NoticeKind.Progress, controller.Store.Value.Notice?.Kind);

        // The window gets narrow: the wide pane is hidden.
        window.Width = 420;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // The history comes, with the message.
        chat.Replace([
            new TimelineItem {
                Id = "old",
                EventId = "$old",
                Body = "Long ago",
                SenderId = "@bob",
                SenderName = "Bob",
                Ts = Now - 90 * 86400_000L
            },
            .. chat.Items
        ]);
        chat.OlderGate.SetResult(false);
        await search;
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();

        // Nobody said it was not found, and the pane on the screen has it.
        Assert.NotEqual(NoticeKind.Error,
            controller.Store.Value.Notice?.Kind);
        Assert.Equal(12, screen.Narrow.Messages.ItemCount);
        Assert.NotNull(screen.Narrow.Messages.ContainerFromIndex(0));
    }

    [AvaloniaFact]
    public async Task A_pane_thrown_away_ends_its_search_and_writes_nothing()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var chat = engine.Opened.Last();
        chat.OlderGate = new TaskCompletionSource<bool>();
        var search = screen.Wide.Reveal("$old");
        Assert.Equal(NoticeKind.Progress, controller.Store.Value.Notice?.Kind);

        // The account is switched: the screen goes while the search waits.
        Lifetime.Release(screen);
        Assert.Null(controller.Store.Value.Notice);

        chat.OlderGate.SetResult(false);
        await search;
        Dispatcher.UIThread.RunJobs();
        // No "not found" for an account that is not shown, no mark, and
        // the pane does not start another search.
        Assert.Null(controller.Store.Value.Notice);
        Assert.Null(screen.Wide.Highlighted);
        Assert.Null(controller.Store.Value.JumpToEventId);
        await screen.Wide.Reveal("$again");
        Assert.Null(controller.Store.Value.Notice);
    }

    private static TimelineItem OldMessage() => new() {
        Id = "old",
        EventId = "$old",
        Body = "Long ago",
        SenderId = "@bob",
        SenderName = "Bob",
        Ts = Now - 90 * 86400_000L
    };

    [AvaloniaFact]
    public async Task A_search_is_dropped_when_the_chat_is_closed_or_changed()
    {
        var (_, controller, engine, screen) = await Open("light", 420);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var chat = engine.Opened.Last();
        chat.OlderGate = new TaskCompletionSource<bool>();
        var search = screen.Narrow.Reveal("$old");
        Assert.Equal(NoticeKind.Progress, controller.Store.Value.Notice?.Kind);

        // The chat is closed while the history is awaited: the narrow pane
        // is hidden, and nothing is left for the next chat.
        controller.SelectRoom(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(controller.Store.Value.JumpToEventId);
        Assert.Null(controller.Store.Value.Notice);

        controller.SelectRoom("!d");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        chat.OlderGate.SetResult(false);
        await search;
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(controller.Store.Value.JumpToEventId);
        Assert.Null(controller.Store.Value.Notice);

        // A jump asked for in a room is cleared when another is chosen.
        controller.OpenMessage("!g", "$later");
        controller.SelectRoom("!d");
        Assert.Null(controller.Store.Value.JumpToEventId);
    }

    [AvaloniaFact]
    public async Task
        A_search_whose_target_came_first_is_taken_by_the_pane_now_shown()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var chat = engine.Opened.Last();
        chat.OlderGate = new TaskCompletionSource<bool>();
        var search = screen.Wide.Reveal("$old");

        // The message is in the timeline while the search still waits.
        chat.Replace([OldMessage(), .. chat.Items]);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();

        // Then the layout changes, and no snapshot comes after it.
        window.Width = 420;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("old", screen.Narrow.Highlighted);
        Assert.Null(controller.Store.Value.JumpToEventId);
        chat.OlderGate.SetResult(false);
        await search;
    }

    [AvaloniaFact]
    public async Task The_mark_of_a_search_goes_when_its_pane_is_hidden()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var search = screen.Wide.Reveal("$2");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(screen.Wide.Highlighted);

        // Within the three seconds the window gets narrow, and wide again.
        window.Width = 420;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Null(screen.Wide.Highlighted);
        window.Width = 1000;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Null(screen.Wide.Highlighted);
        await search;
        Assert.Null(screen.Wide.Highlighted);
    }

    [AvaloniaFact]
    public async Task A_reply_quotes_and_is_sent_as_an_answer()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        var target = controller.Store.Value.Timeline.First(i => i.Id == "2");
        pane.OpenActions(pane.Messages, target);
        Assert.Equal(5, pane.Actions.Rows.Count);
        Assert.Equal(ChatPane.QuickReactions.Length, pane.Actions.Emojis.Count);
        Save(window, "actions");
        pane.Actions.Close();
        controller.SetReplyTo(target);
        Dispatcher.UIThread.RunJobs();
        Save(window, "reply");
        pane.Input.Text = "yes";
        pane.Submit();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["$2"], engine.Opened[0].Replies);
        Assert.Null(controller.Store.Value.ReplyTo);
    }

    [AvaloniaFact]
    public async Task Reactions_are_toggled_and_typing_is_shown_in_the_header()
    {
        var (window, controller, engine, _) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        await controller.ToggleReaction("3", "👍");
        Assert.Equal(["3👍"], engine.Opened[0].Reacted);
        engine.Opened[0].Type("alice", "bob", "carol");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, controller.Store.Value.Typing.Count);
        Save(window, "typing");
        engine.Opened[0].Type();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(controller.Store.Value.Typing);
    }

    [AvaloniaFact]
    public async Task Only_my_messages_can_be_edited_or_deleted()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        var tl = controller.Store.Value.Timeline;
        pane.OpenActions(pane.Messages, tl.First(i => i.Id == "2"));
        Assert.Equal(5, pane.Actions.Rows.Count);
        Assert.Equal(ChatPane.QuickReactions.Length, pane.Actions.Emojis.Count);
        pane.OpenActions(pane.Messages, tl.First(i => i.Id == "3"));
        Assert.Equal(7, pane.Actions.Rows.Count);
        Save(window, "own-actions");
    }

    [AvaloniaFact]
    public async Task Editing_fills_the_field_and_sending_replaces_the_text()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        controller.StartEdit(
            controller.Store.Value.Timeline.First(i => i.Id == "3"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Yes!", pane.Input.Text);
        Save(window, "editing");
        pane.Input.Text = "Yes, definitely";
        pane.Submit();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["3:Yes, definitely"], engine.Opened[0].Edits);
        Assert.Empty(engine.Opened[0].Sent);
        Assert.Null(controller.Store.Value.Editing);
    }

    [AvaloniaFact]
    public async Task Deleting_asks_first()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        pane.OpenActions(pane.Messages,
            controller.Store.Value.Timeline.First(i => i.Id == "3"));
        // The Delete row is the last of the menu: Copy, Reply, Edit, Pin, Forward, Select, Delete.
        var row = (Border)pane.Actions.Rows[6];
        row.RaiseEvent(Release(row));
        Assert.True(pane.DeleteDialog.IsOpen);
        Save(window, "delete-dialog");
        var yes = pane.DeleteDialog.Card.GetVisualDescendants()
            .OfType<PrimaryButton>().First();
        yes.RaiseClick();
        await Task.Delay(50);
        Assert.Equal(["3"], engine.Opened[0].Deleted);
        Assert.False(pane.DeleteDialog.IsOpen);
    }

    [AvaloniaFact]
    public async Task An_image_message_shows_its_picture_at_the_fitted_size()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        Assert.True(pane.ScrollToMessage("img"));
        LayoutTimeline(window);
        var picture = pane.Messages.GetVisualDescendants()
            .OfType<Image>().First();
        for (var i = 0; i < 20 && picture.Source == null; i++) {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.NotNull(picture.Source);
        // With words under it the picture runs to the edges of the bubble: 12
        // more on each side.
        Assert.Equal(300 + 24, picture.Width);
        Assert.Equal(169, picture.Height);
        Save(window, "image-loaded");
    }

    [AvaloniaFact]
    public async Task The_language_page_switches_the_interface_language()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Language);
        Dispatcher.UIThread.RunJobs();
        var rows = screen.LanguageScreen.Rows.Children;
        Assert.Equal(OhMatrix.Core.I18n.Strings.Languages.Count, rows.Count);
        Save(window, "languages");
        var zh = OhMatrix.Core.I18n.Strings.Languages.ToList()
            .FindIndex(l => l.Id == "zh-CN");
        var press = (Control)rows[zh];
        press.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(
            press,
            new Avalonia.Input.Pointer(0, Avalonia.Input.PointerType.Mouse,
                true), press,
            new Avalonia.Point(10, 10), 0,
            new Avalonia.Input.PointerPointProperties(
                Avalonia.Input.RawInputModifiers.LeftMouseButton,
                Avalonia.Input.PointerUpdateKind.LeftButtonPressed),
            Avalonia.Input.KeyModifiers.None) {
            RoutedEvent = Avalonia.Input.InputElement.PointerPressedEvent,
        });
        Assert.Equal("zh-CN", controller.Store.Value.Locale);
        Save(window, "languages-zh");
    }

    [AvaloniaFact]
    public async Task Zoom_is_set_from_the_settings_page_with_the_keep_dialog()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Settings);
        Dispatcher.UIThread.RunJobs();
        var page = screen.SettingsScreen;
        page.Zoom.Open(page.ZoomRow);
        Assert.True(page.Zoom.Menu.IsOpen);
        Save(window, "zoom-menu");
        page.Zoom.Menu.Close();
        controller.TryZoom(1.5);
        Assert.True(page.Zoom.Dialog.IsOpen);
        Save(window, "zoom-trial");
        controller.KeepZoom();
        Assert.False(page.Zoom.Dialog.IsOpen);
        Assert.Equal(1.5, controller.Store.Value.Prefs.UiScale);
        Save(window, "zoom-kept");
    }

    [AvaloniaFact]
    public async Task
        The_settings_rows_change_the_room_through_menus_and_prompts()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .First();
        var texts = screen.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.Contains("Who can join", texts);
        Assert.Contains("Permissions", texts);
        Assert.Contains("Who can send messages", texts);
        Assert.Contains("Add address", texts);
        await controller.SetJoinRule("!g", JoinRule.Public);
        await controller.AddRoomAlias("!g", "#new:s");
        Assert.Contains("joinRule !g Public", engine.Actions);
        Assert.Contains("addAlias !g #new:s", engine.Actions);
        panel.AskAddAlias(
            controller.Store.Value.Rooms.First(r => r.Id == "!g"));
        Assert.Single(panel.MemberPrompt.Fields);
        Save(window, "settings");
    }

    [AvaloniaFact]
    public async Task A_share_is_offered_to_chats_ticked_and_confirmed()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        var page = new SharePage(controller);
        var host = new Window {
            Content = page,
            Width = 600,
            Height = 600
        };
        ThemeScope.SetColors(host,
            OhMatrix.Core.Theming.Themes.Get("light")!.Colors);
        host.Show();
        Assert.False(page.IsVisible);
        controller.SetIncomingShare(new SharedContent("hello there",
            ["/tmp/a.txt"]));
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.IsVisible);
        var room = page.Postable[0];
        page.Toggle(room.Id);
        Assert.Contains(room.Id, page.Picked);
        page.Confirm();
        Assert.True(page.Confirmation.IsOpen);
        Assert.Contains(room.Id, page.Kept);
        Save(window, "share");
        page.Cancel();
        Assert.Null(controller.Store.Value.Share);
        Assert.Empty(page.Picked);
    }

    [Fact]
    public void A_share_is_described_by_its_files_and_text()
    {
        string T(string k,
            params ReadOnlySpan<OhMatrix.Core.I18n.Arg> v) =>
            OhMatrix.Core.I18n.Strings.T("en", k, v);

        Assert.Equal("2 files · hi",
            new SharedContent("hi", ["a", "b"]).Describe(T));
        Assert.Equal("Text", new SharedContent(null, []).Describe(T));
    }

    [AvaloniaFact]
    public async Task The_image_viewer_offers_save_only_when_asked()
    {
        var (window, controller, _, _) = await Open("light", 1000);
        var viewer = new ImageViewer();
        var saved = 0;
        viewer.Show(window, controller.Pictures, "mxc://x", "a.png", null,
            () => {
                saved++;
                return Task.CompletedTask;
            });
        Assert.True(viewer.SaveButton.IsVisible);
        viewer.SaveButton.RaiseClick();
        Assert.Equal(1, saved);
        viewer.Close();
        viewer.Show(window, controller.Pictures, "mxc://x", "a.png", null);
        Assert.False(viewer.SaveButton.IsVisible);
        viewer.Close();
    }

    [AvaloniaFact]
    public async Task
        The_recording_dialog_opens_and_says_so_when_there_is_no_device()
    {
        var (window, controller, _, _) = await Open("light", 1000);
        var dialog = new RecordingDialog(controller);
        dialog.Open(window, false);
        Assert.True(dialog.Dialog.IsOpen);
        dialog.Discard();
        dialog.Dialog.Close();
        Assert.False(dialog.Recording);
    }

    [AvaloniaFact]
    public async Task A_recording_dialog_goes_with_the_page_that_opened_it()
    {
        var (window, controller, _, _) = await Open("light", 1000);
        var dialog = new RecordingDialog(controller);
        var closed = 0;
        dialog.Open(window, false);
        dialog.Dialog.OnClose = () => closed++;
        Assert.True(dialog.Dialog.IsOpen);

        // It hangs on the window, so the page going does not remove it
        // unless it is told.
        Lifetime.Release(dialog);
        Assert.False(dialog.Dialog.IsOpen);
        Assert.False(dialog.Recording);
        Assert.Equal(0, closed);
    }

    [AvaloniaFact]
    public async Task The_font_page_lists_fonts_and_choosing_one_is_kept()
    {
        var (_, controller, _, _) = await Open("light", 1000);
        var page = new FontPage(controller);
        var host = new Window {
            Content = page,
            Width = 400,
            Height = 600
        };
        ThemeScope.SetColors(host,
            OhMatrix.Core.Theming.Themes.Get("light")!.Colors);
        host.Show();
        Assert.True(page.Rows.Children.Count >= 2);
        controller.SetPreferences(p => p with {
            Font = "Serif"
        });
        Assert.Equal("Serif", controller.Store.Value.Prefs.Font);
        controller.SetPreferences(p => p with {
            Font = null
        });
        Assert.Null(controller.Store.Value.Prefs.Font);
    }

    [AvaloniaFact]
    public async Task
        Choosing_the_fonts_in_the_font_page_changes_how_letters_are_drawn()
    {
        var (_, controller, _, _) = await Open("light", 1000);
        var page = new FontPage(controller);
        var sample = new TextBlock {
            Text = "Hello 中文",
            FontSize = 20
        };
        var grid = new Grid {
            RowDefinitions = new RowDefinitions("*,Auto")
        };
        grid.Children.Add(page);
        Grid.SetRow(sample, 1);
        grid.Children.Add(sample);
        var host = new Window {
            Content = grid,
            Width = 500,
            Height = 700
        };
        ThemeScope.SetColors(host,
            OhMatrix.Core.Theming.Themes.Get("light")!.Colors);
        host.Show();
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();

        // Two installed fonts that draw both the Latin and the Chinese.
        var wide = ScriptFontTests.Installed().Wide.Take(2).ToList();
        if (wide.Count < 2)
            Assert.Skip("Two fonts that draw Latin and Chinese are needed.");

        void Choose(string row, string font)
        {
            var label = controller.T(row);
            var field = page.Rows.Children.OfType<Border>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == label);
            field.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(field,
                new Avalonia.Input.Pointer(0,
                    Avalonia.Input.PointerType.Mouse, true), field,
                new Avalonia.Point(10, 10), 0,
                new Avalonia.Input.PointerPointProperties(
                    Avalonia.Input.RawInputModifiers.LeftMouseButton,
                    Avalonia.Input.PointerUpdateKind.LeftButtonPressed),
                Avalonia.Input.KeyModifiers.None) {
                RoutedEvent = Avalonia.Input.InputElement.PointerPressedEvent,
            });
            Assert.True(page.Chooser.IsOpen);
            var item = page.Chooser.Rows.OfType<Border>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == font);
            item.RaiseEvent(Release(item));
            Assert.False(page.Chooser.IsOpen);
            host.UpdateLayout();
        }

        string Of(char letter)
        {
            return sample.TextLayout.TextLines
                .SelectMany(l => l.TextRuns.OfType<ShapedTextRun>())
                .First(r => r.Text.ToString().Contains(letter)).GlyphRun
                .GlyphTypeface.FamilyName;
        }

        try {
            Choose("font.english", wide[0]);
            Choose("font.other", wide[1]);
            Assert.Equal(wide[0], controller.Store.Value.Prefs.EnglishFont);
            Assert.Equal(wide[1], controller.Store.Value.Prefs.OtherFont);
            Assert.Equal(wide[0], Of('H'));
            Assert.Equal(wide[1], Of('中'));

            // The other way round, with the page open: nothing is made again.
            Choose("font.english", wide[1]);
            Choose("font.other", wide[0]);
            Assert.Equal(wide[1], Of('H'));
            Assert.Equal(wide[0], Of('中'));

            // Following the general font again: both are drawn by it.
            Choose("font.english", controller.T("font.follow"));
            Choose("font.other", controller.T("font.follow"));
            Choose("font.general", wide[0]);
            Assert.Null(controller.Store.Value.Prefs.EnglishFont);
            Assert.Null(controller.Store.Value.Prefs.OtherFont);
            Assert.Equal(wide[0], Of('H'));
            Assert.Equal(wide[0], Of('中'));
        } finally {
            controller.SetPreferences(p => p with {
                Font = null,
                EnglishFont = null,
                OtherFont = null
            });
            Fonts.Use(new Preferences());
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task
        Every_text_of_the_settings_window_is_drawn_in_the_font_of_its_letters()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        var wide = ScriptFontTests.Installed().Wide.Take(2).ToList();
        if (wide.Count < 2)
            Assert.Skip("Two fonts that draw Latin and Chinese are needed.");
        try {
            controller.SetPreferences(p => p with {
                Locale = "zh-CN",
                EnglishFont = wide[0],
                OtherFont = wide[1]
            });
            controller.OpenSidebarPage(SidebarPage.Font);
            Dispatcher.UIThread.RunJobs();
            var shell = screen.SettingsWindowContent;
            var host = Assert.IsType<Avalonia.Controls.Window>(
                TopLevel.GetTopLevel(shell));

            void Check(string english, string other)
            {
                host.UpdateLayout();
                var texts = shell.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => !string.IsNullOrEmpty(t.Text)).ToList();
                Assert.True(texts.Count > 10, $"{texts.Count} texts");
                var han = 0;
                var latin = 0;
                foreach (var text in texts) {
                    foreach (var (letter, font) in
                             ScriptFontTests.Letters(text.TextLayout)) {
                        if (letter is >= '\u4E00' and <= '\u9FFF') {
                            han++;
                            Assert.True(font == ScriptFontTests.Drawn(other),
                                $"[{letter}] of [{text.Text}] is in {font}");
                        } else if (letter is >= 'A' and <= 'Z'
                                   or >= 'a' and <= 'z') {
                            latin++;
                            Assert.True(font == ScriptFontTests.Drawn(english),
                                $"[{letter}] of [{text.Text}] is in {font}");
                        }
                    }
                }

                // The list of the kinds is in Chinese; the names of the
                // fonts are in Latin letters: both are there.
                Assert.True(han > 10 && latin > 10, $"{han} and {latin}");
            }

            Check(wide[0], wide[1]);
            // The fonts change with the window open.
            controller.SetPreferences(p => p with {
                EnglishFont = wide[1],
                OtherFont = wide[0]
            });
            Check(wide[1], wide[0]);
        } finally {
            controller.SetPreferences(p => p with {
                Locale = "en",
                EnglishFont = null,
                OtherFont = null
            });
            Fonts.Use(new Preferences());
        }
    }

    [AvaloniaFact]
    public async Task
        Every_text_of_the_settings_window_is_drawn_in_the_chosen_weight()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        try {
            controller.OpenSidebarPage(SidebarPage.Font);
            Dispatcher.UIThread.RunJobs();
            var shell = screen.SettingsWindowContent;
            var host = Assert.IsType<Avalonia.Controls.Window>(
                TopLevel.GetTopLevel(shell));

            void Check(int light, int normal, int bold)
            {
                host.UpdateLayout();
                var texts = shell.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => !string.IsNullOrEmpty(t.Text)).ToList();
                Assert.True(texts.Count > 10, $"{texts.Count} texts");
                var kinds = new HashSet<int>();
                foreach (var text in texts) {
                    var run = text.TextLayout.TextLines
                        .SelectMany(l => l.TextRuns.OfType<ShapedTextRun>())
                        .First();
                    var weight = (int)run.Properties.Typeface.Weight;
                    var asked = (int)text.FontWeight;
                    var expected = asked <= 350 ? light
                        : asked <= 550 ? normal
                        : bold;
                    Assert.True(weight == expected,
                        $"[{text.Text}] asks for {asked}, is drawn in {weight}, not {expected}");
                    kinds.Add(weight);
                }

                // The captions are bold and the rows are normal: both kinds
                // of text are in the window.
                Assert.Contains(normal, kinds);
                Assert.Contains(bold, kinds);
            }

            Check(300, 400, 700);
            controller.SetPreferences(p => p with {
                LightWeight = 200,
                NormalWeight = 500,
                BoldWeight = 900
            });
            Check(200, 500, 900);
            controller.SetPreferences(p => p with {
                NormalWeight = 300,
                BoldWeight = 600
            });
            Check(200, 300, 600);
        } finally {
            controller.SetPreferences(p => p with {
                LightWeight = 300,
                NormalWeight = 400,
                BoldWeight = 700
            });
            Fonts.Use(new Preferences());
        }
    }

    [AvaloniaFact]
    public async Task
        The_log_lines_take_the_font_of_the_app_whatever_is_chosen()
    {
        var (_, controller, _, _) = await Open("light", 1000);
        var (wide, narrow) = ScriptFontTests.Installed();
        var other = wide.Concat(narrow).First();
        logger.ClearLog();
        var page = new LogPage(controller);
        var host = new Window {
            Content = page,
            Width = 500,
            Height = 300
        };
        host.Show();
        logger.Info("hello world");
        logger.Error("it broke");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        try {
            var rows = page.GetVisualDescendants()
                .OfType<SelectableTextBlock>().ToList();
            Assert.Equal(2, rows.Count);
            foreach (var row in rows) {
                Assert.Equal(LogPage.Font, row.FontFamily);
                Assert.All(ScriptFontTests.Letters(row.TextLayout)
                        .Where(l => char.IsLetter(l.Letter)),
                    l => Assert.Equal("Cascadia Mono", l.Font));
            }

            // Another font in the settings changes nothing on this page.
            controller.SetPreferences(p => p with {
                MonoFont = other
            });
            host.UpdateLayout();
            foreach (var row in rows) {
                Assert.Equal(LogPage.Font, row.FontFamily);
                Assert.All(ScriptFontTests.Letters(row.TextLayout)
                        .Where(l => char.IsLetter(l.Letter)),
                    l => Assert.Equal("Cascadia Mono", l.Font));
            }

            // The page was not made again: the lines are the same ones.
            Assert.Equal(rows, page.GetVisualDescendants()
                .OfType<SelectableTextBlock>().ToList());
        } finally {
            controller.SetPreferences(p => p with {
                MonoFont = null
            });
            Fonts.Use(new Preferences());
            logger.ClearLog();
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task
        Choosing_a_weight_and_the_mono_font_in_the_font_page_changes_the_texts()
    {
        var (_, controller, _, _) = await Open("light", 1000);
        var page = new FontPage(controller);
        var bold = new TextBlock {
            Text = "boldword",
            FontSize = 20,
            FontWeight = Fonts.Bold
        };
        var code = new TextBlock {
            Text = "codeword",
            FontSize = 20
        };
        Fonts.Code(code);
        var grid = new Grid {
            RowDefinitions = new RowDefinitions("*,Auto,Auto")
        };
        grid.Children.Add(page);
        Grid.SetRow(bold, 1);
        grid.Children.Add(bold);
        Grid.SetRow(code, 2);
        grid.Children.Add(code);
        var host = new Window {
            Content = grid,
            Width = 500,
            Height = 800
        };
        ThemeScope.SetColors(host,
            OhMatrix.Core.Theming.Themes.Get("light")!.Colors);
        host.Show();
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        var latin = ScriptFontTests.Installed();
        var fonts = latin.Wide.Concat(latin.Narrow).Take(2).ToList();
        if (fonts.Count < 2)
            Assert.Skip("Two fonts that draw Latin letters are needed.");

        void Choose(string row, string item)
        {
            var field = page.Rows.Children.OfType<Border>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == row);
            field.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(field,
                new Avalonia.Input.Pointer(0,
                    Avalonia.Input.PointerType.Mouse, true), field,
                new Avalonia.Point(10, 10), 0,
                new Avalonia.Input.PointerPointProperties(
                    Avalonia.Input.RawInputModifiers.LeftMouseButton,
                    Avalonia.Input.PointerUpdateKind.LeftButtonPressed),
                Avalonia.Input.KeyModifiers.None) {
                RoutedEvent = Avalonia.Input.InputElement.PointerPressedEvent,
            });
            Assert.True(page.Chooser.IsOpen);
            var row2 = page.Chooser.Rows.OfType<Border>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == item);
            row2.RaiseEvent(Release(row2));
            host.UpdateLayout();
        }

        try {
            Assert.Equal((FontWeight)700,
                ScriptFontTests.WeightOf(bold.TextLayout, "boldword"));
            Choose("Bold", "Black 900");
            Assert.Equal(900, controller.Store.Value.Prefs.BoldWeight);
            Assert.Equal((FontWeight)900,
                ScriptFontTests.WeightOf(bold.TextLayout, "boldword"));
            Choose("Bold", "SemiBold 600");
            Assert.Equal((FontWeight)600,
                ScriptFontTests.WeightOf(bold.TextLayout, "boldword"));

            Choose(controller.T("font.mono"), fonts[0]);
            Assert.Equal(fonts[0], controller.Store.Value.Prefs.MonoFont);
            Assert.All(ScriptFontTests.Letters(code.TextLayout),
                l => Assert.Equal(ScriptFontTests.Drawn(fonts[0]), l.Font));
            Choose(controller.T("font.mono"), fonts[1]);
            Assert.All(ScriptFontTests.Letters(code.TextLayout),
                l => Assert.Equal(ScriptFontTests.Drawn(fonts[1]), l.Font));
            Choose(controller.T("font.mono"), controller.T("font.system"));
            Assert.Null(controller.Store.Value.Prefs.MonoFont);
        } finally {
            controller.SetPreferences(p => p with {
                BoldWeight = 700,
                MonoFont = null
            });
            Fonts.Use(new Preferences());
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_pin_that_is_not_loaded_is_fetched_once_and_shown()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        // A pin from long ago: not in the loaded timeline, on the server.
        engine.Old["$old"] = new TimelineItem {
            Id = "$old",
            EventId = "$old",
            SenderName = "Ann",
            Body = "Remember   the\n\nbudget",
        };
        controller.Store.Update(s => s with {
            Rooms = s.Rooms.Select(r => r.Id == "!g"
                ? r with {
                    PinnedEventIds = ["$old"]
                }
                : r).ToList(),
        });
        Dispatcher.UIThread.RunJobs();
        pane.OpenPinnedList();
        // The fetch is asked for and its answer comes back on the UI thread:
        // wait for the row to be filled, for a short time.
        var texts = new List<string?>();
        for (var i = 0; i < 50; i++) {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
            // The dialog's card is in the window's overlay layer, not the screen.
            var window = (Window)TopLevel.GetTopLevel(screen)!;
            texts = window.GetVisualDescendants().OfType<TextBlock>()
                .Select(t => t.Text).ToList();
            if (texts.Contains("Ann: Remember the budget"))
                break;
        }

        // The words on one line, with the sender first (as the React Native
        // app shows a pin).
        Assert.Contains("Ann: Remember the budget", texts);
        // Asked for once, from the room's session.
        Assert.Equal(1, engine.Opened.Sum(o => o.Fetches));
    }

    [AvaloniaFact]
    public async Task The_pinned_bar_fetches_a_pin_that_is_not_loaded()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        engine.Old["$old"] = new TimelineItem {
            Id = "$old",
            EventId = "$old",
            SenderName = "Ann",
            Body = "Remember   the\n\nbudget",
        };
        controller.Store.Update(s => s with {
            Rooms = s.Rooms.Select(r => r.Id == "!g"
                ? r with {
                    PinnedEventIds = ["$gone", "$old"]
                }
                : r).ToList(),
        });
        Dispatcher.UIThread.RunJobs();

        string Text()
        {
            return string.Join("|",
                pane.PinnedBar.GetVisualDescendants().OfType<TextBlock>()
                    .Select(t => t.Text));
        }

        for (var i = 0;
             i < 50 && !Text().Contains("Ann: Remember the budget");
             i++) {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }

        // The newest first, with the sender, on one line; asked for once.
        Assert.Contains("Pinned messages · 1/2", Text());
        Assert.Contains("Ann: Remember the budget", Text());
        Assert.Equal(1, engine.Opened.Sum(o => o.Fetches));
        // The next one is not on the server: the bar says so.
        pane.JumpToPinned();
        for (var i = 0; i < 50 && !Text().Contains("not available"); i++) {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Contains("Pinned messages · 2/2", Text());
        Assert.DoesNotContain("Ann:", Text());
    }

    [AvaloniaFact]
    public async Task The_pinned_list_opens_from_the_bar()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        pane.OpenPinnedList();
        Assert.True(controller.Store.Value.RoomInfoOpen);
    }

    [AvaloniaFact]
    public async Task Dropped_files_are_listed_before_they_are_sent()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        var file = Path.Combine(Path.GetTempPath(),
            "drop-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllText(file, "x");
        pane.OfferFiles([file]);
        Assert.True(pane.SendFiles.Dialog.IsOpen);
        Assert.NotNull(pane.SendFiles.SendButton);
        pane.SendFiles.Dialog.Close();
        Assert.Equal("send.files.file", SendFilesDialog.KindOf(file));
        Assert.Equal("photo", SendFilesDialog.KindOf("a.png"));
        File.Delete(file);
    }

    [AvaloniaFact]
    public async Task A_file_at_hand_is_kept_at_once_with_no_dialog()
    {
        var (window, controller, _, _) = await Open("light", 1000);
        var saveAs = new SaveAsDialog(controller);
        var kept = new List<string>();
        await saveAs.Save(window, ThemeScope.GetColors(window), "a.txt",
            () => Task.FromResult<string?>("/tmp/a.txt"),
            p => {
                kept.Add(p);
                return Task.CompletedTask;
            });
        Assert.Equal(["/tmp/a.txt"], kept);
        Assert.False(saveAs.IsOpen);
    }

    [AvaloniaFact]
    public async Task A_file_that_takes_a_while_shows_a_dialog_until_it_comes()
    {
        Assert.SkipWhen(SaveAsDialog.SpinForever,
            "the save dialog spins for the style test");
        var (window, controller, _, _) = await Open("light", 1000);
        var saveAs = new SaveAsDialog(controller);
        var fetched = new TaskCompletionSource<string?>();
        var kept = new List<string>();
        var saving = saveAs.Save(window, ThemeScope.GetColors(window), "b.txt",
            () => fetched.Task, p => {
                kept.Add(p);
                return Task.CompletedTask;
            });
        await Task.Delay(
            SaveAsDialog.QuickWait + TimeSpan.FromMilliseconds(200));
        Dispatcher.UIThread.RunJobs();
        Assert.True(saveAs.IsOpen);
        fetched.SetResult("/tmp/b.txt");
        await saving;
        Dispatcher.UIThread.RunJobs();
        Assert.False(saveAs.IsOpen);
        Assert.Equal(["/tmp/b.txt"], kept);
    }

    [AvaloniaFact]
    public async Task Cancelling_a_slow_file_keeps_nothing_and_removes_it()
    {
        var (window, controller, _, _) = await Open("light", 1000);
        var saveAs = new SaveAsDialog(controller);
        var file = Path.Combine(Path.GetTempPath(),
            "slow-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, "x");
        var fetched = new TaskCompletionSource<string?>();
        var kept = new List<string>();
        var saving = saveAs.Save(window, ThemeScope.GetColors(window), "c.txt",
            () => fetched.Task, p => {
                kept.Add(p);
                return Task.CompletedTask;
            });
        await Task.Delay(
            SaveAsDialog.QuickWait + TimeSpan.FromMilliseconds(200));
        Dispatcher.UIThread.RunJobs();
        Assert.True(saveAs.IsOpen);
        saveAs.Cancel();
        await saving;
        Assert.False(saveAs.IsOpen);
        fetched.SetResult(file);
        await Task.Delay(100);
        Assert.Empty(kept);
        Assert.False(File.Exists(file));
    }

    [AvaloniaFact]
    public async Task Enter_sends_the_dropped_files_and_Esc_cancels_them()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        var file = Path.Combine(Path.GetTempPath(),
            "keys-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, "x");
        var sent = 0;
        pane.SendFiles.Show(TopLevel.GetTopLevel(pane)!, [file],
            () => sent++, pane);
        Assert.True(pane.SendFiles.Dialog.IsOpen);
        // The key goes to the focused control of the dialog, and bubbles up.
        pane.SendFiles.Dialog.Card.RaiseEvent(new KeyEventArgs {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Escape,
        });
        Assert.False(pane.SendFiles.Dialog.IsOpen);
        Assert.Equal(0, sent);

        pane.SendFiles.Show(TopLevel.GetTopLevel(pane)!, [file],
            () => sent++, pane);
        // A warning takes no Enter: it stays open and nothing is sent.
        pane.SendFiles.Dialog.Warning = true;
        pane.SendFiles.Dialog.Card.RaiseEvent(new KeyEventArgs {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Enter,
        });
        Assert.True(pane.SendFiles.Dialog.IsOpen);
        Assert.Equal(0, sent);
        pane.SendFiles.Dialog.Warning = false;
        pane.SendFiles.Dialog.Card.RaiseEvent(new KeyEventArgs {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Enter,
        });
        Assert.False(pane.SendFiles.Dialog.IsOpen);
        Assert.Equal(1, sent);
        File.Delete(file);
    }

    [Fact]
    public void An_at_sign_offers_people_and_the_ones_picked_are_mentioned()
    {
        Assert.Null(Mentions.TokenAt("mail me a@b", 11));
        Assert.Equal((4, "al"), Mentions.TokenAt("hi, @al", 7));
        Assert.Null(Mentions.TokenAt("hi @al lee", 10));
        RoomMemberInfo[] people = [
            new("@alice:s", "Alice", null, MemberRole.Member),
            new("@bob:s", "Bob", null, MemberRole.Member),
            new("@malik:s", "Malik", null, MemberRole.Member),
        ];
        Assert.Equal(["Alice", "Malik"],
            Mentions.Suggest(people, "al").Select(p => p.Name));
        var m = new Mentions();
        var (text, caret) = m.Apply(people[0], "hi @al", 6);
        Assert.Equal("hi @Alice ", text);
        Assert.Equal(10, caret);
        Assert.Equal(["@alice:s"], m.Resolve(text + "there", people));
        Assert.Empty(m.Resolve("hi Alice", people));
    }

    [AvaloniaFact]
    public async Task
        Typing_is_told_and_the_scroll_button_shows_up_in_the_history()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        pane.Input.Text = "hello";
        Assert.Equal([true], engine.Opened[0].Typed);
        pane.Input.Text = "";
        Assert.Equal([true, false], engine.Opened[0].Typed);
        Assert.False(pane.ScrollToLatest.IsVisible);
    }

    [AvaloniaFact]
    public async Task A_message_that_is_not_there_is_said_not_to_be_found()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        await pane.Reveal("$nothing");
        Assert.Equal("That message could not be found",
            controller.Store.Value.Notice?.Message);
        var known = controller.Store.Value.Timeline
            .First(i => i.EventId != null);
        await pane.Reveal(known.EventId!);
        Assert.Null(controller.Store.Value.Notice);
    }

    [AvaloniaFact]
    public async Task A_chat_that_is_gone_says_so_and_goes_back_to_the_list()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        var pane = FindPane(screen);
        Assert.False(pane.NotFound.IsVisible);
        controller.SelectRoom("!gone");
        Dispatcher.UIThread.RunJobs();
        // Not before the list is known: until then a room may still turn up.
        Assert.False(pane.NotFound.IsVisible);
        await Task.Delay(1200);
        Dispatcher.UIThread.RunJobs();
        Assert.True(controller.Store.Value.RoomsSettled);
        Assert.True(pane.NotFound.IsVisible);
        controller.SelectRoom(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(pane.NotFound.IsVisible);
        Assert.False(pane.DropHint.IsVisible);
    }

    [AvaloniaFact]
    public async Task People_chosen_to_invite_show_as_chips_that_remove_them()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        var picker = new PeoplePicker(controller);
        picker.Show(window, ThemeScope.GetColors(window), "Invite", "", true,
            n => n.ToString(), _ => Task.CompletedTask);
        Assert.False(picker.Chips.IsVisible);
        picker.Toggle(new PersonInfo("@ann:s", "Ann Lee", null));
        picker.Toggle(new PersonInfo("@bob:s", "Bob", null));
        Assert.Equal(2, picker.Chips.Children.Count);
        Assert.True(picker.Chips.IsVisible);
        picker.Toggle(new PersonInfo("@ann:s", "Ann Lee", null));
        Assert.Equal(["@bob:s"], picker.Chosen);
        Assert.Single(picker.Chips.Children);
    }

    [AvaloniaFact]
    public async Task A_key_in_the_message_box_does_not_rebuild_the_pane()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var pane = FindPane(screen);
        var header = pane.Header.Child;
        var idle = pane.SendBackground;
        pane.Input.Text = "h";
        var ready = pane.SendBackground;
        // The send button takes the accent with the first character...
        Assert.NotSame(idle, ready);
        pane.Input.Text = "he";
        pane.Input.Text = "hel";
        // ...and nothing is made again while it stays so; the header is the
        // one the state made, not a new one for every key.
        Assert.Same(ready, pane.SendBackground);
        Assert.Same(header, pane.Header.Child);
        Assert.Equal([true], engine.Opened[0].Typed);
        pane.Input.Text = "";
        Assert.NotSame(ready, pane.SendBackground);
    }

    [AvaloniaFact]
    public async Task The_gallery_page_shows_the_media_of_a_kind_and_goes_back()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .First();
        panel.OpenGallery();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var gallery = Assert.IsType<SharedMediaView>(panel.Gallery);
        Assert.Equal(MediaKind.Image, gallery.Kind);
        Assert.Single(gallery.Shown);
        gallery.Select(MediaKind.File);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("budget-2026.pdf",
            Assert.Single(gallery.Shown).File!.Name);
        Save(window, "gallery");
        panel.LeaveGallery();
        Assert.Null(panel.Gallery);
    }

    [AvaloniaFact]
    public async Task The_info_panel_lists_topic_and_members()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, controller.Store.Value.Details!.Members.Count);
        var texts = screen.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.Contains("We plan the demo here.", texts);
        Assert.Contains("Admin", texts);
        Assert.Contains("Moderator", texts);
        Save(window, "info-wide");
        Assert.Contains("Shared media", texts);
        controller.OpenRoomInfo(false);
        Dispatcher.UIThread.RunJobs();
        Save(window, "info-closed");
    }

    private static async Task<(AppController Controller, RoomInfoPanel Panel)>
        OpenInfo()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .Single();
        Assert.True(panel.IsEffectivelyVisible);
        return (controller, panel);
    }

    [AvaloniaFact]
    public async Task The_info_panel_is_not_made_again_for_other_changes()
    {
        var (controller, panel) = await OpenInfo();
        var first = panel.Content.Children[0];

        controller.Store.Update(s => s with {
            Typing = ["Alice"]
        });
        controller.Store.Update(s => s with {
            Prefs = s.Prefs with {
                OwnBubbleAccent = !s.Prefs.OwnBubbleAccent
            }
        });
        Assert.Same(first, panel.Content.Children[0]);

        // What it shows changing makes it again.
        controller.Store.Update(s => s with {
            Details = s.Details! with {
                Topic = "A new topic"
            }
        });
        Assert.NotSame(first, panel.Content.Children[0]);
    }

    [AvaloniaFact]
    public async Task The_info_is_not_built_until_it_is_opened()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .Single();
        Assert.Empty(panel.Content.Children);
        Assert.False(panel.IsEffectivelyVisible);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsEffectivelyVisible);
        Assert.NotEmpty(panel.Content.Children);
        // It goes away with the motion of the dialog.
        controller.OpenRoomInfo(false);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task The_info_panel_lists_a_big_room_a_page_at_a_time()
    {
        var (controller, panel) = await OpenInfo();
        controller.Store.Update(s => s with {
            Details = s.Details! with {
                Members = [
                    .. Enumerable.Range(0, 120).Select(i =>
                        new RoomMemberInfo($"@p{i}:s", $"Person {i}", null,
                            MemberRole.Member))
                ]
            }
        });

        int Rows() => panel.GetVisualDescendants().OfType<TextBlock>()
            .Count(t => t.Text?.StartsWith("Person ") == true);

        TextButton? More() => panel.GetVisualDescendants()
            .OfType<TextButton>()
            .FirstOrDefault(b => b.Title == "Show 50 more");

        // The info has the first ten, and the way to all of them.
        Assert.Equal(10, Rows());
        Assert.False(panel.MembersOpen);
        panel.OpenMembers();
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.MembersOpen);
        Assert.Equal(50, Rows());
        More()!.RaiseClick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(100, Rows());
        Assert.Null(More());
        var last = panel.GetVisualDescendants().OfType<TextButton>()
            .First(b => b.Title == "Show 20 more");
        last.RaiseClick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(120, Rows());
        panel.LeaveMembers();
        Assert.False(panel.MembersOpen);
        Assert.Equal(10, Rows());
    }

    private static bool Uses(Control root, FontFamily font)
    {
        var texts = root.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => !string.IsNullOrEmpty(t.Text)).ToList();
        return texts.Count > 0 && texts.All(t => Equals(t.FontFamily, font));
    }

    [AvaloniaFact]
    public async Task The_info_panel_follows_a_change_of_font_alone()
    {
        var (controller, panel) = await OpenInfo();
        try {
            var old = Fonts.System;
            Assert.True(Uses(panel, old));
            controller.SetPreferences(p => p with {
                Font = "monospace"
            });
            Assert.NotEqual(old, Fonts.System);
            Assert.True(Uses(panel, Fonts.System));
            var mono = Fonts.System;

            // A panel that was closed takes the font that is set when it is
            // opened again.
            controller.OpenRoomInfo(false);
            await Task.Delay(400);
            Dispatcher.UIThread.RunJobs();
            controller.SetPreferences(p => p with {
                Font = new Preferences().Font
            });
            controller.OpenRoomInfo(true);
            await Task.Delay(400);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(mono, Fonts.System);
            Assert.True(Uses(panel, Fonts.System));
        } finally {
            Fonts.Use(new Preferences());
        }
    }

    [AvaloniaFact]
    public async Task The_sticker_pane_follows_a_change_of_font_alone()
    {
        Reset();
        var (_, controller, _, screen) = await Open("light", 1000, true);
        controller.SelectRoom("!g");
        await Settle();
        var pane = FindPane(screen);
        pane.EmojiButton.RaiseClick();
        await Settle();
        try {
            var old = Fonts.System;
            Assert.True(Uses(pane.Stickers!, old));
            controller.SetPreferences(p => p with {
                Font = "monospace"
            });
            Assert.NotEqual(old, Fonts.System);
            Assert.True(Uses(pane.Stickers!, Fonts.System));
        } finally {
            Fonts.Use(new Preferences());
        }
    }

    [AvaloniaFact]
    public async Task
        The_info_panel_keeps_its_members_for_messages_and_receipts()
    {
        var (controller, panel) = await OpenInfo();

        TextBlock Alice() => panel.GetVisualDescendants().OfType<TextBlock>()
            .First(t => t.Text == "Alice");

        var alice = Alice();
        var first = panel.Content.Children[0];

        // A message, an edit, a receipt: new timelines, the same rows.
        controller.Store.Update(s => s with {
            Timeline = [
                .. s.Timeline,
                new TimelineItem {
                    Id = "plain",
                    Body = "Just text",
                    SenderId = "@bob",
                    SenderName = "Bob",
                    Ts = Now
                }
            ]
        });
        controller.Store.Update(s => s with {
            Timeline = [
                .. s.Timeline.Select(i => i.Id == "plain"
                    ? i with {
                        Body = "Just text, edited",
                        Edited = true
                    }
                    : i)
            ]
        });
        controller.Store.Update(s => s with {
            Timeline = [
                .. s.Timeline.Select(i => i.Id == "plain"
                    ? i with {
                        Read = true,
                        ReadBy = ["@alice:s"]
                    }
                    : i)
            ]
        });
        Assert.Same(alice, Alice());
        Assert.Same(first, panel.Content.Children[0]);
    }

    private static void Press(Control control)
    {
        control.RaiseEvent(new PointerPressedEventArgs(control,
            new Pointer(0, PointerType.Mouse, true), control,
            new Avalonia.Point(5, 5), 0, new PointerPointProperties(
                RawInputModifiers.LeftMouseButton,
                PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
    }

    [AvaloniaFact]
    public async Task The_info_panel_has_the_groups_of_the_react_native_page()
    {
        var (_, panel) = await OpenInfo();
        var texts = panel.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        // The bar, the head, and the groups in the order of the page.
        string[] order = [
            "Group info", "Demo team", "About", "Access", "Messages",
            "Members · 3", "Leave group"
        ];
        var at = order.Select(o => texts.IndexOf(o)).ToList();
        Assert.DoesNotContain(-1, at);
        Assert.Equal(at.Order(), at);
        Assert.Contains("Mute notifications", texts);
        Assert.Contains("Shared media", texts);
        Assert.Contains("Pinned messages", texts);
        // Three people: all of them are in the list, none behind View all.
        Assert.DoesNotContain("View all", texts);
    }

    [AvaloniaFact]
    public async Task The_rows_of_the_info_are_as_high_as_those_of_the_profile()
    {
        var (_, panel) = await OpenInfo();
        Assert.Equal(40, panel.PhotoRow!.Height);
        Assert.Equal(40, panel.NameRow!.Height);
        Assert.Equal(40, panel.LeaveRow!.Height);
    }

    [AvaloniaFact]
    public async Task The_mute_row_has_a_switch_that_mutes_the_chat()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .First(p => p.IsEffectivelyVisible);
        var toggle = panel.GetVisualDescendants().OfType<Toggle>().Single();
        Assert.False(toggle.IsOn);
        Press(toggle);
        Assert.True(toggle.IsOn);
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("mute !g True", engine.Actions);
    }

    [AvaloniaFact]
    public async Task The_pinned_row_counts_the_pins_and_shows_them()
    {
        var (_, panel) = await OpenInfo();
        var shown = 0;
        panel.ShowPinned = () => shown++;
        var row = panel.GetVisualDescendants().OfType<Border>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Pinned messages"));
        Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == "2");
        Press(row);
        Assert.Equal(1, shown);
    }

    [AvaloniaFact]
    public async Task A_person_from_the_list_of_people_goes_back_to_it()
    {
        var (controller, panel) = await OpenInfo();
        var bob =
            controller.Store.Value.Details!.Members.First(m => m.Name == "Bob");
        panel.OpenMembers();
        panel.ViewMember(bob);
        Assert.Equal(bob, panel.Viewing);
        panel.LeaveMember();
        Assert.Null(panel.Viewing);
        Assert.True(panel.MembersOpen);
        panel.LeaveMembers();
        // From the info of the chat it goes back to the info.
        panel.ViewMember(bob);
        panel.LeaveMember();
        Assert.False(panel.MembersOpen);
    }

    [AvaloniaFact]
    public async Task A_direct_chat_shows_the_groups_in_common_with_the_person()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!d");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .Single();
        // The row is on the info of the direct chat, not only on a person.
        var labels = panel.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.Contains("Groups in common", labels);
        // Nothing is searched until its page is opened.
        Assert.Null(controller.Store.Value.CommonRooms);
        var row = panel.GetVisualDescendants().OfType<Border>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Groups in common"));
        Press(row);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(controller.Store.Value.CommonRooms);
        Assert.Contains("1 shared", panel.GetVisualDescendants()
            .OfType<TextBlock>().Select(t => t.Text));
        panel.LeaveCommon();
        Assert.Null(controller.Store.Value.CommonRooms);
    }

    [AvaloniaFact]
    public async Task The_groups_page_updates_as_each_group_is_answered()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        engine.Step = new TaskCompletionSource();
        controller.SelectRoom("!d");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .Single();
        var row = panel.GetVisualDescendants().OfType<Border>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Groups in common"));
        Press(row);
        Dispatcher.UIThread.RunJobs();
        // Nothing answered yet: the page says so.
        var texts = panel.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.Contains("Checked 0 of 1 groups", texts);
        // The first answer is shown without leaving and coming back.
        engine.Step.SetResult();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        texts = panel.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.Contains("1 shared", texts);
        panel.LeaveCommon();
    }

    [AvaloniaFact]
    public async Task Reopening_the_info_shows_the_info_not_the_groups_page()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!d");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .Single();
        var row = panel.GetVisualDescendants().OfType<Border>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Groups in common"));
        Press(row);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("1 shared", panel.GetVisualDescendants()
            .OfType<TextBlock>().Select(t => t.Text));
        // Closed, then opened again: the info, not the page it was left on.
        controller.OpenRoomInfo(false);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(controller.Store.Value.CommonRooms);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var texts = panel.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.DoesNotContain("1 shared", texts);
        Assert.Contains("Groups in common", texts);
    }

    [AvaloniaFact]
    public async Task
        Closed_from_outside_then_reopened_is_the_info_not_the_groups()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!d");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .Single();
        var row = panel.GetVisualDescendants().OfType<Border>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Groups in common"));
        Press(row);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("1 shared", panel.GetVisualDescendants()
            .OfType<TextBlock>().Select(t => t.Text));
        // Closed the way a person closes it: the dialog is over the window,
        // and its close is the same as the backdrop's.
        controller.OpenRoomInfo(false);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var texts = panel.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.DoesNotContain("1 shared", texts);
        Assert.Contains("Groups in common", texts);
    }

    [AvaloniaFact]
    public async Task A_person_with_no_groups_in_common_says_so()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        engine.SharesGroups = false;
        controller.SelectRoom("!d");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .Single();
        var row = panel.GetVisualDescendants().OfType<Border>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Groups in common"));
        Press(row);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("No groups in common", panel.GetVisualDescendants()
            .OfType<TextBlock>().Select(t => t.Text));
        panel.LeaveCommon();
    }

    [AvaloniaFact]
    public async Task
        Groups_in_common_are_searched_on_the_page_and_stopped_on_leave()
    {
        var (controller, panel) = await OpenInfo();
        var bob =
            controller.Store.Value.Details!.Members.First(m => m.Name == "Bob");
        panel.ViewMember(bob);
        // Nothing is searched until the page is opened.
        Assert.Null(controller.Store.Value.CommonRooms);
        panel.OpenCommon(bob.UserId);
        Assert.Equal(bob.UserId, controller.Store.Value.CommonRooms!.UserId);
        Assert.True(controller.Store.Value.CommonRooms.Done);
        var texts = panel.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        // Shown in English (the tests' language): the result and the group.
        Assert.Contains("1 shared", texts);
        Assert.Contains("Demo team", texts);
        panel.LeaveCommon();
        Assert.Null(controller.Store.Value.CommonRooms);
    }

    [AvaloniaFact]
    public async Task The_people_come_in_order_of_their_power()
    {
        var people = new[] {
            new RoomMemberInfo("@z:s", "Zed", null, MemberRole.Member),
            new RoomMemberInfo("@a:s", "Ann", null, MemberRole.Member),
            new RoomMemberInfo("@m:s", "Mia", null, MemberRole.Moderator) {
                Power = 50
            },
            new RoomMemberInfo("@o:s", "Omar", null, MemberRole.Admin),
            new RoomMemberInfo("@d:s", "Dee", null, MemberRole.Admin) {
                Power = 100
            },
        };
        // The creator (no level) first, then the admin, the moderator, and
        // the others by name.
        Assert.Equal(["Omar", "Dee", "Mia", "Ann", "Zed"],
            MemberOrder.Sort(people).Select(m => m.Name));
        Assert.Equal(["Omar", "Dee"],
            MemberOrder.Top(people, 2).Select(m => m.Name));
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task The_banned_have_a_page_of_their_own()
    {
        var (controller, panel) = await OpenInfo();
        Assert.DoesNotContain(panel.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == "Banned · 1");
        controller.Store.Update(s => s with {
            Details = s.Details! with {
                Banned = [new BannedMemberInfo("@eve:s", "Eve", "spam")]
            }
        });
        Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == "Banned · 1");
        Assert.DoesNotContain(panel.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == "Eve");
        panel.OpenBanned();
        Assert.True(panel.BannedOpen);
        var texts = panel.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.Contains("Eve", texts);
        Assert.Contains("@eve:s · spam", texts);
        panel.LeaveBanned();
        Assert.False(panel.BannedOpen);
    }

    [AvaloniaFact]
    public async Task What_the_person_may_not_do_has_no_row()
    {
        var (controller, panel) = await OpenInfo();
        controller.Store.Update(s => s with {
            Details = s.Details! with {
                Can = new RoomPermissions(false, false, false, false, false,
                    false, false)
            }
        });
        Assert.Null(panel.PhotoRow);
        Assert.Null(panel.InviteRow);
        // The name and the description can still be seen, not changed.
        Assert.NotNull(panel.NameRow);
        Assert.NotNull(panel.TopicRow);
        Assert.Equal(40, panel.TopicRow!.Height);
        Assert.NotNull(panel.LeaveRow);
    }

    [AvaloniaFact]
    public async Task The_info_panel_renames_changes_the_topic_and_leaves()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .First();
        // The fixture lets me do everything, so every row is there.
        Assert.NotNull(panel.PhotoRow);
        Assert.NotNull(panel.NameRow);
        Assert.NotNull(panel.TopicRow);
        Assert.NotNull(panel.InviteRow);
        Assert.NotNull(panel.LeaveRow);
        var room = controller.Store.Value.Rooms.First(r => r.Id == "!g");
        panel.AskName(room);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Demo team", panel.EditPrompt.Fields[0].Text);
        panel.EditPrompt.Fields[0].Text = " Demo crew ";
        panel.EditPrompt.Confirm();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        panel.AskTopic(room, "We plan the demo here.");
        panel.EditPrompt.Fields[0].Text = "New topic";
        panel.EditPrompt.Confirm();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Save(window, "info-manage");
        panel.AskLeave(room);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.LeaveDialog.IsOpen);
        var yes = panel.LeaveDialog.Card.GetVisualDescendants()
            .OfType<PrimaryButton>().Single();
        yes.RaiseClick();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(
            ["name !g Demo crew", "topic !g New topic", "leave !g"],
            engine.Actions.Where(a => a.StartsWith("name") ||
                                      a.StartsWith("topic")
                                      || a.StartsWith("leave")));
        Assert.Null(controller.Store.Value.SelectedRoomId);
    }

    [AvaloniaFact]
    public async Task A_member_has_a_page_to_write_to_or_block()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .First();
        var bob =
            controller.Store.Value.Details!.Members.First(m => m.Name == "Bob");
        panel.ViewMember(bob);
        Assert.Equal(bob, panel.Viewing);
        // Copy link, copy address, groups in common, write, block.
        Assert.Equal(6, panel.Content.Children.Count - 1);
        Save(window, "member-page");
        panel.AskBlockForTest(bob);
        panel.LeaveMember();
        Assert.Null(panel.Viewing);
    }

    [AvaloniaFact]
    public async Task
        Members_get_a_role_are_removed_or_banned_from_the_info_panel()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .First();
        var room = controller.Store.Value.Rooms.First(r => r.Id == "!g");
        var bob =
            controller.Store.Value.Details!.Members.First(m => m.Name == "Bob");
        var anchor = panel.Content.Children.OfType<Border>()
            .First(b => b.Cursor != null);
        panel.OpenMemberMenu(anchor, room, bob);
        Assert.True(panel.MemberMenu.IsOpen);
        Assert.Equal(6, panel.MemberMenu.Rows.Count);
        Save(window, "member-menu");
        panel.MemberMenu.Close();
        panel.AskRole(room, bob, MemberRole.Moderator);
        panel.MemberPrompt.Confirm();
        await Task.Delay(50);
        panel.AskRemove(room, bob);
        panel.MemberPrompt.Confirm();
        await Task.Delay(50);
        panel.AskBan(room, bob);
        panel.MemberPrompt.Fields[0].Text = "spam";
        panel.MemberPrompt.Confirm();
        await Task.Delay(50);
        Assert.Equal(
            [
                "role !g @bob:s Moderator", "remove !g @bob:s",
                "ban !g @bob:s spam"
            ],
            engine.Actions.Where(a => a.StartsWith("role") ||
                                      a.StartsWith("remove")
                                      || a.StartsWith("ban")));
    }

    // The card of the dialog and the host that has it with the backdrop.
    private static (Border Card, Grid Host) InfoDialog(RoomInfoPanel panel)
    {
        var card = Assert.IsType<Border>(panel.Parent);
        return (card, Assert.IsType<Grid>(card.Parent));
    }

    [AvaloniaFact]
    public async Task The_info_is_a_dialog_over_the_window_as_the_profile_is()
    {
        var (_, panel) = await OpenInfo();
        var (card, _) = InfoDialog(panel);
        Assert.Equal(new Avalonia.CornerRadius(16), card.CornerRadius);
        Assert.Equal(440, card.Width);
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Center,
            card.HorizontalAlignment);
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Center,
            card.VerticalAlignment);

        IEnumerable<string> Glyphs() => panel.GetVisualDescendants()
            .OfType<Icon>().Select(i => i.Glyph);

        // The first page has the cross, the others a back arrow.
        Assert.Contains("close", Glyphs());
        Assert.DoesNotContain("back", Glyphs());
        panel.OpenGallery();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("back", Glyphs());
        Assert.DoesNotContain("close", Glyphs());
        panel.LeaveGallery();
        Assert.Contains("close", Glyphs());
    }

    [AvaloniaFact]
    public async Task The_info_dialog_is_narrower_in_a_narrow_window()
    {
        var (window, controller, _, screen) = await Open("dark", 420);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
            .Single();
        Assert.True(panel.IsEffectivelyVisible);
        Assert.Equal(388, InfoDialog(panel).Card.Width);
        Save(window, "info-narrow");
    }

    [AvaloniaFact]
    public async Task A_press_outside_or_Escape_closes_the_info()
    {
        var (controller, panel) = await OpenInfo();
        var (card, host) = InfoDialog(panel);
        // The backdrop is the other child of the host.
        var backdrop = host.Children.Single(c => !ReferenceEquals(c, card));
        Press(backdrop);
        Assert.False(controller.Store.Value.RoomInfoOpen);

        await Task.Delay(400);
        controller.OpenRoomInfo(true);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        host.RaiseEvent(new KeyEventArgs {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Escape,
        });
        Assert.False(controller.Store.Value.RoomInfoOpen);
    }

    [AvaloniaFact]
    public async Task
        A_picture_from_disk_is_sent_with_its_size_and_a_file_without()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        var dir = Path.Combine(Path.GetTempPath(),
            "ohm-att-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var png = Path.Combine(dir, "pic.png");
        using (var target =
               new Avalonia.Media.Imaging.RenderTargetBitmap(
                   new Avalonia.PixelSize(40, 20)))
        using (var stream = File.Create(png))
            target.Save(stream);
        var doc = Path.Combine(dir, "notes.pdf");
        File.WriteAllText(doc, "x");
        await controller.SendAttachment(png);
        await controller.SendAttachment(doc);
        Assert.Equal(["pic.png image/png 40x20", "notes.pdf application/pdf x"],
            engine.Opened[0].Attached);
        var pane = FindPane(screen);
        pane.OpenAttach();
        // A photo and a file; recording is not offered here.
        Assert.Equal(2, pane.AttachMenu.Rows.Count);
        var labels = pane.AttachMenu.Rows
            .SelectMany(r => r.GetVisualDescendants().OfType<TextBlock>())
            .Select(t => t.Text).ToList();
        Assert.DoesNotContain("Record a voice message", labels);
        Assert.DoesNotContain("Record a video", labels);
        Save(window, "attach");
    }

    [AvaloniaFact]
    public async Task
        The_emoji_button_opens_a_picker_that_fills_the_draft_and_remembers()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        pane.EmojiButton.RaiseClick();
        Dispatcher.UIThread.RunJobs();
        Assert.True(pane.Emoji.IsOpen);
        // Nothing used yet: no recent tab, and the first group is open.
        Assert.DoesNotContain("recent", pane.Emoji.TabIds);
        Assert.Equal(EmojiData.Groups[0].Emojis.Length, pane.Emoji.Tiles.Count);
        Save(window, "emoji");
        pane.Emoji.Search.Text = "🎉";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["🎉"], pane.Emoji.Shown);
        pane.Input.Text = "hi ";
        pane.Input.CaretIndex = 3;
        pane.InsertEmoji("🎉");
        Assert.Equal("hi 🎉", pane.Input.Text);
        Assert.Equal(["🎉"], controller.Store.Value.Prefs.RecentEmoji);
        pane.InsertEmoji("😀");
        pane.InsertEmoji("🎉");
        Assert.Equal(["🎉", "😀"], controller.Store.Value.Prefs.RecentEmoji);
        // Opened again, the recent ones come first.
        pane.Emoji.Close();
        pane.EmojiButton.RaiseClick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("recent", pane.Emoji.TabIds[0]);
        Assert.Equal(["🎉", "😀"], pane.Emoji.Shown);
        Save(window, "emoji-recent");
    }

    private static string Png(string name, int w, int h)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ohmatrix-sticker-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        using var target =
            new Avalonia.Media.Imaging.RenderTargetBitmap(
                new Avalonia.PixelSize(w, h));
        using var stream = File.Create(path);
        target.Save(stream);
        return path;
    }

    private static void Reset()
    {
        Stickers.Pack = [
            new("cat", "mxc://s/cat", "image/png", 64, 64, 900),
            new("dog", "mxc://s/dog", "image/png", 64, 64, 900),
            new("owl", "mxc://s/owl", "image/png", 64, 64, 900),
        ];
        Stickers.Groups = [];
        Stickers.Calls.Clear();
    }

    private static async Task Settle()
    {
        await Task.Delay(80);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task The_sticker_pane_shows_the_pack_and_a_press_sends_one()
    {
        Reset();
        var (window, controller, _, screen) = await Open("light", 1000, true);
        controller.SelectRoom("!g");
        await Settle();
        var pane = FindPane(screen);
        pane.EmojiButton.RaiseClick();
        await Settle();
        Assert.True(pane.Emoji.IsOpen);
        var stickers = pane.Stickers!;
        // The add tile and the three stickers; the default group is the only tab, with the new-group tab after it.
        Assert.Equal(4, stickers.Tiles.Count);
        Assert.Equal(2, stickers.Tabs!.Children.Count);
        Save(window, "stickers");
        // A press on a sticker sends it and shuts the picker.
        ((Avalonia.Controls.Border)stickers.Tiles[2]).RaiseEvent(
            new Avalonia.Input.PointerPressedEventArgs(
                stickers.Tiles[2],
                new Avalonia.Input.Pointer(0, Avalonia.Input.PointerType.Mouse,
                    true),
                (Avalonia.Visual)stickers.Tiles[2], default, 0,
                new Avalonia.Input.PointerPointProperties(
                    Avalonia.Input.RawInputModifiers.LeftMouseButton,
                    Avalonia.Input.PointerUpdateKind.LeftButtonPressed),
                Avalonia.Input.KeyModifiers.None) {
                RoutedEvent = Avalonia.Input.InputElement.PointerPressedEvent
            });
        await Settle();
        Assert.Equal(["send !g dog"], Stickers.Calls);
        Assert.False(pane.Emoji.IsOpen);
    }

    [AvaloniaFact]
    public async Task The_sticker_tiles_are_made_again_only_for_the_stickers()
    {
        Reset();
        var (_, controller, _, screen) = await Open("light", 1000, true);
        controller.SelectRoom("!g");
        await Settle();
        var pane = FindPane(screen);
        pane.EmojiButton.RaiseClick();
        await Settle();
        var stickers = pane.Stickers!;
        var tile = stickers.Tiles[2];

        // Typing, a notice: the store changes, the stickers do not.
        controller.Store.Update(s => s with {
            Typing = ["Alice"]
        });
        controller.Store.Update(s => s with {
            Timeline = [.. s.Timeline]
        });
        Assert.Same(tile, stickers.Tiles[2]);

        // A sticker less is a new set of tiles.
        controller.Store.Update(s => s with {
            Stickers = [.. s.Stickers.Skip(1)]
        });
        Assert.Equal(3, stickers.Tiles.Count);
    }

    [AvaloniaFact]
    public async Task Stickers_are_added_chosen_and_removed()
    {
        Reset();
        var (window, controller, _, screen) = await Open("dark", 1000, true);
        controller.SelectRoom("!g");
        await Settle();
        var pane = FindPane(screen);
        pane.EmojiButton.RaiseClick();
        await Settle();
        var stickers = pane.Stickers!;
        // The built-in set takes nothing; the loose stickers are in the group
        // that follows it.
        stickers.Show("default");
        await Settle();
        await stickers.Add([Png("fox.png", 40, 30), Png("fox2.txt", 10, 10)]);
        await Settle();
        // The picture was added; the other is not a picture the pack takes.
        Assert.Equal(["add fox", "groups 1"], Stickers.Calls);
        Assert.Equal(4, controller.Store.Value.Stickers.Count);
        Assert.Contains("fox",
            controller.Store.Value.StickerGroups.SelectMany(g => g.Stickers));
        Assert.Equal(NoticeKind.Error, controller.Store.Value.Notice!.Kind);
        Save(window, "stickers-added");
        // Choosing and deleting.
        stickers.SetMode(StickerPane.PaneMode.Choose);
        stickers.Choose("cat");
        stickers.Choose("owl");
        stickers.Choose("owl");
        Assert.Equal(["cat"], stickers.Chosen);
        Save(window, "stickers-choose");
        await stickers.RemoveChosen();
        await Settle();
        Assert.Equal(["dog", "fox", "owl"],
            controller.Store.Value.Stickers.Select(s => s.Shortcode).Order());
        Assert.Equal(StickerPane.PaneMode.Browse, stickers.Mode);
    }

    [AvaloniaFact]
    public async Task Groups_are_made_named_reordered_and_deleted()
    {
        Reset();
        var (window, controller, _, screen) = await Open("light", 1000, true);
        controller.SelectRoom("!g");
        await Settle();
        var pane = FindPane(screen);
        pane.EmojiButton.RaiseClick();
        await Settle();
        var stickers = pane.Stickers!;
        Assert.Empty(stickers.SettingsLabels);
        stickers.Show("default");
        await Settle();
        Assert.Equal([
                "Select to delete", "Reorder", "Set group name",
                "Set group cover", "Delete group"
            ],
            stickers.SettingsLabels);
        await controller.SetStickerGroups([new("g1", "Pets", null, ["owl"])]);
        await Settle();
        stickers.Show("g1");
        await Settle();
        Assert.Equal("g1", stickers.CurrentId);
        Assert.Equal("g1", controller.Store.Value.Prefs.StickerGroup);
        Assert.Equal(
            [
                "Select to delete", "Set group name", "Set group cover",
                "Delete group"
            ],
            stickers.SettingsLabels);
        Assert.Equal(2, stickers.Tiles.Count);
        Save(window, "stickers-group");
        await stickers.Move(0, 0);
        // Reordering in the default group.
        stickers.Show("default");
        await stickers.Move(0, 1);
        await Settle();
        var order = StickerPack.WithDefault(
                controller.Store.Value.StickerGroups,
                controller.Store.Value.Stickers)
            .First(g => g.Id == "default").Stickers;
        Assert.Equal(["dog", "cat"], order);
        // Deleting the group takes its stickers with it.
        stickers.Show("g1");
        await stickers.DeleteGroup();
        await Settle();
        Assert.DoesNotContain(controller.Store.Value.Stickers,
            s => s.Shortcode == "owl");
        Assert.DoesNotContain(controller.Store.Value.StickerGroups,
            g => g.Id == "g1");
        Assert.Equal("builtin", stickers.CurrentId);
    }

    [AvaloniaFact]
    public async Task Messages_are_chosen_and_forwarded_in_two_steps()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Settle();
        var pane = FindPane(screen);
        var items = controller.Store.Value.Timeline;
        var first = items.First(i =>
            i.Kind == TimelineKind.Message && i.Image == null &&
            i.File == null);
        pane.StartSelect(first);
        Assert.True(pane.Selecting);
        Assert.Equal(["" + first.Id], pane.Chosen);
        Save(window, "selecting");
        var second = items.Last(i =>
            i.Kind == TimelineKind.Message && i.Image == null &&
            i.File == null);
        pane.ToggleChosen(second.Id);
        Assert.Equal(2, pane.Chosen.Count);
        // Forward: the first step ticks chats, the second asks again.
        var forwarding = pane.Forwarding;
        forwarding.Show(window, [first, second]);
        Assert.True(forwarding.IsOpen);
        Assert.Equal(2, forwarding.Rows.Count);
        forwarding.Toggle("!d");
        forwarding.Toggle("!g");
        forwarding.Toggle("!g");
        Assert.Equal(["!d"], forwarding.Picked);
        forwarding.Confirm();
        Assert.True(forwarding.Confirming);
        Assert.Single(forwarding.Rows);
        Save(window, "forward-confirm");
        await forwarding.Send();
        await Settle();
        Assert.Equal(2, engine.Forwarded.Count);
        Assert.StartsWith("!d m.text", engine.Forwarded[0]);
        Assert.False(forwarding.IsOpen);
        pane.CancelSelect();
        Assert.False(pane.Selecting);
        Assert.Empty(pane.Chosen);
    }

    [AvaloniaFact]
    public async Task A_message_that_failed_can_be_sent_again_or_dropped()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Settle();
        var pane = FindPane(screen);
        var failed = controller.Store.Value.Timeline.First(i => i.Failed);
        pane.OpenActions(pane.Messages, failed);
        Assert.Empty(pane.Actions.Emojis);
        Assert.Equal(2, pane.Actions.Rows.Count);
        Save(window, "failed-menu");
        var send = (Border)pane.Actions.Rows[0];
        send.RaiseEvent(Release(send));
        pane.OpenActions(pane.Messages, failed);
        var drop = (Border)pane.Actions.Rows[1];
        drop.RaiseEvent(Release(drop));
        await Settle();
        Assert.Equal([$"resend {failed.Id}", $"discard {failed.Id}"],
            engine.Opened[0].Retried);
    }

    [Xunit.Theory]
    [Xunit.InlineData(0L, "")]
    [Xunit.InlineData(512L, "512 B")]
    [Xunit.InlineData(1_450_000L, "1.4 MB")]
    [Xunit.InlineData(52_000L, "51 KB")]
    public void Sizes_are_read_by_people(long n, string expected)
    {
        Assert.Equal(expected, Format.Bytes(n));
    }

    [AvaloniaFact]
    public async Task
        Pressing_a_picture_opens_the_viewer_that_zooms_and_closes()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        Assert.True(pane.ScrollToMessage("img"));
        LayoutTimeline(window);
        var picture = pane.Messages.GetVisualDescendants().OfType<Image>()
            .First();
        for (var i = 0; i < 20 && picture.Source == null; i++) {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
        }

        picture.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(
            picture,
            new Avalonia.Input.Pointer(0, Avalonia.Input.PointerType.Mouse,
                true), picture,
            new Avalonia.Point(10, 10), 0,
            new Avalonia.Input.PointerPointProperties(
                Avalonia.Input.RawInputModifiers.LeftMouseButton,
                Avalonia.Input.PointerUpdateKind.LeftButtonPressed),
            Avalonia.Input.KeyModifiers.None) {
            RoutedEvent = Avalonia.Input.InputElement.PointerPressedEvent,
        });
        Assert.True(pane.Viewer.IsOpen);
        window.UpdateLayout();
        Save(window, "viewer");
        var centre = new Avalonia.Point(window.ClientSize.Width / 2,
            window.ClientSize.Height / 2);
        pane.Viewer.ZoomBy(2, centre);
        pane.Viewer.ZoomBy(2, centre);
        Assert.Equal(4, pane.Viewer.Zoom, 3);
        Save(window, "viewer-zoomed");
        pane.Viewer.ZoomBy(100, centre);
        Assert.Equal(ImageViewer.MaxZoom, pane.Viewer.Zoom);
        pane.Viewer.ZoomBy(0.001, centre);
        Assert.Equal(1, pane.Viewer.Zoom);
        window.KeyPress(Avalonia.Input.Key.Escape,
            Avalonia.Input.RawInputModifiers.None,
            Avalonia.Input.PhysicalKey.Escape, null);
        Assert.False(pane.Viewer.IsOpen);
    }

    [AvaloniaFact]
    public async Task The_search_bar_is_low_and_its_text_is_a_message_body()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        pane.ToggleSearch();
        Assert.Equal(40, pane.SearchBar.Height);
        // Smaller than a message bubble's 16; no fixed line height, so a
        // letter such as g is not cut.
        Assert.Equal(15, pane.SearchInput.FontSize);
        Assert.True(double.IsNaN(pane.SearchInput.LineHeight));
        // Hovering the input paints no background of its own.
        Assert.Equal(Brushes.Transparent,
            pane.SearchInput.Resources["TextControlBackgroundPointerOver"]);
    }

    [AvaloniaFact]
    public async Task Search_finds_loaded_messages_and_steps_through_them()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        pane.ToggleSearch();
        Assert.True(pane.Searching);
        pane.SearchInput.Text = "d";
        Assert.Empty(pane.Matches);
        pane.SearchInput.Text = "Ye";
        Assert.Equal(["3"], pane.Matches);
        pane.SearchInput.Text = "ing";
        // "Morning" and "Look at this" has none; "bring" is in the long message.
        Assert.Equal(["2", "4"], pane.Matches);
        Assert.Equal(1, pane.CurrentMatch);
        Save(window, "search");
        pane.SearchInput.Text = "zzzz";
        Assert.Empty(pane.Matches);
        Save(window, "search-none");
        pane.ToggleSearch();
        Assert.False(pane.Searching);
        Assert.Empty(pane.Matches);
    }

    [AvaloniaFact]
    public async Task The_rings_of_a_search_are_shared_and_follow_the_colours()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        pane.ToggleSearch();
        // Two lines have "ing": the newest has the strong ring, the other
        // the soft one.
        pane.SearchInput.Text = "ing";
        Assert.Equal(2, pane.Matches.Count);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var light = Themes.Get("light")!.Colors;

        List<SolidColorBrush> Rings(ColorTokens c) => pane.Messages
            .GetVisualDescendants().OfType<Border>()
            .Select(b => b.BorderBrush).OfType<SolidColorBrush>()
            .Where(b => b.Color == c.Accent || b.Color == c.MentionHighlight)
            .ToList();

        var rings = Rings(light);
        Assert.Contains(rings, r => r.Color == light.Accent);
        Assert.Contains(rings, r => r.Color == light.MentionHighlight);

        // Typing another key does not make the brushes again.
        pane.SearchInput.Text = "in";
        pane.SearchInput.Text = "ing";
        Dispatcher.UIThread.RunJobs();
        var again = Rings(light);
        Assert.Equal(rings.Count, again.Count);
        Assert.All(again, r => Assert.Contains(rings,
            b => ReferenceEquals(b, r)));

        // Another theme: the rings are of its colours.
        var dark = Themes.Get("dark")!.Colors;
        ThemeScope.SetColors(window, dark);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Contains(Rings(dark), r => r.Color == dark.Accent);
        Assert.Contains(Rings(dark), r => r.Color == dark.MentionHighlight);
    }

    [AvaloniaFact]
    public async Task The_pinned_bar_shows_the_newest_pin_and_goes_round()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        Assert.True(pane.PinnedBar.IsVisible);

        string Text()
        {
            return string.Join("|",
                pane.PinnedBar.GetVisualDescendants().OfType<TextBlock>()
                    .Select(t => t.Text));
        }

        Assert.Contains("Pinned messages · 1/2", Text());
        Assert.Contains("Yes!", Text());
        // The pinned messages carry a pin in their bubbles.
        Assert.NotEmpty(pane.Messages.GetVisualDescendants().OfType<Bubble>()
            .Where(b => b.PinMark != null));
        Save(window, "pinned");
        pane.JumpToPinned();
        Assert.Contains("Pinned messages · 2/2", Text());
        Assert.Contains("Are we still on for the demo", Text());
        pane.JumpToPinned();
        Assert.Contains("Pinned messages · 1/2", Text());
        var target = controller.Store.Value.Timeline.First(i => i.Id == "4");
        Assert.Null(target.EventId);
        await controller.SetMessagePinned("3", false);
        Assert.Equal(["3 False"], engine.Opened[0].Pins);
    }

    [AvaloniaFact]
    public async Task A_message_somebody_read_shows_two_checks()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.True(FindPane(screen).ScrollToMessage("3"));
        LayoutTimeline(window);
        var glyphs = screen.GetVisualDescendants().OfType<Icon>()
            .Select(i => i.Glyph).ToList();
        Assert.Single(glyphs, "checks");
        Assert.Contains("check", glyphs);
        Save(window, "read");
    }

    [AvaloniaFact]
    public async Task A_picture_file_becomes_my_photo_and_the_photo_of_a_group()
    {
        var (_, controller, engine, screen) = await Open("light", 1000);
        var path = Path.Combine(Path.GetTempPath(),
            "ohm-photo-" + Guid.NewGuid().ToString("N") + ".png");
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
        try {
            controller.OpenSidebarPage(SidebarPage.Profile);
            Dispatcher.UIThread.RunJobs();
            var page = screen.GetVisualDescendants().OfType<ProfilePage>()
                .Single();
            await page.ChangePhoto(path);
            controller.SelectRoom("!g");
            await Task.Delay(50);
            controller.OpenRoomInfo(true);
            await Task.Delay(100);
            Dispatcher.UIThread.RunJobs();
            var panel = screen.GetVisualDescendants().OfType<RoomInfoPanel>()
                .First();
            Assert.NotNull(panel.PhotoRow);
            await panel.ChangePhoto(
                controller.Store.Value.Rooms.First(r => r.Id == "!g"), path);
            Assert.Contains("avatar !g image/png 4", engine.Actions);
        } finally {
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task
        Audio_and_video_messages_show_their_length_and_files_are_fetched()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.True(FindPane(screen).ScrollToMessage("voice"));
        LayoutTimeline(window);
        var texts = screen.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        // An audio message plays in its own card: the name, a bar and its length.
        Assert.Contains("1:15", texts);
        Assert.Single(screen.GetVisualDescendants().OfType<AudioCard>());
        Assert.Contains(texts, t => t != null && t.EndsWith("· 1:02:05"));
        var icons = screen.GetVisualDescendants().OfType<Icon>()
            .Select(i => i.Glyph).ToList();
        Assert.Contains("play", icons);
        // A video that is a file shows the tile of its kind.
        Assert.NotEmpty(screen.GetVisualDescendants().OfType<FileTile>());
        Save(window, "audio-video");
        var path = await controller.DownloadFile(
            new FileAttachment("a.pdf", 1, "mxc://s/a", "application/pdf"));
        Assert.Equal("/tmp/a.pdf", path);
        Assert.Null(
            await controller.DownloadFile(new FileAttachment("b.pdf", 1)));
    }

    [AvaloniaFact]
    public async Task
        The_settings_toggle_puts_my_messages_in_the_accent_colour_or_not()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Settings);
        Dispatcher.UIThread.RunJobs();
        var toggle = screen.SettingsScreen.AccentToggle;
        Assert.True(toggle.IsOn);
        toggle.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(
            toggle,
            new Avalonia.Input.Pointer(0, Avalonia.Input.PointerType.Mouse,
                true), toggle,
            new Avalonia.Point(5, 5), 0,
            new Avalonia.Input.PointerPointProperties(
                Avalonia.Input.RawInputModifiers.LeftMouseButton,
                Avalonia.Input.PointerUpdateKind.LeftButtonPressed),
            Avalonia.Input.KeyModifiers.None));
        Dispatcher.UIThread.RunJobs();
        Assert.False(controller.Store.Value.Prefs.OwnBubbleAccent);
        Assert.False(screen.SettingsScreen.AccentToggle.IsOn);
    }

    private sealed class Notes : INotifier {
        public readonly List<Notification> Sent = [];

        public void Notify(Notification notification) => Sent.Add(notification);
    }

    [AvaloniaFact]
    public async Task
        New_unread_messages_are_announced_except_at_start_up_when_muted_or_off()
    {
        var engine = new Engine();
        var notes = new Notes();
        var controller = new AppController(engine, new NoSessions(), null, null,
            engine, engine,
            new Media(), new Profiles(), Sessions, null, Keys, notes);
        controller.SetPreferences(p => p with {
            Locale = "en",
            Notifications = true
        });
        await controller.Login("matrix.org", "me", "pw");

        RoomSummary Room(string id, int unread, string text,
            bool muted = false) => new() {
            Id = id,
            Name = "Room " + id,
            UnreadCount = unread,
            LastMessage = text,
            LastSender = "Ann",
            LastActivityTs = Now,
            Muted = muted,
        };

        engine.Push(Room("!a", 1, "first"), Room("!b", 0, "x"),
            Room("!m", 0, "x", true));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(notes.Sent);
        engine.Push(Room("!a", 2, "hello   there"), Room("!b", 0, "x"),
            Room("!m", 3, "loud", true),
            Room("!new", 4, "unknown before"));
        Dispatcher.UIThread.RunJobs();
        var one = Assert.Single(notes.Sent);
        Assert.Equal(("!a", "Room !a", "Ann: hello there"),
            (one.RoomId, one.Title, one.Body));
        controller.SetPreferences(p => p with {
            NotificationPreview = false
        });
        engine.Push(Room("!a", 3, "secret"), Room("!b", 0, "x"),
            Room("!m", 3, "loud", true),
            Room("!new", 4, "unknown before"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("New message", notes.Sent[1].Body);
        controller.SetPreferences(p => p with {
            Notifications = false
        });
        engine.Push(Room("!a", 4, "more"), Room("!b", 0, "x"),
            Room("!m", 3, "loud", true),
            Room("!new", 4, "unknown before"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, notes.Sent.Count);
    }

    [AvaloniaFact]
    public async Task A_space_lists_its_rooms_and_joins_one_that_is_not_joined()
    {
        var (window, controller, engine, screen) = await Open("light", 1000);
        controller.OpenSpace("!g");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(SidebarPage.Space, controller.Store.Value.SidebarPage);
        var page = screen.SpaceScreen;
        Assert.Equal(["Alice", "Not joined room", "Sub space"],
            page.Children_.Select(c => c.Name));
        var texts = screen.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.Contains("Not joined yet", texts);
        Assert.Contains("Demo team", texts);
        Save(window, "space");
        page.AskJoin(page.Children_[1]);
        Assert.True(page.Card.Dialog.IsOpen);
        page.Card.JoinButton!.RaiseClick();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("!joined", controller.Store.Value.SelectedRoomId);
        Assert.Equal(SidebarPage.Chats, controller.Store.Value.SidebarPage);
    }

    [AvaloniaFact]
    public async Task
        The_encryption_page_unlocks_the_history_with_the_recovery_key()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        Keys.Current = SecurityState.NeedsRecovery;
        await controller.RefreshSecurity();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(SecurityState.NeedsRecovery,
            controller.Store.Value.Security);
        controller.OpenSidebarPage(SidebarPage.Profile);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Verify device",
            screen.GetVisualDescendants().OfType<TextBlock>()
                .Select(t => t.Text));
        controller.OpenSidebarPage(SidebarPage.Encryption);
        Dispatcher.UIThread.RunJobs();
        var page = screen.EncryptionScreen;
        Assert.NotNull(page.RecoveryRow);
        Save(window, "encryption");
        page.AskRecoveryKey();
        page.RecoveryPrompt.Fields[0].Text = "wrong";
        page.RecoveryPrompt.Confirm();
        await Task.Delay(50);
        Assert.Equal("Wrong recovery key", page.RecoveryPrompt.ErrorText);
        page.RecoveryPrompt.Fields[0].Text = "EsTc good key";
        page.RecoveryPrompt.Confirm();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(SecurityState.Ready, controller.Store.Value.Security);
        Assert.Null(page.RecoveryRow);
        Keys.Current = SecurityState.NeedsRecovery;
    }

    [AvaloniaFact]
    public async Task
        The_encryption_page_sets_the_keys_up_and_shows_the_recovery_key_once()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        Keys.Current = SecurityState.NeedsSetup;
        await controller.RefreshSecurity();
        controller.OpenSidebarPage(SidebarPage.Encryption);
        Dispatcher.UIThread.RunJobs();
        var page = screen.EncryptionScreen;
        Assert.NotNull(page.SetupRow);
        page.AskSetup();
        page.SetupPrompt.Fields[0].Text = "wrong";
        page.SetupPrompt.Confirm();
        await Task.Delay(50);
        Assert.Equal("Wrong password", page.SetupPrompt.ErrorText);
        page.SetupPrompt.Fields[0].Text = "pw";
        page.SetupPrompt.Confirm();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("EsTc new key", page.ShownKey);
        Assert.True(page.KeyDialog.IsOpen);
        Assert.Equal(SecurityState.Ready, controller.Store.Value.Security);
        Save(window, "recovery-key");
        Keys.Current = SecurityState.NeedsRecovery;
    }

    [AvaloniaFact]
    public async Task
        A_call_is_placed_from_a_direct_chat_rings_connects_and_ends()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        CallLine.Sent.Clear();
        CallSound.Log.Clear();
        controller.SelectRoom("!g");
        await Task.Delay(50);
        // Only a one-to-one chat can be called.
        var group =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                controller.PlaceCall("!g", false));
        Assert.Equal("direct", group.Message);
        await controller.PlaceCall("!d", false);
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.Call.IsVisible);
        Assert.Equal("Alice", screen.Call.PeerName);
        Assert.Equal("Calling…", screen.Call.Status);
        Assert.Equal("ringback", CallSound.Log.Last());
        Assert.Contains("call.hangup", screen.Call.Buttons.Keys);
        var invite = CallLine.Sent.Single(x => x.Type == "m.call.invite");
        Save(window, "call-calling");

        CallLine.Deliver("m.call.answer", "@alice:s",
            new System.Text.Json.Nodes.JsonObject {
                ["call_id"] = (string?)invite.Content["call_id"],
                ["party_id"] = "alice-1",
                ["answer"] = new System.Text.Json.Nodes.JsonObject {
                    ["type"] = "answer",
                    ["sdp"] = "v=0"
                },
            });
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(OhMatrix.Core.Calls.CallPhase.Connected,
            controller.Store.Value.Call!.Phase);
        Assert.Matches(@"^\d\d:\d\d$", screen.Call.Status);
        Assert.Contains("call.mic", screen.Call.Buttons.Keys);
        controller.SetCallMuted(true);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("call.mic", screen.Call.Buttons.Keys);
        Assert.Contains("muted True", CallMedia.Log);
        Save(window, "call-connected");
        screen.Call.OpenDevices();
        Assert.Equal(2, screen.Call.DevicesMenu.Rows.Count);
        Save(window, "call-devices");
        controller.UseCallDevice(false, "m2");
        Assert.Contains("use False m2", CallMedia.Log);
        screen.Call.DevicesMenu.Close();
        screen.Call.Minimize(true);
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.Call.IsMinimized);
        Assert.True(screen.Call.MiniWindow.IsVisible);
        Save(window, "call-minimized");
        screen.Call.Minimize(false);
        Dispatcher.UIThread.RunJobs();
        Assert.False(screen.Call.MiniWindow.IsVisible);

        await controller.HangupCall();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Call ended", screen.Call.Status);
        Assert.Empty(screen.Call.Buttons);
        await Task.Delay(2200);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(controller.Store.Value.Call);
        Assert.False(screen.Call.IsVisible);
    }

    [AvaloniaFact]
    public async Task A_call_that_comes_in_is_accepted_or_declined()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        CallLine.Sent.Clear();
        controller.SetPreferences(p => p with {
            Notifications = true
        });
        CallLine.Deliver("m.call.invite", "@alice:s",
            new System.Text.Json.Nodes.JsonObject {
                ["call_id"] = "in-1",
                ["party_id"] = "alice-1",
                ["lifetime"] = 60000,
                ["offer"] = new System.Text.Json.Nodes.JsonObject {
                    ["type"] = "offer",
                    ["sdp"] = "v=0\nm=audio"
                },
            });
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.Call.IsVisible);
        Assert.Equal("Incoming voice call", screen.Call.Status);
        Assert.Contains("call.accept", screen.Call.Buttons.Keys);
        Assert.Contains("call.decline", screen.Call.Buttons.Keys);
        Save(window, "call-incoming");
        Assert.Equal("ring", CallSound.Log.Last());
        Assert.Contains(CallNotes.Sent, n => n.Body == "Incoming voice call");
        await controller.AnswerCall();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(OhMatrix.Core.Calls.CallPhase.Connected,
            controller.Store.Value.Call!.Phase);
        Assert.Contains(CallLine.Sent, x => x.Type == "m.call.answer");
        Assert.Contains("stop", CallSound.Log);
        await controller.HangupCall();
        Assert.Equal("ended", CallSound.Log.Last());
        await Task.Delay(2200);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(controller.Store.Value.Call);
    }

    [AvaloniaFact]
    public async Task
        The_log_is_reached_from_settings_and_follows_what_is_logged()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Settings);
        Dispatcher.UIThread.RunJobs();
        controller.OpenSidebarPage(SidebarPage.Advanced);
        Dispatcher.UIThread.RunJobs();
        controller.OpenSidebarPage(SidebarPage.Logs);
        logger.ClearLog();
        logger.Info("started");
        logger.Error("it broke");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, screen.LogScreen.LineCount);
        Save(window, "log");
        logger.ClearLog();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, screen.LogScreen.LineCount);
    }

    [AvaloniaFact]
    public async Task
        The_log_page_builds_nothing_off_screen_and_adds_only_new_lines()
    {
        var (_, controller, _, _) = await Open("light", 1000);
        logger.ClearLog();
        var page = new LogPage(controller);
        logger.Info("one");
        logger.Info("two");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, page.LineCount);

        var host = new Window {
            Content = page,
            Width = 400,
            Height = 300
        };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, page.LineCount);
        var first = page.GetVisualDescendants().OfType<SelectableTextBlock>()
            .First();

        logger.Warn("three");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var rows = page.GetVisualDescendants().OfType<SelectableTextBlock>()
            .ToList();
        Assert.Equal(3, rows.Count);
        Assert.Same(first, rows[0]);

        // The file is kept whole: a long run shows every line.
        for (var i = 0; i < 3000; i++)
            logger.Info("line " + i);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3003, page.LineCount);
        Assert.EndsWith("line 2999", page.GetVisualDescendants()
            .OfType<SelectableTextBlock>().Last().Text);
        logger.ClearLog();
        host.Close();
    }

    [AvaloniaFact]
    public async Task Resetting_the_keys_warns_first_then_asks_the_password()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        Keys.Current = SecurityState.Ready;
        await controller.RefreshSecurity();
        controller.OpenSidebarPage(SidebarPage.Encryption);
        Dispatcher.UIThread.RunJobs();
        var page = screen.EncryptionScreen;
        Assert.NotNull(page.ResetRow);
        page.AskReset();
        Assert.True(page.ResetDialog.IsOpen);
        Save(window, "reset-keys");
        page.ResetDialog.Close();
        Keys.Current = SecurityState.NeedsRecovery;
    }

    [AvaloniaFact]
    public async Task
        A_device_is_verified_by_comparing_pictures_with_another_session()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        Keys.Current = SecurityState.NeedsRecovery;
        await controller.RefreshSecurity();
        controller.OpenSidebarPage(SidebarPage.Encryption);
        Dispatcher.UIThread.RunJobs();
        Verify.Calls.Clear();
        Assert.NotNull(screen.EncryptionScreen.VerifyRow);
        await controller.RequestVerification();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["request"], Verify.Calls);
        Assert.True(screen.Verify.Dialog.IsOpen);
        Assert.Contains("verify.close", screen.Verify.Buttons.Keys);

        Verify.Tell(new VerifyFlow(VerifyPhase.Waiting, false));
        Verify.Tell(new VerifyFlow(VerifyPhase.Emojis, false, null,
        [
            new("🐶", "Dog"), new("🔥", "Fire"), new("🎩", "Hat"),
            new("🌹", "Rose"),
            new("🍎", "Apple"), new("🚀", "Rocket"), new("🔑", "Key")
        ]));
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(7, screen.Verify.Symbols.Count);
        Save(window, "verify-pictures");
        screen.Verify.Buttons["verify.match"].RaiseClick();
        await Task.Delay(50);
        Assert.Contains("match", Verify.Calls);

        Verify.Tell(new VerifyFlow(VerifyPhase.Done, false));
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(VerifyPhase.Done,
            controller.Store.Value.Verification!.Phase);
        Keys.Current = SecurityState.Ready;
        await controller.DismissVerification();
        Dispatcher.UIThread.RunJobs();
        Assert.False(screen.Verify.Dialog.IsOpen);
        Assert.Null(controller.Store.Value.Verification);
        Assert.Equal(SecurityState.Ready, controller.Store.Value.Security);
        Keys.Current = SecurityState.NeedsRecovery;
    }

    [AvaloniaFact]
    public async Task A_request_from_another_session_is_accepted_or_declined()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        Verify.Calls.Clear();
        Verify.Tell(new VerifyFlow(VerifyPhase.Requested, true, "Pixel 9"));
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.Verify.Dialog.IsOpen);
        Assert.Contains("verify.accept", screen.Verify.Buttons.Keys);
        Save(window, "verify-request");
        await controller.AcceptVerification();
        Assert.Equal(["accept"], Verify.Calls);
        await controller.DismissVerification();
        Dispatcher.UIThread.RunJobs();
        Assert.False(screen.Verify.Dialog.IsOpen);
        Assert.Equal(["accept", "cancel"], Verify.Calls);
    }

    [Fact]
    public void An_ended_verification_stays_until_dismissed()
    {
        var done = new VerifyFlow(VerifyPhase.Done, false);
        Assert.Same(done,
            VerifyFlow.After(done,
                new VerifyFlow(VerifyPhase.Cancelled, false)));
        var cancelled = new VerifyFlow(VerifyPhase.Cancelled, true, "X");
        Assert.Same(cancelled,
            VerifyFlow.After(cancelled,
                new VerifyFlow(VerifyPhase.Waiting, true)));
        Assert.Null(VerifyFlow.After(null,
            new VerifyFlow(VerifyPhase.Waiting, false)));
        var next = VerifyFlow.After(
            new VerifyFlow(VerifyPhase.Requested, true, "X"),
            new VerifyFlow(VerifyPhase.Waiting, false)
        );
        Assert.Equal(new VerifyFlow(VerifyPhase.Waiting, true, "X"), next);
    }

    [Fact]
    public void The_security_state_follows_what_the_sdk_says()
    {
        Assert.Equal(SecurityState.Unavailable,
            new RawSecurity("Unknown", null, false).State());
        Assert.Equal(SecurityState.Ready,
            new RawSecurity("Enabled", true, true).State());
        Assert.Equal(SecurityState.NeedsSetup,
            new RawSecurity("Disabled", true, false).State());
        Assert.Equal(SecurityState.NeedsRecovery,
            new RawSecurity("Enabled", false, false).State());
        Assert.Equal(SecurityState.NeedsRecovery,
            new RawSecurity("Disabled", false, true).State());
        Assert.Equal(SecurityState.NeedsSetup,
            new RawSecurity("Disabled", false, false).State());
    }

    [AvaloniaFact]
    public async Task
        The_sessions_page_lists_devices_and_signs_one_out_with_the_password()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Sessions);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        var page = screen.SessionsScreen;
        Assert.Equal(["D1", "D2", "D3"], page.Devices.Select(d => d.Id));
        // The page is in the settings window, not under the main screen.
        var texts = page.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToList();
        Assert.Contains("This device", texts);
        Assert.Contains("Other sessions", texts);
        Assert.Contains("No recent activity", texts);
        Save(window, "sessions");
        page.AskSignOut(["D2"], false);
        page.Confirm.Fields[0].Text = "wrong";
        page.Confirm.Confirm();
        await Task.Delay(50);
        Assert.Equal("Wrong password.", page.Confirm.ErrorText);
        page.Confirm.Fields[0].Text = "pw";
        page.Confirm.Confirm();
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["D2"], Sessions.Removed);
        Assert.Single(page.Devices);
    }

    [AvaloniaFact]
    public async Task
        The_profile_page_sets_a_status_and_tells_when_the_server_cannot()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Profile);
        Dispatcher.UIThread.RunJobs();
        var page = screen.GetVisualDescendants().OfType<ProfilePage>().Single();
        page.AskStatus();
        Dispatcher.UIThread.RunJobs();
        page.StatusPrompt.Fields[0].Text = "refused";
        page.StatusPrompt.Confirm();
        await Task.Delay(50);
        Assert.Equal("This server does not support statuses.",
            page.StatusPrompt.ErrorText);
        page.StatusPrompt.Fields[0].Text = "  Coding  ";
        page.StatusPrompt.Confirm();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Coding", controller.Store.Value.Profile!.Status);
        Save(window, "profile-status");
    }

    [AvaloniaFact]
    public async Task The_profile_page_changes_my_name()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Profile);
        Dispatcher.UIThread.RunJobs();
        var page = screen.GetVisualDescendants().OfType<ProfilePage>().Single();
        Assert.Equal("Mia Example",
            controller.Store.Value.Profile!.DisplayName);
        page.AskName();
        Dispatcher.UIThread.RunJobs();
        var prompt = page.NamePrompt;
        Assert.Equal("Mia Example", prompt.Fields[0].Text);
        prompt.Fields[0].Text = "  Mia E.  ";
        prompt.Confirm();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Mia E.", controller.Store.Value.Profile!.DisplayName);
        Save(window, "profile-account");
    }

    private static Avalonia.Input.PointerReleasedEventArgs Release(Control row)
    {
        return new Avalonia.Input.PointerReleasedEventArgs(
            row,
            new Avalonia.Input.Pointer(0, Avalonia.Input.PointerType.Mouse,
                true), row,
            new Avalonia.Point(10, 10), 0,
            new Avalonia.Input.PointerPointProperties(
                Avalonia.Input.RawInputModifiers.None,
                Avalonia.Input.PointerUpdateKind.LeftButtonReleased),
            Avalonia.Input.KeyModifiers.None, Avalonia.Input.MouseButton.Left) {
            RoutedEvent = Avalonia.Input.InputElement.PointerReleasedEvent,
        };
    }

    // Bytes allocated by one call of work, over many calls.
    private static long PerCall(Action work)
    {
        for (var i = 0; i < 200; i++)
            work();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            work();
        return (GC.GetAllocatedBytesForCurrentThread() - before) / 1000;
    }

    [AvaloniaFact]
    public async Task
        The_text_of_the_interface_takes_values_without_an_array_or_a_string_of_a_number()
    {
        var (_, controller, _, screen) = await Open("light", 1000);
        var n = 7;
        var name = "Bob";
        string? sink = null;
        const string five = "{a} {b} {c} {d} {e}";

        // The same text with a word where the number goes: what a call
        // costs of itself. The number must cost no more, so no text is made
        // of it, and no list of values for the five.
        var words = PerCall(() => sink = controller.T(five, ("a", "1"),
            ("b", "2"), ("c", "3"), ("d", "4"), ("e", "5")));
        var numbers = PerCall(() => sink = controller.T(five, ("a", "1"),
            ("b", "2"), ("c", "3"), ("d", "4"), ("e", 7L)));
        Assert.True(numbers <= words,
            $"{numbers} bytes for a number, {words} for a word");
        Assert.Equal("1 2 3 4 7", controller.T(five, ("a", "1"), ("b", "2"),
            ("c", "3"), ("d", "4"), ("e", n)));
        Assert.Equal("7 members", controller.T("members", ("n", n)));
        // No value at all makes no list; one makes the text only.
        var none = PerCall(() => sink = controller.T("cancel"));
        var one = PerCall(() => controller.T("members", ("n", 7L)));
        Assert.True(one <= none + 22 + 2L * 12,
            $"{one} bytes for one value, {none} for none");
        Assert.NotNull(sink);
        Assert.Equal("Bob", name);
        Assert.NotNull(sink);
    }

    private static ChatPane FindPane(MainScreen screen)
    {
        return (ChatPane)screen.Wide;
    }

    private sealed class Echo : ITranslator {
        public readonly List<string> Asked = [];

        public Task<string?> Translate(string text,
            TranslationProvider provider,
            string target)
        {
            Asked.Add(text);
            return Task.FromResult<string?>("T: " + text);
        }
    }

    private sealed class Failing : ITranslator {
        public readonly List<string> Asked = [];

        public Task<string?> Translate(string text,
            TranslationProvider provider,
            string target)
        {
            Asked.Add(text);
            return Task.FromException<string?>(
                new TranslationException("Provider: HTTP 500"));
        }
    }

    private static void UseProvider(AppController controller, bool auto,
        string target = "fr")
    {
        controller.SetPreferences(p => p with {
            TranslationProviders = [
                new TranslationProvider {
                    Id = "p",
                    Name = "P",
                    Kind = TranslationKinds.AnthropicMessages,
                    ApiKey = "k",
                    Model = "m",
                }
            ],
            TranslationProviderId = "p",
            TranslationTargetLanguage = target,
            TranslationAutoTranslate = auto,
        });
        Dispatcher.UIThread.RunJobs();
    }

    private static int Translations(ChatPane pane)
    {
        return pane.Messages.GetVisualDescendants().OfType<TextBlock>()
            .Count(t => t.Text == "Translation");
    }

    [AvaloniaFact]
    public async Task The_menu_translates_by_hand_and_the_bubble_shows_it()
    {
        var echo = new Echo();
        var (window, controller, _, screen) =
            await Open("light", 1000, translator: echo);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        var target = controller.Store.Value.Timeline.First(i => i.Id == "2");
        // With no provider chosen there is no entry in the menu.
        pane.OpenActions(pane.Messages, target);
        var without = pane.Actions.Rows.Count;
        pane.Actions.Close();
        UseProvider(controller, false);
        pane.OpenActions(pane.Messages, target);
        Assert.Equal(without + 1, pane.Actions.Rows.Count);
        pane.Actions.Close();
        Assert.Equal(0, Translations(pane));

        await pane.TranslateMessage(target);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([target.Body], echo.Asked);
        Assert.Equal(1, Translations(pane));
        Save(window, "translated");
        Assert.Contains(pane.Messages.GetVisualDescendants()
            .OfType<SelectableTextBlock>(), t => t.Inlines!
            .OfType<Avalonia.Controls.Documents.Run>()
            .Any(r => r.Text == "T: " + target.Body));
    }

    [AvaloniaFact]
    public async Task Automatic_translation_translates_what_is_on_the_screen()
    {
        var echo = new Echo();
        var (_, controller, _, screen) =
            await Open("light", 1000, translator: echo);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        Assert.Equal(0, Translations(pane));
        UseProvider(controller, true);
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEmpty(echo.Asked);
        // The rows that are made are translated, and each shows it; a row below the window is not made yet.
        Assert.True(echo.Asked.Count >= 3);
        Assert.Equal(echo.Asked.Count, echo.Asked.Distinct().Count());
        var shown = Translations(pane);
        Assert.InRange(shown, 3, echo.Asked.Count);
    }

    [AvaloniaFact]
    public async Task A_message_in_the_target_language_is_not_translated()
    {
        var echo = new Echo();
        var (_, controller, _, screen) =
            await Open("light", 1000, translator: echo);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        UseProvider(controller, true, "zh-CN");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        // The English messages are asked for.
        Assert.NotEmpty(echo.Asked);
        var shown = Translations(pane);

        controller.Store.Update(s => s with {
            Timeline = [
                .. s.Timeline,
                new TimelineItem {
                    Id = "cn",
                    Body = "你好，世界！",
                    SenderId = "@bob",
                    SenderName = "Bob",
                    Ts = Now + 10
                }
            ]
        });
        Assert.True(pane.ScrollToMessage("cn"));
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        // It is in the target language already: no request, and no wait where a translation would be.
        Assert.DoesNotContain("你好，世界！", echo.Asked);
        Assert.Equal(shown, Translations(pane));
    }

    [AvaloniaFact]
    public async Task
        A_failed_automatic_translation_is_tried_twice_and_no_more()
    {
        var failing = new Failing();
        var (_, controller, _, screen) =
            await Open("light", 1000, translator: failing);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var pane = FindPane(screen);
        UseProvider(controller, true);
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEmpty(failing.Asked);
        // Each message on the screen was tried twice, and none a third time.
        foreach (var body in failing.Asked.Distinct())
            Assert.Equal(2, failing.Asked.Count(t => t == body));
        // The reason is shown where the translation would be.
        Assert.True(Translations(pane) > 0);
        Assert.Contains(pane.Messages.GetVisualDescendants()
            .OfType<SelectableTextBlock>(), t => t.Inlines!
            .OfType<Avalonia.Controls.Documents.Run>()
            .Any(r => r.Text == "Provider: HTTP 500"));
        // The rows look again when a setting changes, and a failure is not asked for a third time.
        var asked = failing.Asked.Count;
        controller.SetPreferences(p => p with {
            TranslationAutoTranslate = false
        });
        Dispatcher.UIThread.RunJobs();
        controller.SetPreferences(p => p with {
            TranslationAutoTranslate = true
        });
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(asked, failing.Asked.Count);
    }

    [AvaloniaFact]
    public async Task
        The_failures_of_a_page_are_tried_again_when_it_is_loaded_again()
    {
        var failing = new Failing();
        var (_, controller, _, screen) =
            await Open("light", 1000, translator: failing);
        controller.SelectRoom("!g");
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        UseProvider(controller, true);
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
        var first = failing.Asked.ToList();
        Assert.NotEmpty(first);
        foreach (var body in first.Distinct())
            Assert.Equal(2, first.Count(t => t == body));
        // Another page, and back: the failures start over.
        controller.SelectRoom("!d");
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        controller.SelectRoom("!g");
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
        foreach (var body in first.Distinct())
            Assert.Equal(4, failing.Asked.Count(t => t == body));
    }

    [AvaloniaFact]
    public async Task The_translation_pane_sets_up_providers_and_the_language()
    {
        var (window, controller, _, screen) = await Open("light", 1000);
        controller.OpenSidebarPage(SidebarPage.Translation);
        Dispatcher.UIThread.RunJobs();
        var shell = screen.SettingsWindowContent;
        Assert.Same(screen.TranslationScreen, shell.Pane);
        Assert.Equal(SidebarPage.Translation, shell.Chosen);
        var page = screen.TranslationScreen;
        Assert.Empty(page.ProviderRows);
        // A provider is added with the form, and chosen as the service.
        page.Form.Show(TopLevel.GetTopLevel(page)!, Themes.Get("light")!.Colors,
            null, p => controller.SetPreferences(x => x with {
                TranslationProviders = [p],
                TranslationProviderId = p.Id,
            }));
        Assert.True(page.Form.SaveButton.Disabled);
        page.Form.NameField.Text = "Mine";
        page.Form.KeyField.Text = "sk-1";
        page.Form.ModelField.Text = "deepseek-flash";
        Assert.False(page.Form.SaveButton.Disabled);
        page.Form.Confirm();
        Dispatcher.UIThread.RunJobs();
        var saved = controller.Store.Value.Prefs.TranslationProviders.Single();
        Assert.Equal(("Mine", "sk-1", "deepseek-flash", null),
            (saved.Name, saved.ApiKey, saved.Model, saved.BaseUrl));
        Assert.Single(page.ProviderRows);
        Assert.Same(saved, controller.ActiveTranslationProvider);
        // The form is shown again, to change the provider, and again for a new one.
        var host = TopLevel.GetTopLevel(page)!;
        page.Form.Show(host, Themes.Get("light")!.Colors, saved, _ => {
        });
        Assert.Equal("Mine", page.Form.NameField.Text);
        page.Form.Close();
        page.Form.Show(host, Themes.Get("light")!.Colors, null, _ => {
        });
        Assert.Equal("", page.Form.NameField.Text);
        page.Form.Close();
        controller.SetPreferences(x => x with {
            TranslationTargetLanguage = "zh-CN",
            TranslationAutoTranslate = true,
        });
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.AutoToggle.IsOn);
        Save(window, "translation-pane");
    }
}
