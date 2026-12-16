using OhMatrix.Core.Platform;
using Xunit;

namespace OhMatrix.Tests.Platform;

// The Wayland display a session names in WAYLAND_DISPLAY, beside XDG_RUNTIME_DIR.
public class WaylandDisplayTests {
    [Fact]
    public void A_name_in_the_runtime_directory_is_found_by_its_socket()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OhMatrixTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            File.WriteAllText(Path.Combine(dir, "wayland-9"), "");
            Assert.True(WaylandDisplay.Available("wayland-9", dir));
            Assert.False(WaylandDisplay.Available("wayland-8", dir));
        } finally {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_name_that_is_a_path_is_found_where_it_points()
    {
        var file = Path.Combine(Path.GetTempPath(), "OhMatrixTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try {
            File.WriteAllText(file, "");
            Assert.True(WaylandDisplay.Available(file, null));
            Assert.False(WaylandDisplay.Available(file + "-none", null));
        } finally {
            File.Delete(file);
        }
    }

    [Fact]
    public void No_name_or_no_runtime_directory_is_no_compositor()
    {
        Assert.False(WaylandDisplay.Available(null, "/run/user/1000"));
        Assert.False(WaylandDisplay.Available("", "/run/user/1000"));
        Assert.False(WaylandDisplay.Available("wayland-0", null));
        Assert.False(WaylandDisplay.Available("wayland-0", ""));
    }
}
