using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Core.Theming;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Chat.Messages;
using OhMatrix.Core.Ui.Support;
using OhMatrix.Core.Ui.Widgets;

namespace OhMatrix.Core.Ui.Chat;

public sealed partial class ChatPane {
    private sealed class MessageEntry(TimelineItem item) {
        public TimelineItem Item = item;
        public int Index;
        public bool Above;
        public bool Below;
        public bool StickAbove;
        public bool StickBelow;
        public bool NewSender;
        public MessageView? View;
        public Control? Container;
    }

    private sealed class MessageView {
        // The 10 at each side belongs to the row, so that its tint reaches
        // the edges of the chat.
        public readonly Border Root = new() {
            Padding = new Thickness(10, 0)
        };

        public Border? Frame;
        public StackPanel? Column;
        public Bubble? Bubble;
        public Control? Reactions;
        public Border? SelectionMark;
        public TimelineItem? Shown;
        public bool Above;
        public bool Below;
        public bool StickAbove;
        public bool StickBelow;
        public Border? AvatarSlot;
        public (string Id, string? Picture) AvatarOf;
        public int Presentation = -1;
        public bool Selecting;
        public bool Chosen;
        public bool Pinned;
    }

    private readonly ObservableCollection<MessageEntry> messageEntries = [];
    private readonly Dictionary<string, MessageEntry> messagesById = [];
    private readonly Dictionary<Control, MessageEntry> containers = [];
    private readonly HashSet<MessageEntry> realizedMessages = [];
    private readonly Dictionary<string, string> memberNames = [];
    private IReadOnlyList<RoomMemberInfo>? indexedMembers;
    private ColorTokens? messageColors;
    private int messageFont = -1;
    private string? messageLocale;
    private bool messageAccent;
    private string? messagePins;
    private string? messageTranslation;
    private bool messageGroup;
    private DateTime messageDay;
    private int presentationVersion;
    private int roomVersion;
    private int scrollVersion;
    private bool updatingMessages;
    private bool messagesDirty;
    private bool adjustingScroll;
    private bool historyStart;
    private bool scrollInputPending;
    private int scrollInputVersion;
    private double bubbleWidth;

    private sealed record ScrollAnchor(string Id, double Y);

    static ChatPane()
    {
        ThemeScope.ColorsProperty.Changed.AddClassHandler<ChatPane>((pane, _) =>
            pane.Apply());
    }

    private void InitializeMessages()
    {
        scroller.AddHandler(PointerWheelChangedEvent, (_, _) => ScrollInput(),
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        scroller.AddHandler(PointerPressedEvent, (_, e) => {
            ScrollInput();
            // A press anywhere in the list ends the selection of the text of
            // a bubble, unless it is on that text.
            foreach (var entry in realizedMessages) {
                var bubble = entry.View?.Bubble;
                if (bubble == null)
                    continue;
                bubble.ClearTextSelection(e.GetPosition(bubble));
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        scroller.AddHandler(PointerMovedEvent, (_, e) => {
            if (e.GetCurrentPoint(scroller).Properties.IsLeftButtonPressed)
                ScrollInput();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        scroller.AddHandler(KeyDownEvent, (_, _) => ScrollInput(),
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        list.ItemsPanel = new FuncTemplate<Panel?>(() =>
            new VirtualizingStackPanel {
                CacheLength = 0.5
            });
        list.ItemTemplate = new FuncDataTemplate<MessageEntry>((entry, _) =>
                entry == null ? null : RealizeMessage(entry),
            supportsRecycling: false);
        list.ItemsSource = messageEntries;
        list.ContainerPrepared += (_, e) => {
            if (e.Index >= 0 && e.Index < messageEntries.Count) {
                var entry = messageEntries[e.Index];
                entry.Container = e.Container;
                containers[e.Container] = entry;
            }
        };
        list.ContainerClearing += (_, e) => {
            if (!containers.Remove(e.Container, out var entry) ||
                !ReferenceEquals(entry.Container, e.Container))
                return;
            var frame = entry.View?.Frame;
            if (frame != null &&
                rowsById.TryGetValue(entry.Item.Id, out var current) &&
                ReferenceEquals(frame, current))
                rowsById.Remove(entry.Item.Id);
            realizedMessages.Remove(entry);
            entry.Container = null;
            entry.View = null;
        };
    }

    // Whether the open room is a group. The room is looked for again when
    // the snapshot of the rooms or the open room changes (its summary can
    // arrive after it is selected, and IsDirect can change); a room that is
    // not there yet is not remembered.
    private IReadOnlyList<RoomSummary>? groupRooms;
    private string? groupRoomId;
    private bool cachedIsGroup;

    private bool IsGroup(AppState state)
    {
        if (ReferenceEquals(groupRooms, state.Rooms) &&
            groupRoomId == state.SelectedRoomId)
            return cachedIsGroup;
        var room = state.Rooms.FirstOrDefault(r =>
            r.Id == state.SelectedRoomId);
        cachedIsGroup = room is { IsDirect: false };
        if (room == null) {
            groupRooms = null;
            groupRoomId = null;
        } else {
            groupRooms = state.Rooms;
            groupRoomId = state.SelectedRoomId;
        }

        return cachedIsGroup;
    }

    private bool MessagePresentationChanged(AppState state, ColorTokens colors)
    {
        return shownRoom != state.SelectedRoomId || messageColors != colors ||
               messageLocale != state.Locale ||
               messageFont != Fonts.Version ||
               messageAccent != state.Prefs.OwnBubbleAccent ||
               messagePins != PinKey() ||
               messageTranslation != TranslationKey(state.Prefs) ||
               messageGroup != IsGroup(state) ||
               !ReferenceEquals(indexedMembers, state.Details?.Members) ||
               messageDay != time.GetUtcNow().LocalDateTime.Date;
    }

    // A request that comes while a refresh runs (the store is changed from
    // inside it) only marks it; the refresh is run again, from the newest
    // state, when the one in progress is over.
    private void RefreshMessages()
    {
        if (updatingMessages) {
            messagesDirty = true;
            return;
        }

        do {
            messagesDirty = false;
            RefreshMessagesOnce();
        } while (messagesDirty);
    }

    private void RefreshMessagesOnce()
    {
        updatingMessages = true;
        try {
            var state = controller.Store.Value;
            var colors = ThemeScope.GetColors(this);
            var roomChanged = shownRoom != state.SelectedRoomId;
            var changed = !ReferenceEquals(shownItems, state.Timeline);
            var anchor = !roomChanged && !stickToBottom
                ? CaptureAnchor()
                : null;
            var presentation = MessagePresentationChanged(state, colors);
            if (roomChanged) {
                // The bar of the pinned messages starts at the newest again.
                pinnedAt = 0;
                roomVersion++;
                ClearRevealNotice();
                scrollVersion++;
                lastSeenId = null;
                highlightId = null;
                newWhileAway = 0;
                stickToBottom = true;
                loadingOlder = false;
                historyStart = false;
                olderTimer?.Dispose();
                ShowOlder(false);
                messagesById.Clear();
                rowsById.Clear();
                messageEntries.Clear();
                containers.Clear();
                realizedMessages.Clear();
                ForgetFailures();
            }

            if (roomChanged ||
                !ReferenceEquals(indexedMembers, state.Details?.Members)) {
                indexedMembers = state.Details?.Members;
                memberNames.Clear();
                if (indexedMembers != null) {
                    foreach (var member in indexedMembers)
                        memberNames.TryAdd(member.UserId, member.Name);
                }
            }

            shownRoom = state.SelectedRoomId;
            shownItems = state.Timeline;
            messageColors = colors;
            messageLocale = state.Locale;
            messageFont = Fonts.Version;
            messageAccent = state.Prefs.OwnBubbleAccent;
            messagePins = PinKey();
            messageTranslation = TranslationKey(state.Prefs);
            messageGroup = IsGroup(state);
            messageDay = time.GetUtcNow().LocalDateTime.Date;
            bubbleWidth = MessageWidth();
            if (presentation)
                presentationVersion++;

            if (changed || roomChanged)
                ReconcileMessages(state.Timeline);
            foreach (var entry in realizedMessages.ToArray())
                UpdateMessage(entry);
            BuildHeader(colors, state);
            if (changed || roomChanged) {
                var last = state.Timeline.LastOrDefault();
                if (lastSeenId != null && last != null &&
                    last.Id != lastSeenId && !last.IsOwn && !stickToBottom)
                    newWhileAway++;
                lastSeenId = last?.Id;
            }

            ShowLatest();
            var target = state.JumpToEventId;
            if (target != null && state.TimelineReady) {
                controller.Store.Update(s => s with {
                    JumpToEventId = null
                });
                stickToBottom = false;
                _ = Reveal(target);
            } else if (searching && (changed || roomChanged || presentation)) {
                Search();
            } else if (stickToBottom) {
                ScrollToEnd();
            } else if (anchor != null) {
                RestoreAnchor(anchor);
            }
        } finally {
            updatingMessages = false;
        }
    }

    private void ReconcileMessages(IReadOnlyList<TimelineItem> items)
    {
        var wanted = new List<MessageEntry>(items.Count);
        var ids = new HashSet<string>();
        for (var i = 0; i < items.Count; i++) {
            var item = items[i];
            if (item.Kind == TimelineKind.Date &&
                (i + 1 == items.Count ||
                 items[i + 1].Kind == TimelineKind.Date))
                continue;
            ids.Add(item.Id);
            if (!messagesById.TryGetValue(item.Id, out var entry)) {
                entry = new MessageEntry(item);
                messagesById.Add(item.Id, entry);
            }

            entry.Item = item;
            entry.Index = wanted.Count;
            entry.Above = i > 0 && SameRun(items[i - 1], item);
            entry.Below = i + 1 < items.Count && SameRun(item, items[i + 1]);
            // Only plain text bubbles stick to their neighbours by the corners.
            entry.StickAbove =
                entry.Above && Plain(items[i - 1]) && Plain(item);
            entry.StickBelow =
                entry.Below && Plain(item) && Plain(items[i + 1]);
            // Under a bubble of someone else the gap is tripled.
            entry.NewSender =
                i > 0 && items[i - 1].Kind == TimelineKind.Message &&
                item.Kind == TimelineKind.Message &&
                items[i - 1].SenderId != item.SenderId &&
                SameDay(items[i - 1].Ts, item.Ts);
            wanted.Add(entry);
        }

        for (var i = messageEntries.Count - 1; i >= 0; i--) {
            if (!ids.Contains(messageEntries[i].Item.Id)) {
                realizedMessages.Remove(messageEntries[i]);
                messagesById.Remove(messageEntries[i].Item.Id);
                rowsById.Remove(messageEntries[i].Item.Id);
                messageEntries.RemoveAt(i);
            }
        }

        var present = messageEntries.ToHashSet();
        var positions = new Dictionary<MessageEntry, int>();
        for (var i = 0; i < messageEntries.Count; i++)
            positions[messageEntries[i]] = i;
        for (var i = 0; i < wanted.Count; i++) {
            if (i < messageEntries.Count && messageEntries[i] == wanted[i])
                continue;
            if (present.Contains(wanted[i])) {
                var from = positions[wanted[i]];
                messageEntries.Move(from, i);
                for (var j = Math.Min(from, i); j <= Math.Max(from, i); j++)
                    positions[messageEntries[j]] = j;
            } else {
                messageEntries.Insert(i, wanted[i]);
                for (var j = i; j < messageEntries.Count; j++)
                    positions[messageEntries[j]] = j;
            }
        }
    }

    private Control RealizeMessage(MessageEntry entry)
    {
        if (entry.View == null) {
            entry.View = new MessageView();
            realizedMessages.Add(entry);
            entry.View.Root.PointerPressed += (_, e) => {
                if (!Selecting || entry.Item.Kind != TimelineKind.Message)
                    return;
                e.Handled = true;
                ToggleChosen(entry.Item.Id);
            };
        }

        UpdateMessage(entry);
        return entry.View.Root;
    }

    private void UpdateMessage(MessageEntry entry)
    {
        var view = entry.View!;
        var item = entry.Item;
        var old = view.Shown;
        var colors = messageColors;
        var presentation = view.Presentation != presentationVersion;
        if (old == null || old.Kind != item.Kind) {
            rowsById.Remove(item.Id);
            view.Root.Child = null;
            view.Bubble = null;
            view.Reactions = null;
            view.Column = null;
            view.SelectionMark = null;
            if (item.Kind == TimelineKind.Message) {
                view.Column = new StackPanel();
                // The frame's border of 2 is for the mark of a found message; the
                // margin takes it back, so the bubble sits where the row puts it.
                view.Frame = new Border {
                    Child = view.Column,
                    CornerRadius = new CornerRadius(Radius.Bubble + 2),
                    BorderThickness = new Thickness(2),
                    BorderBrush = Brushes.Transparent,
                    Margin = new Thickness(-2),
                };
                view.SelectionMark = (Border)SelectMark(colors, false);
                // The columns: the choosing mark, the avatar of a group's
                // message (or the room kept for it), and the bubble.
                view.AvatarSlot = new Border {
                    Width = 0,
                    VerticalAlignment = VerticalAlignment.Bottom,
                };
                var grid = new Grid {
                    ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*")
                };
                Grid.SetColumn(view.AvatarSlot, 1);
                Grid.SetColumn(view.Frame, 2);
                grid.Children.Add(view.SelectionMark);
                grid.Children.Add(view.AvatarSlot);
                grid.Children.Add(view.Frame);
                view.Root.Child = grid;
            } else {
                view.Frame = (Border)DateChip(colors, "");
                view.Root.Child = view.Frame;
            }
        }

        if (item.Kind != TimelineKind.Message) {
            if (old == null || old.Kind != item.Kind || old.Body != item.Body ||
                old.Ts != item.Ts || presentation) {
                var text = (TextBlock)view.Frame!.Child!;
                text.Text = item.Kind == TimelineKind.Date
                    ? Format.DayLabel(item.Ts, time.GetUtcNow(), messageLocale!,
                        key => controller.T(key))
                    : item.Body == TimelineItem.Undecryptable
                        ? controller.T("undecryptable")
                        : item.Body;
                text.Foreground = new SolidColorBrush(colors.ServiceChipText);
                view.Frame.Background = new SolidColorBrush(colors.ServiceChip);
            }

            view.Root.Background = Brushes.Transparent;
            view.Root.Cursor = null;
            view.Shown = item;
            view.Presentation = presentationVersion;
            return;
        }

        var contentChanged = old == null || !SameContent(old, item);
        var pinned = IsPinned(item);
        var appearance = contentChanged || presentation || old == null ||
                         view.Pinned != pinned ||
                         !SameMetadata(old, item) ||
                         view.StickAbove != entry.StickAbove ||
                         view.StickBelow != entry.StickBelow ||
                         view.Above != entry.Above ||
                         view.Below != entry.Below;
        var reactionsChanged = old == null || old.Kind != item.Kind ||
                               presentation || old.IsOwn != item.IsOwn ||
                               !old.Reactions.SequenceEqual(item.Reactions);
        if (!appearance && !reactionsChanged && view.Selecting == Selecting &&
            view.Chosen == chosen.Contains(item.Id)) {
            view.Shown = item;
            return;
        }

        if (view.Bubble == null || contentChanged) {
            var bubble = MakeBubble(entry, colors);
            if (view.Bubble == null)
                view.Column!.Children.Insert(0, bubble);
            else
                view.Column!.Children[0] = bubble;
            view.Bubble = bubble;
            ShowTranslation(entry);
        } else if (appearance) {
            view.Bubble.UpdatePresentation(colors,
                Format.Clock(item.Ts, messageLocale!), item.IsOwn,
                messageGroup && !entry.Above ? item.SenderName : null,
                item.SenderId, entry.StickAbove, entry.StickBelow,
                item.Sending, item.Failed,
                item.Edited ? controller.T("edited") : null, messageAccent,
                item.Read, ReadLabel(item), pinned);
        }

        var column = view.Column!;
        column.MaxWidth = bubbleWidth;
        column.HorizontalAlignment = item.IsOwn
            ? HorizontalAlignment.Right
            : HorizontalAlignment.Left;
        column.Margin = new Thickness(0, entry.NewSender ? 6 : 2, 0, 0);
        UpdateAvatar(view, item, entry);
        view.Frame!.HorizontalAlignment = column.HorizontalAlignment;
        if (reactionsChanged) {
            if (view.Reactions != null)
                column.Children.Remove(view.Reactions);
            view.Reactions = item.Reactions.Count > 0
                ? Chips(colors, item, messageAccent)
                : null;
            if (view.Reactions != null)
                column.Children.Add(view.Reactions);
        }

        UpdateSelection(entry, colors);
        rowsById[item.Id] = view.Frame;
        PaintMessage(item.Id, view.Frame, colors);
        view.Shown = item;
        view.Above = entry.Above;
        view.Below = entry.Below;
        view.StickAbove = entry.StickAbove;
        view.StickBelow = entry.StickBelow;
        view.Pinned = pinned;
        view.Presentation = presentationVersion;
        AutoTranslate(entry);
    }

    private Bubble MakeBubble(MessageEntry entry, ColorTokens colors)
    {
        var item = entry.Item;
        var bubble = new Bubble(new BubbleParams {
            Colors = colors,
            Text = item.Body,
            Time = Format.Clock(item.Ts, messageLocale!),
            Own = item.IsOwn,
            SenderName = messageGroup && !entry.Above ? item.SenderName : null,
            SenderId = item.SenderId,
            StuckAbove = entry.StickAbove,
            StuckBelow = entry.StickBelow,
            Sending = item.Sending,
            Failed = item.Failed,
            EditedLabel = item.Edited ? controller.T("edited") : null,
            Accent = messageAccent,
            // A photo that is quoted is called "Photo", as in the React Native app.
            Reply = item.Reply is { IsImage: true } quoted
                ? quoted with {
                    Preview = controller.T("photo")
                }
                : item.Reply,
            Image = item.Image,
            Pictures = controller.Pictures,
            File = item.File,
            OpenImage = image => OpenViewer(entry.Item, image),
            Formatted = item.FormattedBody,
            Read = item.Read,
            Pinned = IsPinned(item),
            ReadLabel = ReadLabel(item),
            OpenFile = OpenFile,
            Preview = controller.LinkPreview,
            Fetch = controller.DownloadFile
        });
        var quote = bubble.Quote;
        if (quote != null) {
            quote.Cursor = new Cursor(StandardCursorType.Hand);
            quote.PointerPressed += (_, e) => {
                var quoted = entry.Item.Reply?.EventId;
                if (!e.GetCurrentPoint(quote).Properties.IsLeftButtonPressed ||
                    quoted == null)
                    return;
                e.Handled = true;
                _ = Reveal(quoted);
            };
        }

        // A right press opens the message's menu wherever it lands, the text
        // included: the text takes the press for its own selection, so it is
        // taken on the way down. Its own menu, the white one of the theme, is
        // asked for by the context request, which is stopped here as well.
        bubble.AddHandler(InputElement.PointerPressedEvent,
            (object? _, PointerPressedEventArgs e) => {
                if (!e.GetCurrentPoint(bubble).Properties.IsRightButtonPressed)
                    return;
                e.Handled = true;
                OpenActions(bubble, entry.Item,
                    e.GetPosition(TopLevel.GetTopLevel(bubble)));
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        bubble.AddHandler(InputElement.ContextRequestedEvent,
            (object? _, ContextRequestedEventArgs e) => e.Handled = true,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        return bubble;
    }

    private string? ReadLabel(TimelineItem item)
    {
        if (!item.IsOwn || !item.Read || item.Sending || item.Failed)
            return null;
        return item.ReadBy.Count > 0
            ? controller.T("readBy", ("names", string.Join(", ",
                item.ReadBy.Select(NameOfUser))))
            : controller.T("read");
    }

    private static bool SameContent(TimelineItem a, TimelineItem b) =>
        a.Kind == b.Kind && a.Body == b.Body &&
        a.FormattedBody == b.FormattedBody && a.Reply == b.Reply &&
        a.Image == b.Image && a.File == b.File;

    private static bool SameMetadata(TimelineItem a, TimelineItem b) =>
        a.Ts == b.Ts && a.IsOwn == b.IsOwn && a.SenderName == b.SenderName &&
        a.SenderAvatar == b.SenderAvatar &&
        a.SenderId == b.SenderId && a.Sending == b.Sending &&
        a.Failed == b.Failed && a.Edited == b.Edited && a.Read == b.Read &&
        a.ReadBy.SequenceEqual(b.ReadBy);

    private void RefreshSelection()
    {
        var colors = ThemeScope.GetColors(this);
        foreach (var entry in realizedMessages) {
            if (entry.View?.Column != null)
                UpdateSelection(entry, colors);
        }
    }

    private void UpdateSelection(MessageEntry entry, ColorTokens colors)
    {
        var view = entry.View!;
        var mark = view.SelectionMark!;
        view.Selecting = Selecting;
        view.Chosen = chosen.Contains(entry.Item.Id);
        var selected = Selecting && view.Chosen;
        ShadeRow(entry, selected, colors);
        view.Root.Cursor = Selecting
            ? new Cursor(StandardCursorType.Hand)
            : null;
        view.Frame!.IsHitTestVisible = !Selecting;
        mark.IsVisible = Selecting;
        mark.BorderBrush = new SolidColorBrush(selected
            ? colors.Accent
            : colors.TextTertiary);
        mark.Background = selected
            ? new SolidColorBrush(colors.Accent)
            : Brushes.Transparent;
        if (selected && mark.Child == null)
            mark.Child = new Icon {
                Glyph = "check",
                Size = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        if (mark.Child is Icon icon) {
            icon.IsVisible = selected;
            icon.Color = new SolidColorBrush(colors.OnAccent);
        }
    }

    // The two rings are brushes of the colours, shared by every line that
    // has one and made again only when the colours are other ones.
    private ColorTokens? ringColors;
    private IBrush? currentRing;
    private IBrush? matchRing;

    // The whole row, edge to edge, is tinted with the accent: for a chosen
    // message, and for a message that was jumped to (as the React Native
    // app does). The jumped-to row also grows by 4 above and below, so the
    // tint reaches past the bubble; the gap above the message stays outside
    // the tint.
    private void ShadeRow(MessageEntry entry, bool chosen, ColorTokens colors)
    {
        var view = entry.View!;
        var found = entry.Item.Id == highlightId;
        view.Root.Background = chosen || found
            ? new SolidColorBrush(Color.FromArgb(chosen ? (byte)46 : (byte)56,
                colors.Accent.R, colors.Accent.G, colors.Accent.B))
            : Brushes.Transparent;
        if (view.Column == null)
            return;
        var gap = entry.NewSender ? 6 : 2;
        view.Root.Padding = found ? new Thickness(10, 4) : new Thickness(10, 0);
        view.Root.Margin =
            found ? new Thickness(0, gap, 0, 0) : new Thickness(0);
        view.Column.Margin = new Thickness(0, found ? 0 : gap, 0, 0);
    }

    private void PaintMessage(string id, Border frame, ColorTokens colors)
    {
        if (!Equals(ringColors, colors)) {
            ringColors = colors;
            currentRing = new SolidColorBrush(colors.Accent);
            matchRing = new SolidColorBrush(colors.MentionHighlight);
        }

        var match = matchAt.GetValueOrDefault(id, -1);
        if (messagesById.TryGetValue(id, out var entry) &&
            entry.View != null)
            ShadeRow(entry, Selecting && entry.View.Chosen, colors);
        frame.BorderBrush = match >= 0 && match == current
            ? currentRing
            : match >= 0
                ? matchRing
                : Brushes.Transparent;
    }

    // A bubble is at most 78% of the row (less the avatar's room) and never
    // wider than 520.
    private double MessageWidth()
    {
        var available = Bounds.Width > 0 ? Bounds.Width : 800;
        return Math.Max(0, Math.Min(520, (available - 20 - 38) * 0.78));
    }

    // The last message of someone else's run has their avatar at its foot,
    // in a group and in a chat of two alike (the React Native app leaves it
    // out of a chat of two; here it is always there); the others keep the
    // room, so the bubbles line up.
    private void UpdateAvatar(MessageView view, TimelineItem item,
        MessageEntry entry)
    {
        var slot = view.AvatarSlot!;
        var shown = !item.IsOwn;
        slot.Width = shown ? 32 : 0;
        slot.Margin = new Thickness(0, 0, shown ? 6 : 0, 0);
        if (shown && !entry.Below) {
            if (slot.Child is not Avatar ||
                view.AvatarOf != (item.SenderId, item.SenderAvatar)) {
                var avatar = new Avatar(item.SenderId, item.SenderName, 32);
                controller.Pictures.Attach(avatar, item.SenderAvatar, 32);
                slot.Child = avatar;
                view.AvatarOf = (item.SenderId, item.SenderAvatar);
            }
        } else {
            slot.Child = null;
            view.AvatarOf = default;
        }
    }

    private void ResizeMessages()
    {
        var width = MessageWidth();
        if (Math.Abs(width - bubbleWidth) < 0.1)
            return;
        var anchor = stickToBottom ? null : CaptureAnchor();
        bubbleWidth = width;
        foreach (var entry in realizedMessages) {
            var column = entry.View?.Column;
            if (column != null)
                column.MaxWidth = width;
        }

        if (adjustingScroll || updatingMessages)
            return;
        if (stickToBottom)
            ScrollToEnd();
        else if (anchor != null)
            RestoreAnchor(anchor);
    }

    private void ScrollInput()
    {
        scrollVersion++;
        scrollInputPending = true;
        var version = ++scrollInputVersion;
        Dispatcher.UIThread.Post(() => {
            if (version == scrollInputVersion)
                scrollInputPending = false;
        }, DispatcherPriority.Background);
    }

    private ScrollAnchor? CaptureAnchor()
    {
        ScrollAnchor? anchor = null;
        foreach (var (container, entry) in containers) {
            if (!container.IsVisible || container.Bounds.Height <= 0)
                continue;
            var at = container.TranslatePoint(default, scroller);
            if (at == null)
                continue;
            var top = at.Value.Y;
            if (top + container.Bounds.Height <= 0 ||
                top >= scroller.Viewport.Height)
                continue;
            if (anchor == null || top < anchor.Y)
                anchor = new ScrollAnchor(entry.Item.Id, top);
        }

        return anchor;
    }

    private void RestoreAnchor(ScrollAnchor anchor)
    {
        var generation = roomVersion;
        var request = ++scrollVersion;
        Dispatcher.UIThread.Post(() => {
            if (generation != roomVersion || request != scrollVersion ||
                stickToBottom ||
                !messagesById.TryGetValue(anchor.Id, out var entry))
                return;
            adjustingScroll = true;
            try {
                list.ScrollIntoView(entry.Index);
                list.UpdateLayout();
                var container = list.ContainerFromIndex(entry.Index);
                var point = container?.TranslatePoint(default, scroller);
                if (point != null)
                    scroller.Offset = new Vector(scroller.Offset.X,
                        Math.Max(0,
                            scroller.Offset.Y + point.Value.Y - anchor.Y));
                list.UpdateLayout();
            } finally {
                adjustingScroll = false;
            }

            ShowLatest();
        }, DispatcherPriority.Background);
    }

    private void ScrollToEnd()
    {
        var generation = roomVersion;
        var request = ++scrollVersion;
        Dispatcher.UIThread.Post(() => {
            if (generation != roomVersion || request != scrollVersion ||
                !stickToBottom || messageEntries.Count == 0)
                return;
            adjustingScroll = true;
            try {
                list.ScrollIntoView(messageEntries.Count - 1);
                list.UpdateLayout();
                scroller.ScrollToEnd();
                list.UpdateLayout();
                newWhileAway = 0;
            } finally {
                adjustingScroll = false;
            }

            ShowLatest();
        }, DispatcherPriority.Background);
    }

    /// <summary>Shows a loaded timeline item by its stable ID.</summary>
    public bool ScrollToMessage(string id)
    {
        if (!messagesById.TryGetValue(id, out var entry))
            return false;
        stickToBottom = false;
        var generation = roomVersion;
        var request = ++scrollVersion;
        list.ScrollIntoView(entry.Index);
        Dispatcher.UIThread.Post(() => {
            if (generation != roomVersion || request != scrollVersion ||
                !messagesById.TryGetValue(id, out var currentEntry))
                return;
            adjustingScroll = true;
            try {
                list.ScrollIntoView(currentEntry.Index);
                list.UpdateLayout();
                currentEntry.View?.Root.BringIntoView();
            } finally {
                adjustingScroll = false;
            }

            ShowLatest();
        }, DispatcherPriority.Background);
        return true;
    }
}
