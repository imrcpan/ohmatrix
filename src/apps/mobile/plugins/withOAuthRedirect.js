// Lets the browser come back into the app after signing in with OAuth: Matrix's authorization servers (matrix.org's MAS and
// others) accept a private-use URI scheme only when it carries a dot (RFC 8252: the reverse of the app's domain), and send
// the browser to `org.ohmatrix.app:/oauth/callback`. Android gets the scheme on MainActivity's deep-link filter, iOS in
// the URL types. The plain `ohmatrix` scheme of app.json stays as it was.
const { AndroidConfig, withAndroidManifest, withInfoPlist } = require("@expo/config-plugins");

const SCHEME = "org.ohmatrix.app";

module.exports = (config) => {
  const withAndroid = withAndroidManifest(config, (c) => {
    const app = AndroidConfig.Manifest.getMainApplicationOrThrow(c.modResults);
    const main = (app.activity ?? []).find((a) => a.$["android:name"] === ".MainActivity");
    if (!main) throw new Error("no MainActivity in the manifest");
    const filters = (main["intent-filter"] ??= []);
    const view = filters.find(
      (f) =>
        (f.action ?? []).some((a) => a.$["android:name"] === "android.intent.action.VIEW") &&
        (f.category ?? []).some((cat) => cat.$["android:name"] === "android.intent.category.BROWSABLE"),
    );
    if (!view) throw new Error("MainActivity has no deep-link intent filter");
    view.data = view.data ?? [];
    if (!view.data.some((d) => d.$?.["android:scheme"] === SCHEME)) view.data.push({ $: { "android:scheme": SCHEME } });
    return c;
  });
  return withInfoPlist(withAndroid, (c) => {
    const types = (c.modResults.CFBundleURLTypes ??= []);
    const list = types.length > 0 ? types : [((types[0] = { CFBundleTypeRole: "Editor", CFBundleURLSchemes: [] }), types[0])];
    for (const type of list) {
      const schemes = (type.CFBundleURLSchemes ??= []);
      if (!schemes.includes(SCHEME)) schemes.push(SCHEME);
    }
    return c;
  });
};
