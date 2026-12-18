using Ro3Emu.Loc;

namespace Ro3Emu.Tests;

/// <summary>
/// The developers' note to translators (无需翻译) in each spelling the client's Chinese table uses, on invented texts.
/// The same rule runs in the client's text sink (Ro3Loc.Plain); Ro3Emu.Server links the file.
/// </summary>
public sealed class TranslatorNoteTests
{
    [Theory]
    [InlineData("苔石守卫（无需翻译）", "苔石守卫")]
    [InlineData("苔石守卫(无需翻译)", "苔石守卫")]
    [InlineData("苔石守卫【无需翻译】", "苔石守卫")]
    [InlineData("苔石守卫[无需翻译]", "苔石守卫")]
    [InlineData("苔石守卫(无需翻译）", "苔石守卫")] // mixed widths
    [InlineData("苔石徽章（占位-无需翻译）", "苔石徽章")] // a tag before the note
    [InlineData("去码头看看吧。(无需翻译，旧版本)", "去码头看看吧。")] // a remark after it
    [InlineData("(无需翻译)技能@{1}苔石雨", "技能@{1}苔石雨")]
    [InlineData("（无需翻译） 苔石滚滚！", "苔石滚滚！")]
    [InlineData("苔石守卫【无需翻译】旧", "苔石守卫旧")]
    [InlineData("^{1}苔石赛跑（无需翻译）^{2}", "^{1}苔石赛跑^{2}")]
    [InlineData("（无需翻译@{1}.点击苔石可以收集 \n@{2}.再次点击取消", "@{1}.点击苔石可以收集 \n@{2}.再次点击取消")] // opened, never closed
    [InlineData("\n（无需翻译苔石可以叠放", "\n苔石可以叠放")]
    [InlineData("对周围敌人造成@{1}%伤害。无需翻译", "对周围敌人造成@{1}%伤害。")] // bare
    [InlineData("苔石无需翻译", "苔石")]
    [InlineData("用于购买苔石无需翻译（）", "用于购买苔石")]
    [InlineData("\n● 苔石有限，务必节省。（无需翻译）", "\n● 苔石有限，务必节省。")] // line breaks stay
    [InlineData("苔石守卫 （无需翻译）\n去码头看看吧。", "苔石守卫\n去码头看看吧。")]
    public void TheNoteIsTakenOut(string text, string expected) => Assert.Equal(expected, TranslatorNote.Strip(text));

    [Theory]
    [InlineData("（无需翻译）")]
    [InlineData("(无需翻译)")]
    [InlineData("【无需翻译】")]
    [InlineData("无需翻译")]
    [InlineData(" （无需翻译） ")]
    public void ATextThatWasOnlyTheNoteBecomesEmpty(string text) => Assert.Equal("", TranslatorNote.Strip(text));

    [Theory]
    [InlineData("苔石守卫")]
    [InlineData("（苔石守卫）")]
    [InlineData("Moss Warden (No Translation Required)")]
    [InlineData("无需")]
    [InlineData("")]
    public void ATextWithoutTheNoteIsTheSameString(string text) => Assert.Same(text, TranslatorNote.Strip(text));
}
