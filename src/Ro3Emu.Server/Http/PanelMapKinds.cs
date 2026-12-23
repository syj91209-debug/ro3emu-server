using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Http;

/// <summary>
/// Which of the website's scenes a map belongs to (www/scenes.js, docs/guide/panel.md; a fork addition, the owner's
/// decision of 2026-12-23). The client has no such field: (inferred) MapConfig._iSceneType tells towns and guild-war maps,
/// and the map's own resource name ("sc_pay_fild03_001_sceneeditor") the landscape. A map nobody listed is a meadow.
/// </summary>
internal static class PanelMapKinds
{
    internal const string Town = "town", Meadow = "meadow", Forest = "forest", Sand = "sand", Sea = "sea", Mine = "mine", Magic = "magic", War = "war";

    /// <summary>MapConfig._iSceneType: 0 a town, 8 a territory-war map.</summary>
    private const long TownScene = 0, WarScene = 8;

    private const string ResourcePrefix = "sc_";

    /// <summary>Landscapes by the start of the resource name, the first that fits; they win over the scene type, since a
    /// few beaches and ruins are towns to the client.</summary>
    private static readonly (string Start, string Kind)[] ByName =
    [
        ("cmd_fild07", Sea), ("izlu2dun", Sea), ("iz_dun", Sea), ("alb2trea", Sea), ("treasure", Sea),
        ("moc_fild", Sand), ("moc_pryd", Sand), ("in_sphinx", Sand), ("anthell", Sand),
        ("pay_fild04", Meadow), ("pay_fild", Forest), ("mjolnir", Forest), ("prt_maze", Forest), ("cmd_fild", Forest),
        ("mjo_dun", Mine), ("prt_sewb", Mine), ("orcsdun", Mine), ("pay_dun", Mine),
        ("gef_dun", Magic), ("glast", Magic), ("gl_", Magic),
        ("gvg_", War), ("pm_leaguematches", War),
    ];

    internal static string Of(MapConfig map) => Of(map.ResSceneEditorName, map.SceneType);

    internal static string Of(string name, long sceneType)
    {
        if (name.StartsWith(ResourcePrefix, StringComparison.Ordinal)) name = name[ResourcePrefix.Length..];
        foreach (var (start, kind) in ByName)
            if (name.StartsWith(start, StringComparison.Ordinal)) return kind;
        return sceneType switch { TownScene => Town, WarScene => War, _ => Meadow };
    }
}
