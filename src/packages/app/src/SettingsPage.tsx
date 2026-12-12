import { useEffect, useRef, useState, type ComponentRef } from "react";
import { Platform, ScrollView, Text, View } from "react-native";
import { fetchLatestRelease, isNewer, pickApk, RELEASES_PAGE, type Release } from "@ohmatrix/core";
import {
  Dialog,
  fontFamily,
  Icon,
  listThemes,
  Menu,
  PrimaryButton,
  SYSTEM_THEME,
  TextButton,
  themeLabel,
  Toggle,
  useTheme,
  type Anchor,
  useNavBottom,
} from "@ohmatrix/ui";
import { useAppState, useController, useLocale, useServices, useT } from "./context.js";
import { ConfirmDialog } from "./ConfirmDialog.js";
import { FontDialog } from "./FontDialog.js";
import { LANGUAGES } from "./languages.js";
import { Group, Item, PageHeader } from "./settings/kit.js";
import { useNotice } from "./useNotice.js";
import { SCALES, useZoomChange } from "./useZoomChange.js";

/** The project page, opened outside the app from the About group. */
const REPOSITORY = "https://github.com/imrcpan/ohmatrix";

/** How long a dialog takes to fade away. */
const FADE_MS = 300;

/** The phone's ABIs in the order to try them: the APK of the first that the release has is the one offered. (The app cannot ask the phone; nearly every phone is 64-bit ARM.) */
const ANDROID_ABIS = ["arm64-v8a", "armeabi-v7a", "x86_64"];

export function SettingsPage() {
  const { colors } = useTheme();
  const nav = useNavBottom();
  const t = useT();
  const locale = useLocale();
  const controller = useController();
  const services = useServices();
  const prefs = useAppState((s) => s.prefs);
  const system = services.notifications?.kind === "system";
  const [permission, setPermission] = useState(() => services.notifications?.permission() ?? "unsupported");
  const [confirm, setConfirm] = useState(false);
  const notice = useNotice();
  const [checking, setChecking] = useState(false);
  const [update, setUpdate] = useState<Release | null>(null);
  const checkUpdate = async () => {
    if (checking) return;
    setChecking(true);
    notice.show(t("update.checking"), "progress");
    try {
      const release = await fetchLatestRelease();
      if (isNewer(release.version, services.appVersion)) {
        notice.show("", "success", 1); // the notice of the check is done; the question takes its place
        setUpdate(release);
      } else notice.show(t("update.latest"));
    } catch (e) {
      notice.show(t("update.failed", { reason: e instanceof Error ? e.message : String(e) }), "error");
    } finally {
      setChecking(false);
    }
  };
  // For now only on Android: the APK itself is opened (the browser downloads it and the system offers to install it), or the page of the release
  // when it has none for this phone.
  const install = (release: Release) => services.openLink?.(pickApk(release.assets, ANDROID_ABIS)?.url ?? release.page ?? RELEASES_PAGE);
  const serviceRef = useRef<ComponentRef<typeof View>>(null);
  const [serviceAnchor, setServiceAnchor] = useState<Anchor | null>(null);
  const [serviceMenu, setServiceMenu] = useState(false);
  const targetRef = useRef<ComponentRef<typeof View>>(null);
  const [targetAnchor, setTargetAnchor] = useState<Anchor | null>(null);
  const [targetMenu, setTargetMenu] = useState(false);
  const langRef = useRef<ComponentRef<typeof View>>(null);
  const [langAnchor, setLangAnchor] = useState<Anchor | null>(null);
  const [langMenu, setLangMenu] = useState(false);
  const scaleRef = useRef<ComponentRef<typeof View>>(null);
  const [scaleAnchor, setScaleAnchor] = useState<Anchor | null>(null);
  const [scaleMenu, setScaleMenu] = useState(false);
  const [fonts, setFonts] = useState<string[] | null>(null);
  const [fontDialog, setFontDialog] = useState(false);
  // The folder saved files go to (a desktop): null is the system's Downloads folder.
  const folderRef = useRef<ComponentRef<typeof View>>(null);
  const [folderAnchor, setFolderAnchor] = useState<Anchor | null>(null);
  const [folderMenu, setFolderMenu] = useState(false);
  const [folder, setFolder] = useState<string | null>(null);
  useEffect(() => {
    services.downloadFolder?.current().then(setFolder, () => {});
  }, [services]);
  // Read when the page opens, so that the dialog has them at once.
  useEffect(() => {
    services.listFonts?.().then(setFonts, () => setFonts([]));
  }, [services]);
  const zoom = useZoomChange();
  const themeName = prefs.theme === SYSTEM_THEME ? t("theme.system") : themeLabel(listThemes().find((x) => x.id === prefs.theme) ?? listThemes()[0]!, locale);
  const current = LANGUAGES.find((l) => l.id === locale) ?? LANGUAGES[0];

  return (
    <View style={{ flex: 1, backgroundColor: colors.bg }}>
      <PageHeader title={t("settings")} onBack={() => controller.sidebarBack()} backLabel={t("profile")} />
      <ScrollView contentContainerStyle={{ paddingBottom: 32 + nav }}>
        <Group title={t("notifications")}>
          <Item
            label={t("notif.messages")}
            icon="bell"
            chevron={false}
            right={
              <Toggle
                label={t("notif.messages")}
                value={prefs.notifications && permission === "granted"}
                disabled={permission === "unsupported"}
                onChange={(on) => {
                  if (!on) {
                    controller.setPreferences({ notifications: false });
                    return;
                  }
                  void (async () => {
                    const result = permission === "granted" ? "granted" : await services.notifications?.request();
                    setPermission(result ?? "unsupported");
                    controller.setPreferences({ notifications: result === "granted" });
                  })();
                }}
              />
            }
          />
          <Text style={{ fontSize: 13, lineHeight: 18, fontFamily, color: colors.textSecondary, marginHorizontal: 18 }}>
            {t(
              permission === "denied"
                ? system
                  ? "notif.footer.deniedSystem"
                  : "notif.footer.denied"
                : permission === "unsupported"
                  ? system
                    ? "notif.footer.unsupportedSystem"
                    : "notif.footer.unsupported"
                  : "notif.footer.default",
            )}
          </Text>
          {services.push && (
            <>
              <Item
                label={t("push.enable")}
                icon="bell"
                chevron={false}
                right={<Toggle label={t("push.enable")} value={prefs.pushEnabled} onChange={(v) => controller.setPreferences({ pushEnabled: v })} />}
              />
              <Text style={{ fontSize: 13, lineHeight: 18, fontFamily, color: colors.textSecondary, marginHorizontal: 18 }}>{t("push.footer")}</Text>
            </>
          )}
          {((prefs.notifications && permission === "granted") || (services.push && prefs.pushEnabled)) && (
            <Item
              label={t("notif.preview")}
              icon="mailUnread"
              chevron={false}
              right={
                <Toggle label={t("notif.preview")} value={prefs.notificationPreview} onChange={(v) => controller.setPreferences({ notificationPreview: v })} />
              }
            />
          )}
        </Group>
        <Group title={t("translation")}>
          <View ref={serviceRef}>
            <Item
              label={t("translation.service")}
              icon="chat"
              value={
                prefs.translationProvider
                  ? (prefs.translationProviders.find((p) => p.id === prefs.translationProvider)?.name ?? t("translation.service.none"))
                  : t("translation.service.none")
              }
              chevron={false}
              right={<Icon name="chevronDown" size={16} color={colors.textTertiary} />}
              onPress={() =>
                serviceRef.current?.measureInWindow((x: number, y: number, width: number, height: number) => {
                  setServiceAnchor({ x, y, width, height });
                  setServiceMenu(true);
                })
              }
            />
          </View>
          <View ref={targetRef}>
            <Item
              label={t("translation.target")}
              icon="globe"
              value={
                prefs.translationTargetLanguage
                  ? (LANGUAGES.find((l) => l.id === prefs.translationTargetLanguage)?.label ?? prefs.translationTargetLanguage)
                  : t("translation.target.none")
              }
              chevron={false}
              right={<Icon name="chevronDown" size={16} color={colors.textTertiary} />}
              onPress={() =>
                targetRef.current?.measureInWindow((x: number, y: number, width: number, height: number) => {
                  setTargetAnchor({ x, y, width, height });
                  setTargetMenu(true);
                })
              }
            />
          </View>
          <Item
            label={t("translation.auto")}
            icon="globe"
            chevron={false}
            right={
              <Toggle
                label={t("translation.auto")}
                value={prefs.translationAutoTranslate}
                onChange={(v) => controller.setPreferences({ translationAutoTranslate: v })}
              />
            }
          />
          <Item label={t("translation.providers")} icon="gear" onPress={() => controller.openSidebarPage("translation")} />
        </Group>
        <Group title={t("appearance")}>
          <View ref={langRef}>
            <Item
              label={t("language")}
              icon="chat"
              value={current.label}
              chevron={false}
              right={<Icon name="chevronDown" size={16} color={colors.textTertiary} />}
              onPress={() =>
                langRef.current?.measureInWindow((x, y, width, height) => {
                  setLangAnchor({ x, y, width, height });
                  setLangMenu(true);
                })
              }
            />
          </View>
          <View ref={scaleRef}>
            <Item
              label={t("zoom")}
              icon="zoomIn"
              value={`${Math.round(prefs.uiScale * 100)}%`}
              chevron={false}
              right={<Icon name="chevronDown" size={16} color={colors.textTertiary} />}
              onPress={() =>
                scaleRef.current?.measureInWindow((x, y, width, height) => {
                  setScaleAnchor({ x, y, width, height });
                  setScaleMenu(true);
                })
              }
            />
          </View>
          <Text style={{ fontSize: 13, lineHeight: 18, fontFamily, color: colors.textSecondary, marginHorizontal: 18 }}>{t("zoom.footer")}</Text>
          {services.listFonts && <Item label={t("font")} icon="font" value={prefs.font ?? t("font.system")} onPress={() => setFontDialog(true)} />}
          <Item label={t("theme")} icon="palette" value={themeName} onPress={() => controller.openSidebarPage("theme")} />
          {services.appIcons && <Item label={t("appIcon")} icon="image" onPress={() => controller.openSidebarPage("appIcon")} />}
          <Item
            label={t("ownAccent")}
            icon="palette"
            chevron={false}
            right={<Toggle label={t("ownAccent")} value={prefs.ownBubbleAccent} onChange={(v) => controller.setPreferences({ ownBubbleAccent: v })} />}
          />
          <Text style={{ fontSize: 13, lineHeight: 18, fontFamily, color: colors.textSecondary, marginHorizontal: 18 }}>{t("ownAccent.footer")}</Text>
        </Group>
        <Group title={t("advanced")}>
          {services.downloadFolder && (
            <View ref={folderRef}>
              <Item
                label={t("downloadFolder")}
                icon="download"
                value={folder ?? t("downloadFolder.default")}
                copyable
                onPress={() =>
                  folderRef.current?.measureInWindow((x, y, width, height) => {
                    setFolderAnchor({ x, y, width, height });
                    setFolderMenu(true);
                  })
                }
              />
            </View>
          )}
          <Item label={t("advanced.options")} icon="gear" onPress={() => controller.openSidebarPage("advanced")} />
        </Group>
        <Group title={t("account")}>
          <Item label={t("sessions")} icon="device" onPress={() => controller.openSidebarPage("sessions")} />
          <Item label={t("signOut")} icon="signOut" danger onPress={() => setConfirm(true)} chevron={false} />
        </Group>
        <Group title={t("about")}>
          <Item label="GitHub" value={REPOSITORY.replace("https://", "")} icon="external" onPress={() => services.openLink?.(REPOSITORY)} />
          <Text style={{ fontSize: 13, lineHeight: 18, fontFamily, color: colors.textSecondary, marginHorizontal: 18 }}>{t("about.feedback")}</Text>
          <Item label="OhMatrix" value={`${t("version")} ${services.appVersion ?? "dev"}`} icon="about" />
          {Platform.OS === "android" && <Item label={t("update.check")} icon="update" onPress={() => void checkUpdate()} chevron={false} />}
        </Group>
        <Text style={{ textAlign: "center", marginTop: 24, fontSize: 12, fontFamily, color: colors.textSecondary }}>OhMatrix · GPL-3.0</Text>
      </ScrollView>
      <Menu
        visible={serviceMenu}
        anchor={serviceAnchor}
        alignRight
        onClose={() => setServiceMenu(false)}
        items={[
          {
            label: t("translation.service.none"),
            checked: prefs.translationProvider === null,
            onPress: () => controller.setPreferences({ translationProvider: null }),
          },
          ...prefs.translationProviders.map((p) => ({
            label: p.name,
            checked: p.id === prefs.translationProvider,
            onPress: () => controller.setPreferences({ translationProvider: p.id }),
          })),
        ]}
      />
      <Menu
        visible={targetMenu}
        anchor={targetAnchor}
        alignRight
        onClose={() => setTargetMenu(false)}
        items={[
          {
            label: t("translation.target.none"),
            checked: prefs.translationTargetLanguage === null,
            onPress: () => controller.setPreferences({ translationTargetLanguage: null }),
          },
          ...LANGUAGES.map((l) => ({
            label: l.label,
            checked: l.id === prefs.translationTargetLanguage,
            onPress: () => controller.setPreferences({ translationTargetLanguage: l.id }),
          })),
        ]}
      />
      <Menu
        visible={langMenu}
        anchor={langAnchor}
        alignRight
        onClose={() => setLangMenu(false)}
        items={LANGUAGES.map((l) => ({ label: l.label, checked: l.id === locale, onPress: () => controller.setPreferences({ locale: l.id }) }))}
      />
      <Menu
        visible={folderMenu}
        anchor={folderAnchor}
        alignRight
        onClose={() => setFolderMenu(false)}
        items={[
          {
            label: t("downloadFolder.default"),
            checked: folder === null,
            onPress: () =>
              void services.downloadFolder?.reset().then(
                () => setFolder(null),
                () => {},
              ),
          },
          {
            label: t("downloadFolder.choose"),
            onPress: () =>
              void services.downloadFolder?.choose().then(
                (chosen) => chosen !== null && setFolder(chosen),
                () => {},
              ),
          },
        ]}
      />
      <Menu
        fade={false}
        visible={scaleMenu}
        anchor={scaleAnchor}
        alignRight
        onClose={() => setScaleMenu(false)}
        items={SCALES.map((v) => ({
          label: `${Math.round(v * 100)}%`,
          checked: v === prefs.uiScale,
          onPress: () => zoom.start(v),
        }))}
      />
      <ConfirmDialog
        visible={!!update}
        title={t("update.title")}
        message={t("update.body", { version: update?.version ?? "", current: services.appVersion ?? "dev" })}
        confirmLabel={t("update.install")}
        onConfirm={() => {
          if (update) install(update);
          setUpdate(null);
        }}
        onClose={() => setUpdate(null)}
      />
      <FontDialog
        visible={fontDialog}
        fonts={fonts}
        current={prefs.font}
        onClose={() => setFontDialog(false)}
        onConfirm={(font) => {
          setFontDialog(false);
          // After the dialog has faded out: the font of its own text would change under the person's eyes while it does.
          setTimeout(() => controller.setPreferences({ font }), FADE_MS);
        }}
      />
      {/* Not saved until Keep: left alone, the zoom goes back by itself when the time is up. */}
      <Dialog
        visible={!!zoom.trial}
        title={t("zoom.confirm.title")}
        message={t("zoom.confirm.body", { n: zoom.left, from: `${Math.round((zoom.trial?.from ?? 1) * 100)}%` })}
        onClose={zoom.revert}
        modal
      >
        <PrimaryButton title={t("zoom.confirm.keep")} onPress={zoom.keep} />
        <TextButton title={t("zoom.confirm.revert")} onPress={zoom.revert} />
      </Dialog>
      <Dialog visible={confirm} title={t("signOut.title")} message={t("signOut.body")} onClose={() => setConfirm(false)}>
        <PrimaryButton
          title={t("signOut")}
          onPress={() => {
            setConfirm(false);
            void controller.logout();
          }}
        />
        <TextButton title={t("cancel")} onPress={() => setConfirm(false)} />
      </Dialog>
    </View>
  );
}
