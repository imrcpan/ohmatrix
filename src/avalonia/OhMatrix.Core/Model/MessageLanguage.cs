using System.Text;

namespace OhMatrix.Core.Model;

/// <summary>
/// Whether a message is already written in the language a translation would turn it into (<c>isInLanguage</c> of the React Native
/// app). The letters of the text, without its punctuation, emoji, digits and marks, must all be of the script of that language: the
/// letters of a script are shared by its languages (Chinese and Japanese both write the ideographs), so this answers of the script,
/// not of the language, which is enough to spare a translation that would give back the same text. It is asked each time a
/// translation is, and never kept.
/// </summary>
public static class MessageLanguage {
    private enum Script {
        Han,
        Kana,
        Hangul,
        Cyrillic,
        Bengali,
        Devanagari,
    }

    /// <summary>The scripts a target language is written in, by the id of the language ("zh-CN", "ja", ...); none for a language the letters cannot tell apart.</summary>
    private static Script[] ScriptsOf(string target)
    {
        var dash = target.IndexOf('-');
        var plain = (dash < 0 ? target : target[..dash]).ToLowerInvariant();
        return plain switch {
            "zh" => [Script.Han],
            "ja" => [Script.Han, Script.Kana],
            "ko" => [Script.Hangul],
            "ru" => [Script.Cyrillic],
            "hi" => [Script.Devanagari],
            "bn" => [Script.Bengali],
            _ => [],
        };
    }

    /// <summary>
    /// Whether every letter of <paramref name="text"/> belongs to the language <paramref name="target"/> writes in; false when it
    /// has no letter, and for a language it has no script for.
    /// </summary>
    public static bool IsIn(string text, string target)
    {
        var scripts = ScriptsOf(target);
        if (scripts.Length == 0)
            return false;
        var letters = false;
        foreach (var rune in text.EnumerateRunes()) {
            if (!Rune.IsLetter(rune))
                continue;
            letters = true;
            if (!InScript(rune.Value, scripts))
                return false;
        }

        return letters;
    }

    private static bool InScript(int code, Script[] scripts)
    {
        foreach (var script in scripts) {
            if (InScript(code, script))
                return true;
        }

        return false;
    }

    // The blocks a script writes its letters in.
    private static bool InScript(int code, Script script)
    {
        return script switch {
            Script.Han => Between(code, 0x3005, 0x3007) ||
                          Between(code, 0x3400, 0x4DBF) ||
                          Between(code, 0x4E00, 0x9FFF) ||
                          Between(code, 0xF900, 0xFAFF) ||
                          Between(code, 0x20000, 0x3FFFF),
            Script.Kana => Between(code, 0x3040, 0x30FF) ||
                           Between(code, 0x31F0, 0x31FF) ||
                           Between(code, 0x1B000, 0x1B16F) ||
                           Between(code, 0xFF66, 0xFF9D),
            Script.Hangul => Between(code, 0x1100, 0x11FF) ||
                             Between(code, 0x3130, 0x318F) ||
                             Between(code, 0xA960, 0xA97F) ||
                             Between(code, 0xAC00, 0xD7AF) ||
                             Between(code, 0xFFA0, 0xFFDC),
            Script.Cyrillic => Between(code, 0x400, 0x52F) ||
                               Between(code, 0x1C80, 0x1C8F) ||
                               Between(code, 0x2DE0, 0x2DFF) ||
                               Between(code, 0xA640, 0xA69F),
            Script.Bengali => Between(code, 0x980, 0x9FF),
            Script.Devanagari =>
                Between(code, 0x900, 0x97F) || Between(code, 0xA8E0, 0xA8FF),
        };
    }

    private static bool Between(int code, int low, int high)
    {
        return code >= low && code <= high;
    }
}
