using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// The six looks this build ships but switches off (WardRobeConfig._iDisable 1) are listed again. Fork addition, the
    /// owner's decision of 2026-12-22; the server accepts the same ids (Ro3Emu.Server.Game.ReopenedLooks).
    /// Lua_CFG_WardRobeConfig.ctor is the only reader of _iDisable: it builds the wardrobe's type, material and suit
    /// lists from the rows left on. So the rows are changed first and ctor runs once more, the call
    /// Lua_DBManager.ReLoadAllCfg makes; it starts from empty lists, so nothing is listed twice.
    /// Five rows carry another item's icon or a placeholder. Theirs become item sprites no config row names, whose
    /// pictures TextureSwap replaces with Textures/item_10112xx.png; the dragon keeps its own.
    /// Injected with the pass challenge rows (PassChallenges), so a config reload puts the looks back.
    /// </summary>
    internal static class ReopenedLooks
    {
        internal static void Inject(Obf_R.Obf_ff dbm)
        {
            var config = dbm.Obf_RuA<Obf_R.Obf_ff>("m_kCFG_WardRobeConfig");
            var rows = PassChallenges.Values(dbm, "m_kCFG_WardRobeConfig");
            var build = config?.Obf_RuA<Obf_R.Obf_Ef>("ctor");
            if (rows == null || build == null)
            {
                Debug.LogWarning("[Ro3Emu.Looks] WardRobeConfig missing; the disabled looks stay hidden");
                return;
            }
            int listed = Look(rows, 20060010, "item_1011212.png", "item_1011213.png") // Phoenix face paint
                + Look(rows, 40030011, "item_1011205.png", "item_1011206.png")        // Meow Go costume
                + Look(rows, 50050406, "item_1011207.png", "item_1011210.png")        // Cat tail
                + Look(rows, 60040032, "item_1011211.png", "item_1011211.png")        // Cat cart
                + Look(rows, 60060010, null, null)                                    // Starshatter Dragon
                + Look(rows, 90040001, "item_1011214.png", "item_1011214.png");       // Phoenix footprints
            build.Obf_HuA(config, "wardrobeconfig");
            // The vouchers that unlock two of them show a placeholder too.
            var items = PassChallenges.Values(dbm, "m_kCFG_ItemConfig");
            Icon(items, 3993403, "item_1011205.png");
            Icon(items, 3993404, "item_1011206.png");
            Icon(items, 3025503, "item_1011210.png");
            Debug.Log("[Ro3Emu.Looks] " + listed + " disabled look(s) listed again");
        }

        /// <summary>GetIcon returns _kIconB for a male role and _kIconG for a female one.</summary>
        private static int Look(Obf_R.Obf_ff rows, long id, string male, string female)
        {
            var row = rows.Obf_ruA<long, Obf_R.Obf_ff>(id);
            if (row == null) return 0;
            PassChallenges.RawSet(row, "_iDisable", 0L);
            if (male == null) return 1;
            PassChallenges.RawSet(row, "_kIcon", male);
            PassChallenges.RawSet(row, "_kIconB", male);
            PassChallenges.RawSet(row, "_kIconG", female);
            return 1;
        }

        private static void Icon(Obf_R.Obf_ff items, long id, string icon)
        {
            var row = items?.Obf_ruA<long, Obf_R.Obf_ff>(id);
            if (row != null) PassChallenges.RawSet(row, "_kIcon", icon);
        }
    }
}
