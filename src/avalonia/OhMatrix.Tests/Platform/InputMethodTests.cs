using OhMatrix.Core.Platform;
using Xunit;

namespace OhMatrix.Tests.Platform;

// The variables are the ones fcitx and the X11 backend of Avalonia read.
public class InputMethodTests {
    [Fact]
    public void Fcitx_is_seen_in_every_variable_it_fills()
    {
        Assert.True(InputMethod.IsFcitx("@im=fcitx5", null, null));
        Assert.True(InputMethod.IsFcitx(null, "fcitx", null));
        Assert.True(InputMethod.IsFcitx(null, null, "fcitx5"));
        Assert.True(InputMethod.IsFcitx(null, "FCITX", null));
    }

    [Fact]
    public void Another_input_method_or_none_is_not_fcitx()
    {
        Assert.False(InputMethod.IsFcitx("@im=ibus", "ibus", "ibus"));
        Assert.False(InputMethod.IsFcitx(null, null, null));
        Assert.False(InputMethod.IsFcitx("", "", ""));
    }

    [Fact]
    public void The_session_of_fcitx_asks_for_xim()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var saved = new Dictionary<string, string?> {
            ["AVALONIA_IM_MODULE"] = Environment.GetEnvironmentVariable(
                InputMethod.Variable),
            ["XMODIFIERS"] =
                Environment.GetEnvironmentVariable("XMODIFIERS"),
            ["GTK_IM_MODULE"] =
                Environment.GetEnvironmentVariable("GTK_IM_MODULE"),
            ["QT_IM_MODULE"] =
                Environment.GetEnvironmentVariable("QT_IM_MODULE"),
        };
        try {
            Environment.SetEnvironmentVariable(InputMethod.Variable, null);
            Environment.SetEnvironmentVariable("XMODIFIERS", "@im=fcitx5");
            Environment.SetEnvironmentVariable("GTK_IM_MODULE", "fcitx");
            Environment.SetEnvironmentVariable("QT_IM_MODULE", "fcitx");
            InputMethod.EnsureXim();
            Assert.Equal("xim",
                Environment.GetEnvironmentVariable(InputMethod.Variable));
        } finally {
            foreach (var (name, value) in saved)
                Environment.SetEnvironmentVariable(name, value);
        }
    }

    [Fact]
    public void A_choice_already_made_is_left_alone()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var saved = new Dictionary<string, string?> {
            [InputMethod.Variable] = Environment.GetEnvironmentVariable(
                InputMethod.Variable),
            ["XMODIFIERS"] =
                Environment.GetEnvironmentVariable("XMODIFIERS"),
        };
        try {
            Environment.SetEnvironmentVariable("XMODIFIERS", "@im=fcitx5");
            Environment.SetEnvironmentVariable(InputMethod.Variable, "none");
            InputMethod.EnsureXim();
            Assert.Equal("none",
                Environment.GetEnvironmentVariable(InputMethod.Variable));
        } finally {
            foreach (var (name, value) in saved)
                Environment.SetEnvironmentVariable(name, value);
        }
    }

    [Fact]
    public void A_session_without_fcitx_is_not_given_xim()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var saved = new Dictionary<string, string?> {
            [InputMethod.Variable] = Environment.GetEnvironmentVariable(
                InputMethod.Variable),
            ["XMODIFIERS"] =
                Environment.GetEnvironmentVariable("XMODIFIERS"),
            ["GTK_IM_MODULE"] =
                Environment.GetEnvironmentVariable("GTK_IM_MODULE"),
            ["QT_IM_MODULE"] =
                Environment.GetEnvironmentVariable("QT_IM_MODULE"),
        };
        try {
            Environment.SetEnvironmentVariable(InputMethod.Variable, null);
            Environment.SetEnvironmentVariable("XMODIFIERS", "@im=ibus");
            Environment.SetEnvironmentVariable("GTK_IM_MODULE", "ibus");
            Environment.SetEnvironmentVariable("QT_IM_MODULE", "ibus");
            InputMethod.EnsureXim();
            Assert.Null(Environment.GetEnvironmentVariable(
                InputMethod.Variable));
        } finally {
            foreach (var (name, value) in saved)
                Environment.SetEnvironmentVariable(name, value);
        }
    }
}
