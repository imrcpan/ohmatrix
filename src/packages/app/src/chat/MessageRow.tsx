import { useEffect, useState } from "react";
import { PixelRatio, Pressable, ScrollView, StyleSheet, Text, View } from "react-native";
import type { TimelineItem } from "@ohmatrix/core";
import {
  parseFormatted,
  plainRuns,
  Avatar,
  Bubble,
  Dialog,
  fontFamily,
  Icon,
  MessageMenu,
  PrimaryButton,
  ReactionChips,
  TextButton,
  VideoViewer,
  type MenuPoint,
  mix,
  useTheme,
  type Run,
} from "@ohmatrix/ui";
import { useAppState, useController, useLocale, useServices, useT } from "../context.js";
import { LANGUAGES } from "../languages.js";
import { useNotice } from "../useNotice.js";
import { usePinnedSet } from "./pinnedContext.js";
import { PhotoViewer } from "../PhotoViewer.js";
import { bubbleProps } from "./bubbleProps.js";
import { QUICK_REACTIONS, type RowActions } from "./rowActions.js";
import { useSelection } from "./selection.js";
import { gapAbove } from "./rowWindow.js";
import { useMessageMedia } from "./useMessageMedia.js";
import { GroupChoice } from "./StickerGroups.js";
import { userOfLink } from "./userLink.js";
import { CustomEmoji } from "./CustomEmoji.js";
import { cacheTranslation, cachedTranslation } from "./translationCache.js";
import { translateMessage, TranslationCorsError } from "./translateMessage.js";
import { isInLanguage } from "./messageLanguage.js";

const AVATAR = 32;
/** A bubble is never wider than this (layout px): in a wide window (landscape, a desktop) 78% of the chat would be a line too long to read. */
const BUBBLE_MAX = 520;

/** One message: avatar, bubble, reactions, the picture and video viewers, the context menu and the delete confirmation. */
export function MessageRow(props: {
  rowKey: string;
  item: TimelineItem;
  first: boolean;
  /** Directly under a bubble of someone else (the gap is tripled). */
  newSender: boolean;
  /** Plain text bubbles that sit against their neighbours by the corners. */
  stickAbove: boolean;
  stickBelow: boolean;
  last: boolean;
  isGroup: boolean;
  actions: RowActions;
  highlighted?: boolean | undefined;
}) {
  const { item: m, actions } = props;
  const c = m.content;
  const t = useT();
  const locale = useLocale();
  const services = useServices();
  const controller = useController();
  const pinned = usePinnedSet().has(m.id);
  const canStickers = controller.canStickers;
  const media = useMessageMedia(m);
  const { colors } = useTheme();
  const choosing = useSelection();
  const accent = useAppState((s) => s.prefs.ownBubbleAccent);
  const prefs = useAppState((s) => s.prefs);
  const notice = useNotice();
  const [translation, setTranslation] = useState<string | null>(null);
  const [pickingLang, setPickingLang] = useState(false);
  const [translating, setTranslating] = useState(false);
  const [corsHost, setCorsHost] = useState<string | null>(null);
  const chosen = choosing.active && choosing.has(m.id);
  // Between two chosen messages the gap is part of the row (as padding), so that the shade has no break.
  const joined = choosing.active && choosing.joinedAbove(m.id);
  const joinedBelow = choosing.active && choosing.joinedBelow(m.id);
  const gap = PixelRatio.roundToNearestPixel(gapAbove(props.newSender));
  const [menu, setMenu] = useState<MenuPoint | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [pickingGroup, setPickingGroup] = useState(false);

  // Rich text: a formatted body is parsed into safe runs; a plain body still gets links and mention pills.
  const runs: readonly Run[] | undefined = c.kind === "text" ? (c.formattedBody ? parseFormatted(c.formattedBody) : plainRuns(c.body, c.mentions)) : undefined;
  const showAvatar = props.isGroup && !m.isOwn;
  const open = (x: number, y: number) => {
    if (choosing.active) return;
    if (!unsent || failed) setMenu({ x, y });
  };

  const provider = prefs.translationProviders.find((p) => p.id === prefs.translationProvider);
  /**
   * Translate the body. By hand: always asks the provider, and tells the person what went wrong in a notice or a dialog.
   * Automatically: reads the cache first, and puts a failure into the translation itself; a message already in the target language shows nothing.
   */
  const doTranslate = async (lang?: string, auto = false, cancelled: () => boolean = () => false) => {
    if (c.kind !== "text" || !provider) return;
    const target = lang ?? prefs.translationTargetLanguage;
    if (!target) {
      if (!auto) setPickingLang(true);
      return;
    }
    // Asked of the message every time, never kept: one already written in the target language is not sent to the provider, and
    // shows no wait for a translation that would come back the same.
    if (isInLanguage(c.body, target)) {
      setTranslation(null);
      if (!auto) notice.show(t("translation.same"));
      return;
    }
    if (auto) {
      const hit = await cachedTranslation(services.kv, c.body, target);
      if (cancelled()) return;
      if (hit !== null) {
        // A cached copy equal to the original records that the message is in the target language already.
        setTranslation(hit === c.body ? null : hit);
        return;
      }
    }
    setTranslating(true);
    try {
      const result = await translateMessage(c.body, provider, target);
      if (cancelled()) return;
      void cacheTranslation(services.kv, c.body, target, result ?? c.body);
      if (result === null) {
        if (!auto) notice.show(t("translation.same"));
      } else setTranslation(result);
    } catch (err) {
      if (cancelled()) return;
      const reason = err instanceof Error ? err.message : String(err);
      console.warn(
        `Translation failed: provider=${provider.name} kind=${provider.kind} model=${provider.model ?? ""} baseUrl=${provider.baseUrl ?? ""} target=${target} auto=${auto}: ${reason}`,
      );
      if (auto) setTranslation(err instanceof TranslationCorsError ? t("translation.cors.body", { host: err.host }) : reason);
      else if (err instanceof TranslationCorsError) setCorsHost(err.host);
      else notice.show(reason, "error");
    } finally {
      setTranslating(false);
    }
  };
  // Automatic translation: a row exists only for what is on the screen (and a little around it), so this translates just that.
  const autoOn = prefs.translationAutoTranslate && !!provider && !!prefs.translationTargetLanguage;
  const body = c.kind === "text" ? c.body : "";
  useEffect(() => {
    if (!autoOn || !body) return;
    let stop = false;
    void doTranslate(undefined, true, () => stop);
    return () => {
      stop = true;
    };
    // The inputs are what decides a translation; `doTranslate` is made again on every render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [autoOn, body, prefs.translationProvider, prefs.translationTargetLanguage, m.id]);

  const copyText = (text: string) =>
    services.copyText
      ? services.copyText(text).catch(() => {})
      : (
          (globalThis as { navigator?: { clipboard?: { writeText(t: string): Promise<void> } } }).navigator?.clipboard?.writeText(text) ?? Promise.resolve()
        ).catch(() => {});
  const mineKeys = (m.reactions ?? []).filter((r) => r.mine).map((r) => r.key);
  // A message that has not reached the server has no event to reply to, pin, edit or react on, and nothing to delete
  // there: it can only be sent again or dropped. One that is still being sent has nothing to offer yet.
  const unsent = m.status !== "sent";
  const failed = m.status === "failed" && !!m.transactionId;

  const bubble = bubbleProps({
    item: m,
    pinned,
    first: props.first,
    last: props.last,
    stickAbove: props.stickAbove,
    stickBelow: props.stickBelow,
    showAvatar,
    t,
    locale,
    actions,
    runs,
    openLink: (url) => {
      // A link to a person (a mention, or one pasted) opens that person's page here, not a web page.
      const user = userOfLink(url);
      if (user) controller.openMember({ userId: user, name: user.slice(1).split(":")[0]!, from: "chat" });
      else services.openLink?.(url);
    },
    image: media.imageDims ? { uri: media.image, ...media.imageDims } : undefined,
    video: media.videoDims ? { poster: media.poster, ...media.videoDims } : undefined,
    audio: { state: media.audio.state, toggle: () => void media.audio.toggle() },
    previews: media.previews,
    previewImageUrl: media.previewImage,
    replyImage: media.replyImage,
    openImage: media.openImage,
    openVideo: () => media.setViewingVideo(true),
  });

  return (
    <View
      // The row's key lets the list find it again (to centre a message it jumped to); the label marks the highlighted one.
      {...({ dataSet: { rowKey: props.rowKey } } as object)}
      accessibilityLabel={props.highlighted ? "Found message" : undefined}
      style={{
        flexDirection: "row",
        alignItems: "flex-end",
        gap: 6,
        paddingHorizontal: 10,
        // Room for the round box at the left while messages are being chosen.
        paddingLeft: choosing.active ? 40 : 10,
        paddingVertical: props.highlighted ? 4 : 0,
        ...(joined ? { paddingTop: gap + (props.highlighted ? 4 : 0) } : {}),
        // Whole device pixels: a gap of 2 dp is 7.52 px on a phone, which the screen would round to 7 or 8 from one gap to the next.
        marginTop: joined ? 0 : gap,
        justifyContent: m.isOwn ? "flex-end" : "flex-start",
        backgroundColor: props.highlighted && !chosen ? "rgba(51,144,236,0.22)" : "transparent",
      }}
    >
      {chosen && (
        // The shade of a chosen message is a layer of its own, one pixel longer where the next message is chosen too: rows end on whole
        // device pixels that are not the same for each, and without the overlap a hairline of the wallpaper shows between them. It is
        // opaque (the accent mixed into the wallpaper) so that the overlap is not darker.
        <View
          pointerEvents="none"
          style={{ position: "absolute", left: 0, right: 0, top: 0, bottom: joinedBelow ? -1 : 0, backgroundColor: mix(colors.chatBg, "#3390EC", 0.22) }}
        />
      )}
      {choosing.active && (
        <>
          <View
            pointerEvents="none"
            style={{
              position: "absolute",
              left: 12,
              top: "50%",
              marginTop: -11,
              width: 22,
              height: 22,
              borderRadius: 11,
              borderWidth: 2,
              borderColor: chosen ? colors.accent : colors.textTertiary,
              backgroundColor: chosen ? colors.accent : "transparent",
              alignItems: "center",
              justifyContent: "center",
            }}
          >
            {chosen && <Icon name="check" size={14} color={colors.onAccent} strokeWidth={3} />}
          </View>
          {/* Over the whole row: a press anywhere on it (links, pictures, quotes too) only chooses or un-chooses the message. */}
          <Pressable
            accessibilityRole="checkbox"
            accessibilityState={{ checked: chosen }}
            style={[StyleSheet.absoluteFill, { zIndex: 5 }]}
            onPress={() => choosing.toggle(m.id)}
          />
        </>
      )}
      {showAvatar &&
        (props.last ? (
          <Pressable
            accessibilityRole="button"
            accessibilityLabel={m.senderName}
            disabled={choosing.active}
            onPress={() => controller.openMember({ userId: m.sender, name: m.senderName, from: "chat" })}
          >
            <Avatar id={m.sender} name={m.senderName} size={AVATAR} src={media.avatar} />
          </Pressable>
        ) : (
          <View style={{ width: AVATAR }} />
        ))}
      <View style={{ maxWidth: "78%", alignItems: m.isOwn ? "flex-end" : "flex-start" }}>
        <View style={{ maxWidth: BUBBLE_MAX, alignItems: m.isOwn ? "flex-end" : "flex-start" }}>
          {/* The bubble opens the context menu but is read, not clicked: show the text cursor, not the hand (nested buttons such as quotes and files keep theirs). */}
          <Pressable
            style={{ cursor: "text" } as object}
            onLongPress={(e) => {
              const n = e.nativeEvent as { pageX?: number; pageY?: number };
              open(n.pageX ?? 0, n.pageY ?? 0);
            }}
            delayLongPress={350}
            {...({
              onContextMenu: (e: { preventDefault(): void; clientX: number; clientY: number }) => {
                e.preventDefault();
                open(e.clientX, e.clientY);
              },
            } as object)}
          >
            <Bubble
              {...bubble}
              accent={accent}
              translationText={translating ? undefined : (translation ?? undefined)}
              translationLabel={t("translation.label")}
              translating={translating}
              onLongPress={(e) => {
                const n = e.nativeEvent as { pageX?: number; pageY?: number };
                open(n.pageX ?? 0, n.pageY ?? 0);
              }}
            />
          </Pressable>
          {!!m.reactions?.length && (
            <ReactionChips items={m.reactions} own={m.isOwn && accent} onToggle={(k) => actions.react(m.id, k)} image={(mxc) => <CustomEmoji mxc={mxc} />} />
          )}
        </View>
      </View>
      {c.kind === "image" && (
        <PhotoViewer
          visible={media.viewingImage}
          onClose={() => media.setViewingImage(false)}
          title={c.body}
          fileName={c.body}
          uri={media.original}
          previewUri={media.image}
          width={c.width}
          height={c.height}
          origin={media.imageOrigin}
        />
      )}
      {c.kind === "video" && (
        <VideoViewer
          visible={media.viewingVideo}
          onClose={() => media.setViewingVideo(false)}
          uri={media.videoFile}
          poster={media.poster}
          width={c.width}
          height={c.height}
          closeLabel={t("viewer.close")}
        />
      )}
      <MessageMenu
        visible={!!menu}
        anchor={menu}
        onClose={() => setMenu(null)}
        emojis={unsent ? [] : QUICK_REACTIONS}
        activeEmojis={mineKeys}
        onEmoji={(k) => actions.react(m.id, k)}
        actions={
          unsent
            ? [
                { label: t("resend"), icon: "send" as const, onPress: () => actions.resend(m.transactionId!) },
                { label: t("delete"), icon: "trash" as const, danger: true, onPress: () => actions.discard(m.transactionId!) },
              ]
            : [
                // First for text: the message's own words, without what it quotes (the quote is `m.replyTo`, not part of the body).
                ...(c.kind === "text" ? [{ label: t("copy"), icon: "copy" as const, onPress: () => void copyText(c.body) }] : []),
                { label: t("reply"), icon: "reply" as const, onPress: () => actions.reply(m) },
                ...(m.isOwn && c.kind === "text" ? [{ label: t("edit"), icon: "edit" as const, onPress: () => actions.edit(m) }] : []),
                { label: t(pinned ? "unpin" : "pin"), icon: "pin" as const, onPress: () => actions.pin(m, !pinned) },
                { label: t("forward"), icon: "forward" as const, onPress: () => actions.forward(m) },
                ...(c.kind === "text" && prefs.translationProvider
                  ? [{ label: t("translation.action"), icon: "globe" as const, onPress: () => void doTranslate() }]
                  : []),
                ...(c.kind === "image" && canStickers ? [{ label: t("sticker.add"), icon: "sticker" as const, onPress: () => setPickingGroup(true) }] : []),
                { label: t("select.multi"), icon: "multiSelect" as const, onPress: () => actions.select(m) },
                ...(m.isOwn ? [{ label: t("delete"), icon: "trash" as const, danger: true, onPress: () => setConfirmDelete(true) }] : []),
              ]
        }
      />
      <Dialog visible={pickingGroup} title={t("sticker.add.where")} onClose={() => setPickingGroup(false)}>
        <GroupChoice
          onPick={(groupId) => {
            setPickingGroup(false);
            actions.addSticker(m, groupId);
          }}
        />
        <TextButton title={t("cancel")} onPress={() => setPickingGroup(false)} />
      </Dialog>
      <Dialog
        visible={corsHost !== null}
        title={t("translation.cors.title")}
        message={t("translation.cors.body", { host: corsHost ?? "" })}
        onClose={() => setCorsHost(null)}
      >
        <PrimaryButton title={t("close")} onPress={() => setCorsHost(null)} />
      </Dialog>
      <Dialog visible={pickingLang} title={t("translation.target")} onClose={() => setPickingLang(false)}>
        <ScrollView style={{ maxHeight: 300 }}>
          {LANGUAGES.map((l) => (
            <Pressable
              key={l.id}
              accessibilityRole="button"
              accessibilityLabel={l.label}
              onPress={() => {
                setPickingLang(false);
                controller.setPreferences({ translationTargetLanguage: l.id });
                void doTranslate(l.id);
              }}
              style={({ hovered, pressed }: { hovered?: boolean; pressed: boolean }) => ({
                height: 44,
                justifyContent: "center",
                paddingHorizontal: 14,
                borderRadius: 10,
                backgroundColor: pressed || hovered ? colors.hover : "transparent",
              })}
            >
              <Text style={{ fontSize: 15, fontFamily, color: colors.text }}>{l.label}</Text>
            </Pressable>
          ))}
        </ScrollView>
        <TextButton title={t("cancel")} onPress={() => setPickingLang(false)} />
      </Dialog>
      <Dialog visible={confirmDelete} title={t("delete.title")} message={t("delete.body")} onClose={() => setConfirmDelete(false)}>
        <PrimaryButton
          title={t("delete")}
          onPress={() => {
            setConfirmDelete(false);
            actions.remove(m.id);
          }}
        />
        <TextButton title={t("cancel")} onPress={() => setConfirmDelete(false)} />
      </Dialog>
    </View>
  );
}
