import { useColorScheme } from "react-native";

const light = {
  bg: "#ffffff",
  surface: "#f2f4f7",
  text: "#14171a",
  muted: "#5b6672",
  accent: "#2481cc",
  accentHover: "#1d6fae",
  line: "#e3e7ec",
  shadow: "rgba(16, 34, 53, 0.12)",
};

const dark = {
  bg: "#0e1116",
  surface: "#181c23",
  text: "#f1f3f5",
  muted: "#97a1ad",
  accent: "#4aa3e8",
  accentHover: "#6bb7ef",
  line: "#262c35",
  shadow: "rgba(0, 0, 0, 0.5)",
};

export type Colors = typeof light;

export const themes = { light, dark };

/** The colours of the system (the site keeps its own choice apart). */
export function useColors(): Colors {
  return useColorScheme() === "dark" ? dark : light;
}
