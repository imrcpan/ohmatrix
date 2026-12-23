using OhMatrix.Core.I18n;
using OhMatrix.Core.Ui.Media;
using OhMatrix.Infra.Logging;
using OhMatrix.Core.Model;

namespace OhMatrix.Core.State;

/// <summary>The controller of one account: it changes the <see cref="Store"/> and talks to the engine (<c>AppController</c> of the TypeScript state).</summary>
public sealed class AppController(
    IAuthEngine engine,
    ISessionStore sessions,
    IPreferencesStore? preferences = null,
    TimeProvider? clock = null,
    IRoomsEngine? rooms = null,
    IChatEngine? chats = null,
    IMediaEngine? media = null,
    IProfileEngine? profiles = null,
    IDevicesEngine? devices = null,
    ILinkPreviewEngine? links = null,
    ISecurityEngine? security = null,
    INotifier? notifier = null,
    IVerificationEngine? verification = null,
    ICallsEngine? callsEngine = null,
    ICallPlatform? callPlatform = null,
    Calls.ICallSounds? callSounds = null,
    IStickersEngine? stickersEngine = null,
    ISearchEngine? searchEngine = null,
    ISpacesEngine? spacesEngine = null,
    ITranslator? translator = null,
    ITranslationCache? translationCache = null,
    IOAuthBrowser? oauthBrowser = null
) {
    private static readonly Logger logger = Logger.GetDefault();

    /// <summary>How long a zoom is tried before it goes back by itself.</summary>
    public static readonly TimeSpan ZoomTrialTime = TimeSpan.FromSeconds(15);

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private ITimer? zoomTimer;

    // The engine tells of changes from its own threads; the store is changed on the thread the controller was made on (the UI thread).
    private readonly SynchronizationContext? context =
        SynchronizationContext.Current;

    private bool roomsHooked;
    private bool verifyHooked;
    private bool callsHooked;
    private Calls.CallSignalling? signalling;
    private ITimer? callEndedTimer;
    private IChatSession? chat;
    private int chatOpening;

    /// <summary>The room of the open chat, and the activity time of its newest message read already.</summary>
    private string? readRoom;

    private long readUpto;

    public Store<AppState> Store { get; } = new(new AppState());

    /// <summary>The pictures of rooms and people.</summary>
    public Pictures Pictures { get; } = new(media);

    /// <summary>Restores the saved session, if there is one. Called once at the start.</summary>
    public async Task Bootstrap()
    {
        try {
            if (preferences != null) {
                var saved = await Quietly(preferences.Load);
                if (saved != null) {
                    Ui.Appearance.Fonts.Use(saved);
                    Store.Update(s => s with {
                        Prefs = saved
                    });
                }
            }

            var session = await sessions.Load();
            if (session == null) {
                SignedOut();
                return;
            }

            await engine.Restore(session);
            Store.Update(s => s with {
                Auth = AuthStatus.SignedIn,
                UserId = session.UserId,
                Homeserver = session.Homeserver,
            });
            StartRooms();
        } catch (Exception e) {
            logger.Exception("AppController", e);
            var code = (e as EngineException)?.Code;
            // A session the server no longer takes, or whose keys are gone, is not kept.
            if (code is EngineErrorCode.Unauthorized
                or EngineErrorCode.KeysLost)
                await sessions.Clear();
            SignedOut(code == EngineErrorCode.Unauthorized ? null : e.Message,
                code);
        }
    }

    public Task Login(string homeserver, string username, string password)
    {
        return SignIn(homeserver,
            () => engine.LoginWithPassword(homeserver, username, password));
    }

    private CancellationTokenSource? oauthCancel;
    private int oauthCheck;

    /// <summary>Whether the app can sign in through the browser here (the loopback listener and the system browser).</summary>
    public bool OAuthPossible => oauthBrowser != null;

    /// <summary>Asks whether the homeserver offers browser sign-in and sets <see cref="AppState.OAuthAvailable"/> for the screen.</summary>
    public async Task CheckOAuth(string homeserver)
    {
        var seq = ++oauthCheck;
        var typed = homeserver.Trim();
        if (oauthBrowser == null || typed.Length == 0) {
            Store.Update(s => s with {
                OAuthAvailable = false
            });
            return;
        }

        bool ok;
        try {
            ok = await engine.OAuthAvailable(typed);
        } catch (EngineException e) {
            logger.Exception("AppController", e);
            ok = false;
        }

        if (seq == oauthCheck)
            Store.Update(s => s with {
                OAuthAvailable = ok
            });
    }

    /// <summary>
    /// Signs in through the server's OAuth authorization server in the browser. <paramref name="create"/> opens account creation on the
    /// authorization server. Giving up (<see cref="CancelOAuth"/>) goes back to the sign-in screen without an error.
    /// </summary>
    public async Task OAuthLogin(string homeserver, bool create = false)
    {
        var browser = oauthBrowser;
        if (browser == null)
            return;
        oauthCancel?.Cancel();
        var cancel = new CancellationTokenSource();
        oauthCancel = cancel;
        Store.Update(s => s with {
            Auth = AuthStatus.SigningIn,
            AuthError = null,
            AuthErrorCode = null,
            OAuthWaiting = true,
        });
        try {
            var callback = await browser.Authorize(
                () => engine.OAuthStart(homeserver.Trim(), browser.RedirectUri,
                    create), cancel.Token);
            if (cancel.IsCancellationRequested)
                return;
            var session = await engine.OAuthComplete(callback);
            await sessions.Save(session);
            Store.Update(s => s with {
                Auth = AuthStatus.SignedIn,
                UserId = session.UserId,
                Homeserver = session.Homeserver,
                OAuthWaiting = false,
            });
            StartRooms();
            RememberHomeserver(homeserver);
        } catch (Exception e) {
            try {
                await engine.OAuthAbort();
            } catch (Exception abortError) {
                logger.Exception("AppController", abortError);
            }

            if (cancel.IsCancellationRequested) {
                // The person cancelled: back to the sign-in screen without a word of error.
                Store.Update(s => s with {
                    Auth = AuthStatus.SignedOut,
                    AuthError = null,
                    AuthErrorCode = null,
                    OAuthWaiting = false,
                });
            } else {
                logger.Exception("AppController", e);
                SignedOut(e.Message, (e as EngineException)?.Code);
            }
        } finally {
            if (oauthCancel == cancel)
                oauthCancel = null;
            cancel.Dispose();
        }
    }

    /// <summary>Gives up the browser sign-in that is waiting for the person.</summary>
    public void CancelOAuth()
    {
        oauthCancel?.Cancel();
    }

    /// <summary>Creates an account on the server and signs in as it (see <see cref="IAuthEngine.Register"/>).</summary>
    public Task Register(string homeserver, string username, string password,
        string? token = null)
    {
        return SignIn(homeserver,
            () => engine.Register(homeserver, username, password, token));
    }

    /// <summary>The accounts this one is among, when the app keeps several; null otherwise.</summary>
    public AccountManager? Accounts { get; set; }

    public async Task Logout()
    {
        // Whatever is left of a call is let go here without a word to the room: the screen is about to go, and no device may keep
        // capturing behind it.
        if (CallsSupported)
            Signalling().Abandon();
        try {
            CloseChat();
            if (rooms != null)
                await Quietly(rooms.StopSync);
            await engine.Logout();
        } finally {
            await sessions.Clear();
            SignedOut();
        }
    }

    /// <summary>Opens a chat, or closes the open one with null.</summary>
    public void SelectRoom(string? roomId)
    {
        CloseChat();
        Store.Update(s => s with {
            SelectedRoomId = roomId,
            Timeline = [],
            TimelineReady = false,
            Typing = [],
            ReplyTo = null,
            Editing = null,
            Details = null,
            // A jump to a message is for the room it was asked in.
            JumpToEventId = null,
        });
        if (roomId != null && Store.Value.RoomInfoOpen)
            _ = LoadDetails(roomId);
        if (roomId != null && chats != null)
            _ = OpenChat(roomId);
    }

    /// <summary>Joins a room and opens it. Failures are <see cref="EngineException"/>.</summary>
    public async Task JoinRoom(string idOrAlias)
    {
        var id = await rooms!.JoinRoom(idOrAlias.Trim());
        SelectRoom(id);
    }

    /// <summary>
    /// Joins a room of the public directory behind a row of the chat list that says so; the failure is in <see cref="AppState.JoinError"/>. The
    /// caller does not wait: the page can go away at once.
    /// </summary>
    /// <summary>Rooms with more people than this can take a while to join.</summary>
    public const long BigRoom = 1000;

    public async Task JoinPublicRoom(PublicRoom room)
    {
        var joiningName = Strings.T(Store.Value.Locale, "explore.joining",
            ("name", room.Name));
        Ops.Start("join public room", room.RoomId);
        ShowNotice(room.Members > BigRoom
            ? joiningName + " " + Strings.T(Store.Value.Locale,
                "explore.joining.big")
            : joiningName, NoticeKind.Progress);
        if (Store.Value.Joining.Any(j => j.Id == room.RoomId))
            return;
        var joining = new JoiningRoom(room.RoomId, room.Name, room.AvatarUrl,
            time.GetUtcNow());
        Store.Update(s => s with {
            Joining = [joining, .. s.Joining],
            JoinError = null
        });
        try {
            await JoinRoom(room.Alias ?? room.RoomId);
            Ops.Done("join public room", room.RoomId);
            ShowNotice(Strings.T(Store.Value.Locale, "explore.joined",
                ("name", room.Name)));
        } catch (EngineException e) {
            Ops.Fail("join public room", e, room.RoomId);
            Store.Update(s => s with {
                JoinError = e.Message,
                Notice = null
            });
        } finally {
            Store.Update(s => s with {
                Joining = s.Joining.Where(j => j.Id != room.RoomId).ToList()
            });
        }
    }

    public void DismissJoinError()
    {
        Store.Update(s => s with {
            JoinError = null
        });
    }

    /// <summary>Starts a one-to-one chat with a person and opens it.</summary>
    public async Task StartDirectChat(string userId)
    {
        var id = await rooms!.CreateRoom(null, true, [userId.Trim()]);
        SelectRoom(id);
    }

    /// <summary>Makes a group, inviting the people, and opens it.</summary>
    public async Task CreateGroup(string name, IReadOnlyList<string> invite)
    {
        var id = await rooms!.CreateRoom(name.Trim(), false, invite);
        SelectRoom(id);
    }

    /// <summary>
    /// Accepts an invitation and opens the chat. Until the server has answered
    /// the room shows above the chat list as a room being joined, as a join
    /// does; a failure is shown the same way.
    /// </summary>
    public async Task AcceptInvite(string roomId)
    {
        var invited = Store.Value.Rooms.FirstOrDefault(r => r.Id == roomId);
        var joining = new JoiningRoom(roomId, invited?.Name ?? roomId,
            invited?.AvatarUrl, time.GetUtcNow());
        if (!Store.Value.Joining.Any(j => j.Id == roomId))
            Store.Update(s => s with {
                Joining = [joining, .. s.Joining],
                JoinError = null
            });
        try {
            await rooms!.AcceptInvite(roomId);
            SelectRoom(roomId);
        } catch (EngineException e) {
            Store.Update(s => s with {
                JoinError = e.Message,
                Notice = null
            });
        } finally {
            Store.Update(s => s with {
                Joining = s.Joining.Where(j => j.Id != roomId).ToList()
            });
        }
    }

    public Task DeclineInvite(string roomId)
    {
        return rooms!.DeclineInvite(roomId);
    }

    public Task SetPinned(string roomId, bool pinned)
    {
        return rooms!.SetPinned(roomId, pinned);
    }

    public Task SetRoomMuted(string roomId, bool muted)
    {
        return rooms!.SetMuted(roomId, muted);
    }

    public Task SetMarkedUnread(string roomId, bool unread)
    {
        return rooms!.SetMarkedUnread(roomId, unread);
    }

    public Task MarkRoomRead(string roomId)
    {
        // The row is read at once; the engine's receipt follows.
        Store.Update(s => s with {
            Rooms = WithRead(s.Rooms, roomId),
        });
        return rooms!.MarkRoomRead(roomId);
    }

    /// <summary>Renames a group. Failures (not allowed to) are <see cref="EngineException"/>.</summary>
    public Task SetRoomName(string roomId, string name)
    {
        return rooms!.SetRoomName(roomId, name.Trim());
    }

    /// <summary>Changes the description of a group, and shows the new one in the info panel.</summary>
    public async Task SetRoomTopic(string roomId, string topic)
    {
        await rooms!.SetRoomTopic(roomId, topic.Trim());
        await LoadDetails(roomId);
    }

    public Task<IReadOnlyList<PersonInfo>> SearchPeople(string term)
    {
        return rooms == null
            ? Task.FromResult<IReadOnlyList<PersonInfo>>([])
            : rooms.SearchPeople(term);
    }

    private CancellationTokenSource? commonScan;

    /// <summary>
    /// Starts the search for the groups the person shares with the one given:
    /// the joined groups (not the direct chats nor the spaces) are checked
    /// one by one, and the progress is in the store. A search that is going
    /// on is stopped first; one for another person is replaced.
    /// </summary>
    public void StartCommonRooms(string userId)
    {
        commonScan?.Cancel();
        commonScan?.Dispose();
        var scan = commonScan = new CancellationTokenSource();
        var groups = Store.Value.Rooms
            .Where(r => !r.IsDirect && !r.IsSpace && !r.Invite)
            .ToList();
        Store.Update(s => s with {
            CommonRooms = new CommonRoomsState(userId, false,
                new CommonRoomsProgress(0, groups.Count, []))
        });
        if (rooms == null) {
            Store.Update(s => s with {
                CommonRooms = new CommonRoomsState(userId, true,
                    new CommonRoomsProgress(0, 0, []))
            });
            return;
        }

        _ = ScanCommonRooms(userId, groups, scan.Token);
    }

    private async Task ScanCommonRooms(string userId,
        IReadOnlyList<RoomSummary> groups, CancellationToken cancel)
    {
        try {
            await rooms!.CommonRooms(userId, groups, progress => {
                if (cancel.IsCancellationRequested)
                    return;
                Store.Update(s => s.CommonRooms?.UserId == userId
                    ? s with {
                        CommonRooms = new CommonRoomsState(userId,
                            progress.Checked == progress.Total,
                            progress)
                    }
                    : s);
            }, cancel);
        } catch (OperationCanceledException) {
            // Left, or started again for someone else: nothing to show.
        } catch (EngineException e) {
            logger.Exception("AppController", e);
            Store.Update(s => s.CommonRooms?.UserId == userId
                ? s with {
                    CommonRooms = new CommonRoomsState(userId, true,
                        s.CommonRooms.Progress)
                }
                : s);
        }
    }

    /// <summary>Stops the search for the groups shared with a person (when its page is left).</summary>
    public void StopCommonRooms()
    {
        commonScan?.Cancel();
        commonScan?.Dispose();
        commonScan = null;
        Store.Update(s => s with {
            CommonRooms = null
        });
    }

    /// <summary>Invites people to a group, and shows them in the info panel.</summary>
    public async Task InviteToRoom(string roomId, IReadOnlyList<string> userIds)
    {
        await rooms!.InviteToRoom(roomId, userIds);
        await LoadDetails(roomId);
    }

    /// <summary>Changes the role of a person in a group, and shows it in the info panel.</summary>
    public async Task SetMemberRole(string roomId, string userId,
        MemberRole role)
    {
        await rooms!.SetMemberRole(roomId, userId, role);
        await LoadDetails(roomId);
    }

    /// <summary>Changes who can join a room, and shows it in the info panel.</summary>
    public async Task SetJoinRule(string roomId, JoinRule rule)
    {
        await rooms!.SetJoinRule(roomId, rule);
        await Changed(roomId, d => d with {
            JoinRule = rule
        });
    }

    public async Task SetHistoryVisibility(string roomId,
        HistoryVisibility visibility)
    {
        await rooms!.SetHistoryVisibility(roomId, visibility);
        await Changed(roomId, d => d with {
            HistoryVisibility = visibility
        });
    }

    /// <summary>Whether the address (<c>#name:server</c>) is free to take.</summary>
    public Task<bool> IsAliasAvailable(string alias) =>
        rooms!.IsAliasAvailable(alias);

    public async Task AddRoomAlias(string roomId, string alias)
    {
        await rooms!.AddRoomAlias(roomId, alias);
        await Changed(roomId);
    }

    public async Task RemoveRoomAlias(string roomId, string alias)
    {
        await rooms!.RemoveRoomAlias(roomId, alias);
        await Changed(roomId);
    }

    public async Task SetMainAlias(string roomId, string alias)
    {
        await rooms!.SetMainAlias(roomId, alias);
        await Changed(roomId);
    }

    public async Task SetPowerThresholds(string roomId,
        PowerThresholds thresholds)
    {
        await rooms!.SetPowerThresholds(roomId, thresholds);
        await Changed(roomId);
    }

    public async Task SetMemberPower(string roomId, string userId, int level)
    {
        await rooms!.SetMemberPower(roomId, userId, level);
        await Changed(roomId);
    }

    public async Task UnbanMember(string roomId, string userId)
    {
        await rooms!.UnbanMember(roomId, userId);
        await Changed(roomId);
    }

    /// <summary>Removes a person from a group.</summary>
    public async Task RemoveMember(string roomId, string userId)
    {
        await rooms!.RemoveMember(roomId, userId);
        await LoadDetails(roomId);
    }

    /// <summary>Bans a person from a group.</summary>
    public async Task BanMember(string roomId, string userId, string? reason)
    {
        await rooms!.BanMember(roomId, userId,
            string.IsNullOrWhiteSpace(reason) ? null : reason);
        await LoadDetails(roomId);
    }

    private readonly Dictionary<string, Task<LinkPreview?>> previews = [];

    /// <summary>The preview of a link, asked once and kept; null when there is none.</summary>
    public Task<LinkPreview?> LinkPreview(string url)
    {
        if (links == null)
            return Task.FromResult<LinkPreview?>(null);
        if (!previews.TryGetValue(url, out var task)) {
            task = Quietly(() => links.Preview(url));
            previews[url] = task;
        }

        return task;
    }

    /// <summary>Asks the engine where the account stands with its keys; it comes a little after sign-in, so it is asked again on request.</summary>
    public async Task RefreshSecurity()
    {
        if (security == null)
            return;
        var state = await Quietly(security.State);
        var now = state;
        if (now != null)
            Post(() => Store.Update(s => s with {
                Security = now
            }));
    }

    /// <summary>Sets the encryption of the account up with the password; gives the recovery key to keep. Failures (a wrong password) are <see cref="EngineException"/>.</summary>
    public async Task<string> SetUpEncryption(string password)
    {
        var key = await security!.SetUp(password);
        await RefreshSecurity();
        return key;
    }

    /// <summary>Unlocks the encrypted history with the recovery key. Failures (a wrong key) are <see cref="EngineException"/>.</summary>
    public async Task RestoreWithRecoveryKey(string key)
    {
        await security!.RestoreWithRecoveryKey(key);
        await RefreshSecurity();
    }

    /// <summary>This machine and this build can make calls.</summary>
    public bool CallsSupported => callsEngine != null &&
                                  callPlatform is { Available: true };

    /// <summary>How long a call that has ended stays on screen, saying how it ended.</summary>
    public static readonly TimeSpan CallEndedStays =
        TimeSpan.FromMilliseconds(1800);

    private Calls.CallSignalling Signalling()
    {
        return signalling ??= new Calls.CallSignalling(
            new Calls.CallTransport(callsEngine!, callPlatform!, time, Post),
            () => Store.Value.UserId ?? "",
            info => {
                var before = Store.Value.Call;
                Store.Update(s => s with {
                    Call = info
                });
                CallHeard(before, info);
                // An ended call goes by itself after a moment.
                callEndedTimer?.Dispose();
                if (info is { Phase: Calls.CallPhase.Ended })
                    callEndedTimer = time.CreateTimer(
                        _ => Post(() => signalling?.Dismiss()), null,
                        CallEndedStays, Timeout.InfiniteTimeSpan);
            }
        );
    }

    /// <summary>The sound and the notification of a call: it rings while it is ringing, and a short sound ends it.</summary>
    private void CallHeard(Calls.CallInfo? before, Calls.CallInfo? now)
    {
        var ringing = now is { Phase: Calls.CallPhase.Ringing };
        var wasRinging = before is { Phase: Calls.CallPhase.Ringing } &&
                         before.CallId == now?.CallId;
        if (ringing && !wasRinging) {
            callSounds?.Ring(now!.Incoming);
            if (now!.Incoming && notifier != null &&
                Store.Value.Prefs.Notifications) {
                var room =
                    Store.Value.Rooms.FirstOrDefault(r => r.Id == now.RoomId);
                notifier.Notify(new Notification(now.RoomId,
                    room?.Name ?? now.Peer,
                    Strings.T(Store.Value.Locale,
                        now.Video
                            ? "call.incoming.video"
                            : "call.incoming.voice"),
                    false));
            }
        } else if (!ringing && wasRinging)
            callSounds?.Stop();

        if (now is { Phase: Calls.CallPhase.Ended } &&
            before is not { Phase: Calls.CallPhase.Ended })
            callSounds?.Ended();
    }

    private async Task ListenForCalls()
    {
        if (callsEngine == null || callPlatform == null)
            return;
        if (!callsHooked) {
            callsHooked = true;
            callsEngine.CallEvent += e => Post(() => {
                // An event of the room I am in as I am signed in; a failure inside the conversation must not reach the engine's thread.
                _ = Receive(e);
            });
        }

        await Quietly(callsEngine.Listen);
    }

    private async Task Receive(Calls.CallEvent e)
    {
        try {
            if (e.Type == "m.call.invite") {
                var details = rooms == null
                    ? null
                    : await rooms.Details(e.RoomId);
                var other = details?.Members.Where(m =>
                    m.UserId != Store.Value.UserId).ToList() ?? [];
                if (details?.IsDirect != true || other.Count != 1 ||
                    other[0].UserId != e.Sender)
                    return;
            }

            await Signalling().Receive(e);
        } catch (Exception ex) {
            // Nothing of a call event may reach the engine's thread or a sync: it is said here, with its stack.
            logger.Unexpected("CallSignalling", ex);
        }
    }

    /// <summary>
    /// Calls the other person of a one-to-one chat. Throws <see cref="InvalidOperationException"/> with "busy" (a call is on), "no_media" (the
    /// devices are refused), "direct" (the chat is not one-to-one) or "unsupported".
    /// </summary>
    public async Task PlaceCall(string roomId, bool video)
    {
        if (!CallsSupported)
            throw new InvalidOperationException("unsupported");
        var room = Store.Value.Rooms.FirstOrDefault(r => r.Id == roomId);
        var details = rooms == null ? null : await rooms.Details(roomId);
        var other =
            details?.Members.FirstOrDefault(m =>
                m.UserId != Store.Value.UserId);
        if (room is not { IsDirect: true } || other == null)
            throw new InvalidOperationException("direct");
        await Signalling().Place(roomId, other.UserId, video);
    }

    /// <summary>The newest picture of the other side of a video call, if one has come; see <see cref="ICallPlatform.TakeRemoteFrame"/>.</summary>
    public bool TakeCallFrame(Action<IntPtr, int, int> copy)
    {
        return callPlatform?.TakeRemoteFrame(copy) == true;
    }

    /// <summary>My own camera in a video call, small; see <see cref="ICallPlatform.TakeLocalFrame"/>.</summary>
    public bool TakeLocalCallFrame(Action<IntPtr, int, int> copy)
    {
        return callPlatform?.TakeLocalFrame(copy) == true;
    }

    /// <summary>The microphones and cameras of the machine, the ones in use marked; empty where calls are not supported.</summary>
    public Calls.CallDevices CallDevices()
    {
        return callPlatform?.Media.Devices() ?? new Calls.CallDevices([], []);
    }

    /// <summary>Changes the microphone (or camera) of the call and the ones after it.</summary>
    public void UseCallDevice(bool camera, string id)
    {
        callPlatform?.Media.UseDevice(camera, id);
    }

    public Task AnswerCall()
    {
        return Signalling().Answer(Store.Value.Call?.Video == true);
    }

    public Task HangupCall()
    {
        return Signalling().Hangup();
    }

    public void SetCallMuted(bool muted)
    {
        Signalling().SetMuted(muted);
    }

    public void SetCallCameraOff(bool off)
    {
        Signalling().SetCameraOff(off);
    }

    /// <summary>Asks my other sessions to verify this one; the progress is in <see cref="AppState.Verification"/>.</summary>
    public async Task RequestVerification()
    {
        if (verification == null)
            return;
        Store.Update(s => s with {
            Verification = new VerifyFlow(VerifyPhase.Requested, false)
        });
        try {
            await verification.Request();
        } catch (Exception e) {
            logger.Exception("AppController", e);
            Store.Update(s => s with {
                Verification = new VerifyFlow(VerifyPhase.Failed, false)
            });
        }
    }

    /// <summary>Whether sessions can be verified.</summary>
    public bool CanVerify => verification != null;

    /// <summary>Whether a person can be asked to verify.</summary>
    public bool CanVerifyUser => verification != null;

    /// <summary>Asks another person to verify with me; the progress is in <see cref="AppState.Verification"/>.</summary>
    public async Task VerifyUser(string userId)
    {
        if (verification == null)
            return;
        Store.Update(s => s with {
            Verification = new VerifyFlow(VerifyPhase.Requested, false)
        });
        try {
            await verification.RequestUser(userId);
        } catch (Exception e) {
            logger.Exception("AppController", e);
            Store.Update(s => s with {
                Verification = new VerifyFlow(VerifyPhase.Failed, false)
            });
        }
    }

    private bool typingSent;

    /// <summary>Tells the open chat that I am typing (when the draft has text) or not; only a change is sent.</summary>
    public void SetTyping(bool typing)
    {
        if (typing == typingSent || chat == null)
            return;
        typingSent = typing;
        _ = Quietly(() => chat.SetTyping(typing));
    }

    public Task AcceptVerification()
    {
        return Quietly(() => verification!.Accept());
    }

    /// <summary>Says whether the seven pictures matched.</summary>
    public Task ConfirmVerification(bool match)
    {
        return Quietly(() => verification!.Confirm(match));
    }

    /// <summary>Stops the verification (when it is still going) and takes it off the screen; a finished one also refreshes the keys' state.</summary>
    public async Task DismissVerification()
    {
        var flow = Store.Value.Verification;
        if (flow == null)
            return;
        Store.Update(s => s with {
            Verification = null
        });
        if (verification != null && !flow.Ended)
            await Quietly(() => verification.Cancel());
        if (flow.Phase == VerifyPhase.Done)
            await RefreshSecurity();
    }

    /// <summary>My sessions, this one first. Failures are <see cref="EngineException"/>.</summary>
    public Task<IReadOnlyList<DeviceInfo>> ListDevices()
    {
        return devices == null
            ? Task.FromResult<IReadOnlyList<DeviceInfo>>([])
            : devices.ListDevices();
    }

    /// <summary>Signs other sessions out; the server wants the password.</summary>
    public Task RemoveDevices(IReadOnlyList<string> ids, string password)
    {
        return devices!.RemoveDevices(ids, password);
    }

    /// <summary>Searches the public rooms of the homeserver (or of <paramref name="server"/>).</summary>
    public Task<IReadOnlyList<PublicRoom>> SearchPublicRooms(string filter,
        string? server = null)
    {
        return rooms == null
            ? Task.FromResult<IReadOnlyList<PublicRoom>>([])
            : rooms.SearchPublicRooms(filter, server);
    }

    /// <summary>Leaves a chat and closes it.</summary>
    /// <summary>Blocks a person.</summary>
    public Task BlockUser(string userId)
    {
        return rooms!.BlockUser(userId);
    }

    public async Task LeaveRoom(string roomId)
    {
        await rooms!.LeaveRoom(roomId);
        if (Store.Value.SelectedRoomId == roomId)
            SelectRoom(null);
    }

    /// <summary>Opens a space in the left pane: the rooms it lists.</summary>
    public void OpenSpace(string spaceId)
    {
        Store.Update(s => s with {
            SidebarPage = SidebarPage.Space,
            OpenSpaceId = spaceId
        });
    }

    /// <summary>The rooms and spaces a space lists. Failures are <see cref="EngineException"/>.</summary>
    public Task<IReadOnlyList<SpaceChild>> SpaceChildren(string spaceId)
    {
        return rooms == null
            ? Task.FromResult<IReadOnlyList<SpaceChild>>([])
            : rooms.SpaceChildren(spaceId);
    }

    /// <summary>Shows a page in the left pane.</summary>
    public void OpenSidebarPage(SidebarPage page)
    {
        Store.Update(s => s with {
            SidebarPage = page
        });
    }

    /// <summary>Sends text to the open chat. Nothing is sent for an empty text.</summary>
    public Task Send(string text, IReadOnlyList<string>? mentions = null)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || chat == null)
            return Task.CompletedTask;
        var editing = Store.Value.Editing;
        if (editing != null) {
            StartEdit(null);
            return chat.Edit(editing.Id, trimmed);
        }

        var reply = Store.Value.ReplyTo?.EventId;
        if (reply != null)
            SetReplyTo(null);
        return chat.Send(trimmed, reply, mentions);
    }

    /// <summary>Answers a message in the open chat: the next text sent quotes it. Null cancels.</summary>
    public void SetReplyTo(TimelineItem? item)
    {
        Store.Update(s => s with {
            ReplyTo = item,
            Editing = item == null ? Store.Value.Editing : null,
        });
    }

    /// <summary>Shows or hides the info panel of the open chat.</summary>
    public void OpenRoomInfo(bool open)
    {
        // Closed, the search for the groups in common stops: it is not kept
        // for a page nobody sees.
        if (!open)
            StopCommonRooms();
        Store.Update(s => s with {
            RoomInfoOpen = open
        });
        var id = Store.Value.SelectedRoomId;
        if (open && id != null)
            _ = LoadDetails(id);
    }

    /// <summary>
    /// Shows a change of the room in the info panel at once (the SDK keeps
    /// the old value for a moment after the server has taken the new one),
    /// reads the room again, and once more a little later.
    /// </summary>
    private async Task Changed(string roomId,
        Func<RoomDetails, RoomDetails>? shown = null)
    {
        if (shown != null)
            Store.Update(s => s.Details == null || s.SelectedRoomId != roomId
                ? s
                : s with {
                    Details = shown(s.Details)
                });
        await LoadDetails(roomId);
        _ = Task.Delay(1500).ContinueWith(_ => LoadDetails(roomId));
    }

    public async Task LoadDetails(string roomId)
    {
        if (rooms == null)
            return;
        try {
            var details = await rooms.Details(roomId);
            Post(() => {
                if (Store.Value.SelectedRoomId == roomId)
                    Store.Update(s => s with {
                        Details = details
                    });
            });
        } catch (Exception e) {
            logger.Exception("AppController", e);
            // The panel shows what it has; opening it again tries again.
        }
    }

    /// <summary>Sends a file from disk to the open chat (a picture as a picture). Failures are <see cref="EngineException"/>.</summary>
    public async Task SendAttachment(string path)
    {
        if (chat == null)
            return;
        var mime = MimeTypes.For(path);
        int? width = null;
        int? height = null;
        if (MimeTypes.IsImage(mime)) {
            try {
                using var stream = File.OpenRead(path);
                using var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                width = bitmap.PixelSize.Width;
                height = bitmap.PixelSize.Height;
            } catch (Exception) {
                // A picture whose size cannot be read is sent without one.
            }
        }

        await chat.SendAttachment(path, mime, width, height);
    }

    /// <summary>Sends a recording to the open chat as a voice message. Failures are <see cref="EngineException"/>.</summary>
    public async Task SendVoice(string path, TimeSpan duration,
        IReadOnlyList<float> waveform)
    {
        if (chat == null)
            return;
        await chat.SendVoice(path, MimeTypes.For(path), duration, waveform);
    }

    private ITimer? noticeTimer;
    private long noticeSerial;

    /// <summary>Shows a message at the top of the screen, over whatever is showing.</summary>
    public void ShowNotice(string message, NoticeKind kind = NoticeKind.Success,
        TimeSpan? stay = null)
    {
        noticeTimer?.Dispose();
        noticeTimer = null;
        var serial = ++noticeSerial;
        Store.Update(s => s with {
            Notice = new Notice(message, kind, serial)
        });
        var wait = stay ?? kind switch {
            NoticeKind.Progress => (TimeSpan?)null,
            NoticeKind.Error => TimeSpan.FromSeconds(4),
            _ => TimeSpan.FromSeconds(2.5),
        };
        if (wait != null)
            noticeTimer = time.CreateTimer(_ => Post(() => {
                if (Store.Value.Notice?.Serial == serial)
                    Store.Update(s => s with {
                        Notice = null
                    });
            }), null, wait.Value, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Sends a message of the open chat on to another chat.</summary>
    public Task ForwardMessage(TimelineItem item, string roomId)
    {
        var content = Forward.Content(item) ?? throw new EngineException(
            EngineErrorCode.Unsupported, "This cannot be forwarded.");
        return chats == null
            ? Task.CompletedTask
            : chats.SendMessageContent(roomId, content);
    }

    /// <summary>Fetches the picture of a message and asks where to keep a copy (the save of the photo viewer); says so when it is kept.</summary>
    public async Task SavePicture(Avalonia.Controls.TopLevel window,
        string source, string name)
    {
        if (media == null)
            return;
        Ops.Start("save picture", name);
        try {
            var path = await media.Download(source, name, "");
            if (path == null)
                throw new IOException();
            if (Store.Value.Prefs.DownloadFolder is { Length: > 0 } folder &&
                Directory.Exists(folder)) {
                var kept = Path.Combine(folder, Path.GetFileName(name));
                File.Copy(path, kept, true);
                Ops.Done("save picture", name);
                ShowNotice(Strings.T(Store.Value.Locale, "viewer.saved"));
                return;
            }

            var target = await window.StorageProvider.SaveFilePickerAsync(
                new Avalonia.Platform.Storage.FilePickerSaveOptions {
                    SuggestedFileName = name
                });
            if (target == null)
                return;
            await using (var from = File.OpenRead(path))
            await using (var to = await target.OpenWriteAsync())
                await from.CopyToAsync(to);
            Ops.Done("save picture", name);
            ShowNotice(Strings.T(Store.Value.Locale, "viewer.saved"));
        } catch (Exception e) {
            Ops.Fail("save picture", e, name);
            ShowNotice(Strings.T(Store.Value.Locale, "copyFailed"),
                NoticeKind.Error);
        }
    }

    /// <summary>Fetches a file of a message to disk for "Save as" and gives its path; null when it cannot be fetched.</summary>
    public Task<string?> FetchFile(string source, string name, string mime)
    {
        return media == null
            ? Task.FromResult<string?>(null)
            : media.Download(source, name, mime);
    }

    /// <summary>Asks where to keep a fetched file, and copies it there. Says so when it is kept; nothing is shown when the person cancels.</summary>
    public async Task KeepFile(Avalonia.Controls.TopLevel window, string path,
        string name)
    {
        Ops.Start("save as", name);
        try {
            // A sticker has no extension in its name: it is given the one of
            // its picture.
            var suggested = Path.GetExtension(name).Length == 0
                ? name + (MimeTypes.SniffExtension(path) ?? "")
                : name;
            var target = await window.StorageProvider.SaveFilePickerAsync(
                new Avalonia.Platform.Storage.FilePickerSaveOptions {
                    SuggestedFileName = suggested
                });
            if (target == null)
                return;
            await using (var from = File.OpenRead(path))
            await using (var to = await target.OpenWriteAsync())
                await from.CopyToAsync(to);
            Ops.Done("save as", name);
            ShowNotice(Strings.T(Store.Value.Locale, "file.saved"));
        } catch (Exception e) {
            Ops.Fail("save as", e, name);
            ShowNotice(Strings.T(Store.Value.Locale, "copyFailed"),
                NoticeKind.Error);
        }
    }

    /// <summary>What another app handed over to be shared (text and files); null when nothing waits.</summary>
    public void SetIncomingShare(SharedContent? content)
    {
        Store.Update(s => s with {
            Share = content
        });
    }

    /// <summary>Sends shared text and files to a chat, as messages of that chat; the chat need not be the open one.</summary>
    public async Task SendShared(string roomId, SharedContent content)
    {
        if (chats == null)
            throw new EngineException(EngineErrorCode.Unsupported,
                "Not available.");
        using var session = await chats.Open(roomId);
        if (content.Text is { Length: > 0 } text)
            await session.Send(text);
        foreach (var path in content.Files) {
            var mime = MimeTypes.For(path);
            int? width = null;
            int? height = null;
            if (MimeTypes.IsImage(mime)) {
                try {
                    using var stream = File.OpenRead(path);
                    using var bitmap =
                        new Avalonia.Media.Imaging.Bitmap(stream);
                    width = bitmap.PixelSize.Width;
                    height = bitmap.PixelSize.Height;
                } catch (Exception) {
                    // A picture whose size cannot be read is sent without one.
                }
            }

            await session.SendAttachment(path, mime, width, height);
        }
    }

    /// <summary>Whether spaces can be made and arranged.</summary>
    public bool CanManageSpaces => spacesEngine != null;

    /// <summary>Creates a space and opens it.</summary>
    public async Task CreateSpace(string name)
    {
        var id = await spacesEngine!.CreateSpace(name.Trim());
        OpenSpace(id);
    }

    public Task AddSpaceChild(string spaceId, string roomId) =>
        spacesEngine!.AddChild(spaceId, roomId);

    public Task RemoveSpaceChild(string spaceId, string roomId) =>
        spacesEngine!.RemoveChild(spaceId, roomId);

    public Task MoveSpaceChild(string spaceId, string roomId, bool first) =>
        spacesEngine!.MoveChild(spaceId, roomId, first);

    /// <summary>Creates a room and lists it in a space.</summary>
    public async Task CreateRoomInSpace(string spaceId, string name)
    {
        var id = await rooms!.CreateRoom(name.Trim(), false, []);
        await spacesEngine!.AddChild(spaceId, id);
    }

    /// <summary>Whether messages can be searched through the server.</summary>
    public bool CanSearchMessages => searchEngine != null;

    /// <summary>A page of the messages with a term, in one room or all of them.</summary>
    public async Task<SearchPage> SearchMessages(string term, string? roomId,
        string? from)
    {
        if (searchEngine == null)
            return new SearchPage([], null);
        var page = await searchEngine.Messages(term, roomId, from);
        var names = Store.Value.Rooms.ToDictionary(r => r.Id, r => r.Name);
        return page with {
            Results = [
                .. page.Results.Select(r =>
                    names.TryGetValue(r.RoomId, out var n)
                        ? r with {
                            RoomName = n
                        }
                        : r)
            ]
        };
    }

    /// <summary>Opens a chat at a message: the chat shows it as soon as it is loaded.</summary>
    public void OpenMessage(string roomId, string eventId)
    {
        if (Store.Value.SelectedRoomId != roomId)
            SelectRoom(roomId);
        Store.Update(s => s with {
            JumpToEventId = eventId
        });
    }

    /// <summary>A page of the shared media of a room (see <see cref="IChatEngine.SharedMedia"/>).</summary>
    public Task<SharedMediaPage> SharedMedia(string roomId, MediaKind kind,
        int offset, int want)
    {
        return chats == null
            ? Task.FromResult(new SharedMediaPage([], null))
            : chats.SharedMedia(roomId, kind, offset, want);
    }

    /// <summary>Whether this account can keep a sticker pack (the picker has a stickers tab).</summary>
    public bool CanStickers => stickersEngine != null;

    /// <summary>Reads my stickers and their groups from the account into the state.</summary>
    public async Task LoadStickers()
    {
        if (stickersEngine == null)
            return;
        var (stickers, groups) = await stickersEngine.Load();
        Store.Update(s => s with {
            Stickers = stickers,
            StickerGroups = groups
        });
    }

    /// <summary>Puts a picture file in my pack (in a group, when given), and gives the name it got.</summary>
    public async Task<string> AddSticker(string path, string? groupId = null)
    {
        var upload = ReadUpload(path);
        var code = await stickersEngine!.Add(upload, groupId);
        await LoadStickers();
        return code;
    }

    /// <summary>Puts the picture of a message in my pack, in a group.</summary>
    public async Task AddStickerFrom(TimelineItem item, string groupId)
    {
        var picture = item.Image ?? throw new EngineException(
            EngineErrorCode.Unsupported,
            "Not a picture.");
        if (!picture.Source.StartsWith("mxc://", StringComparison.Ordinal))
            throw new EngineException(EngineErrorCode.Unsupported,
                "A picture in a private room cannot be added without downloading it.");
        var mime = StickerPack.Mime(picture.FileName,
            MimeTypes.For(picture.FileName));
        await stickersEngine!.AddExisting(new Sticker(picture.FileName,
            picture.Source, mime,
            picture.Width, picture.Height), groupId);
        await LoadStickers();
    }

    private static StickerUpload ReadUpload(string path)
    {
        var name = Path.GetFileName(path);
        var mime = StickerPack.Check(name, MimeTypes.For(path),
            new FileInfo(path).Length);
        var data = File.ReadAllBytes(path);
        int? width = null;
        int? height = null;
        try {
            using var bitmap =
                new Avalonia.Media.Imaging.Bitmap(new MemoryStream(data));
            width = bitmap.PixelSize.Width;
            height = bitmap.PixelSize.Height;
        } catch (Exception) {
            // A picture whose size cannot be read is kept without one.
        }

        return new StickerUpload(name, mime, data, width, height);
    }

    /// <summary>Takes stickers out of my pack.</summary>
    public async Task RemoveStickers(IReadOnlyList<string> shortcodes)
    {
        await stickersEngine!.Remove(shortcodes);
        await LoadStickers();
    }

    /// <summary>Replaces my sticker groups.</summary>
    public async Task SetStickerGroups(IReadOnlyList<StickerGroup> groups)
    {
        await stickersEngine!.SetGroups(groups);
        Store.Update(s => s with {
            StickerGroups = groups
        });
    }

    /// <summary>Uploads a picture file to be the cover of a group.</summary>
    public Task<StickerIcon> UploadGroupIcon(string path)
    {
        return stickersEngine!.UploadGroupIcon(ReadUpload(path));
    }

    // The address of a built-in emoji's picture on the server. The picture is
    // uploaded the first time one is sent, and the address is kept: the sends
    // after that do not upload it again. A failed upload is not kept.
    private readonly Dictionary<string, Task<string>> builtinAddresses = [];

    private async Task<string> BuiltinAddress(string shortcode)
    {
        if (!builtinAddresses.TryGetValue(shortcode, out var address)) {
            var png = BuiltinStickers.Png(shortcode) ??
                      throw new EngineException(
                          EngineErrorCode.NotFound, "No such sticker.");
            address = stickersEngine!.UploadPicture(new StickerUpload(
                shortcode, "image/png", png, BuiltinStickers.Pixels,
                BuiltinStickers.Pixels));
            builtinAddresses[shortcode] = address;
        }

        try {
            return await address;
        } catch (Exception) {
            builtinAddresses.Remove(shortcode);
            throw;
        }
    }

    /// <summary>
    /// Sends one of my stickers to the open chat. It is a line of the chat at once, being sent, as a message is (the sdk keeps that line).
    /// </summary>
    public async Task SendSticker(string shortcode, bool builtin = false)
    {
        var open = chat ?? throw new EngineException(
            EngineErrorCode.NotFound, "No chat is open.");
        if (builtin) {
            var address = await BuiltinAddress(shortcode);
            await open.SendSticker(new Sticker(shortcode, address, "image/png",
                BuiltinStickers.Pixels, BuiltinStickers.Pixels));
            return;
        }

        var mine =
            Store.Value.Stickers.FirstOrDefault(s =>
                s.Shortcode == shortcode) ?? throw new EngineException(
                EngineErrorCode.NotFound, "No such sticker.");
        await open.SendSticker(mine);
    }

    /// <summary>Starts changing one of my messages: the composer takes its text, and the next send replaces it. Null cancels.</summary>
    public void StartEdit(TimelineItem? item)
    {
        Store.Update(s => s with {
            Editing = item,
            ReplyTo = null
        });
    }

    /// <summary>Pins a message of the open chat, or takes the pin away.</summary>
    public async Task SetMessagePinned(string itemId, bool pinned)
    {
        if (chat == null)
            return;
        try {
            await chat.SetPinned(itemId, pinned);
        } catch (Exception e) {
            Ops.Fail("pin message", e, itemId);
            ShowNotice(e.Message, NoticeKind.Error);
        }
    }

    /// <summary>The ids pinned in a room now; null when not known.</summary>
    public async Task<IReadOnlyList<string>?> FetchPinnedIds(string roomId)
    {
        if (chats == null)
            return null;
        try {
            return await chats.PinnedEvents(roomId);
        } catch (Exception e) {
            logger.Exception("AppController", e);
            return null;
        }
    }

    /// <summary>
    /// A pinned message of the open chat that is not among the lines loaded:
    /// asked for from the server; null when it cannot be had.
    /// </summary>
    public async Task<TimelineItem?> FetchPinned(string roomId,
        string eventId)
    {
        if (chats == null)
            return null;
        // The open chat of the room when it is ready; otherwise a session of
        // the room for this request, which is let go after it.
        var open = chat != null && Store.Value.SelectedRoomId == roomId
            ? chat
            : null;
        IChatSession? own = null;
        try {
            own = open == null ? await chats.Open(roomId) : null;
            return await (open ?? own)!.FetchEvent(eventId);
        } catch (EngineException e) {
            logger.Exception("AppController", e);
            return null;
        } finally {
            own?.Dispose();
        }
    }

    /// <summary>Removes one of my messages for everyone.</summary>
    public Task DeleteMessage(string itemId)
    {
        return chat == null ? Task.CompletedTask : chat.Delete(itemId);
    }

    /// <summary>Tries again to send a message that could not be sent.</summary>
    public Task ResendMessage(string itemId)
    {
        return chat == null ? Task.CompletedTask : chat.Resend(itemId);
    }

    /// <summary>Drops a message that could not be sent.</summary>
    public Task DiscardMessage(string itemId)
    {
        return chat == null ? Task.CompletedTask : chat.Discard(itemId);
    }

    /// <summary>Adds my reaction to a message, or takes it away.</summary>
    public Task ToggleReaction(string itemId, string key)
    {
        return chat == null
            ? Task.CompletedTask
            : chat.ToggleReaction(itemId, key);
    }

    /// <summary>Loads older messages of the open chat.</summary>
    public async Task<bool> LoadOlder()
    {
        return chat != null && await chat.LoadOlder();
    }

    private async Task OpenChat(string roomId)
    {
        var ticket = ++chatOpening;
        try {
            var session = await chats!.Open(roomId);
            // Another chat was chosen while this one was opening.
            if (ticket != chatOpening) {
                session.Dispose();
                return;
            }

            chat = session;
            session.Changed += items => Post(() => {
                if (ReferenceEquals(chat, session))
                    Store.Update(s => s with {
                        Timeline = items,
                        TimelineReady = true,
                        Rooms = WithRead(
                            WithPreview(s.Rooms, roomId, items), roomId),
                    });
            });
            session.TypingChanged += names => Post(() => {
                if (ReferenceEquals(chat, session))
                    Store.Update(s => s with {
                        Typing = names
                    });
            });
            var now = session.Items;
            Store.Update(s => s with {
                Timeline = now,
                TimelineReady = true,
                Rooms = WithRead(WithPreview(s.Rooms, roomId, now), roomId),
            });
            readRoom = roomId;
            readUpto = now.Count > 0 ? now[^1].Ts : 0;
            _ = Quietly(session.MarkRead);
        } catch (Exception e) {
            logger.Exception("AppController", e);
            // The chat stays empty; choosing it again tries again.
        }
    }

    /// <summary>
    /// The chat that is open stays read as messages come: its row is cleared at once, as when the room was chosen, and the receipt is sent
    /// when the list has an activity time newer than the one read already.
    /// </summary>
    private void KeepOpenChatRead()
    {
        var roomId = readRoom;
        var session = chat;
        if (roomId == null || session == null)
            return;
        var row = Store.Value.Rooms.FirstOrDefault(r => r.Id == roomId);
        if (row == null || (row.UnreadCount == 0 && !row.MarkedUnread))
            return;
        Store.Update(s => s with {
            Rooms = WithRead(s.Rooms, roomId)
        });
        if (row.LastActivityTs <= readUpto)
            return;
        var upto = row.LastActivityTs;
        readUpto = upto;
        _ = MarkOpenChatRead(session, roomId, upto);
    }

    /// <summary>The receipt of the open chat; a failure is logged, and the next update of the list tries again.</summary>
    private async Task MarkOpenChatRead(IChatSession session, string roomId,
        long upto)
    {
        if (await Quietly(session.MarkRead))
            return;
        if (readRoom == roomId && readUpto == upto)
            readUpto = 0;
    }

    /// <summary>
    /// The row of a room as read at once: its unread count and its mark go, before the engine has
    /// sent the receipt and the sync has come back with the same. The same list is kept when the room has nothing unread.
    /// </summary>
    public static IReadOnlyList<RoomSummary> WithRead(
        IReadOnlyList<RoomSummary> rooms,
        string roomId)
    {
        var index = -1;
        for (var i = 0; i < rooms.Count; i++) {
            if (rooms[i].Id == roomId)
                index = i;
        }

        if (index < 0 || (rooms[index].UnreadCount == 0 &&
                          !rooms[index].MarkedUnread))
            return rooms;
        var copy = rooms.ToList();
        copy[index] = copy[index] with {
            UnreadCount = 0,
            HighlightCount = 0,
            MarkedUnread = false,
        };
        return copy;
    }

    /// <summary>
    /// The engine does not always know the newest message of a room it has not opened; once the chat is open its own messages give the row's
    /// text and time, when the row has none.
    /// </summary>
    public static IReadOnlyList<RoomSummary> WithPreview(
        IReadOnlyList<RoomSummary> rooms,
        string roomId,
        IReadOnlyList<TimelineItem> items
    )
    {
        var last = items.LastOrDefault(i => !i.Sending
                                            && (i.Kind == TimelineKind.Message
                                                || (i.Kind ==
                                                    TimelineKind.Service
                                                    && i.Body !=
                                                    TimelineItem
                                                        .Undecryptable)));
        var index = -1;
        for (var i = 0; i < rooms.Count; i++) {
            if (rooms[i].Id == roomId)
                index = i;
        }

        if (last == null || index < 0 || rooms[index].LastActivityTs != 0)
            return rooms;
        var text = last.Body.Length > 0 ? last.Body
            : last.Image != null ? last.Image.FileName
            : last.File?.Name;
        var copy = rooms.ToList();
        copy[index] = copy[index] with {
            LastMessage = text,
            LastSender = last.IsOwn || last.Kind == TimelineKind.Service
                ? null
                : last.SenderName,
            LastIsLine = last.Kind == TimelineKind.Service,
            LastActivityTs = last.Ts,
        };
        return Order(copy);
    }

    private void CloseChat()
    {
        chatOpening++;
        chat?.Dispose();
        typingSent = false;
        chat = null;
        readRoom = null;
        readUpto = 0;
    }

    /// <summary>Changes the preferences and keeps them.</summary>
    public void SetPreferences(Func<Preferences, Preferences> change)
    {
        var before = Store.Value.Prefs;
        var after = change(before);
        // The fonts are set before the store changes, so that the pages it
        // wakes up draw with them.
        if (Ui.Appearance.Fonts.Differs(before, after))
            Ui.Appearance.Fonts.Use(after);
        Store.Update(s => s with {
            Prefs = change(s.Prefs)
        });
        SavePreferences();
    }

    /// <summary>
    /// Starts the app again, for a setting the window backend reads only before it opens; null where the platform cannot. The
    /// preferences are written out first, so that the new process reads the one just chosen.
    /// </summary>
    public Func<Task>? Restart { get; set; }

    /// <summary>Writes the preferences out now, for a restart that has to read them at once.</summary>
    public Task SavePreferencesNow()
    {
        return preferences == null
            ? Task.CompletedTask
            : Quietly(() => preferences.Save(Store.Value.Prefs));
    }

    /// <summary>The provider that translates now, or null when translation is off (or its provider was deleted).</summary>
    public TranslationProvider? ActiveTranslationProvider {
        get {
            var prefs = Store.Value.Prefs;
            return prefs.TranslationProviderId == null
                ? null
                : prefs.TranslationProviders.FirstOrDefault(p =>
                    p.Id == prefs.TranslationProviderId);
        }
    }

    /// <summary>Whether a text message can be translated: a provider is chosen and the app can reach it.</summary>
    public bool CanTranslate =>
        translator != null && ActiveTranslationProvider != null;

    /// <summary>
    /// Translates <paramref name="text"/> into <paramref name="target"/>; null when it is already in that language. By hand
    /// (<paramref name="auto"/> false) it always asks the provider; automatically it reads what was translated before first. Either way a
    /// new translation is remembered, replacing the old one. Fails with a <see cref="TranslationException"/>.
    /// </summary>
    public async Task<string?> Translate(string text, string target,
        bool auto)
    {
        var provider = ActiveTranslationProvider;
        if (translator == null || provider == null)
            throw new TranslationException(this.T("translation.error"));
        if (auto && translationCache != null) {
            var hit = await Quietly(() =>
                translationCache.Get(text, target));
            // A cached copy equal to the original records that the message is in the target language already.
            if (hit != null)
                return hit == text ? null : hit;
        }

        var result = await translator.Translate(text, provider, target);
        if (translationCache != null)
            _ = Quietly(async () => {
                await translationCache.Set(text, target, result ?? text);
                return true;
            });
        return result;
    }

    /// <summary>
    /// Draws the interface at <paramref name="scale"/> without keeping it: it goes back by itself after <see cref="ZoomTrialTime"/> unless
    /// <see cref="KeepZoom"/> is called. The size already kept ends any trial.
    /// </summary>
    public void TryZoom(double scale)
    {
        var from = Store.Value.Prefs.UiScale;
        StopZoomTimer();
        if (scale == from) {
            Store.Update(s => s with {
                ZoomTrial = null
            });
            return;
        }

        var until = time.GetUtcNow() + ZoomTrialTime;
        Store.Update(s => s with {
            ZoomTrial = new ZoomTrial(from, scale, until)
        });
        zoomTimer = time.CreateTimer(
            _ => Post(() => Store.Update(s => s with {
                ZoomTrial = null
            })),
            null,
            ZoomTrialTime,
            Timeout.InfiniteTimeSpan
        );
    }

    /// <summary>Keeps the size being tried: it is saved as the preference.</summary>
    public void KeepZoom()
    {
        var trial = Store.Value.ZoomTrial;
        if (trial == null)
            return;
        StopZoomTimer();
        Store.Update(s => s with {
            ZoomTrial = null
        });
        SetPreferences(p => p with {
            UiScale = trial.To
        });
    }

    /// <summary>Goes back to the size that was kept.</summary>
    public void RevertZoom()
    {
        StopZoomTimer();
        Store.Update(s => s with {
            ZoomTrial = null
        });
    }

    private void StopZoomTimer()
    {
        zoomTimer?.Dispose();
        zoomTimer = null;
    }

    // Signing in and registering end the same way: keep the session, remember the server.
    private async Task SignIn(string homeserver, Func<Task<Session>> start)
    {
        Store.Update(s => s with {
            Auth = AuthStatus.SigningIn,
            AuthError = null,
            AuthErrorCode = null,
        });
        try {
            var session = await start();
            await sessions.Save(session);
            Store.Update(s => s with {
                Auth = AuthStatus.SignedIn,
                UserId = session.UserId,
                Homeserver = session.Homeserver,
            });
            StartRooms();
            RememberHomeserver(homeserver);
        } catch (Exception e) {
            logger.Exception("AppController", e);
            SignedOut(e.Message, (e as EngineException)?.Code);
        }
    }

    // Offered again the next time the sign-in screen is shown (after signing out, or on another account).
    private void RememberHomeserver(string homeserver)
    {
        var typed = homeserver.Trim();
        if (Store.Value.Prefs.LastHomeserver != typed) {
            Store.Update(s => s with {
                Prefs = s.Prefs with {
                    LastHomeserver = typed
                }
            });
            SavePreferences();
        }
    }

    /// <summary>Fetches the file of a message to disk and gives its path; null when it cannot be fetched.</summary>
    public async Task<string?> DownloadFile(FileAttachment file)
    {
        if (media == null || file.Source.Length == 0)
            return null;
        return await media.Download(file.Source, file.Name, file.Mime);
    }

    /// <summary>Makes a picture file my picture. Failures are <see cref="EngineException"/>.</summary>
    public async Task SetAvatar(string path)
    {
        var data = await File.ReadAllBytesAsync(path);
        await profiles!.SetAvatar(MimeTypes.For(path), data);
        await LoadProfile();
    }

    /// <summary>Makes a picture file the picture of a group.</summary>
    public async Task SetRoomAvatar(string roomId, string path)
    {
        var data = await File.ReadAllBytesAsync(path);
        await rooms!.SetRoomAvatar(roomId, MimeTypes.For(path), data);
    }

    /// <summary>Sets my status line; the profile shows it at once. Failures are <see cref="EngineException"/>.</summary>
    public async Task SetStatus(string status)
    {
        var trimmed = status.Trim();
        await profiles!.SetStatus(trimmed);
        Store.Update(s => s with {
            Profile = s.Profile == null
                ? null
                : s.Profile with {
                    Status = trimmed.Length == 0 ? null : trimmed
                }
        });
        Remember();
    }

    /// <summary>Changes my name; the profile shows the new one at once. Failures are <see cref="EngineException"/>.</summary>
    public async Task SetDisplayName(string name)
    {
        var trimmed = name.Trim();
        await profiles!.SetDisplayName(trimmed);
        Store.Update(s => s with {
            Profile = s.Profile == null
                ? null
                : s.Profile with {
                    DisplayName = trimmed
                }
        });
        Remember();
    }

    private async Task LoadProfile()
    {
        if (profiles == null)
            return;
        try {
            var profile = await profiles.Load();
            Post(() => {
                Store.Update(s => s with {
                    Profile = profile
                });
                Remember();
            });
        } catch (Exception e) {
            logger.Exception("AppController", e);
            // The name stays what it was until the next sign-in.
        }
    }

    // The name and the picture of the account are kept on this device, so
    // that they show at once the next time the app starts for the same account.
    private void Remember()
    {
        var profile = Store.Value.Profile;
        if (profile == null || profile == Store.Value.Prefs.CachedProfile)
            return;
        SetPreferences(p => p with {
            CachedProfile = profile
        });
    }

    // Shown until the server's name and picture come, when they were kept for this account.
    private void ShowCachedProfile()
    {
        var cached = Store.Value.Prefs.CachedProfile;
        if (Store.Value.Profile != null || cached == null ||
            cached.UserId != Store.Value.UserId)
            return;
        Store.Update(s => s with {
            Profile = cached
        });
    }

    // Right after sign-in the SDK has not found the keys of the account yet: the state is asked a few times.
    private async Task WatchSecurity()
    {
        for (var i = 0; i < 6; i++) {
            await RefreshSecurity();
            if (Store.Value.Security != SecurityState.Unavailable
                && Store.Value.Security != SecurityState.NeedsSetup)
                return;
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }

    private async Task ListenForVerification()
    {
        if (verification == null)
            return;
        if (!verifyHooked) {
            verifyHooked = true;
            verification.Changed += next => Post(() => Store.Update(s =>
                s with {
                    Verification = VerifyFlow.After(s.Verification, next)
                }));
        }

        await Quietly(verification.Listen);
    }

    private void StartRooms()
    {
        ShowCachedProfile();
        _ = LoadProfile();
        _ = WatchSecurity();
        _ = ListenForVerification();
        _ = ListenForCalls();
        if (rooms == null)
            return;
        if (!roomsHooked) {
            roomsHooked = true;
            rooms.RoomsChanged += list => Post(() => {
                var before = Store.Value.Rooms;
                Store.Update(s => s with {
                    Rooms = Order(list)
                });
                Announce(before, Store.Value.Rooms);
                KeepOpenChatRead();
                if (Store.Value is
                    { SyncState: SyncState.Syncing, RoomsSettled: false })
                    Settle(false);
            });
            rooms.SyncChanged += state => Post(() => {
                Store.Update(s => s with {
                    SyncState = state
                });
                if (state == SyncState.Syncing && !Store.Value.RoomsSettled)
                    Settle(true);
            });
        }

        _ = Quietly(rooms.StartSync);
    }

    private CancellationTokenSource? settleQuiet;
    private CancellationTokenSource? settleCap;

    /// <summary>The first load is over when the list has been still for 700 ms once syncing, or after 6 s at most.</summary>
    private void Settle(bool start)
    {
        settleQuiet?.Cancel();
        settleQuiet = new CancellationTokenSource();
        _ = SettleAfter(TimeSpan.FromMilliseconds(700), settleQuiet.Token);
        if (start && settleCap == null) {
            settleCap = new CancellationTokenSource();
            _ = SettleAfter(TimeSpan.FromSeconds(6), settleCap.Token);
        }
    }

    private void Unsettle()
    {
        settleQuiet?.Cancel();
        settleCap?.Cancel();
        settleQuiet = null;
        settleCap = null;
    }

    private async Task SettleAfter(TimeSpan wait, CancellationToken token)
    {
        try {
            await Task.Delay(wait, time, token);
        } catch (OperationCanceledException) {
            return;
        }

        Post(() => {
            if (!Store.Value.RoomsSettled)
                Store.Update(s => s with {
                    RoomsSettled = true
                });
        });
    }

    /// <summary>
    /// Tells of the messages that came in since the list was last seen: a chat whose unread count went up, that is not muted. The first list (the
    /// start-up) and a chat not known before are not announced.
    /// </summary>
    private void Announce(IReadOnlyList<RoomSummary> before,
        IReadOnlyList<RoomSummary> now)
    {
        var prefs = Store.Value.Prefs;
        if (notifier == null || !prefs.Notifications || before.Count == 0)
            return;
        var known = before.ToDictionary(r => r.Id);
        var locale = Store.Value.Locale;
        foreach (var room in now) {
            if (room.Muted || room.Invite || room.UnreadCount == 0
                || !known.TryGetValue(room.Id, out var was) ||
                room.UnreadCount <= was.UnreadCount)
                continue;
            var text = room.LastMessage == null
                ? ""
                : string.Join(" ",
                    room.LastMessage.Split((char[]?)null,
                        StringSplitOptions.RemoveEmptyEntries));
            var body = !prefs.NotificationPreview || text.Length == 0
                ? I18n.Strings.T(locale, "notif.new")
                : room.LastSender is { Length: > 0 } who && !room.IsDirect
                    ? $"{who}: {text}"
                    : text;
            notifier.Notify(new Notification(room.Id, room.Name, body,
                Store.Value.SelectedRoomId == room.Id));
        }
    }

    private void Post(Action change)
    {
        if (context == null)
            change();
        else
            context.Post(_ => change(), null);
    }

    /// <summary>Invitations first, then the pinned chats, then the latest activity first (<c>compareRooms</c>).</summary>
    public static IReadOnlyList<RoomSummary> Order(
        IEnumerable<RoomSummary> list)
    {
        // A list that is in order already (the engine keeps its own so) is
        // what a sort would give back, and is not sorted or copied again.
        if (list is IReadOnlyList<RoomSummary> ready && InOrder(ready))
            return ready;
        return list.OrderByDescending(r => r.Invite)
            .ThenByDescending(r => r.Pinned)
            .ThenByDescending(r => r.LastActivityTs)
            .ToList();
    }

    private static bool InOrder(IReadOnlyList<RoomSummary> list)
    {
        for (var i = 1; i < list.Count; i++) {
            var before = list[i - 1];
            var room = list[i];
            if (room.Invite && !before.Invite)
                return false;
            if (room.Invite != before.Invite)
                continue;
            if (room.Pinned && !before.Pinned)
                return false;
            if (room.Pinned == before.Pinned &&
                room.LastActivityTs > before.LastActivityTs)
                return false;
        }

        return true;
    }

    private void SignedOut(string? error = null, EngineErrorCode? code = null)
    {
        if (error != null)
            logger.Error($"Signed out with an error ({code}): {error}");
        Unsettle();
        Store.Update(s => s with {
            Rooms = [],
            RoomsSettled = false,
            TimelineReady = false,
            RoomInfoOpen = false,
            Details = null,
            Profile = null,
            SidebarPage = SidebarPage.Chats,
            SyncState = SyncState.Stopped,
            Security = SecurityState.Unavailable,
            Verification = null,
            Call = null,
            Joining = [],
            JoinError = null,
            SelectedRoomId = null,
            Auth = AuthStatus.SignedOut,
            AuthError = error,
            AuthErrorCode = code,
            OAuthWaiting = false,
            UserId = null,
            Homeserver = null,
        });
    }

    // A preference that cannot be saved is not worth stopping for: it is what the person has set until the app is closed.
    private void SavePreferences()
    {
        if (preferences == null)
            return;
        var now = Store.Value.Prefs;
        _ = Quietly(() => preferences.Save(now));
    }

    private static async Task<T?> Quietly<T>(Func<Task<T>> run)
    {
        try {
            return await run();
        } catch (Exception e) {
            logger.Error(e.Message);
            return default;
        }
    }

    private static async Task<bool> Quietly(Func<Task> run)
    {
        try {
            await run();
            return true;
        } catch (Exception e) {
            logger.Error(e.Message);
            return false;
        }
    }
}
