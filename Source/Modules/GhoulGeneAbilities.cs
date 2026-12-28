using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace VanillaTuneUp
{
    /// <summary>
    /// Vanilla filters a ghoul's abilities down to the ghoul whitelist, so abilities from genes are lost while the
    /// metabolism cost of those genes still applies. Put the gene abilities back after the filter. Genes that ghouls
    /// have disabled, and genes that need one of those (hemogen abilities need Hemogenic), stay blocked.
    /// </summary>
    [HarmonyPatchCategory("GhoulGeneAbilities")]
    [HarmonyPatch(typeof(Pawn_AbilityTracker), nameof(Pawn_AbilityTracker.AllAbilitiesForReading), MethodType.Getter)]
    public static class GhoulGeneAbilities
    {
        // The filter only runs when the cached list is rebuilt, so this adds nothing to the per-tick reads.
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo toList = AccessTools.Method(typeof(Enumerable), nameof(Enumerable.ToList)).MakeGenericMethod(typeof(Ability));
            MethodInfo addBack = AccessTools.Method(typeof(GhoulGeneAbilities), nameof(AddGeneAbilities));
            bool done = false;
            foreach (CodeInstruction code in instructions)
            {
                yield return code;
                if (!done && code.Calls(toList))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, addBack);
                    done = true;
                }
            }
            if (!done)
                Log.Warning("[Vanilla Tune-Up] GhoulGeneAbilities: ability filter not found, ghouls lose gene abilities as in vanilla.");
        }

        public static List<Ability> AddGeneAbilities(List<Ability> filtered, Pawn_AbilityTracker tracker)
        {
            Pawn pawn = tracker.pawn;
            if (!pawn.IsGhoul || pawn.genes == null)
                return filtered;
            foreach (Ability ability in tracker.abilities)
            {
                if (!filtered.Contains(ability) && FromUsableGene(pawn.genes, ability.def))
                    filtered.Add(ability);
            }
            return filtered;
        }

        private static bool FromUsableGene(Pawn_GeneTracker genes, AbilityDef def)
        {
            foreach (Gene gene in genes.GenesListForReading)
            {
                if (gene.def.abilities != null && gene.def.abilities.Contains(def) && gene.Active
                    && (gene.def.prerequisite == null || genes.HasActiveGene(gene.def.prerequisite)))
                    return true;
            }
            return false;
        }
    }
}
