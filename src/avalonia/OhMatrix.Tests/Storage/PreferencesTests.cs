using OhMatrix.Core.Model;
using OhMatrix.Core.Storage;
using Xunit;

namespace OhMatrix.Tests.Storage;

// The preferences as the start reads them, before the window is opened.
public class PreferencesTests {
    [Fact]
    public async Task Wayland_is_off_and_is_read_back_from_the_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OhMatrixTests",
            Guid.NewGuid().ToString("N"));
        try {
            var store = new FilePreferencesStore(dir);
            Assert.False(store.ReadNow().UseWayland);
            await store.Save(new Preferences {
                UseWayland = true
            });
            Assert.True(store.ReadNow().UseWayland);
        } finally {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }
}
