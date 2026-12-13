using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.Grammar;

namespace VanillaTuneUp
{
    /// <summary>
    /// Fixes mistakes in official translations that sit inside grammar rule lists. A mod's DefInjected file cannot
    /// replace these: a second full-list injection for the same key throws and the whole file is skipped. So the
    /// rules are rewritten in place after the translation has been injected, and the cached rules are dropped.
    /// </summary>
    public static class TranslationFixes
    {
        private static readonly AccessTools.FieldRef<RulePack, List<string>> RulesStrings =
            AccessTools.FieldRefAccess<RulePack, List<string>>("rulesStrings");
        private static readonly AccessTools.FieldRef<RulePack, List<Rule>> RulesResolved =
            AccessTools.FieldRefAccess<RulePack, List<Rule>>("rulesResolved");

        public static void Apply()
        {
            QuestFactionRules.Apply();
            UntranslatedRules.Apply();
            StrayRecoveryMessages.Apply();
            MistranslatedThoughts.Apply();
        }

        /// <summary>Rewrites every rule in the pack with <paramref name="rewrite"/>; returns how many changed.</summary>
        public static int Rewrite(RulePack pack, Func<string, string> rewrite)
        {
            List<string> rules = pack == null ? null : RulesStrings(pack);
            if (rules == null)
                return 0;
            int count = 0;
            for (int i = 0; i < rules.Count; i++)
            {
                string fixedRule = rewrite(rules[i]);
                if (fixedRule == rules[i])
                    continue;
                rules[i] = fixedRule;
                count++;
            }
            if (count > 0)
                RulesResolved(pack) = null;
            return count;
        }
    }

    /// <summary>
    /// Some official translations compare a quest's faction constant against a faction def that does not exist,
    /// e.g. Traditional Chinese ProblemCauser uses "siteFaction==Mechanoids" where the def is "Mechanoid". No rule
    /// matches, so the quest name and description show "ERR:" with raw [tags]. Rewrite such conditions to the
    /// def name they were meant to be.
    /// </summary>
    public static class QuestFactionRules
    {
        // Translator typo -> real FactionDef name. Applied only while the typo is not itself a FactionDef.
        private static readonly Dictionary<string, string> Typos = new Dictionary<string, string>
        {
            { "Mechanoids", "Mechanoid" },
        };

        private static readonly Regex Condition = new Regex(@"(?<key>\w*[Ff]action)(?<op>==|!=)(?<value>[^,)\s]+)");

        public static void Apply()
        {
            int fixedCount = 0;
            foreach (QuestScriptDef def in DefDatabase<QuestScriptDef>.AllDefsListForReading)
            {
                fixedCount += TranslationFixes.Rewrite(def.questNameRules, FixRule);
                fixedCount += TranslationFixes.Rewrite(def.questDescriptionRules, FixRule);
                fixedCount += TranslationFixes.Rewrite(def.questDescriptionAndNameRules, FixRule);
                fixedCount += TranslationFixes.Rewrite(def.questContentRules, FixRule);
                fixedCount += TranslationFixes.Rewrite(def.questSubjectRules, FixRule);
            }
            if (fixedCount > 0)
                Log.Message($"[Vanilla Tune-Up] Fixed {fixedCount} quest text rule(s) with a misspelled faction condition.");
        }

        private static string FixRule(string rule)
        {
            int arrow = rule.IndexOf("->");
            if (arrow < 0)
                return rule;
            // Only the condition part before "->"; the output text is left untouched.
            string head = rule.Substring(0, arrow);
            string fixedHead = Condition.Replace(head, m =>
            {
                string value = m.Groups["value"].Value;
                if (!Typos.TryGetValue(value, out string real) || DefDatabase<FactionDef>.GetNamedSilentFail(value) != null)
                    return m.Value;
                return m.Groups["key"].Value + m.Groups["op"].Value + real;
            });
            return fixedHead == head ? rule : fixedHead + rule.Substring(arrow);
        }
    }

    /// <summary>
    /// Rules an official translation left (partly) in English. Each fix replaces an exact piece of the shipped
    /// text, so it stops matching on its own once the translation is corrected.
    /// </summary>
    public static class UntranslatedRules
    {
        private class Fix
        {
            public string Language;
            public Func<RulePack> Pack;
            public string Old;
            public string New;
        }

        private const string TraditionalChinese = "ChineseTraditional";

        private static RulePack Tale(string defName) => DefDatabase<TaleDef>.GetNamedSilentFail(defName)?.rulePack;

        private static readonly List<Fix> Fixes = new List<Fix>
        {
            // Ideology: pilgrims quest when every pilgrim is a child.
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => DefDatabase<QuestScriptDef>.GetNamedSilentFail("ReliquaryPilgrims")?.questDescriptionRules,
                Old = "A group of child [pilgrimsLabelSingularOrPlural] has arrived to venerate the [relic_name].",
                New = "一群兒童[pilgrimsLabelSingularOrPlural]為朝拜[relic_name]來訪。"
            },
            // Ideology: accusation in a trial, translation followed by the English original.
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => DefDatabase<InteractionDef>.GetNamedSilentFail("Trial_Accuse")?.logRulesInitiator,
                Old = "wrongdoing->不尊重崇高的理念disrespecting sacred ideas",
                New = "wrongdoing->不尊重崇高的理念"
            },
            // Ideology: founder job in ideoligion stories.
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => DefDatabase<PlaceDef>.GetNamedSilentFail("Oubanyen")?.placeRules,
                Old = "place_job->goat-herd",
                New = "place_job->牧羊人"
            },
            // Core: art descriptions of a killing or a prisoner sale.
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => Tale("KilledBy"),
                Old = "image->[VICTIM_nameFull]being killed by[KILLER_nameFull][circumstance_group]",
                New = "image->[VICTIM_nameFull][circumstance_group]被[KILLER_nameFull]殺死"
            },
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => Tale("KilledBy"),
                Old = "image->[KILLER_nameFull]killing[VICTIM_nameFull][circumstance_group]",
                New = "image->[KILLER_nameFull][circumstance_group]殺死[VICTIM_nameFull]"
            },
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => Tale("KilledBy"),
                Old = "image->[KILLER_nameFull]ending[VICTIM_nameFull]'s life[circumstance_group]",
                New = "image->[KILLER_nameFull][circumstance_group]結束了[VICTIM_nameFull]的生命"
            },
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => Tale("KilledBy"),
                Old = "image->[KILLER_nameFull]brutally murdering[VICTIM_nameFull][circumstance_group]",
                New = "image->[KILLER_nameFull][circumstance_group]殘殺[VICTIM_nameFull]"
            },
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => Tale("KilledBy"),
                Old = "image->[VICTIM_nameFull]being killed[circumstance_group]",
                New = "image->[VICTIM_nameFull][circumstance_group]遭到殺害"
            },
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => Tale("SoldPrisoner"),
                Old = "image->[SELLER_nameFull]selling[PRISONER_nameFull]to[TRADER_nameFull][circumstance_group]",
                New = "image->[SELLER_nameFull][circumstance_group]將[PRISONER_nameFull]賣給[TRADER_nameFull]"
            },
            // Core: art title for the ship escape message.
            new Fix
            {
                Language = TraditionalChinese,
                Pack = () => Tale("EndGame_ShipEscape"),
                Old = "tale_noun->an opportunity arriving for[PAWN_nameDef]的[Community]",
                New = "tale_noun->[PAWN_nameDef]的[Community]迎來的機會"
            },
        };

        public static void Apply()
        {
            string language = LanguageDatabase.activeLanguage?.folderName;
            if (language == null)
                return;
            int fixedCount = 0;
            foreach (Fix fix in Fixes)
            {
                if (!language.StartsWith(fix.Language))
                    continue;
                fixedCount += TranslationFixes.Rewrite(fix.Pack(), rule => rule.Contains(fix.Old) ? rule.Replace(fix.Old, fix.New) : rule);
            }
            if (fixedCount > 0)
                Log.Message($"[Vanilla Tune-Up] Fixed {fixedCount} untranslated rule(s) in the official translation.");
        }
    }

    /// <summary>
    /// Recovery messages an official translation added where the English def has none. Traditional Chinese gives
    /// social fighting "{0}和{1}不再爭吵了。", but MentalState.PostEnd passes only the pawn itself, so every fighter
    /// gets an extra "X和X" message next to the real one (MessageNoLongerSocialFighting). Cleared only while the
    /// shipped text is unchanged.
    /// </summary>
    public static class StrayRecoveryMessages
    {
        private static readonly Dictionary<string, string> Messages = new Dictionary<string, string>
        {
            { "SocialFighting", "{0}和{1}不再爭吵了。" },
        };

        public static void Apply()
        {
            string language = LanguageDatabase.activeLanguage?.folderName;
            if (language == null || !language.StartsWith("ChineseTraditional"))
                return;
            int fixedCount = 0;
            foreach (KeyValuePair<string, string> entry in Messages)
            {
                MentalStateDef def = DefDatabase<MentalStateDef>.GetNamedSilentFail(entry.Key);
                if (def == null || def.recoveryMessage != entry.Value)
                    continue;
                def.recoveryMessage = null;
                fixedCount++;
            }
            if (fixedCount > 0)
                Log.Message($"[Vanilla Tune-Up] Removed {fixedCount} stray recovery message(s) from the official translation.");
        }
    }

    /// <summary>
    /// Thought labels an official translation got wrong. A DefInjected file would replace them but log a duplicate
    /// key error, so the label is swapped here. Traditional Chinese reads "will diminished" (a prisoner's will was
    /// reduced) as "will ... fade" and shows "將會消散". Replaced only while the shipped text is unchanged.
    /// </summary>
    public static class MistranslatedThoughts
    {
        private class Fix
        {
            public string Def;
            public int Stage;
            public string Old;
            public string New;
        }

        private static readonly AccessTools.FieldRef<ThoughtStage, string> CachedLabelCap =
            AccessTools.FieldRefAccess<ThoughtStage, string>("cachedLabelCap");

        private static readonly List<Fix> Fixes = new List<Fix>
        {
            new Fix { Def = "WillDiminished", Stage = 0, Old = "將會消散", New = "意志被削弱" },
        };

        public static void Apply()
        {
            string language = LanguageDatabase.activeLanguage?.folderName;
            if (language == null || !language.StartsWith("ChineseTraditional"))
                return;
            int fixedCount = 0;
            foreach (Fix fix in Fixes)
            {
                List<ThoughtStage> stages = DefDatabase<ThoughtDef>.GetNamedSilentFail(fix.Def)?.stages;
                ThoughtStage stage = stages != null && fix.Stage < stages.Count ? stages[fix.Stage] : null;
                if (stage == null || stage.label != fix.Old)
                    continue;
                stage.label = fix.New;
                CachedLabelCap(stage) = null;
                fixedCount++;
            }
            if (fixedCount > 0)
                Log.Message($"[Vanilla Tune-Up] Fixed {fixedCount} mistranslated thought label(s) in the official translation.");
        }
    }

    /// <summary>Changing the language reloads all defs after startup; fix the newly injected rules again.</summary>
    [HarmonyPatchCategory("TranslationFixes")]
    [HarmonyPatch(typeof(LoadedLanguage), nameof(LoadedLanguage.InjectIntoData_AfterImpliedDefs))]
    public static class Patch_LoadedLanguage_InjectIntoData_AfterImpliedDefs
    {
        public static void Postfix() => TranslationFixes.Apply();
    }
}
