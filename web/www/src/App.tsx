import { useEffect, useState } from "react";
import { Image, Pressable, ScrollView, StyleSheet, Text, View, useColorScheme, useWindowDimensions, type ViewStyle } from "react-native";
import { Glyph } from "./Glyph.js";
import { Link } from "./Link.js";
import { detectLanguage, LANGUAGES, TEXT, type LangId, type SiteText } from "./i18n.js";
import { themes, type Colors } from "./theme.js";
import logo from "./logo.svg";

const WIDE = 900;
const GITHUB = "https://github.com/imrcpan/ohmatrix";
const RELEASES = `${GITHUB}/releases`;
const WEB_APP = "https://web.ohmatrix.org/";

const THEME_KEY = "ohmatrix.site.theme";
const LANGUAGE_KEY = "ohmatrix.site.language";

type Mode = "light" | "dark";

// The top bar stays at the top while the page scrolls. The style types of React Native do not name `sticky`,
// because a phone has no scroll port to stick to; the web renderer does, so the value is passed as it is.
// The top bar stays at the top of the screen while the page scrolls. The style types of React Native do not name
// `sticky`, because a phone has no scroll port to stick to; the web renderer does, so the value is passed as it is.
const sticky = { position: "sticky", top: 0 } as unknown as ViewStyle;
const fixedFill = { position: "fixed", top: 0, right: 0, bottom: 0, left: 0 } as unknown as ViewStyle;

function read(key: string): string | null {
  try {
    return window.localStorage.getItem(key);
  } catch {
    // The choice is not remembered (private browsing), and the site works all the same.
    return null;
  }
}

function write(key: string, value: string) {
  try {
    window.localStorage.setItem(key, value);
  } catch {
    // The choice is not remembered, and the site works all the same.
  }
}

function startLanguage(): LangId {
  const saved = read(LANGUAGE_KEY);
  if (saved != null && LANGUAGES.some((l) => l.id === saved)) return saved as LangId;
  const tags = typeof navigator === "undefined" ? [] : [navigator.language, ...(navigator.languages ?? [])];
  return detectLanguage(tags);
}

function startTheme(): Mode | null {
  const saved = read(THEME_KEY);
  return saved === "light" || saved === "dark" ? saved : null;
}

const PLATFORMS: readonly { name: string; status: "inTesting" | "planned" }[] = [
  { name: "Android", status: "inTesting" },
  { name: "Web", status: "inTesting" },
  { name: "Linux", status: "planned" },
  { name: "Windows", status: "planned" },
  { name: "macOS", status: "planned" },
];

export function App() {
  const system = useColorScheme();
  const [chosen, setChosen] = useState<Mode | null>(startTheme);
  const mode: Mode = chosen ?? (system === "dark" ? "dark" : "light");
  const c = themes[mode];
  const [lang, setLang] = useState<LangId>(startLanguage);
  const t: SiteText = TEXT[lang];
  const { width } = useWindowDimensions();
  const wide = width >= WIDE;

  // The language of the page is the one chosen, for a screen reader and for the browser.
  useEffect(() => {
    document.documentElement.lang = lang;
  }, [lang]);

  const chooseLanguage = (id: LangId) => {
    setLang(id);
    write(LANGUAGE_KEY, id);
  };

  const toggleTheme = () => {
    const next: Mode = mode === "dark" ? "light" : "dark";
    setChosen(next);
    write(THEME_KEY, next);
  };

  return (
    <View style={[styles.page, { backgroundColor: c.bg }]}>
      <TopBar t={t} c={c} mode={mode} language={lang} wide={wide} onLanguage={chooseLanguage} onTheme={toggleTheme} />

      <View nativeID="top" style={[styles.hero, { paddingTop: wide ? 104 : 64 }]}>
        <Image source={{ uri: logo }} style={styles.logo} accessibilityLabel="OhMatrix" />
        <Text role="heading" aria-level={1} style={[styles.title, { color: c.text, fontSize: wide ? 56 : 40 }]}>
          {t.hero.title}
        </Text>
        <Text style={[styles.intro, { color: c.muted, fontSize: wide ? 19 : 17 }]}>{t.hero.intro}</Text>
        <View style={styles.heroActions}>
          <Link href={RELEASES} external style={[styles.primary, { backgroundColor: c.accent }]}>
            {t.hero.get}
          </Link>
          <Link href={GITHUB} external style={[styles.secondary, { borderColor: c.line, color: c.text }]}>
            {t.hero.github}
          </Link>
          <Link href={WEB_APP} external style={[styles.secondary, { borderColor: c.line, color: c.text }]}>
            {t.hero.web}
          </Link>
        </View>
      </View>

      <Section c={c} id="features" title={t.features.title}>
        <View style={styles.grid}>
          {t.features.items.map((f) => (
            <View key={f.title} style={[styles.card, { backgroundColor: c.surface, width: wide ? "31.5%" : "100%" }]}>
              <Text role="heading" aria-level={3} style={[styles.cardTitle, { color: c.text }]}>
                {f.title}
              </Text>
              <Text style={[styles.cardBody, { color: c.muted }]}>{f.body}</Text>
            </View>
          ))}
        </View>
      </Section>

      <Section c={c} id="platforms" title={t.platforms.title}>
        <View style={styles.platforms}>
          {PLATFORMS.map((p) => (
            <View key={p.name} style={[styles.platform, { borderColor: c.line }]}>
              <Text style={[styles.platformName, { color: c.text }]}>{p.name}</Text>
              <Text style={{ color: p.status === "planned" ? c.muted : c.accent, fontSize: 14 }}>
                {p.status === "planned" ? t.platforms.planned : t.platforms.inTesting}
              </Text>
            </View>
          ))}
        </View>
      </Section>

      <View style={[styles.footer, { borderTopColor: c.line }]}>
        <Text style={{ color: c.muted, fontSize: 14 }}>
          <Link href={GITHUB} external style={{ color: c.accent }}>
            {t.footer.source}
          </Link>
          {" · "}
          {t.footer.license}
        </Text>
      </View>
    </View>
  );
}

function TopBar({
  t,
  c,
  mode,
  language,
  wide,
  onLanguage,
  onTheme,
}: {
  t: SiteText;
  c: Colors;
  mode: Mode;
  language: LangId;
  wide: boolean;
  onLanguage: (id: LangId) => void;
  onTheme: () => void;
}) {
  const [menu, setMenu] = useState(false);
  const current = LANGUAGES.find((l) => l.id === language) ?? LANGUAGES[0]!;

  return (
    <View style={[styles.nav, sticky, { backgroundColor: c.bg, borderBottomColor: c.line }]}>
      <View style={[styles.navInner, { paddingHorizontal: wide ? 20 : 14, gap: wide ? 24 : 10 }]}>
        <Link href="#top" style={styles.brand}>
          <Image source={{ uri: logo }} style={styles.brandMark} accessibilityLabel="OhMatrix" />
          <Text numberOfLines={1} style={[styles.brandName, { color: c.text }]}>
            OhMatrix
          </Text>
        </Link>

        {wide && (
          <View style={styles.navLinks}>
            <Link href="#features" style={[styles.navLink, { color: c.muted }]}>
              {t.nav.features}
            </Link>
            <Link href="#platforms" style={[styles.navLink, { color: c.muted }]}>
              {t.nav.platforms}
            </Link>
          </View>
        )}

        <View style={styles.navRight}>
          <View style={styles.languageAnchor}>
            <Pressable
              onPress={() => setMenu(!menu)}
              accessibilityRole="button"
              accessibilityLabel={t.nav.language}
              style={({ pressed }) => [styles.iconButton, { backgroundColor: pressed || menu ? c.surface : "transparent" }]}
            >
              <Glyph name="globe" color={c.muted} size={22} />
              {wide && <Text style={[styles.iconButtonText, { color: c.muted }]}>{current.label}</Text>}
            </Pressable>

            {menu && (
              <>
                <Pressable style={[styles.scrim, fixedFill]} onPress={() => setMenu(false)} accessible={false} />
                <View style={[styles.menu, { backgroundColor: c.bg, borderColor: c.line, shadowColor: c.shadow }]}>
                  <ScrollView style={styles.menuScroll}>
                    {LANGUAGES.map((l) => (
                      <Pressable
                        key={l.id}
                        onPress={() => {
                          onLanguage(l.id);
                          setMenu(false);
                        }}
                        accessibilityRole="button"
                        style={({ pressed }) => [styles.menuRow, { backgroundColor: pressed ? c.surface : "transparent" }]}
                      >
                        <Text style={[styles.menuText, { color: l.id === language ? c.accent : c.text }]}>{l.label}</Text>
                        {l.id === language && <Glyph name="check" color={c.accent} size={16} />}
                      </Pressable>
                    ))}
                  </ScrollView>
                </View>
              </>
            )}
          </View>

          <Pressable
            onPress={onTheme}
            accessibilityRole="button"
            accessibilityLabel={t.nav.theme}
            style={({ pressed }) => [styles.iconButton, { backgroundColor: pressed ? c.surface : "transparent" }]}
          >
            <Glyph name={mode === "dark" ? "sun" : "moon"} color={c.muted} size={22} />
          </Pressable>

          <Pressable
            onPress={() => window.open(GITHUB, "_blank", "noopener,noreferrer")}
            accessibilityRole="link"
            accessibilityLabel={t.nav.source}
            style={({ pressed }) => [styles.iconButton, { backgroundColor: pressed ? c.surface : "transparent" }]}
          >
            <Glyph name="github" color={c.muted} size={22} />
          </Pressable>

          {wide && (
            <Link href={RELEASES} external style={[styles.getButton, { backgroundColor: c.accent }]}>
              {t.nav.get}
            </Link>
          )}
        </View>
      </View>
    </View>
  );
}

function Section({ c, id, title, children }: { c: Colors; id: string; title: string; children: React.ReactNode }) {
  return (
    <View nativeID={id} style={styles.section}>
      <Text role="heading" aria-level={2} style={[styles.sectionTitle, { color: c.text }]}>
        {title}
      </Text>
      {children}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, width: "100%", alignItems: "center" },

  nav: { width: "100%", zIndex: 50, borderBottomWidth: 1 },
  navInner: {
    width: "100%",
    maxWidth: 1120,
    height: 56,
    paddingHorizontal: 20,
    flexDirection: "row",
    alignItems: "center",
    gap: 24,
    alignSelf: "center",
    position: "relative",
  },
  brand: { display: "flex", flexDirection: "row", alignItems: "center", gap: 9, flexShrink: 0 },
  brandMark: { width: 26, height: 26 },
  brandName: { fontSize: 17, fontWeight: "700", letterSpacing: -0.2 },
  navLinks: { flexDirection: "row", alignItems: "center", gap: 22 },
  navLink: { fontSize: 15, fontWeight: "500" },
  navRight: { flexDirection: "row", alignItems: "center", gap: 5, marginLeft: "auto" },
  languageAnchor: { position: "relative", zIndex: 60 },
  iconButton: {
    flexDirection: "row",
    alignItems: "center",
    gap: 6,
    height: 34,
    paddingHorizontal: 10,
    borderRadius: 9,
  },
  iconButtonText: { fontSize: 14, fontWeight: "500" },
  getButton: {
    color: "#ffffff",
    fontSize: 14,
    fontWeight: "600",
    paddingVertical: 8,
    paddingHorizontal: 16,
    borderRadius: 999,
    overflow: "hidden",
    marginLeft: 7,
  },
  scrim: { zIndex: 55 },
  menu: {
    position: "absolute",
    top: 52,
    right: 20,
    width: 220,
    paddingVertical: 6,
    borderRadius: 14,
    borderWidth: 1,
    zIndex: 60,
    shadowOpacity: 0.18,
    shadowRadius: 24,
    shadowOffset: { width: 0, height: 10 },
    elevation: 10,
  },
  menuScroll: { maxHeight: 400 },
  menuRow: {
    minHeight: 38,
    paddingHorizontal: 14,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    gap: 10,
  },
  menuText: { fontSize: 15 },

  hero: { alignItems: "center", gap: 14, paddingHorizontal: 24, paddingBottom: 72, maxWidth: 720 },
  logo: { width: 104, height: 104 },
  title: { fontWeight: "700", textAlign: "center", letterSpacing: -1 },
  intro: { lineHeight: 28, textAlign: "center" },
  heroActions: { flexDirection: "row", flexWrap: "wrap", justifyContent: "center", gap: 10, marginTop: 12 },
  primary: {
    color: "#ffffff",
    fontSize: 16,
    fontWeight: "600",
    paddingVertical: 12,
    paddingHorizontal: 24,
    borderRadius: 999,
    overflow: "hidden",
  },
  secondary: {
    fontSize: 16,
    fontWeight: "600",
    paddingVertical: 11,
    paddingHorizontal: 24,
    borderRadius: 999,
    borderWidth: 1,
    overflow: "hidden",
  },

  section: { width: "100%", maxWidth: 1040, paddingHorizontal: 24, paddingBottom: 64, gap: 24 },
  sectionTitle: { fontSize: 28, fontWeight: "700", letterSpacing: -0.5 },
  grid: { flexDirection: "row", flexWrap: "wrap", gap: 16 },
  card: { borderRadius: 16, padding: 24, gap: 8 },
  cardTitle: { fontSize: 18, fontWeight: "600" },
  cardBody: { fontSize: 16, lineHeight: 24 },
  platforms: { flexDirection: "row", flexWrap: "wrap", gap: 12 },
  platform: { borderWidth: 1, borderRadius: 12, paddingVertical: 12, paddingHorizontal: 20, gap: 2, minWidth: 130 },
  platformName: { fontSize: 16, fontWeight: "600" },
  footer: {
    width: "100%",
    maxWidth: 1040,
    borderTopWidth: 1,
    paddingVertical: 32,
    paddingHorizontal: 24,
    marginTop: 8,
  },
});
