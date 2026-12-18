using Ro3Emu.DataExport;
using Ro3Emu.Setup;

namespace Ro3Emu.Launcher;

/// <summary>
/// The launcher's few texts outside its page (the tray icon's tip, menu and balloon, the WebView2 message box) in the
/// page's language: in RO3Emu mode the one of Settings → Language (<see cref="Flows.TextLanguage"/>), English in an
/// operator's launcher, whose page has no language setting. The page's own texts are in ui/i18n.js.
/// </summary>
static class LauncherTexts
{
    internal static string Pick(bool ro3emuMode, string english, string simplifiedChinese, string traditionalChinese) =>
        !ro3emuMode ? english : Flows.TextLanguage() switch
        {
            LocMapBuilder.SimplifiedChinese => simplifiedChinese,
            LocMapBuilder.TraditionalChinese => traditionalChinese,
            _ => english,
        };
}
