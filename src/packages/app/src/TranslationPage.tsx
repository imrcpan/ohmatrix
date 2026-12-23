import { useRef, useState } from "react";
import { Pressable, ScrollView, Text, View, type HostInstance } from "react-native";
import type { TranslationProvider, TranslationProviderKind } from "@ohmatrix/core";
import { Dialog, fontFamily, Icon, Menu, PrimaryButton, TextField, TextButton, useNavBottom, useTheme, type Anchor } from "@ohmatrix/ui";
import { useAppState, useController, useT } from "./context.js";
import { Group, Item, PageHeader } from "./settings/kit.js";

/** The kind labels for the dropdown; extend when new kinds are added. */
const KINDS: { id: TranslationProviderKind; label: string }[] = [
  { id: "openai-chat", label: "OpenAI Chat Completions" },
  { id: "openai-responses", label: "OpenAI Responses" },
  { id: "anthropic-messages", label: "Anthropic Messages" },
];

const LLM_KINDS: TranslationProviderKind[] = ["openai-chat", "openai-responses", "anthropic-messages"];

function kindLabel(kind: TranslationProviderKind): string {
  return KINDS.find((k) => k.id === kind)?.label ?? kind;
}

function newId(): string {
  return `provider-${Date.now()}`;
}

type T = ReturnType<typeof useT>;

/** The list of providers with an Add row at the bottom. */
function ProvidersList(props: {
  providers: TranslationProvider[];
  onAdd(): void;
  onRowMenu(p: TranslationProvider, anchor: Anchor): void;
  t: T;
  colors: ReturnType<typeof useTheme>["colors"];
}) {
  const { t, colors } = props;
  return (
    <Group title={t("translation.providers")}>
      {props.providers.length === 0 && (
        <Text style={{ fontSize: 14, fontFamily, color: colors.textSecondary, marginHorizontal: 18, marginVertical: 8 }}>
          {t("translation.providers.empty")}
        </Text>
      )}
      {props.providers.map((p) => (
        <Pressable
          key={p.id}
          accessibilityRole="button"
          onPress={(e) => {
            const ev = e.nativeEvent as { pageX?: number; pageY?: number };
            props.onRowMenu(p, { x: ev.pageX ?? 0, y: ev.pageY ?? 0, width: 0, height: 0 });
          }}
          {...({
            onContextMenu: (e: { preventDefault(): void; clientX: number; clientY: number }) => {
              e.preventDefault();
              props.onRowMenu(p, { x: e.clientX, y: e.clientY, width: 0, height: 0 });
            },
          } as object)}
        >
          {({ hovered, pressed }: { hovered?: boolean; pressed: boolean }) => (
            <View
              style={{
                flexDirection: "row",
                alignItems: "center",
                gap: 12,
                marginHorizontal: 6,
                paddingHorizontal: 12,
                paddingVertical: 12,
                borderRadius: 12,
                backgroundColor: pressed ? colors.separator : hovered ? colors.hover : "transparent",
              }}
            >
              <View style={{ flex: 1, minWidth: 0 }}>
                <Text numberOfLines={1} style={{ fontSize: 16, fontWeight: "600", fontFamily, color: colors.text }}>
                  {p.name}
                </Text>
                <Text numberOfLines={1} style={{ fontSize: 13, lineHeight: 17, fontFamily, color: colors.textSecondary, marginTop: 2 }}>
                  {kindLabel(p.kind)}
                </Text>
              </View>
              <Icon name="chevronRight" size={16} color={colors.textTertiary} />
            </View>
          )}
        </Pressable>
      ))}
      <Item label={t("translation.providers.add")} icon="userPlus" chevron={false} onPress={props.onAdd} />
    </Group>
  );
}

/** Dialog to add or edit a provider: type, name, API key. */
function ProviderDialog(props: { initial: TranslationProvider | null; onClose(): void; onConfirm(p: TranslationProvider): void; t: T }) {
  const { t } = props;
  const { colors } = useTheme();
  const isNew = props.initial === null;
  const [name, setName] = useState(props.initial?.name ?? "");
  const [kind, setKind] = useState<TranslationProviderKind>(props.initial?.kind ?? "openai-chat");
  const [apiKey, setApiKey] = useState(props.initial?.apiKey ?? "");
  const [model, setModel] = useState(props.initial?.model ?? "");
  const [baseUrl, setBaseUrl] = useState(props.initial?.baseUrl ?? "");
  const isLlm = LLM_KINDS.includes(kind);
  const kindRef = useRef<HostInstance>(null);
  const [kindAnchor, setKindAnchor] = useState<Anchor | null>(null);
  const [kindMenu, setKindMenu] = useState(false);
  const valid = name.trim().length > 0 && apiKey.trim().length > 0 && (!isLlm || model.trim().length > 0);
  const confirm = () => {
    if (!valid) return;
    props.onConfirm({
      id: props.initial?.id ?? newId(),
      name: name.trim(),
      kind,
      apiKey: apiKey.trim(),
      ...(isLlm ? { model: model.trim(), baseUrl: baseUrl.trim() || null } : {}),
    });
  };
  return (
    <>
      <Dialog visible title={t(isNew ? "translation.providers.add" : "translation.provider.edit")} onClose={props.onClose}>
        {/* Type selector — same visual shape as TextField */}
        <View style={{ gap: 10 }}>
          <View>
            <Text style={{ color: colors.textSecondary, fontSize: 13, marginBottom: 6, marginLeft: 4, fontFamily }}>{t("translation.provider.type")}</Text>
            <View ref={kindRef}>
              <Pressable
                accessibilityRole="button"
                onPress={() =>
                  kindRef.current?.measureInWindow((x: number, y: number, width: number, height: number) => {
                    setKindAnchor({ x, y, width, height });
                    setKindMenu(true);
                  })
                }
                style={({ pressed }: { pressed: boolean }) => ({
                  height: 48,
                  borderRadius: 10,
                  paddingLeft: 14,
                  paddingRight: 14,
                  backgroundColor: pressed ? colors.separator : colors.bgSecondary,
                  borderWidth: 2,
                  borderColor: "transparent",
                  flexDirection: "row" as const,
                  alignItems: "center" as const,
                })}
              >
                <Text style={{ flex: 1, fontSize: 17, fontFamily, color: colors.text }}>{kindLabel(kind)}</Text>
                <Icon name="chevronDown" size={16} color={colors.textTertiary} />
              </Pressable>
            </View>
          </View>
          <TextField label={t("translation.provider.name")} value={name} onChangeText={setName} />
          <TextField
            label={t("translation.provider.key")}
            value={apiKey}
            onChangeText={setApiKey}
            revealLabels={{ show: t("password.show"), hide: t("password.hide") }}
            textContentType="password"
            onSubmitEditing={isLlm ? undefined : confirm}
          />
          {isLlm && (
            <>
              <TextField label={t("translation.provider.model")} value={model} onChangeText={setModel} autoCapitalize="none" autoCorrect={false} />
              <TextField
                label={t("translation.provider.baseurl")}
                value={baseUrl}
                onChangeText={setBaseUrl}
                autoCapitalize="none"
                autoCorrect={false}
                keyboardType="url"
                onSubmitEditing={confirm}
              />
            </>
          )}
        </View>
        <PrimaryButton title={t("save")} disabled={!valid} onPress={confirm} />
        <TextButton title={t("cancel")} onPress={props.onClose} />
      </Dialog>
      <Menu
        visible={kindMenu}
        anchor={kindAnchor}
        alignRight
        onClose={() => setKindMenu(false)}
        items={KINDS.map((k) => ({
          label: k.label,
          checked: k.id === kind,
          onPress: () => {
            setKind(k.id);
            setKindMenu(false);
          },
        }))}
      />
    </>
  );
}

/** The translation settings page: pick an active service and manage providers. */
export function TranslationPage() {
  const { colors } = useTheme();
  const nav = useNavBottom();
  const t = useT();
  const controller = useController();
  const prefs = useAppState((s) => s.prefs);
  const providers = prefs.translationProviders;
  const activeId = prefs.translationProvider;

  const serviceRef = useRef<HostInstance>(null);
  const [serviceAnchor, setServiceAnchor] = useState<Anchor | null>(null);
  const [serviceMenu, setServiceMenu] = useState(false);

  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<TranslationProvider | null>(null);
  const [deleting, setDeleting] = useState<TranslationProvider | null>(null);
  const [rowMenu, setRowMenu] = useState<{ provider: TranslationProvider; anchor: Anchor } | null>(null);

  const activeLabel = activeId === null ? t("translation.service.none") : (providers.find((p) => p.id === activeId)?.name ?? t("translation.service.none"));

  const saveProvider = (p: TranslationProvider) => {
    const exists = providers.some((x) => x.id === p.id);
    const next = exists ? providers.map((x) => (x.id === p.id ? p : x)) : [...providers, p];
    controller.setPreferences({ translationProviders: next });
  };

  const deleteProvider = (id: string) => {
    const next = providers.filter((p) => p.id !== id);
    controller.setPreferences({
      translationProviders: next,
      translationProvider: activeId === id ? null : activeId,
    });
  };

  return (
    <View style={{ flex: 1, backgroundColor: colors.bg }}>
      <PageHeader title={t("translation")} onBack={() => controller.sidebarBack()} backLabel={t("settings")} />
      <ScrollView contentContainerStyle={{ paddingBottom: 32 + nav }}>
        <Group>
          <View ref={serviceRef}>
            <Item
              label={t("translation.service")}
              icon="chat"
              value={activeLabel}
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
        </Group>
        <ProvidersList
          providers={providers}
          onAdd={() => setAdding(true)}
          onRowMenu={(provider, anchor) => setRowMenu({ provider, anchor })}
          t={t}
          colors={colors}
        />
      </ScrollView>

      <Menu
        visible={serviceMenu}
        anchor={serviceAnchor}
        alignRight
        onClose={() => setServiceMenu(false)}
        items={[
          {
            label: t("translation.service.none"),
            checked: activeId === null,
            onPress: () => controller.setPreferences({ translationProvider: null }),
          },
          ...providers.map((p) => ({
            label: p.name,
            checked: p.id === activeId,
            onPress: () => controller.setPreferences({ translationProvider: p.id }),
          })),
        ]}
      />

      <Menu
        visible={!!rowMenu}
        anchor={rowMenu?.anchor ?? null}
        onClose={() => setRowMenu(null)}
        items={
          rowMenu
            ? [
                {
                  label: t("translation.provider.edit"),
                  icon: "edit" as const,
                  onPress: () => {
                    setEditing(rowMenu.provider);
                    setRowMenu(null);
                  },
                },
                {
                  label: t("translation.provider.delete"),
                  icon: "trash" as const,
                  danger: true,
                  onPress: () => {
                    setDeleting(rowMenu.provider);
                    setRowMenu(null);
                  },
                },
              ]
            : []
        }
      />

      {adding && (
        <ProviderDialog
          initial={null}
          onClose={() => setAdding(false)}
          onConfirm={(p) => {
            saveProvider(p);
            setAdding(false);
          }}
          t={t}
        />
      )}

      {editing && (
        <ProviderDialog
          initial={editing}
          onClose={() => setEditing(null)}
          onConfirm={(p) => {
            saveProvider(p);
            setEditing(null);
          }}
          t={t}
        />
      )}

      <Dialog visible={!!deleting} title={deleting?.name ?? ""} message={t("translation.provider.delete.body")} onClose={() => setDeleting(null)}>
        <PrimaryButton
          title={t("translation.provider.delete")}
          onPress={() => {
            if (deleting) deleteProvider(deleting.id);
            setDeleting(null);
          }}
        />
        <TextButton title={t("cancel")} onPress={() => setDeleting(null)} />
      </Dialog>
    </View>
  );
}
