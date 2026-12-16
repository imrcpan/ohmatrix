using Avalonia;
using OhMatrix.Core.Platform;
using OhMatrix.Core.Storage;
using OhMatrix.Core.Ui.Appearance;
using OhMatrix.Infra.Logging;

namespace OhMatrix.Desktop;

class Program {
    // "OhMatrix" in letters of characters, written to the log at start.
    private const string Banner = """
                                    ___  _     __  __       _        _
                                   / _ \| |__ |  \/  | __ _| |_ _ __(_)_  __
                                  | | | | '_ \| |\/| |/ _` | __| '__| \ \/ /
                                  | |_| | | | | |  | | (_| | |_| |  | |>  <
                                   \___/|_| |_|_|  |_|\__,_|\__|_|  |_/_/\_\
                                  """;

    [STAThread]
    public static void Main(string[] args)
    {
        // Before the toolkit reads the variables of an input method: fcitx sets GTK_IM_MODULE and
        // QT_IM_MODULE, which the X11 backend counts as an input method of its own, so XIM has to be
        // asked for by name or the field takes no input method at all.
        InputMethod.EnsureXim();
        var data = Data;
        var logger = new Logger(pathBase: data);
        logger.Init();
        Logger.SetDefault(logger);
        logger.Info("\n" + Banner + "\n");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>The folder of the settings, the sessions and the log.</summary>
    public static string Data => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder
            .ApplicationData),
        "OhMatrix");

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect();
        // UsePlatformDetect finds X11, which a Wayland session serves through XWayland. Wayland itself is asked for in the advanced
        // settings; the backend is chosen before the settings can be read, so the file they are saved in is read here. Without a
        // compositor to reach the backend aborts the app, and the switch that asked for it is in a window that would not open, so
        // the window stays on X11 then.
        if (OperatingSystem.IsLinux() && WaylandDisplay.Available() &&
            new FilePreferencesStore(Data).ReadNow().UseWayland)
            builder = builder.UseWayland();
        return builder.With(Fonts.ManagerOptions).LogToTrace();
    }
}
