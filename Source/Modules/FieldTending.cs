using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace VanillaTuneUp
{
    /// <summary>
    /// Field tending and cheaper medicine (vanilla tends humanlikes only in bed, so patients outside one waited):
    /// - With a bed free, a bleeding patient outside a bed is tended where they are only until the bleeding stops;
    ///   the tend job then ends and rescue carries them to the bed for the rest.
    /// - With no bed free, a downed patient is tended where they lie for everything, and an undrafted patient on
    ///   their feet or asleep on the ground for bleeding or a deadly disease.
    /// - Tending a downed patient who would bleed to death within 6 hours uses only medicine the doctor carries,
    ///   or none, instead of walking to a stockpile first.
    /// - Patients with no untended wound that can get infected and no disease that can kill get the cheapest
    ///   allowed medicine instead of the best one. Better medicine only raises tend quality, which lowers the
    ///   infection chance of a wound and speeds its healing (it never changes whether bleeding stops), so wounds
    ///   that can get infected (cuts, bites, gunshots, burns, frostbite) and deadly diseases still get the best.
    /// </summary>
    public static class FieldTending
    {
        private const int FastBleedTicks = 6 * GenDate.TicksPerHour;
        private const int BedCheckIntervalTicks = 250;

        private static readonly ConditionalWeakTable<Pawn, BedCheck> bedChecks = new ConditionalWeakTable<Pawn, BedCheck>();

        private class BedCheck
        {
            public int Tick = -BedCheckIntervalTicks;
            public bool HasBed;
        }

        public static bool BleedingFast(Pawn patient) =>
            HealthUtility.TicksUntilDeathDueToBloodLoss(patient) < FastBleedTicks;

        public static bool LyingOutsideBed(Pawn patient) =>
            patient.Spawned && patient.Downed && patient.RaceProps.Humanlike && !patient.InBed();

        /// <summary>
        /// Whether a bed is free for the patient, by the same lookup vanilla rescue uses. Cached per patient for
        /// 250 ticks, since work scans ask for every doctor and every tend work giver.
        /// </summary>
        private static bool HasBed(Pawn patient, Pawn doctor)
        {
            BedCheck check = bedChecks.GetOrCreateValue(patient);
            int now = Find.TickManager.TicksGame;
            if (now - check.Tick >= BedCheckIntervalTicks)
            {
                check.Tick = now;
                check.HasBed = RestUtility.FindBedFor(patient, doctor, checkSocialProperness: false, ignoreOtherReservations: false, patient.GuestStatus) != null;
            }
            return check.HasBed;
        }

        public static bool Bleeding(Pawn patient) => patient.health.hediffSet.BleedRateTotal > 0f;

        /// <summary>
        /// Bleeding: tended where they are whether a bed is free or not. Otherwise only with no bed free: a downed
        /// patient for anything, one on their feet or asleep on the ground for a deadly disease. Cheap checks first:
        /// work scans ask this for every pawn with any hediff, for every doctor.
        /// </summary>
        public static bool CanTendInPlace(Pawn patient, Pawn doctor)
        {
            if (patient == doctor || !patient.Spawned || !patient.RaceProps.Humanlike || patient.InBed())
                return false;
            if (!patient.Downed && !UpPatient(patient))
                return false;
            if (Bleeding(patient))
                return true;
            return (patient.Downed || DeadlyIllNow(patient)) && !HasBed(patient, doctor);
        }

        /// <summary>
        /// Ends a tend outside a bed once the bleeding has stopped while a bed is free, so rescue carries the patient
        /// to it and the rest is tended there.
        /// </summary>
        public static bool StopTendInPlace(Pawn patient, Pawn doctor) =>
            patient != doctor && patient.Spawned && patient.RaceProps.Humanlike && !patient.InBed()
            && !Bleeding(patient) && HasBed(patient, doctor);

        /// <summary>
        /// A patient on their feet or asleep on the ground the colony looks after, not drafted and not in a mental
        /// state. Vanilla only tends them once they lie in a bed.
        /// </summary>
        private static bool UpPatient(Pawn patient) =>
            !patient.Drafted && !patient.InMentalState
            && (patient.Faction == Faction.OfPlayer || patient.HostFaction == Faction.OfPlayer);

        private static bool DeadlyIllNow(Pawn patient)
        {
            List<Hediff> hediffs = patient.health.hediffSet.hediffs;
            for (int i = 0; i < hediffs.Count; i++)
            {
                Hediff h = hediffs[i];
                if (!(h is Hediff_Injury) && CanKill(h.def) && h.TendableNow())
                    return true;
            }
            return false;
        }

        /// <summary>
        /// No untended wound that can get infected and no deadly disease still running. For diseases the tend timer
        /// is ignored: one tended a few hours ago is not tendable now, but the next tend for another wound should
        /// still get the best medicine. Wounds that cannot get infected (bruises, cracks) and chronic conditions that
        /// cannot kill (asthma, gut worms, mechanites) do not count.
        /// </summary>
        public static bool OnlyMinorWounds(Pawn patient)
        {
            List<Hediff> hediffs = patient.health.hediffSet.hediffs;
            for (int i = 0; i < hediffs.Count; i++)
            {
                Hediff h = hediffs[i];
                if (h is Hediff_Injury)
                {
                    if (h.TendableNow() && h.TryGetComp<HediffComp_Infecter>() != null)
                        return false;
                }
                else if (h.TendableNow(ignoreTimer: true) && CanKill(h.def))
                    return false;
            }
            return true;
        }

        private static readonly Dictionary<HediffDef, bool> canKill = new Dictionary<HediffDef, bool>();

        /// <summary>
        /// Lethal at some severity, life-threatening at some stage, or destroying its body part at some stage
        /// (carcinoma kills that way when it grows in a vital organ). Read from the def, so modded diseases count.
        /// </summary>
        public static bool CanKill(HediffDef def)
        {
            if (!canKill.TryGetValue(def, out bool result))
            {
                result = def.lethalSeverity > 0f
                    || (def.stages != null && def.stages.Any(s => s.lifeThreatening || s.destroyPart));
                canKill[def] = result;
            }
            return result;
        }

        public static void DrawSettings(Listing_Standard listing)
        {
            TuneUpSettings settings = VanillaTuneUpMod.Settings;
            listing.CheckboxLabeled("VTU_FieldTendBeforeCapture".Translate(), ref settings.fieldTendBeforeCapture,
                "VTU_FieldTendBeforeCapture_Desc".Translate());
            listing.CheckboxLabeled("VTU_SurgeryIgnoresMedCare".Translate(), ref settings.surgeryIgnoresMedCare,
                "VTU_SurgeryIgnoresMedCare_Desc".Translate());
        }

        /// <summary>
        /// Whether a surgery on this bill giver may fall back to medicine above the patient's medical care setting.
        /// </summary>
        public static bool SurgeryFallback(object billGiver) =>
            VanillaTuneUpMod.Settings.surgeryIgnoresMedCare
            && billGiver is Pawn { playerSettings: not null } patient
            && patient.playerSettings.medCare != MedicalCareCategory.Best;

        /// <summary>Set while FindBestMedicine runs for a patient with only minor wounds.</summary>
        public static bool PreferCheapest;

        /// <summary>Replaces vanilla's medicine priority (potency, higher is better) inside FindBestMedicine.</summary>
        public static float MedicinePriority(Thing t)
        {
            float potency = t.def.GetStatValueAbstract(StatDefOf.MedicalPotency);
            return PreferCheapest ? -potency : potency;
        }
    }

    /// <summary>
    /// Urgent tends go to whoever bleeds out soonest: within 2 hours, then within 6 hours, then the rest. Within a
    /// tier the closest patient comes first, as in vanilla. Colonists, prisoners and outsiders are treated alike.
    /// WorkGiver_TendOtherUrgent overrides neither member, so the base ones are patched for that type only.
    /// </summary>
    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(WorkGiver_Scanner), nameof(WorkGiver_Scanner.Prioritized), MethodType.Getter)]
    public static class Patch_WorkGiver_Scanner_Prioritized
    {
        public static void Postfix(WorkGiver_Scanner __instance, ref bool __result)
        {
            if (__instance is WorkGiver_TendOtherUrgent)
                __result = true;
        }
    }

    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(WorkGiver_Scanner), nameof(WorkGiver_Scanner.GetPriority), new[] { typeof(Pawn), typeof(TargetInfo) })]
    public static class Patch_WorkGiver_Scanner_GetPriority
    {
        private const int CriticalBleedTicks = 2 * GenDate.TicksPerHour;
        private const int FastBleedTicks = 6 * GenDate.TicksPerHour;

        public static void Postfix(WorkGiver_Scanner __instance, TargetInfo t, ref float __result)
        {
            if (!(__instance is WorkGiver_TendOtherUrgent) || !(t.Thing is Pawn patient))
                return;
            int ticks = HealthUtility.TicksUntilDeathDueToBloodLoss(patient);
            __result = ticks < CriticalBleedTicks ? 2f : ticks < FastBleedTicks ? 1f : 0f;
        }
    }

    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(WorkGiver_Tend), nameof(WorkGiver_Tend.GoodLayingStatusForTend))]
    public static class Patch_WorkGiver_Tend_GoodLayingStatusForTend
    {
        public static void Postfix(Pawn patient, Pawn doctor, ref bool __result)
        {
            // A burning patient keeps getting new burns, so a tend never runs out of wounds: put the fire out first.
            if (patient != doctor && patient.IsBurning())
                __result = false;
            else if (!__result && FieldTending.CanTendInPlace(patient, doctor))
                __result = true;
        }
    }

    /// <summary>
    /// A patient who is not lying down would walk off mid-tend: vanilla holds the patient in place (WaitWith) only for
    /// a drafted tend order, and that flag changes nothing else in the tend job, so it is set for them too.
    /// </summary>
    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(WorkGiver_Tend), nameof(WorkGiver_Tend.JobOnThing))]
    public static class Patch_WorkGiver_Tend_JobOnThing
    {
        public static void Postfix(Pawn pawn, Thing t, Job __result)
        {
            if (__result != null && t is Pawn patient && patient != pawn && !patient.Downed && !patient.InBed()
                && patient.GetPosture() == PawnPosture.Standing)
                __result.draftedTend = true;
        }
    }

    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(HealthAIUtility), nameof(HealthAIUtility.FindBestMedicine))]
    public static class Patch_HealthAIUtility_FindBestMedicine
    {
        public static void Prefix(Pawn healer, Pawn patient, ref bool onlyUseInventory)
        {
            // Fast bleeder on the ground: no detour to the stockpile, use carried medicine or none.
            if (!onlyUseInventory && patient != healer && patient.playerSettings != null
                && FieldTending.LyingOutsideBed(patient) && FieldTending.BleedingFast(patient))
                onlyUseInventory = true;
            FieldTending.PreferCheapest = FieldTending.OnlyMinorWounds(patient);
        }

        public static void Finalizer() => FieldTending.PreferCheapest = false;
    }

    /// <summary>
    /// Optional: a surgery is not blocked by the patient's medical care setting. Vanilla only offers the surgery
    /// medicine that setting allows; the medicine above it is appended after those, cheapest first, so it is used
    /// only when the allowed medicine cannot cover the recipe, and then the lowest grade the recipe accepts.
    /// Medicine reaches a surgery bill only through this method (the region scan skips medicine for pawn givers).
    /// </summary>
    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(WorkGiver_DoBill), "AddEveryMedicineToRelevantThings")]
    public static class Patch_WorkGiver_DoBill_AddEveryMedicineToRelevantThings
    {
        private static readonly List<Thing> extra = new List<Thing>();

        public static void Postfix(Pawn pawn, Thing billGiver, List<Thing> relevantThings, System.Predicate<Thing> baseValidator, Map map)
        {
            if (!FieldTending.SurgeryFallback(billGiver))
                return;
            MedicalCareCategory care = WorkGiver_DoBill.GetMedicalCareCategory(billGiver);
            List<Thing> medicine = map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine);
            extra.Clear();
            for (int i = 0; i < medicine.Count; i++)
            {
                Thing t = medicine[i];
                if (!care.AllowsMedicine(t.def) && baseValidator(t) && pawn.CanReach(t, PathEndMode.OnCell, Danger.Deadly))
                    extra.Add(t);
            }
            extra.SortBy(t => t.GetStatValue(StatDefOf.MedicalPotency), t => t.Position.DistanceToSquared(billGiver.Position));
            relevantThings.AddRange(extra);
            extra.Clear();
        }
    }

    /// <summary>The "no medicine for this restriction" warning when adding a surgery, matched to the fallback.</summary>
    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(HealthCardUtility), "CanDoRecipeWithMedicineRestriction")]
    public static class Patch_HealthCardUtility_CanDoRecipeWithMedicineRestriction
    {
        public static void Postfix(IBillGiver giver, RecipeDef recipe, ref bool __result)
        {
            if (__result || !FieldTending.SurgeryFallback(giver))
                return;
            Map map = ((Pawn)giver).MapHeld;
            if (map == null)
                return;
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine))
            {
                if (recipe.ingredients.Any(ing => ing.filter.Allows(t)))
                {
                    __result = true;
                    return;
                }
            }
        }
    }

    /// <summary>A surgery that still cannot start reports missing medicine, not the medical care restriction.</summary>
    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(WorkGiver_DoBill), "CannotDoBillDueToMedicineRestriction")]
    public static class Patch_WorkGiver_DoBill_CannotDoBillDueToMedicineRestriction
    {
        public static void Postfix(IBillGiver giver, ref bool __result)
        {
            if (__result && FieldTending.SurgeryFallback(giver))
                __result = false;
        }
    }

    /// <summary>
    /// Optional: a colonist told to capture or arrest a downed pawn who would bleed to death within 6 hours tends
    /// them where they lie first (carried medicine or none), then carries them to the bed as ordered. The target
    /// is taken prisoner as the tend begins, so recovering mid-tend leaves a prisoner rather than an enemy on its
    /// feet. Each target is tried once per in-game hour, so a tend that cannot happen does not keep replacing the
    /// capture.
    /// </summary>
    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob))]
    public static class Patch_Pawn_JobTracker_StartJob
    {
        private static readonly AccessTools.FieldRef<Pawn_JobTracker, Pawn> jobPawn =
            AccessTools.FieldRefAccess<Pawn_JobTracker, Pawn>("pawn");

        private static readonly ConditionalWeakTable<Pawn, StrongBox<int>> lastTry = new ConditionalWeakTable<Pawn, StrongBox<int>>();

        /// <summary>Tend jobs started in place of a capture or arrest; their target is taken prisoner on arrival.</summary>
        private static readonly ConditionalWeakTable<Job, object> captureTends = new ConditionalWeakTable<Job, object>();

        public static bool IsCaptureTend(Job job) => captureTends.TryGetValue(job, out _);

        public static void Prefix(Pawn_JobTracker __instance, ref Job newJob, JobTag? tag)
        {
            if (!VanillaTuneUpMod.Settings.fieldTendBeforeCapture || newJob == null
                || (newJob.def != JobDefOf.Capture && newJob.def != JobDefOf.Arrest))
                return;
            Pawn doctor = jobPawn(__instance);
            if (!(newJob.targetA.Thing is Pawn target) || doctor == null || !doctor.IsColonistPlayerControlled
                || !target.Spawned || !target.Downed || target.IsBurning() || !FieldTending.BleedingFast(target)
                || doctor.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) || !doctor.CanReserve(target))
                return;
            StrongBox<int> last = lastTry.GetValue(target, _ => new StrongBox<int>(-GenDate.TicksPerHour));
            int now = Find.TickManager.TicksGame;
            if (now - last.Value < GenDate.TicksPerHour)
                return;
            last.Value = now;

            Job tend = JobMaker.MakeJob(JobDefOf.TendPatient, target, CarriedMedicineForPrisoner(doctor, target));
            tend.count = 1;
            // Not forced, the tend job would end at once: the target is not a patient the colony tends on its own.
            tend.playerForced = true;
            captureTends.Add(tend, null);
            __instance.jobQueue.EnqueueFirst(newJob, tag);
            newJob = tend;
        }

        /// <summary>
        /// Best carried medicine the target may get once they are a prisoner. Before capture they have no player
        /// settings, so vanilla would allow any carried medicine; the medical care check in JobDriver_TendPatient
        /// then fails the tend as soon as they turn prisoner if it is better than the prisoners' default.
        /// </summary>
        private static Thing CarriedMedicineForPrisoner(Pawn doctor, Pawn target)
        {
            MedicalCareCategory care = target.IsPrisonerOfColony && target.playerSettings != null
                ? target.playerSettings.medCare
                : Find.PlaySettings.defaultCareForPrisoner;
            if (care <= MedicalCareCategory.NoMeds)
                return null;
            return doctor.inventory.innerContainer
                .Where(t => t.def.IsMedicine && care.AllowsMedicine(t.def) && !t.IsForbidden(doctor) && doctor.CanReserve(t, 10, 1))
                .OrderByDescending(t => t.def.GetStatValueAbstract(StatDefOf.MedicalPotency))
                .FirstOrDefault();
        }

        /// <summary>
        /// What JobDriver_TakeToBed does when it reaches the target (arrest-resistance toil, then CheckMakeTakeePrisoner),
        /// done before the tend. The capture job queued after the tend then finds a prisoner and only carries them
        /// to the bed. A downed target never resists, so the arrest-resistance roll is left out.
        /// </summary>
        public static void MakePrisoner(Pawn target, Pawn capturer)
        {
            if (target.IsPrisonerOfColony)
                return;
            target.GetLord()?.Notify_PawnAttemptArrested(target);
            GenClamor.DoClamor(target, 10f, ClamorDefOf.Harm);
            if (!target.IsSlave)
            {
                bool lodger = target.IsQuestLodger();
                Faction homeFaction = target.HomeFaction;
                QuestUtility.SendQuestTargetSignals(target.questTags, "Arrested", target.Named("SUBJECT"));
                if (target.Faction != null)
                    QuestUtility.SendQuestTargetSignals(target.Faction.questTags, "FactionMemberArrested", target.Faction.Named("FACTION"));
                if (lodger)
                    target.SetFaction(homeFaction);
            }
            target.guest.CapturedBy(Faction.OfPlayer, capturer);
            if (target.playerSettings == null)
                target.playerSettings = new Pawn_PlayerSettings(target);
        }
    }

    /// <summary>
    /// Takes the target of a capture-replacing tend prisoner as the tend itself begins: a pre-init action on the
    /// toil just before FinalizeTend (vanilla's tend wait), so the doctor has arrived, fetched any medicine and is
    /// about to treat. Runs again on each repeat tend, where MakePrisoner returns at once.
    /// <para>
    /// Also ends any tend (vanilla in-bed ones included) once the patient catches fire. The tend job repeats while
    /// the patient has wounds to tend, and fire adds a burn every so often, so the doctor kept tending until the
    /// patient burned to death; a held patient (draftedTend) could not put themselves out either. The doctor then
    /// beats out the patient's fire through vanilla's finalizer job, the same way vanilla firefighting would.
    /// </para>
    /// <para>
    /// Also ends a tend outside a bed once the bleeding stops while a bed is free. Vanilla's tend job jumps back for
    /// the next wound as long as the patient needs tending and never asks again whether they may be tended where
    /// they lie, so the doctor used to treat every wound on the ground before rescue carried the patient off.
    /// </para>
    /// </summary>
    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch(typeof(JobDriver_TendPatient), "MakeNewToils")]
    public static class Patch_JobDriver_TendPatient_MakeNewToils
    {
        private static readonly AccessTools.FieldRef<JobDriver, System.Func<JobCondition, Job>> finalizerJob =
            AccessTools.FieldRefAccess<JobDriver, System.Func<JobCondition, Job>>("finalizerJobFactory");

        public static void Postfix(JobDriver_TendPatient __instance, ref IEnumerable<Toil> __result)
        {
            JobDriver_TendPatient driver = __instance;
            driver.AddEndCondition(() => PatientBurning(driver) ? JobCondition.Incompletable : JobCondition.Ongoing);
            // A tend the player ordered by hand keeps going; capture tends only need to stop the bleeding.
            if (driver.job != null && (!driver.job.playerForced || Patch_Pawn_JobTracker_StartJob.IsCaptureTend(driver.job)))
            {
                driver.AddEndCondition(() => StopTend(driver) ? JobCondition.Succeeded : JobCondition.Ongoing);
                // The doctor picked up enough medicine to treat every wound; vanilla drops what is left in hand when
                // the job ends, so it goes back into the doctor's inventory instead.
                driver.AddFinishAction(_ =>
                {
                    Thing carried = driver.pawn.carryTracker?.CarriedThing;
                    if (carried != null && carried.def.IsMedicine && StopTend(driver))
                        driver.pawn.carryTracker.innerContainer.TryTransferToContainer(carried, driver.pawn.inventory.innerContainer, carried.stackCount);
                });
            }
            if (finalizerJob(driver) == null)
                finalizerJob(driver) = condition => condition == JobCondition.Incompletable ? BeatPatientFire(driver) : null;
            if (driver.job != null && Patch_Pawn_JobTracker_StartJob.IsCaptureTend(driver.job))
                __result = CaptureOnTendStart(__result, driver);
        }

        private static bool StopTend(JobDriver driver) =>
            driver.job.targetA.Thing is Pawn patient && FieldTending.StopTendInPlace(patient, driver.pawn);

        private static bool PatientBurning(JobDriver driver) =>
            driver.job.targetA.Thing is Pawn patient && patient != driver.pawn && patient.IsBurning();

        private static Job BeatPatientFire(JobDriver driver)
        {
            if (!PatientBurning(driver))
                return null;
            var patient = (Pawn)driver.job.targetA.Thing;
            if (!(patient.GetAttachment(ThingDefOf.Fire) is Fire fire) || !driver.pawn.CanReach(patient, PathEndMode.Touch, Danger.Deadly))
                return null;
            return JobMaker.MakeJob(JobDefOf.BeatFire, fire);
        }

        private static IEnumerable<Toil> CaptureOnTendStart(IEnumerable<Toil> toils, JobDriver_TendPatient driver)
        {
            Toil previous = null;
            bool hooked = false;
            foreach (Toil toil in toils)
            {
                if (!hooked && previous != null && toil.debugName == "FinalizeTend")
                {
                    previous.AddPreInitAction(() =>
                    {
                        if (driver.job.targetA.Thing is Pawn target && target.Spawned)
                            Patch_Pawn_JobTracker_StartJob.MakePrisoner(target, driver.pawn);
                    });
                    hooked = true;
                }
                previous = toil;
                yield return toil;
            }
            if (!hooked)
                Log.WarningOnce("[Vanilla Tune-Up] Could not find the tend step in JobDriver_TendPatient; capture targets turn prisoner when carried, as in vanilla.", 0x5654544E);
        }
    }

    /// <summary>
    /// Points FindBestMedicine and its inventory helper at FieldTending.MedicinePriority. The calls are redirected
    /// instead of patching vanilla's tiny PriorityOf local function, which the JIT may inline.
    /// </summary>
    [HarmonyPatchCategory("FieldTending")]
    [HarmonyPatch]
    public static class Patch_HealthAIUtility_MedicinePriority
    {
        private static bool IsPriorityOf(object operand) =>
            operand is MethodInfo m && m.DeclaringType == typeof(HealthAIUtility) && m.Name.Contains("FindBestMedicine>g__PriorityOf");

        public static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(HealthAIUtility), nameof(HealthAIUtility.FindBestMedicine));
            // The inventory helper captures the validator, so it may live on a compiler-generated nested class.
            foreach (System.Type type in typeof(HealthAIUtility).GetNestedTypes(AccessTools.all).Prepend(typeof(HealthAIUtility)))
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(type))
                    if (m.Name.Contains("FindBestMedicine>g__GetBestMedInInventory"))
                        yield return m;
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            MethodInfo replacement = AccessTools.Method(typeof(FieldTending), nameof(FieldTending.MedicinePriority));
            int replaced = 0;
            foreach (CodeInstruction code in instructions)
            {
                if ((code.opcode == OpCodes.Call || code.opcode == OpCodes.Ldftn) && IsPriorityOf(code.operand))
                {
                    code.operand = replacement;
                    replaced++;
                }
                yield return code;
            }
            if (replaced == 0)
                Log.Warning($"[Vanilla Tune-Up] Could not find the medicine priority in {__originalMethod.Name}; it keeps picking the best medicine.");
        }
    }
}
