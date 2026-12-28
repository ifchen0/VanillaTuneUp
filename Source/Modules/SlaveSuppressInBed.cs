using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace VanillaTuneUp
{
    /// <summary>
    /// Vanilla wardens skip every downed slave, while the prisoner jobs (recruit, reduce resistance) accept a downed
    /// prisoner who is in bed. Suppression keeps falling meanwhile, so a slave gets up from a long recovery with
    /// little left. Accept downed slaves in bed too; vanilla still requires them to be awake, so suppression falls
    /// as usual while they are unconscious.
    /// </summary>
    [HarmonyPatchCategory("SlaveSuppressInBed")]
    [HarmonyPatch(typeof(WorkGiver_Warden_SuppressSlave), nameof(WorkGiver_Warden_SuppressSlave.JobOnThing))]
    public static class SlaveSuppressInBed
    {
        public static bool DownedOutOfBed(Pawn slave) => slave.Downed && !slave.InBed();

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo downed = AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.Downed));
            MethodInfo replacement = AccessTools.Method(typeof(SlaveSuppressInBed), nameof(DownedOutOfBed));
            bool done = false;
            foreach (CodeInstruction code in instructions)
            {
                if (code.Calls(downed))
                {
                    code.opcode = OpCodes.Call;
                    code.operand = replacement;
                    done = true;
                }
                yield return code;
            }
            if (!done)
                Log.Warning("[Vanilla Tune-Up] SlaveSuppressInBed: downed check not found, wardens skip downed slaves in bed as in vanilla.");
        }
    }
}
