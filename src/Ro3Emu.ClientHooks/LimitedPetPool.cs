using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// The Hatching Notes of the Limited-Time Pool. Fork addition, the owner's decision of 2026-12-22: the pool's boosted
    /// pet 33401 is 30% of its gold pets (the server's weights: Ro3Emu.Server.Data.Config.AddedRows).
    /// The client's banner (UI_Sys_PetGacha_BannerUpWidgetCtrl, limited pool only) names the pet and says 50%, but the
    /// lists under it (UI_Sys_PetGacha_ProbabilityInfoWidgetCtrl: GetPreviewPetDrops, GetPreviewItemDrops) leave it out.
    /// Both getters read the slot's row on every call, so changing the row is enough.
    /// </summary>
    internal static class LimitedPetPool
    {
        private const long LimitedSlot = 10008, Pet = 33401, Fragment = 1633401;

        /// <summary>LanguageKV: "When a gold-quality pet is obtained, it accounts for 50% of the Chance".</summary>
        private const long ShareText = 40228;

        internal static void Inject(Obf_R.Obf_ff dbm, Obf_R.Obf_ff texts)
        {
            Relabel(texts);
            var slot = PassChallenges.Values(dbm, "m_kCFG_PetIncubationSlotConfig")?.Obf_ruA<long, Obf_R.Obf_ff>(LimitedSlot);
            if (slot == null)
            {
                Debug.LogWarning("[Ro3Emu.LimitedPet] slot " + LimitedSlot + " missing; the Hatching Notes stay as they are");
                return;
            }
            PutFirst(slot, "_kPreviewPetDrops", Pet);
            PutFirst(slot, "_kPreviewItemDrops", Fragment);
            Debug.Log("[Ro3Emu.LimitedPet] pet " + Pet + " listed in the Limited-Time Pool");
        }

        /// <summary>The share in the current language's text; AfkExpLabels calls it again after a language change.</summary>
        internal static void Relabel(Obf_R.Obf_ff texts)
        {
            string text = texts?.Obf_ruA<long, Obf_R.Obf_ff>(ShareText)?.Obf_RuA<string>("_kDes");
            if (text != null && text.Contains("50%")) PassChallenges.Text(texts, ShareText, text.Replace("50%", "30%"));
        }

        /// <summary>A new list in the row's field: the client's rows may share one table for equal lists.</summary>
        private static void PutFirst(Obf_R.Obf_ff row, string field, long id)
        {
            var old = row.Obf_RuA<Obf_R.Obf_ff>(field);
            if (old == null) return;
            var items = new System.Collections.Generic.List<object> { id };
            for (long i = 1; old.Obf_ruA<long, object>(i) is object item; i++)
            {
                if (LuaPatches.ToLong(item) == id) return;
                items.Add(item);
            }
            PassChallenges.RawSet(row, field, PassChallenges.List(items.ToArray()));
        }
    }
}
