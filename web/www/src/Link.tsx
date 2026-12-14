import { Text, type TextProps } from "react-native";

/**
 * A link: react-native-web renders a Text with `href` as an anchor, though its types do not list the prop. An
 * external link opens in a new tab; an anchor of this page (`#features`) scrolls to it.
 */
export function Link({ href, external = false, ...rest }: TextProps & { href: string; external?: boolean }) {
  const web = external ? { href, hrefAttrs: { target: "_blank", rel: "noopener noreferrer" } } : { href };
  return <Text role="link" {...rest} {...web} />;
}
