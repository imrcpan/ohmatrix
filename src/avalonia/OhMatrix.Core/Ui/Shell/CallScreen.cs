using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using OhMatrix.Core.Calls;
using OhMatrix.Core.State;
using OhMatrix.Core.Theming;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Core.Ui.Support;
using OhMatrix.Core.Ui.Widgets;
using Menu = OhMatrix.Core.Ui.Overlays.Menu;
using MenuItem = OhMatrix.Core.Ui.Overlays.MenuItem;

namespace OhMatrix.Core.Ui.Shell;

/// <summary>
/// The call over the whole window (<c>CallScreen</c> of the React Native app): the person's picture and name, what the call is doing (calling,
/// the clock, how it ended) and round buttons: accept and decline while it rings, otherwise the microphone, the camera for a video call, and end.
/// </summary>
public sealed class CallScreen : Grid {
    private static readonly Color Backdrop = Color.Parse("#111418");
    private static readonly Color Danger = Color.Parse("#E5484D");
    private static readonly Color Accept = Color.Parse("#30A46C");

    private readonly AppController controller;
    private readonly TimeProvider time;

    private readonly Border avatarHolder = new() {
        HorizontalAlignment = HorizontalAlignment.Center
    };

    private readonly TextBlock name = new() {
        FontSize = 26,
        FontWeight = Fonts.Bold,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private readonly TextBlock status = new() {
        FontSize = 17,
        Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private readonly TextBlock videoStatus = new() {
        FontSize = 13,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 360,
        IsVisible = false,
    };

    private static readonly Color Warning = Color.Parse("#E8A33D");

    /// <summary>The homeserver gave no relay server, and that is what the call needs.</summary>
    private readonly TextBlock relayNote = new() {
        FontSize = 12,
        Foreground = new SolidColorBrush(Warning),
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 360,
        IsVisible = false,
    };

    /// <summary>The last failure of the call, with how many there have been, so what went wrong is on the screen too.</summary>
    private readonly TextBlock issueNote = new() {
        FontSize = 12,
        Foreground = new SolidColorBrush(Warning),
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 360,
        IsVisible = false,
    };

    private readonly StackPanel buttons = new() {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 48),
    };

    private readonly DispatcherTimer clock = new() {
        Interval = TimeSpan.FromMilliseconds(500)
    };

    private readonly Image remote = new() {
        Stretch = Stretch.Uniform,
        IsVisible = false,
        IsHitTestVisible = false,
    };

    private readonly DispatcherTimer frames = new() {
        Interval = TimeSpan.FromMilliseconds(33)
    };

    private readonly Image local = new() {
        Width = 160,
        Height = 120,
        Stretch = Stretch.UniformToFill,
        IsVisible = false,
        IsHitTestVisible = false,
    };

    private readonly Border localFrame = new() {
        CornerRadius = new CornerRadius(12),
        ClipToBounds = true,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 16, 140),
        IsVisible = false,
        IsHitTestVisible = false,
    };

    private WriteableBitmap? localPicture;
    private WriteableBitmap? picture;
    private DateTimeOffset? lastRemoteFrameAt;
    private DateTimeOffset? videoExpectedAt;
    private DateTimeOffset? remoteBlankSince;
    private DateTimeOffset? videoConnectedAt;
    private string? videoCall;
    private readonly Grid full = new();

    private readonly Border mini = new() {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(12),
        Padding = new Thickness(14, 8, 8, 8),
        CornerRadius = new CornerRadius(22),
        Background = new SolidColorBrush(Color.Parse("#111418")),
        Cursor = new Cursor(StandardCursorType.Hand),
        IsVisible = false,
    };

    private readonly TextBlock miniName = new() {
        FontSize = 15,
        FontWeight = Fonts.Bold,
        Foreground = Brushes.White,
        MaxWidth = 160,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private readonly TextBlock miniStatus = new() {
        FontSize = 13,
        Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
    };

    private readonly Border miniEnd = new() {
        Width = 36,
        Height = 36,
        CornerRadius = new CornerRadius(18),
        Background = new SolidColorBrush(Color.Parse("#E5484D")),
        Cursor = new Cursor(StandardCursorType.Hand),
    };

    private bool minimized;
    private string? minimizedCall;
    private readonly StackPanel middle;
    private string? shownRoom;

    public CallScreen(AppController controller, TimeProvider? time = null)
    {
        this.controller = controller;
        this.time = time ?? TimeProvider.System;
        full.Background = new SolidColorBrush(Backdrop);
        IsVisible = false;
        middle = new StackPanel {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 12,
            Margin = new Thickness(24, 0, 24, 80),
        };
        middle.Children.Add(avatarHolder);
        middle.Children.Add(name);
        middle.Children.Add(status);
        middle.Children.Add(videoStatus);
        middle.Children.Add(relayNote);
        middle.Children.Add(issueNote);
        full.Children.Add(remote);
        full.Children.Add(middle);
        full.Children.Add(buttons);
        localFrame.Child = local;
        full.Children.Add(localFrame);
        var minimize = new IconButton("chevronDown", "Minimize", 24, 44) {
            Tint = Colors.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12),
        };
        ThemeScope.SetColors(minimize, Themes.Resolve("dark", null).Colors);
        minimize.Click += (_, _) => Minimize(true);
        full.Children.Add(minimize);
        var gear = new IconButton("gear", "Devices", 24, 44) {
            Tint = Colors.White,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12),
        };
        ThemeScope.SetColors(gear, Themes.Resolve("dark", null).Colors);
        gear.Click += (_, _) => OpenDevices(gear);
        full.Children.Add(gear);
        Children.Add(full);
        BuildMini();
        Children.Add(mini);
        Lifetime.OwnAll(this, DevicesMenu);
        Lifetime.Watch(this, controller, _ => Apply());
        clock.Tick += (_, _) => Apply();
        frames.Tick += (_, _) => TakeFrame();
        Lifetime.Stop(this, clock);
        Lifetime.Stop(this, frames);
        Apply();
    }

    /// <summary>The round buttons, by the key of their label in the language file.</summary>
    public IReadOnlyDictionary<string, Border> Buttons { get; private set; } =
        new Dictionary<string, Border>();

    public string Status => status.Text ?? "";

    public string PeerName => name.Text ?? "";

    /// <summary>The menu of microphones and cameras.</summary>
    public Menu DevicesMenu { get; } = new() {
        AlignRight = true
    };

    /// <summary>Lists the microphones (and, in a video call, the cameras) with the ones in use checked; choosing one switches to it.</summary>
    public void OpenDevices(Control? anchor = null)
    {
        var window = TopLevel.GetTopLevel(this);
        if (window == null)
            return;
        var devices = controller.CallDevices();
        var items = new List<MenuItem>();
        foreach (var d in devices.Microphones)
            items.Add(new MenuItem(
                $"{controller.T("call.microphone")}: {d.Label}",
                () => controller.UseCallDevice(false, d.Id),
                Checked: d.Current));
        var call = controller.Store.Value.Call;
        if (call != null && call.Video) {
            foreach (var d in devices.Cameras)
                items.Add(new MenuItem(
                    $"{controller.T("call.camera")}: {d.Label}",
                    () => controller.UseCallDevice(true, d.Id),
                    Checked: d.Current));
        }

        if (items.Count > 0)
            DevicesMenu.Show(anchor ?? this, window, items);
    }

    /// <summary>The call is shrunk to a small window at the top right; pressing it opens the call again.</summary>
    public bool IsMinimized => minimized;

    public Border MiniWindow => mini;

    /// <summary>Shrinks the call to the small window, or opens it again.</summary>
    public void Minimize(bool value)
    {
        minimized = value;
        minimizedCall = controller.Store.Value.Call?.CallId;
        Apply();
    }

    private void BuildMini()
    {
        var words = new StackPanel {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        words.Children.Add(miniName);
        words.Children.Add(miniStatus);
        miniEnd.Child = new Icon {
            Glyph = "fluentCall",
            Size = 18,
            Color = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new RotateTransform(135),
        };
        miniEnd.PointerPressed += (_, e) => {
            e.Handled = true;
            _ = controller.HangupCall();
        };
        var row = new StackPanel {
            Orientation = Orientation.Horizontal
        };
        row.Children.Add(words);
        row.Children.Add(miniEnd);
        mini.Child = row;
        mini.PointerPressed += (_, _) => Minimize(false);
    }

    /// <summary>True once a picture of the other side is on screen.</summary>
    public bool ShowsVideo => remote.IsVisible;

    /// <summary>True while my own picture is on screen.</summary>
    public bool ShowsOwnVideo => localFrame.IsVisible;

    private static WriteableBitmap Fill(WriteableBitmap? bitmap, IntPtr data,
        int width, int height)
    {
        if (bitmap == null || bitmap.PixelSize.Width != width ||
            bitmap.PixelSize.Height != height)
            bitmap = new WriteableBitmap(new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var frame = bitmap.Lock();
        unsafe {
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy((byte*)data + y * width * 4,
                    (byte*)frame.Address + y * frame.RowBytes, frame.RowBytes,
                    width * 4);
        }

        return bitmap;
    }

    private static bool IsBlankFrame(IntPtr data, int width, int height)
    {
        if (data == IntPtr.Zero || width <= 0 || height <= 0)
            return false;
        const int side = 12;
        const int dark = 12;
        var total = side * side;
        var nearBlack = 0;
        double red = 0;
        double green = 0;
        double blue = 0;
        double luminance = 0;
        double luminanceSquared = 0;
        unsafe {
            var pixels = (byte*)data;
            for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++) {
                var px = (2 * x + 1) * width / (2 * side);
                var py = (2 * y + 1) * height / (2 * side);
                var i = (py * width + px) * 4;
                var b = pixels[i];
                var g = pixels[i + 1];
                var r = pixels[i + 2];
                if (r <= dark && g <= dark && b <= dark)
                    nearBlack++;
                red += r;
                green += g;
                blue += b;
                var yValue = (r + g + b) / 3d;
                luminance += yValue;
                luminanceSquared += yValue * yValue;
            }
        }

        if (nearBlack >= total * 99 / 100)
            return true;
        var average = luminance / total;
        var variance = luminanceSquared / total - average * average;
        var redAverage = red / total;
        var greenAverage = green / total;
        var blueAverage = blue / total;
        var channelSpread =
            Math.Max(redAverage, Math.Max(greenAverage, blueAverage)) -
            Math.Min(redAverage, Math.Min(greenAverage, blueAverage));
        return average < 112 && variance < 16 && channelSpread < 5;
    }

    /// <summary>Copies the newest picture of the other side into the bitmap shown behind the buttons.</summary>
    public void TakeFrame()
    {
        // My own camera, in the corner, while it is on.
        if (controller.TakeLocalCallFrame((data, width, height) => {
                localPicture = Fill(localPicture, data, width, height);
                local.Source = localPicture;
            }))
            local.InvalidateVisual();
        var call = controller.Store.Value.Call;
        localFrame.IsVisible = localPicture != null && call != null &&
                               !call.CameraOff;
        var received = controller.TakeCallFrame((data, width, height) => {
            if (picture == null || picture.PixelSize.Width != width
                                || picture.PixelSize.Height != height) {
                picture = new WriteableBitmap(new PixelSize(width, height),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Opaque);
                remote.Source = picture;
            }

            var now = time.GetUtcNow();
            var wasBlack = remoteBlankSince != null;
            if (IsBlankFrame(data, width, height)) {
                remoteBlankSince ??= now;
                videoConnectedAt = null;
            } else {
                remoteBlankSince = null;
                if (lastRemoteFrameAt == null ||
                    now - lastRemoteFrameAt.Value > TimeSpan.FromSeconds(3) ||
                    wasBlack)
                    videoConnectedAt = now;
            }

            lastRemoteFrameAt = now;

            using var frame = picture.Lock();
            unsafe {
                for (var y = 0; y < height; y++)
                    Buffer.MemoryCopy((byte*)data + y * width * 4,
                        (byte*)frame.Address + y * frame.RowBytes,
                        frame.RowBytes, width * 4);
            }
        });
        if (received)
            remote.InvalidateVisual();
        UpdateVideoPresentation(controller.Store.Value.Call);
    }

    private void UpdateVideoPresentation(CallInfo? call)
    {
        if (call == null || !call.Video ||
            call.Phase != CallPhase.Connected) {
            lastRemoteFrameAt = null;
            videoExpectedAt = null;
            remoteBlankSince = null;
            videoConnectedAt = null;
            remote.IsVisible = false;
            avatarHolder.IsVisible = true;
            middle.IsVisible = true;
            videoStatus.IsVisible = false;
            return;
        }

        if (call.RemoteCameraOff) {
            lastRemoteFrameAt = null;
            videoExpectedAt = null;
            remoteBlankSince = null;
            videoConnectedAt = null;
            remote.IsVisible = false;
            avatarHolder.IsVisible = true;
            middle.IsVisible = true;
            videoStatus.IsVisible = true;
            videoStatus.Text = controller.T("call.video.cameraOff");
            return;
        }

        var now = time.GetUtcNow();
        videoExpectedAt ??= now;
        var age = lastRemoteFrameAt != null
            ? now - lastRemoteFrameAt.Value
            : now - videoExpectedAt.Value;
        var fresh = lastRemoteFrameAt != null &&
                    age <= TimeSpan.FromSeconds(3);
        if (!fresh)
            videoConnectedAt = null;
        var blackPending = remoteBlankSince != null && fresh;
        var black = remoteBlankSince != null && fresh &&
                    now - remoteBlankSince.Value >= TimeSpan.FromSeconds(1.5);
        var unavailable = black || (lastRemoteFrameAt != null
            ? !fresh
            : age >= TimeSpan.FromSeconds(10));
        var showPicture = fresh && !black;
        remote.IsVisible = showPicture;
        avatarHolder.IsVisible = !showPicture;
        middle.IsVisible = true;
        var showConnected = showPicture && videoConnectedAt != null &&
                            now - videoConnectedAt.Value <
                            TimeSpan.FromSeconds(3);
        videoStatus.IsVisible = blackPending || !showPicture || showConnected;
        if (videoStatus.IsVisible)
            videoStatus.Text = controller.T(unavailable
                ? "call.video.unavailable"
                : blackPending
                    ? "call.video.waiting"
                    : showPicture
                        ? "call.video.connected"
                        : "call.video.waiting");
    }


    private static string ClockText(TimeSpan t)
    {
        var s = Math.Max(0, (int)t.TotalSeconds);
        return s >= 3600
            ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}"
            : $"{s / 60:00}:{s % 60:00}";
    }

    private string StatusOf(CallInfo call)
    {
        if (call.Phase == CallPhase.Ended) {
            return controller.T(call.EndReason switch {
                EndReason.Rejected => "call.end.rejected",
                EndReason.Cancelled => "call.end.cancelled",
                EndReason.Busy => "call.end.busy",
                EndReason.Unanswered => "call.end.unanswered",
                EndReason.Failed => "call.end.failed",
                EndReason.NoMedia => "call.end.nomedia",
                _ => "call.end.hangup",
            });
        }

        if (call.Phase == CallPhase.Connected) {
            return call.Poor
                ? controller.T("call.poor")
                : ClockText(time.GetUtcNow() -
                            (call.ConnectedAt ?? time.GetUtcNow()));
        }

        if (call.Incoming && call.Phase == CallPhase.Ringing)
            return controller.T(call.Video
                ? "call.incoming.video"
                : "call.incoming.voice");
        return controller.T(call.Phase == CallPhase.Ringing
            ? "call.calling"
            : "call.connecting");
    }

    private Border Round(string key, string glyph, Action press,
        Color? tone = null,
        bool off = false, double turn = 0)
    {
        var background = tone != null
            ? tone.Value
            : off
                ? Colors.White
                : Color.FromArgb(46, 255, 255, 255);
        var ink = tone != null ? Colors.White :
            off ? Color.Parse("#1C1C1E") : Colors.White;
        var disc = new Border {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            Background = new SolidColorBrush(background),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new Icon {
                Glyph = glyph,
                Size = 28,
                Color = new SolidColorBrush(ink),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = new RotateTransform(turn),
            },
        };
        disc.PointerPressed += (_, e) => {
            e.Handled = true;
            press();
        };
        Avalonia.Automation.AutomationProperties.SetName(disc,
            controller.T(key));
        var cell = new StackPanel {
            Width = 112,
            Spacing = 8
        };
        cell.Children.Add(disc);
        cell.Children.Add(new TextBlock {
            Text = controller.T(key),
            FontSize = 13,
            Foreground =
                new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        buttons.Children.Add(cell);
        return disc;
    }

    private void Apply()
    {
        var s = controller.Store.Value;
        var call = s.Call;
        IsVisible = call != null;
        if (call == null) {
            clock.Stop();
            frames.Stop();
            remote.IsVisible = false;
            avatarHolder.IsVisible = true;
            middle.IsVisible = true;
            videoStatus.IsVisible = false;
            lastRemoteFrameAt = null;
            videoExpectedAt = null;
            remoteBlankSince = null;
            videoConnectedAt = null;
            videoCall = null;
            remote.Source = null;
            picture?.Dispose();
            picture = null;
            shownRoom = null;
            Buttons = new Dictionary<string, Border>();
            return;
        }

        if (videoCall != call.CallId) {
            videoCall = call.CallId;
            lastRemoteFrameAt = null;
            videoExpectedAt = null;
            remoteBlankSince = null;
            videoConnectedAt = null;
            remote.Source = null;
            picture?.Dispose();
            picture = null;
        }

        if (call.Phase == CallPhase.Connected)
            clock.Start();
        else
            clock.Stop();
        // A video call shows the other side's picture behind the name and buttons once it arrives.
        if (call.Video && call.Phase == CallPhase.Connected)
            frames.Start();
        else {
            frames.Stop();
            remote.IsVisible = false;
            localFrame.IsVisible = false;
            localPicture = null;
        }

        UpdateVideoPresentation(call);

        var room = s.Rooms.FirstOrDefault(r => r.Id == call.RoomId);
        var who = room?.Name ?? call.Peer;
        name.Text = who;
        status.Text = StatusOf(call);
        // What went wrong is on the screen while the call is on: no relay server is a call that may not connect, and the last failure
        // says what was being done when something failed, and how many times (the same failure repeating counts every time).
        var relay = call.Phase != CallPhase.Ended &&
                    call.Turn is TurnState.None or TurnState.Failed;
        relayNote.IsVisible = relay;
        if (relay)
            relayNote.Text = controller.T(call.Turn == TurnState.Failed
                ? "call.relay.failed"
                : "call.relay.none");
        // The last failure stays after the call has ended: that is when it is looked at.
        var issue = call.LastIssue;
        issueNote.IsVisible = issue != null;
        if (issue != null)
            issueNote.Text = controller.T("call.issue",
                ("where", issue.Where), ("message", issue.Message),
                ("n", call.Issues));
        // Only a call that was minimized stays so; another call opens large.
        if (minimized && minimizedCall != call.CallId)
            minimized = false;
        // A call that is ringing or over is not left in a corner: it asks for attention, or says how it ended.
        var small = minimized &&
                    call.Phase is CallPhase.Connecting or CallPhase.Connected;
        full.IsVisible = !small;
        mini.IsVisible = small;
        miniName.Text = who;
        miniStatus.Text = videoStatus.IsVisible
            ? $"{videoStatus.Text} · {status.Text}"
            : status.Text;
        if (shownRoom != call.RoomId) {
            shownRoom = call.RoomId;
            var avatar = new Avatar(call.RoomId, who, 128);
            controller.Pictures.Attach(avatar, room?.AvatarUrl, 128);
            avatarHolder.Child = avatar;
        }

        buttons.Children.Clear();
        var shown = new Dictionary<string, Border>();
        if (call.Phase != CallPhase.Ended) {
            if (call.Incoming && call.Phase == CallPhase.Ringing) {
                shown["call.decline"] = Round("call.decline", "fluentCall",
                    () => _ = controller.HangupCall(), Danger, turn: 135);
                shown["call.accept"] = Round("call.accept", "fluentCall",
                    () => _ = controller.AnswerCall(), Accept);
            } else {
                shown["call.mic"] = Round(
                    call.Muted ? "call.micOff" : "call.micOn", "mic",
                    () => controller.SetCallMuted(!call.Muted),
                    off: call.Muted);
                if (call.Video) {
                    shown["call.camera"] = Round(
                        call.CameraOff ? "call.cameraOff" : "call.cameraOn",
                        "video",
                        () => controller.SetCallCameraOff(!call.CameraOff),
                        off: call.CameraOff);
                }

                shown["call.hangup"] = Round("call.hangup", "fluentCall",
                    () => _ = controller.HangupCall(), Danger, turn: 135);
            }
        }

        Buttons = shown;
    }
}
