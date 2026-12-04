using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace VanillaTuneUp
{
    /// <summary>
    /// Vanilla bottom bar buttons look the same whether or not their tab is open, so with a tab window covering the
    /// screen there is no telling which button opened it. Draws a thin colored strip along the bottom edge of the
    /// button whose tab is open, and on the world button while the world view is shown. No vanilla worker overrides DoButton; a modded worker that replaces DoButton
    /// without calling the base simply gets no strip.
    /// </summary>
    [StaticConstructorOnStartup]
    [HarmonyPatchCategory("OpenTabMarker")]
    [HarmonyPatch(typeof(MainButtonWorker), nameof(MainButtonWorker.DoButton))]
    public static class OpenTabMarker
    {
        private const float StripHeight = 3f;
        private static readonly Texture2D StripTex =
            SolidColorMaterials.NewSolidColorTexture(new Color(0.95f, 0.78f, 0.35f));

        public static void Postfix(MainButtonWorker __instance, Rect rect)
        {
            if (Event.current.type != EventType.Repaint || !IsOpen(__instance))
                return;
            // The bar row is 36 high but starts 35 above the screen bottom, so the last pixel is off screen.
            float bottom = Mathf.Min(rect.yMax, UI.screenHeight);
            GUI.DrawTexture(new Rect(rect.x + 1f, bottom - StripHeight, rect.width - 2f, StripHeight), StripTex);
        }

        // The world button opens no tab window; it switches the view, so it counts as open while the world is shown.
        // A tab opened on top of the world view is marked as well.
        private static bool IsOpen(MainButtonWorker worker) =>
            Find.MainTabsRoot.OpenTab == worker.def
            || (worker is MainButtonWorker_ToggleWorld && WorldRendererUtility.WorldSelected);
    }
}
