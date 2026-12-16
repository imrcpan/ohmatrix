using Avalonia;
using OhMatrix.Core.Platform;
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
        var data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder
                .ApplicationData),
            "OhMatrix");
        var logger = new Logger(pathBase: data);
        logger.Init();
        Logger.SetDefault(logger);
        logger.Info("\n" + Banner + "\n");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(Fonts.ManagerOptions)
            .LogToTrace();
}
