using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using OhMatrix.Core.Model;
using OhMatrix.Infra.Logging;

namespace OhMatrix.Core.Ui.Appearance;

/// <summary>The fonts of the interface: the system UI font (SF on Apple, Segoe UI on Windows, the one the desktop of Linux sets; the stack of theme.tsx) unless the person chose an installed one.</summary>
public static class Fonts {
    private static readonly Logger logger = Logger.GetDefault();

    // The fallbacks of a text, the last of which is the system's own font. On
    // Linux the system's own is the one the desktop sets for its interface,
    // or else the one fontconfig answers for sans-serif: the names of the
    // other systems mean nothing there, and fontconfig gives a font for the
    // first of them whether it has it or not.
    private static readonly string Stack = SystemStack();

    // The families of the interface and of code end in a name that no font
    // has, and that is new each time the fonts or the weights change. The
    // name of the interface's says that the text is the interface's own, and
    // is cut by its letters (see ScriptTextFormatter); that it is new makes
    // whatever holds the family draw again.
    private const string UiMarker = "OhMatrix.Ui.";
    private const string MonoMarker = "OhMatrix.Mono.";

    // The resources the app's texts take their fonts from.
    private const string DefaultFont = "ContentControlThemeFontFamily";
    private const string MonoFont = "OhMatrix.MonoFont";

    /// <summary>
    /// A number that is new each time any of the fonts or the weights change. What measures with a font of its own (the room for the time in a
    /// bubble) holds what it measured with; it is made again when this is not the number it was made at.
    /// </summary>
    public static int Version { get; private set; }

    private static string? usedMono;
    private static string? usedEnglish;
    private static string? usedOther;
    private static FontWeight lightWeight = FontWeight.Light;
    private static FontWeight normalWeight = FontWeight.Normal;
    private static FontWeight boldWeight = FontWeight.Bold;

    // The families of the two fonts of the interface as a chain, one name at
    // a time, and the chain from each name to its end, for the formatter to
    // pick the first that has the letters of a piece (see Family).
    private static string[] englishNames = Stack.Split(", ");
    private static string[] otherNames = Stack.Split(", ");
    private static FontFamily[] englishFamilies = Families(Stack);
    private static FontFamily[] otherFamilies = Families(Stack);

    // The letters each family has, as it was asked once: a font does not
    // gain or lose a letter while the app runs.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        (string Family, int Letter), bool> covered = [];

    // The culture of the language of the interface when its letters are also the letters of another language (the Chinese, the Japanese,
    // the Korean), and the fonts the platform matched for those letters: the fonts of one language draw the shared letters in its shapes,
    // and which font is installed is not the same on two computers, so none is named here.
    private static CultureInfo? scriptCulture;

    private static readonly CultureInfo Japanese =
        CultureInfo.GetCultureInfo("ja");

    private static readonly CultureInfo Korean =
        CultureInfo.GetCultureInfo("ko");

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        (string Culture, int Letter), FontFamily?> matched = [];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        string, FontFamily> namedFamilies = [];

    // How many families at the start of the chain of the other scripts are the person's own choice: the general and the system's fonts
    // are behind the font of the language.
    private static int otherChosen;

    /// <summary>
    /// The font of the interface, and of every text that is given none. It is the English font, the font of the other scripts, the general
    /// font and the system's stack, and it ends in a name that marks it. The formatter of the text (<see cref="ScriptTextFormatter"/>) draws a
    /// text with this family letter by letter: a Latin letter with <see cref="English"/> and any other letter with <see cref="Other"/>. Nothing
    /// sets it on a text: the windows hand it down.
    /// </summary>
    public static FontFamily System { get; private set; } =
        new(Stack + ", " + UiMarker + "0");

    /// <summary>The font of the Latin letters: the English font, then the general one, then the system's stack.</summary>
    public static FontFamily English { get; private set; } = new(Stack);

    /// <summary>
    /// The font of the letters that are not Latin: the font for the other languages, then the general one, then the system's stack. It is used
    /// whatever the language of the interface, and before the English font even where the English font has the letter too. <see cref="Family"/>
    /// takes the first of its families whose font has the letters of a piece, so a font that has none of the letters of a language gives them to
    /// the one behind it, not to the font of another piece of the text.
    /// </summary>
    public static FontFamily Other { get; private set; } = new(Stack);

    /// <summary>
    /// The font of the monospaced texts (code, the log). A text that is monospaced does not set it: it is told to take it, with
    /// <see cref="Code"/>, and then follows it when it is changed.
    /// </summary>
    public static FontFamily Mono { get; private set; } =
        new("monospace, " + MonoMarker + "0");

    // The blocks of the emoji, and the signs that join them into one (the
    // joiner, the variation selector, the keycap), as a range of code points.
    private const string EmojiBlocks =
        "U+200D, U+20E3, U+231A-231B, U+23E9-23F3, U+23F8-23FA, U+25FD-25FE, " +
        "U+2600-27BF, U+2B1B-2B1C, U+2B50, U+2B55, U+FE0F, U+1F000-1FAFF";

    /// <summary>
    /// What the font manager of Avalonia is given when the app starts (<c>.With(Fonts.ManagerOptions)</c>): the colour emoji fonts, for the
    /// emoji. A glyph that no font of a text has is looked for by the platform, and fontconfig on Linux can answer with a font that has it in
    /// one colour (Symbola draws the emoji as outlines) and not with the colour one. So the colour fonts are asked first, by the names they have
    /// on each system (the one that is installed answers, the others are skipped), and only for the blocks of the emoji: the letters and the
    /// signs of a text are left to the fonts of the text.
    /// </summary>
    public static FontManagerOptions ManagerOptions { get; } = new() {
        FontFallbacks = [
            ColorEmoji("Apple Color Emoji"),
            ColorEmoji("Segoe UI Emoji"),
            ColorEmoji("Noto Color Emoji"),
        ]
    };

    private static FontFallback ColorEmoji(string family)
    {
        return new FontFallback {
            FontFamily = new FontFamily(family),
            UnicodeRange = UnicodeRange.Parse(EmojiBlocks),
        };
    }

    /// <summary>
    /// The three kinds of weight a text can ask for. What it is drawn in is not the number it asks for but the one chosen for its kind in the
    /// font settings (<see cref="Drawn"/>), whoever draws it, so a text asks for a kind and never for a number.
    /// </summary>
    public static FontWeight Light => FontWeight.Light;

    public static FontWeight Normal => FontWeight.Normal;

    public static FontWeight Bold => FontWeight.Bold;

    /// <summary>
    /// The weight a text that asks for <paramref name="asked"/> is drawn in: the one chosen for the kind it is nearest to. A weight up to
    /// 350 is of the kind Light, up to 550 Normal and a heavier one Bold, so Medium is Normal and SemiBold is Bold.
    /// </summary>
    public static FontWeight Drawn(FontWeight asked)
    {
        return (int)asked <= 350 ? lightWeight
            : (int)asked <= 550 ? normalWeight
            : boldWeight;
    }

    /// <summary>Takes the fonts and weights of the preferences; new families are made when any of them changed, so that what holds the old ones can tell.</summary>
    public static void Use(Preferences p)
    {
        var general = Chosen(p.Font);
        // Null and the empty name follow the general font; the chain of the
        // general font itself is the system's own.
        var english = Chain(Chosen(p.EnglishFont), general);
        var chosenOther = Chosen(p.OtherFont);
        var other = Chain(chosenOther, general);
        var mono = Chosen(p.MonoFont);
        var monospaced = mono == null ? "monospace" : mono + ", monospace";
        var culture = ScriptCulture(p.Locale);
        var light = (FontWeight)p.LightWeight;
        var normal = (FontWeight)p.NormalWeight;
        var bold = (FontWeight)p.BoldWeight;
        // Preferences that look the same are the same families: what holds
        // a family takes an equal one to be the same, and a new one to be a
        // change, and a weight is a change of the families too, since it is
        // by the families that texts are told to be drawn again.
        if (english != usedEnglish || other != usedOther ||
            monospaced != usedMono || light != lightWeight ||
            normal != normalWeight || bold != boldWeight ||
            !Equals(culture, scriptCulture)) {
            usedEnglish = english;
            usedOther = other;
            usedMono = monospaced;
            scriptCulture = culture;
            otherChosen = chosenOther == null
                ? 0
                : chosenOther.Split(", ").Length;
            lightWeight = light;
            normalWeight = normal;
            boldWeight = bold;
            Version++;
            englishNames = english.Split(", ");
            otherNames = other.Split(", ");
            englishFamilies = Families(english);
            otherFamilies = Families(other);
            English = new FontFamily(english);
            Other = new FontFamily(other);
            System = new FontFamily(
                $"{Merge(english, other)}, {UiMarker}{Version}");
            Mono = new FontFamily($"{monospaced}, {MonoMarker}{Version}");
        }

        var app = Application.Current;
        if (app != null)
            Defaults(app);
    }

    /// <summary>
    /// Makes the interface's font the default one of the app: the resource that the window and the controls of the theme take their font from.
    /// The text that is given no font inherits it, and a change of the fonts is handed down to all of it at once.
    /// </summary>
    public static void Defaults(Application app)
    {
        app.Resources[DefaultFont] = System;
        app.Resources[MonoFont] = Mono;
    }

    /// <summary>
    /// Makes a text monospaced: it takes <see cref="Mono"/> and follows it when the font is changed. A text that is given the family itself
    /// would keep the one it was given.
    /// </summary>
    public static void Code(StyledElement text)
    {
        text.Bind(TextElement.FontFamilyProperty,
            text.GetResourceObservable(MonoFont));
    }

    // The names a font falls back through: the chosen one, the general one
    // (also when none is chosen), then the stack. Duplicates are left out.
    private static string Chain(string? chosen, string? general)
    {
        var names = new List<string>();
        if (!string.IsNullOrEmpty(chosen))
            names.Add(chosen);
        if (general != null && !names.Contains(general))
            names.Add(general);
        names.Add(Stack);
        return string.Join(", ", names);
    }

    private static string Merge(string english, string other)
    {
        var stack = Stack.Split(", ");
        var names = new List<string>();
        foreach (var part in new[] {
                     english, other
                 }) {
            foreach (var name in part.Split(", ")) {
                if (!stack.Contains(name) && !names.Contains(name))
                    names.Add(name);
            }
        }

        names.Add(Stack);
        return string.Join(", ", names);
    }

    /// <summary>Whether <paramref name="family"/> is the family of the interface (of any time), whose text is cut by its letters.</summary>
    public static bool IsUi(FontFamily family)
    {
        var names = family.FamilyNames;
        return names.Count > 1 &&
               names[names.Count - 1]
                   .StartsWith(UiMarker, StringComparison.Ordinal);
    }

    /// <summary>
    /// The family of the interface's font that draws a piece of the text: the first family of the English font (or of the font of the other
    /// scripts), in the order they are chosen, whose font has every letter of the piece, and the families after it, so that a letter no font of
    /// the piece has is given to the fonts behind. The font chosen for the other scripts comes before the font of the language; the general
    /// and the system's fonts come after it, as the font of the system may be one of another language that draws the same letters. A piece
    /// without a letter keeps the first family. The families of a chain are not left to the text shaping to walk: Skia gives a run whose family
    /// cannot draw a letter to the font of the fallback rather than to the next family of the chain, and gives another piece of the same text
    /// the next family, so the very same letter is drawn in two fonts.
    /// </summary>
    internal static FontFamily Family(ReadOnlySpan<char> text, bool english)
    {
        var names = english ? englishNames : otherNames;
        var families = english ? englishFamilies : otherFamilies;
        for (var at = 0; at < names.Length; at++) {
            if (!Covers(names[at], text))
                continue;
            if (!english && at >= otherChosen) {
                var language = Matched(text);
                if (language != null)
                    return language;
            }

            return families[at];
        }

        if (!english) {
            var language = Matched(text);
            if (language != null)
                return language;
        }

        return families[0];
    }

    /// <summary>The culture whose shapes the letters of a piece are drawn in (see <see cref="Family"/>), or null to keep the text's own.</summary>
    internal static CultureInfo? PieceCulture(ReadOnlySpan<char> text)
    {
        var letter = FirstLetter(text);
        return letter == 0 ? null : CultureOf(letter);
    }

    // The font the platform matches for the language of the first letter of the piece, when it has every letter of it; null when the
    // platform knows none. A font named in the code would be there on one computer and missing on the next.
    private static FontFamily? Matched(ReadOnlySpan<char> text)
    {
        if (Application.Current == null)
            return null;
        var letter = FirstLetter(text);
        if (letter == 0)
            return null;
        var culture = CultureOf(letter);
        if (culture == null)
            return null;
        var key = (culture.Name, letter);
        if (matched.TryGetValue(key, out var known))
            return known;
        FontFamily? family = null;
        if (FontManager.Current.TryMatchCharacter(letter, FontStyle.Normal,
                FontWeight.Normal, FontStretch.Normal, null, culture,
                out var typeface)) {
            var name = typeface.FontFamily.FamilyNames[0];
            family = namedFamilies.GetOrAdd(name, n => new FontFamily(n));
        }

        if (family != null && !Covers(family.FamilyNames[0], text))
            return null;
        matched[key] = family;
        return family;
    }

    // The culture of the language a letter belongs to when its letters are also the letters of another language: the Japanese and the
    // Korean scripts are theirs alone, and the Chinese letters are the language of the interface's.
    private static CultureInfo? CultureOf(int letter)
    {
        if (IsKana(letter))
            return Japanese;
        if (IsHangul(letter))
            return Korean;
        return IsHan(letter) ? scriptCulture : null;
    }

    // The culture of the language of the interface when it is one whose letters are also another language's; null for the others.
    private static CultureInfo? ScriptCulture(string? locale)
    {
        var name = locale switch {
            "zh-CN" or "zh-Hans" => "zh-CN",
            "zh-TW" or "zh-HK" or "zh-Hant" => "zh-TW",
            "ja" => "ja",
            "ko" => "ko",
            _ => null
        };
        if (name == null)
            return null;
        try {
            return CultureInfo.GetCultureInfo(name);
        } catch (CultureNotFoundException e) {
            logger.Exception("Fonts", e);
            return null;
        }
    }

    // The first letter of the piece that is not Latin, as a code point; 0 when it has none.
    private static int FirstLetter(ReadOnlySpan<char> text)
    {
        for (var at = 0; at < text.Length;) {
            Rune.DecodeFromUtf16(text[at..], out var rune, out var used);
            at += used;
            if (Rune.IsLetter(rune) && rune.Value > 0x7F)
                return rune.Value;
        }

        return 0;
    }

    private static bool IsKana(int letter)
    {
        return letter is >= 0x3040 and <= 0x30FF or
            >= 0x31F0 and <= 0x31FF or >= 0xFF66 and <= 0xFF9D;
    }

    private static bool IsHangul(int letter)
    {
        return letter is >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or
            >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7AF;
    }

    private static bool IsHan(int letter)
    {
        return letter is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or
            >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x3FFFF;
    }

    // Whether the font of a family has every letter of the text. What is not
    // a letter is left to the font that draws the letters around it, and a
    // text without a letter is not told away from the first family, since
    // the fallbacks of the app draw the emoji and the signs.
    private static bool Covers(string family, ReadOnlySpan<char> text)
    {
        var letters = false;
        for (var at = 0; at < text.Length;) {
            Rune.DecodeFromUtf16(text[at..], out var rune, out var used);
            at += used;
            if (!Rune.IsLetter(rune))
                continue;
            letters = true;
            if (!Has(family, rune.Value))
                return false;
        }

        return letters;
    }

    // Whether the font of a family has the letter, asked of the font manager
    // once for each pair, since the formatter asks it for every run. The
    // manager answers a name that no font has with the default font, so the
    // answer counts only when it is the font of the family that was asked.
    // Where there is no font manager (nothing is drawn) every font has it.
    private static bool Has(string family, int letter)
    {
        if (covered.TryGetValue((family, letter), out var known))
            return known;
        // With no app there is no font manager to ask, and nothing is drawn:
        // the answer is not kept, since the manager comes with the app.
        if (Application.Current == null)
            return true;
        var manager = FontManager.Current;
        var has = manager.TryGetGlyphTypeface(new Typeface(family),
                      out var glyphs) && glyphs.FamilyName == family &&
                  glyphs.CharacterToGlyphMap.TryGetGlyph(letter, out _);
        covered[(family, letter)] = has;
        return has;
    }

    // The family of each name of a chain, to the end of the chain: the font
    // of a piece and the fonts behind it, made once.
    private static FontFamily[] Families(string chain)
    {
        return [.. Suffixes(chain).Select(f => new FontFamily(f))];
    }

    // The chain from each of its names to its end.
    private static string[] Suffixes(string chain)
    {
        var names = chain.Split(", ");
        var suffixes = new string[names.Length];
        suffixes[names.Length - 1] = names[names.Length - 1];
        for (var i = names.Length - 2; i >= 0; i--)
            suffixes[i] = names[i] + ", " + suffixes[i + 1];
        return suffixes;
    }

    /// <summary>
    /// The length of the first piece of <paramref name="text"/>, and whether it is drawn in the English font (otherwise in the font of the other
    /// scripts). A piece runs up to the first letter of the other kind: a Latin letter takes the English font and any other letter the other
    /// font. What is not a letter (digits, spaces, punctuation, signs, marks) goes with the letter before it, or with the first letter after it
    /// at the start of the text, and a text without a letter is English.
    /// </summary>
    public static (int Length, bool English) Piece(ReadOnlySpan<char> text)
    {
        // The first letter says which kind the piece is; what is before it
        // goes with it. The piece ends at the first letter of the other kind.
        var at = 0;
        var kind = Latin;
        while (at < text.Length) {
            var found = KindAt(text, at, out var used);
            at += used;
            if (found != None) {
                kind = found;
                break;
            }
        }

        while (at < text.Length) {
            var found = KindAt(text, at, out var used);
            if (found != None && found != kind)
                return (at, kind == Latin);
            at += used;
        }

        return (text.Length, kind == Latin);
    }

    private const int None = 0;
    private const int Latin = 1;
    private const int NotLatin = 2;

    // What the character at a place is: not a letter, a Latin letter or any
    // other, and how many chars it is made of. ASCII, most of what is
    // written, is told without decoding it.
    private static int KindAt(ReadOnlySpan<char> text, int at, out int used)
    {
        var c = text[at];
        if (c < 0x80) {
            used = 1;
            return char.IsAsciiLetter(c) ? Latin : None;
        }

        Rune.DecodeFromUtf16(text[at..], out var rune, out used);
        return !Rune.IsLetter(rune) ? None : IsLatin(rune) ? Latin : NotLatin;
    }

    // The letters of the Latin scripts: ASCII, Latin-1, the extended Latin
    // blocks, the phonetic ones and the ligatures.
    private static bool IsLatin(Rune rune)
    {
        var v = rune.Value;
        return v is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or 0xAA or 0xBA
            or >= 0xC0 and <= 0x2AF or >= 0x1D00 and <= 0x1DBF
            or >= 0x1E00 and <= 0x1EFF or >= 0x2C60 and <= 0x2C7F
            or >= 0xA720 and <= 0xA7FF or >= 0xAB30 and <= 0xAB6F
            or >= 0xFB00 and <= 0xFB06;
    }

    /// <summary>Whether two preferences look different to the interface, in the same language.</summary>
    public static bool Differs(Preferences a, Preferences b)
    {
        return a.Font != b.Font || a.EnglishFont != b.EnglishFont ||
               a.OtherFont != b.OtherFont || a.MonoFont != b.MonoFont ||
               a.LightWeight != b.LightWeight ||
               a.NormalWeight != b.NormalWeight || a.BoldWeight != b.BoldWeight;
    }

    // An empty name is the system's own font.
    private static string? Named(string? name)
    {
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    // The names of the system's font: the stack of theme.tsx on the systems
    // it is written for, and on Linux the font the desktop sets.
    private static string SystemStack()
    {
        if (!OperatingSystem.IsLinux())
            return "-apple-system, BlinkMacSystemFont, SF Pro Text, " +
                   "Segoe UI Variable Text, Segoe UI, system-ui, " +
                   "Helvetica Neue, sans-serif";
        var desktop = DesktopFont();
        return desktop == null ? "sans-serif" : desktop + ", sans-serif";
    }

    // The font a Linux desktop sets for its own text. Each keeps it where its
    // own settings live: KDE in kdeglobals, Xfce in the xsettings of xfconf,
    // LXQt in lxqt.conf, and the GTK desktops (GNOME, Cinnamon, MATE, Unity,
    // Budgie) in gsettings, or in the settings of a GTK toolkit when nothing
    // answers there. Null when no desktop sets one, and fontconfig's own is
    // the system's.
    private static string? DesktopFont()
    {
        var config = Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData);
        if (config.Length == 0)
            return null;
        var desktop = DesktopName();
        var kde = IniValue(Path.Combine(config, "kdeglobals"), "General",
            "font");
        var xfce = XfceFont(Path.Combine(config, "xfce4", "xfconf",
            "xfce-perchannel-xml", "xsettings.xml"));
        var gtk = IniValue(Path.Combine(config, "gtk-4.0", "settings.ini"),
                      "Settings", "gtk-font-name") ??
                  IniValue(Path.Combine(config, "gtk-3.0", "settings.ini"),
                      "Settings", "gtk-font-name");
        var lxqt = IniValue(Path.Combine(config, "lxqt", "lxqt.conf"),
            "General", "font");
        var value = desktop switch {
            "kde" => kde ?? gtk ?? xfce ?? lxqt,
            "xfce" => xfce ?? gtk ?? kde ?? lxqt,
            "lxqt" => lxqt ?? kde ?? gtk ?? xfce,
            "gnome" or "cinnamon" or "mate" =>
                GtkFont(desktop) ?? gtk ?? kde ?? xfce ?? lxqt,
            // The other desktops set no font of their own, and a GTK one
            // that is there is the one their applications use.
            _ => kde ?? xfce ?? gtk ?? lxqt,
        };
        return value == null ? null : Chosen(FamilyOf(value));
    }

    // Which desktop the session is: from the names the session gives itself.
    private static string DesktopName()
    {
        var names =
            (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ??
             "") + " " +
            (Environment.GetEnvironmentVariable("XDG_SESSION_DESKTOP") ??
             "") + " " +
            (Environment.GetEnvironmentVariable("DESKTOP_SESSION") ?? "");
        names = names.ToLowerInvariant();
        if (names.Contains("kde") || names.Contains("plasma"))
            return "kde";
        if (names.Contains("xfce"))
            return "xfce";
        if (names.Contains("lxqt"))
            return "lxqt";
        if (names.Contains("cinnamon"))
            return "cinnamon";
        if (names.Contains("mate"))
            return "mate";
        if (names.Contains("gnome") || names.Contains("unity") ||
            names.Contains("budgie") || names.Contains("pantheon"))
            return "gnome";
        return "";
    }

    // The font the GTK desktops keep in gsettings, which is where their
    // settings go: the schema of the desktop, and the value it answers with,
    // between quotes.
    private static string? GtkFont(string desktop)
    {
        var schema = desktop switch {
            "cinnamon" => "org.cinnamon.desktop.interface",
            "mate" => "org.mate.interface",
            _ => "org.gnome.desktop.interface",
        };
        var value = Run("gsettings", "get", schema, "font-name");
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    // The font Xfce keeps in its xsettings: the value of the property Gtk's
    // FontName of the channel.
    internal static string? XfceFont(string file)
    {
        try {
            var doc = global::System.Xml.Linq.XDocument.Load(file);
            return doc.Descendants("property")
                .Where(p => (string?)p.Attribute("name") == "Gtk")
                .SelectMany(p => p.Elements("property"))
                .Where(p => (string?)p.Attribute("name") == "FontName")
                .Select(p => (string?)p.Attribute("value"))
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        } catch (global::System.Xml.XmlException) {
            return null;
        }
    }

    // What a command of the system answers, or null when it is not there or
    // takes too long.
    private static string? Run(string command, params string[] args)
    {
        ProcessStartInfo info = new(command) {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        try {
            using var process = Process.Start(info);
            if (process == null)
                return null;
            // The answer is short: it waits in the pipe while the command ends.
            if (!process.WaitForExit(500)) {
                process.Kill();
                return null;
            }

            var text = process.StandardOutput.ReadToEnd().Trim();
            return text.Length == 0 ? null : text;
        } catch (global::System.ComponentModel.Win32Exception) {
            return null;
        } catch (InvalidOperationException) {
            return null;
        } catch (IOException) {
            return null;
        }
    }

    // The value of a key in a section of an ini file, or null when the file
    // or the key is not there.
    internal static string? IniValue(string file, string section, string key)
    {
        string[] lines;
        try {
            lines = File.ReadAllLines(file);
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }

        var inside = false;
        foreach (var raw in lines) {
            var line = raw.Trim();
            if (line.StartsWith('[')) {
                inside = line == $"[{section}]";
                continue;
            }

            if (!inside)
                continue;
            var at = line.IndexOf('=');
            if (at >= 0 && line[..at].Trim() == key)
                return line[(at + 1)..].Trim();
        }

        return null;
    }

    // The family of a font description: "Noto Sans,10,-1,..." as KDE writes
    // it, "Noto Sans 10" as Pango does, or that between quotes as gsettings
    // answers it.
    internal static string FamilyOf(string description)
    {
        description = description.Trim().Trim('\'', '"');
        var at = description.IndexOf(',');
        if (at >= 0)
            return description[..at].Trim();
        var space = description.LastIndexOf(' ');
        if (space > 0) {
            var size = description[(space + 1)..];
            if (size.Length > 0 &&
                size.All(c => char.IsDigit(c) || c == '.'))
                return description[..space].Trim();
        }

        return description.Trim();
    }

    // The family a name of the preferences names. fontconfig knows a family
    // by its name, and a font by its full name, which is the family and the
    // style ("Noto Sans CJK SC Medium"): the font settings list some fonts by
    // the full name, and a name that names no family at all is given some
    // other font by Skia, which draws letters that were not asked for in it
    // (and in its weight). A name that no font has is kept as it is, and the
    // letters it cannot draw fall to the fonts behind it in the chain. The
    // name kept is the family's English one, the name Skia knows, when the
    // desktop names a font in the language of the person ("苹方-简").
    internal static string? Chosen(string? name)
    {
        var wanted = Named(name);
        if (wanted == null)
            return null;
        var family = Answer("family", wanted);
        if (family != null) {
            // A name Skia matches as it is is the one to ask for: fontconfig
            // may name a font in several languages, and the other names of
            // the answer are not what the font settings show.
            return Matches(wanted) ? wanted : EnglishFamilyOf(family, wanted);
        }

        var full = Answer("fullname", wanted);
        return full == null ? wanted : EnglishFamilyName(full);
    }

    // Whether Skia has a font by this name: a localized name of a font
    // ("苹方-简") is given the font of the fallback, whose family is another
    // name. Where there is no font manager (nothing is drawn) the name is
    // kept as it is.
    private static bool Matches(string name)
    {
        if (Application.Current == null)
            return true;
        var manager = FontManager.Current;
        return manager.TryGetGlyphTypeface(new Typeface(name),
            out var glyphs) && glyphs.FamilyName == name;
    }

    // The families of the fonts that fontconfig knows by one of their
    // properties, and the languages of those names, one line for each font
    // it knows so: the first one, or null when no font is named so.
    private static string? Answer(string property, string name)
    {
        var answer = Run("fc-list", "--format", "%{family}\t%{familylang}\n",
            Pattern(property, name));
        if (answer == null)
            return null;
        var end = answer.IndexOf('\n');
        return end < 0 ? answer : answer[..end];
    }

    // The English name in what fc-match answers, for a name that asks for a
    // font that it matched: the answer is that font's names, and the English
    // one is the one Skia knows.
    internal static string EnglishFamilyName(string answer)
    {
        var tab = answer.IndexOf('\t');
        if (tab < 0)
            return answer.Trim();
        var names = answer[..tab].Split(',').Select(n => n.Trim()).ToArray();
        var langs = answer[(tab + 1)..].Split(',').Select(l => l.Trim())
            .ToArray();
        for (var i = 0; i < names.Length; i++)
            if (i < langs.Length && langs[i].StartsWith("en",
                    StringComparison.OrdinalIgnoreCase))
                return names[i];
        return names[0];
    }

    // The fontconfig pattern that asks for a font by one of its properties.
    // A bare name is a pattern of its own language: "-" starts the size
    // ("苹方-简" is the family "苹方" at the size "简"), "," starts the next
    // family, ":" the properties and "=" a value, so a name that has one of
    // them is matched as something else and fontconfig answers with its
    // fallback. Named by a property, with those signs escaped, it is taken as
    // it is.
    internal static string FamilyPattern(string family)
    {
        return Pattern("family", family);
    }

    internal static string Pattern(string property, string name)
    {
        var text = new StringBuilder(":").Append(property).Append('=');
        foreach (var c in name) {
            if (c is '\\' or '-' or ',' or ':' or '=')
                text.Append('\\');
            text.Append(c);
        }

        return text.ToString();
    }

    // The English name in what fc-match answers: the names of the matched
    // font, a tab, and the language of each name. The name is kept when the
    // answer does not name it at all, since the answer is then some other
    // font that fontconfig falls back to.
    internal static string EnglishFamilyOf(string answer, string requested)
    {
        var tab = answer.IndexOf('\t');
        if (tab < 0)
            return requested;
        var names = answer[..tab].Split(',');
        var langs = answer[(tab + 1)..].Split(',');
        var known = false;
        for (var i = 0; i < names.Length; i++)
            known |= names[i].Trim() == requested;
        if (!known)
            return requested;
        for (var i = 0; i < names.Length && i < langs.Length; i++)
            if (langs[i].Trim().StartsWith("en",
                    StringComparison.OrdinalIgnoreCase))
                return names[i].Trim();
        return requested;
    }

    /// <summary>
    /// Puts the middle of the letters of a one-line text at the middle of its box. A font draws its line with room above and below that is not the same on both sides (differently from one font to the next), so a text centred by its box can sit high or low beside an icon. The text must have its string, font and size.
    /// </summary>
    public static void Center(TextBlock text)
    {
        if (string.IsNullOrEmpty(text.Text))
            return;
        text.RenderTransform = new TranslateTransform(0,
            CenterShift(text.Text, text.IsSet(TextBlock.FontFamilyProperty)
                ? text.FontFamily
                : System, text.FontStyle, text.FontWeight, text.FontSize));
    }

    /// <summary>
    /// How far down a one-line text is moved to put the middle of its letters
    /// at the middle of its box, for a font of the given size and style. A
    /// box (a text field's) is moved the same way.
    /// </summary>
    public static double CenterShift(string text, FontFamily family,
        FontStyle style, FontWeight weight, double size)
    {
        var layout = new TextLayout(text,
            new Typeface(family, style, weight), size, null);
        // The middle of capitals and of ideographs is about 0.36 em above the baseline.
        return layout.Height / 2 - (layout.Baseline - 0.36 * size);
    }

    /// <summary>The names of the fonts installed, sorted.</summary>
    public static IReadOnlyList<string> Installed()
    {
        return [
            .. FontManager.Current.SystemFonts.Select(f => f.Name).Distinct()
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
        ];
    }
}
