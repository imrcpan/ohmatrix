namespace OhMatrix.Core.Platform;

/// <summary>
/// Whether the Wayland compositor of the session can be reached. The Wayland backend of Avalonia (`.UseWayland()`) aborts the
/// app when it cannot connect, and the switch that asks for it lives in a window that would never open: without a compositor to
/// reach, the window stays on X11 (through XWayland, where the session serves both).
/// </summary>
public static class WaylandDisplay {
    /// <summary>
    /// Whether <paramref name="name"/> (the <c>WAYLAND_DISPLAY</c> of a session) names a compositor to reach: a path of its own,
    /// or a socket in <paramref name="runtimeDir"/> (the <c>XDG_RUNTIME_DIR</c>).
    /// </summary>
    public static bool Available(string? name, string? runtimeDir)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        if (Path.IsPathRooted(name))
            return File.Exists(name);
        return !string.IsNullOrEmpty(runtimeDir) &&
               File.Exists(Path.Combine(runtimeDir, name));
    }

    /// <summary>Whether the compositor of this session can be reached.</summary>
    public static bool Available()
    {
        return Available(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"));
    }
}
