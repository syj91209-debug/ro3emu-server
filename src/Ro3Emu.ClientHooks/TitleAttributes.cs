using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// The attributes of the title ranks. Fork addition, the owner's decision of 2026-12-22: the client's TitleConfig
    /// names HP, ATK and MATK in _kAttr with 0 in every row, so its panel shows +0. The server gives the values below
    /// (Ro3Emu.Server.Data.Config.AddedRows.TitleAttributes), so keep the two in step.
    /// </summary>
    internal static class TitleAttributes
    {
        private const long Ranks = 21, MaxHp = 101, Atk = 103, Matk = 104;

        internal static void Inject(Obf_R.Obf_ff dbm)
        {
            var rows = PassChallenges.Values(dbm, "m_kCFG_TitleConfig");
            int changed = 0;
            for (long rank = 1; rank <= Ranks; rank++)
            {
                var row = rows?.Obf_ruA<long, Obf_R.Obf_ff>(rank);
                if (row == null) continue;
                long attack = rank == 1 ? 2 : 8 * (rank - 1);
                // A new list per row: the client's rows may share one table for equal lists.
                PassChallenges.RawSet(row, "_kAttr", PassChallenges.List(PassChallenges.List(MaxHp, 25 * attack),
                    PassChallenges.List(Atk, attack), PassChallenges.List(Matk, attack)));
                changed++;
            }
            if (changed == Ranks) Debug.Log("[Ro3Emu.TitleAttributes] " + changed + " title ranks carry attributes");
            else Debug.LogWarning("[Ro3Emu.TitleAttributes] only " + changed + " of " + Ranks + " title ranks found");
        }
    }
}
