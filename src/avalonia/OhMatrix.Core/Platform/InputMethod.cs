namespace OhMatrix.Core.Platform;

/// <summary>
/// The input method the session runs, for the X11 backend of Avalonia. The backend opens XIM only
/// when <c>XMODIFIERS</c> names a server and <c>AVALONIA_IM_MODULE</c> is empty or <c>"xim"</c>
/// (<c>ShouldUseXim</c> of <c>Avalonia.X11</c>). fcitx fills <c>GTK_IM_MODULE</c> and
/// <c>QT_IM_MODULE</c> with <c>"fcitx"</c>, a module of its own to the backend, so XIM is left
/// unopened; without XIM the backend tries IBus over DBus, which fcitx does not answer. Naming XIM
/// before the backend reads the variables is what lets fcitx type into the window.
/// </summary>
public static class InputMethod {
    /// <summary>The variable the X11 backend of Avalonia reads to choose an input method.</summary>
    public const string Variable = "AVALONIA_IM_MODULE";

    /// <summary>
    /// Whether fcitx runs the session, by any of the variables it fills: <c>XMODIFIERS</c> names
    /// the XIM server (<c>@im=fcitx5</c>), and <c>GTK_IM_MODULE</c> and <c>QT_IM_MODULE</c> its
    /// modules for those toolkits.
    /// </summary>
    public static bool IsFcitx(string? modifiers, string? gtk, string? qt)
    {
        return Mentions(modifiers, "fcitx") || Mentions(gtk, "fcitx") ||
               Mentions(qt, "fcitx");
    }

    /// <summary>
    /// Asks the backend for XIM when fcitx runs the session and nothing has chosen an input method
    /// yet. A value already in <see cref="Variable"/> is a choice of the user or the system and is
    /// left as it is.
    /// </summary>
    public static void EnsureXim()
    {
        if (!OperatingSystem.IsLinux())
            return;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            return;
        if (!IsFcitx(Environment.GetEnvironmentVariable("XMODIFIERS"),
                Environment.GetEnvironmentVariable("GTK_IM_MODULE"),
                Environment.GetEnvironmentVariable("QT_IM_MODULE")))
            return;
        Environment.SetEnvironmentVariable(Variable, "xim");
    }

    private static bool Mentions(string? value, string name)
    {
        return value != null &&
               value.Contains(name, StringComparison.OrdinalIgnoreCase);
    }
}
