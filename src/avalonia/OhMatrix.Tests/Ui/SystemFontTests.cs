using OhMatrix.Core.Ui.Appearance;
using Xunit;

namespace OhMatrix.Tests.Ui;

public class SystemFontTests {
    [Theory]
    [InlineData("Noto Sans,10,-1,5,400,0,0,0,0,0,0,0,0,0,0,1,,0,0",
        "Noto Sans")]
    [InlineData("Noto Sans,  10", "Noto Sans")]
    [InlineData("Noto Sans 10", "Noto Sans")]
    [InlineData("Cantarell 11", "Cantarell")]
    [InlineData("'Noto Sans 11'", "Noto Sans")]
    [InlineData("Noto Sans", "Noto Sans")]
    public void The_family_is_the_one_at_the_start_of_a_description(
        string description, string family)
    {
        Assert.Equal(family, Fonts.FamilyOf(description));
    }

    [Fact]
    public void An_ini_file_gives_the_value_of_a_key_of_its_section()
    {
        var file = Path.Combine(Path.GetTempPath(),
            "ohm-ini-" + Guid.NewGuid().ToString("N"));
        try {
            File.WriteAllText(file,
                "[General]\nfont=Noto Sans,10\n[Other]\nfont=Adwaita Sans\n");
            Assert.Equal("Noto Sans,10",
                Fonts.IniValue(file, "General", "font"));
            Assert.Equal("Adwaita Sans",
                Fonts.IniValue(file, "Other", "font"));
            Assert.Null(Fonts.IniValue(file, "Missing", "font"));
            Assert.Null(Fonts.IniValue(file, "General", "fontName"));
        } finally {
            File.Delete(file);
        }
    }

    [Fact]
    public void Xfce_keeps_its_font_in_the_xsettings_of_its_channel()
    {
        var file = Path.Combine(Path.GetTempPath(),
            "ohm-xsettings-" + Guid.NewGuid().ToString("N"));
        try {
            File.WriteAllText(file,
                "<channel name=\"xsettings\">\n" +
                "  <property name=\"Gtk\" type=\"empty\">\n" +
                "    <property name=\"FontName\" type=\"string\" " +
                "value=\"Noto Sans 10\"/>\n" +
                "  </property>\n" +
                "</channel>\n");
            Assert.Equal("Noto Sans 10", Fonts.XfceFont(file));
            Assert.Null(Fonts.XfceFont(file + ".missing"));
        } finally {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("HarmonyOS Sans SC,鸿蒙黑体\ten,zh-cn", "鸿蒙黑体",
        "HarmonyOS Sans SC")]
    [InlineData("HarmonyOS Sans SC,鸿蒙黑体\ten,zh-cn",
        "HarmonyOS Sans SC", "HarmonyOS Sans SC")]
    [InlineData("鸿蒙黑体,HarmonyOS Sans SC\tzh-cn,en", "鸿蒙黑体",
        "HarmonyOS Sans SC")]
    // A localised name that has a hyphen, with the answer for it once it is
    // asked for by its family property.
    [InlineData("HarmonyOS Sans SC,苹方-简,鸿蒙黑体\ten,zh-cn,zh-cn", "苹方-简",
        "HarmonyOS Sans SC")]
    [InlineData("Noto Sans\ten", "Noto Sans", "Noto Sans")]
    // fc-match answers with another font when it does not know the name.
    [InlineData("Noto Sans\ten", "苹方-简", "苹方-简")]
    // Older answers have no languages, and the name is kept.
    [InlineData("Noto Sans", "Noto Sans", "Noto Sans")]
    public void The_name_of_a_family_is_the_english_one_fontconfig_names(
        string answer, string requested, string name)
    {
        Assert.Equal(name, Fonts.EnglishFamilyOf(answer, requested));
    }

    [Theory]
    [InlineData("Noto Sans", ":family=Noto Sans")]
    [InlineData("苹方-简", @":family=苹方\-简")]
    [InlineData("A,B", @":family=A\,B")]
    [InlineData("A:B=C", @":family=A\:B\=C")]
    [InlineData(@"A\B", @":family=A\\B")]
    public void A_family_is_asked_for_by_its_name_with_the_signs_escaped(
        string family, string pattern)
    {
        Assert.Equal(pattern, Fonts.FamilyPattern(family));
    }

    [Fact]
    public void The_system_font_of_linux_is_taken_from_its_config()
    {
        if (!OperatingSystem.IsLinux())
            return;
        // The names of the other systems are not the system's own: fontconfig
        // answers for them with a font of its own, whether it has them or
        // not.
        Assert.DoesNotContain("-apple-system", Fonts.English.FamilyNames);
        Assert.DoesNotContain("Segoe UI", Fonts.English.FamilyNames);
    }

    [Theory]
    // The font settings list a font by its family and its style ("Noto Sans
    // CJK SC Medium"), and Skia would be given the font of the fallback for
    // that name: the family is the one that is asked for.
    [InlineData("FandolFang\tFandolFang R\ten,en", "FandolFang")]
    // Names of no font are kept, and the letters they cannot draw fall to
    // the fonts behind them.
    [InlineData(null, null)]
    public void The_name_of_a_font_is_its_family(string? answer,
        string? family)
    {
        Assert.Equal(family,
            answer == null ? null : Fonts.EnglishFamilyName(answer));
    }

    [Fact]
    public void A_font_named_by_its_family_and_style_is_searched_by_its_family()
    {
        if (!OperatingSystem.IsLinux())
            return;
        // fc-list names a font's family and its style apart, and a family
        // with a style is not a family of fontconfig.
        Assert.Equal(":fullname=Noto Sans CJK SC Medium",
            Fonts.Pattern("fullname", "Noto Sans CJK SC Medium"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void An_empty_name_is_no_font(string? name)
    {
        Assert.Null(Fonts.Chosen(name));
    }

    [Fact]
    public void A_name_that_is_a_family_and_a_style_is_that_family()
    {
        if (!OperatingSystem.IsLinux())
            return;
        // The machine may not have the font; where it does, the name of its
        // family is the one the font settings would have listed.
        var chosen = Fonts.Chosen("Noto Sans CJK SC Medium");
        if (chosen == "Noto Sans CJK SC Medium")
            Assert.Skip("The font is not installed.");
        Assert.Equal("Noto Sans CJK SC", chosen);
    }

    [Fact]
    public void A_name_that_no_font_has_is_kept()
    {
        if (!OperatingSystem.IsLinux())
            return;
        Assert.Equal("OhMatrix No Such Font",
            Fonts.Chosen("OhMatrix No Such Font"));
    }
}
