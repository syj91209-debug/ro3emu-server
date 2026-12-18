using System.Text.RegularExpressions;

namespace Ro3Emu.Loc
{
    /// <summary>
    /// The developers' note to translators, 无需翻译 ("no translation needed"), that the client's Simplified Chinese
    /// table (Localization_zh_CN) carries in some of its texts: NPC names ("军需官（无需翻译）"), event labels, skill
    /// descriptions. The original client shows it as it is; RO3Emu takes it out of what players read (inferred: it is
    /// an instruction to the translators, not part of the text). One copy for the client's text sink
    /// (<see cref="Ro3Loc.Plain"/>, compiled against the client's own mscorlib) and the server's texts (Ro3Emu.Server
    /// links this file).
    /// <list type="bullet">
    /// <item>in brackets: （无需翻译） (无需翻译) 【无需翻译】 [无需翻译], a tag before it ("占位-") or a remark after it
    /// ("，手游版本") included;</item>
    /// <item>an opening bracket at the start of the text that is never closed: "（无需翻译冒险者可…";</item>
    /// <item>bare, with the empty brackets that may follow it: "…。无需翻译", "…购买无需翻译（）".</item>
    /// </list>
    /// The spaces next to the note go with it; line breaks stay. A text that was nothing but the note becomes empty.
    /// </summary>
    public static class TranslatorNote
    {
        public const string Note = "无需翻译";

        private static readonly Regex Pattern = new Regex(
            @"[ \t\u3000]*(?:"
            + @"[（(【\[](?:[^（()）【】\[\]]{0,6}[-－，,、])?无需翻译(?:[，,、][^（()）【】\[\]]{0,8})?[）)】\]]"
            + @"|(?<=^\s*)[（(]无需翻译"
            + @"|无需翻译(?:（）|\(\))?"
            + @")[ \t\u3000]*",
            RegexOptions.CultureInvariant);

        /// <summary>The text without the note; the same string when it has none.</summary>
        public static string Strip(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains(Note)) return text;
            return Pattern.Replace(text, "");
        }
    }
}
