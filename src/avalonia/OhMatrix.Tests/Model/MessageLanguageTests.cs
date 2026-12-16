using OhMatrix.Core.Model;
using Xunit;

namespace OhMatrix.Tests.Model;

// The cases of messageLanguage.test.ts of the React Native app.
public class MessageLanguageTests {
    [Fact]
    public void Letters_of_the_target_script_are_in_the_language()
    {
        Assert.True(MessageLanguage.IsIn("你好，世界", "zh-CN"));
        Assert.True(MessageLanguage.IsIn("ホーム画面を開く", "ja"));
        Assert.True(MessageLanguage.IsIn("안녕하세요", "ko"));
        Assert.True(MessageLanguage.IsIn("привет", "ru"));
        Assert.True(MessageLanguage.IsIn("नमस्ते", "hi"));
        Assert.True(MessageLanguage.IsIn("হ্যালো", "bn"));
    }

    [Fact]
    public void Punctuation_emoji_and_digits_are_not_letters_and_do_not_count()
    {
        Assert.True(MessageLanguage.IsIn("你好，世界！ 123 😀", "zh-CN"));
        Assert.True(MessageLanguage.IsIn("привет, мир! 42 🎉 … —", "ru"));
    }

    [Fact]
    public void A_letter_of_another_script_makes_it_another_language()
    {
        Assert.False(MessageLanguage.IsIn("Hello 中文", "zh-CN"));
        Assert.False(MessageLanguage.IsIn("Привет 世界", "ru"));
        Assert.True(MessageLanguage.IsIn("我开了一扇门", "ja"));
        Assert.False(MessageLanguage.IsIn("hello", "zh-CN"));
    }

    [Fact]
    public void A_text_without_letters_is_not_judged_to_be_in_the_language()
    {
        Assert.False(MessageLanguage.IsIn("", "zh-CN"));
        Assert.False(MessageLanguage.IsIn("123 !!! 😀", "ja"));
    }

    [Fact]
    public void A_language_the_letters_cannot_tell_apart_gets_no_answer()
    {
        // English, French and Spanish are made of the same letters: the
        // provider says the text is the same when it is.
        Assert.False(MessageLanguage.IsIn("hello there", "en"));
        Assert.False(MessageLanguage.IsIn("hello there", "fr"));
        Assert.False(MessageLanguage.IsIn("Olá", "pt-BR"));
        Assert.False(MessageLanguage.IsIn("hello", ""));
        Assert.False(MessageLanguage.IsIn("hello", "xx"));
    }
}
