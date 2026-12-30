using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace VanillaTuneUp
{
    /// <summary>
    /// The fuel sacs of boomalopes and boomrats glow in the dark. Purely visual: an extra layer on the pawn's render
    /// tree drawn with the post-light shader, so no light source moves with the animal and the glow grid is never
    /// touched. The game finds this class by itself, so there is no Harmony patch.
    /// </summary>
    public class BoomGlowNodeSetup : DynamicPawnRenderNodeSetup
    {
        private const string GlowFolder = "Things/VanillaTuneUp/BoomGlow/";

        // Vanilla body texture -> glow texture. Matching on the texture covers every life stage.
        private static readonly Dictionary<string, string> GlowPaths = new Dictionary<string, string>
        {
            { "Things/Pawn/Animal/Boomalope/Boomalope", GlowFolder + "Boomalope" },
            { "Things/Pawn/Animal/Boomrat/Boomrat", GlowFolder + "Boomrat" },
        };

        private static readonly Dictionary<string, bool> retextured = new Dictionary<string, bool>();

        public override bool HumanlikeOnly => false;

        public override IEnumerable<(PawnRenderNode node, PawnRenderNode parent)> GetDynamicNodes(Pawn pawn, PawnRenderTree tree)
        {
            if (!pawn.RaceProps.Animal || !Modules.IsActive("BoomGlow"))
                yield break;
            GraphicData body = pawn.ageTracker.CurKindLifeStage?.bodyGraphicData;
            if (body?.texPath == null || !GlowPaths.TryGetValue(body.texPath, out string glowPath) || Retextured(body.texPath))
                yield break;
            // Child of the body, so it follows whatever moves or animates the body.
            var props = new PawnRenderNodeProperties
            {
                debugLabel = "VTU boom glow",
                texPath = glowPath,
                workerClass = typeof(PawnRenderNodeWorker_BoomGlow),
                parentTagDef = PawnRenderNodeTagDefOf.Body,
                rotDrawMode = RotDrawMode.Fresh,
                baseLayer = 1f,
            };
            yield return (new PawnRenderNode_BoomGlow(pawn, props, tree), null);
        }

        // With another mod's artwork the sacs are somewhere else, so the glow would float beside them.
        private static bool Retextured(string texPath)
        {
            if (!retextured.TryGetValue(texPath, out bool result))
            {
                result = LoadedModManager.RunningMods.Any(m => m.GetContentHolder<Texture2D>().Get(texPath + "_east") != null);
                retextured[texPath] = result;
            }
            return result;
        }
    }

    public class PawnRenderNode_BoomGlow : PawnRenderNode
    {
        // The glow textures are twice as large as the body, to leave room for the halo.
        private const float CanvasScale = 2f;
        // Local light at which the glow is at full strength / gone.
        private const float FullGlowLight = 0.3f;
        private const float NoGlowLight = 0.9f;
        // Seconds to fade fully in or out when walking between lit and dark places.
        private const float FadeSeconds = 0.8f;

        private float strength;
        private int lastFrame = -10;

        public PawnRenderNode_BoomGlow(Pawn pawn, PawnRenderNodeProperties props, PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        private static Vector2 DrawSize(Pawn pawn) => pawn.ageTracker.CurKindLifeStage.bodyGraphicData.drawSize * CanvasScale;

        // Called from the base constructor, before any field of this class is set.
        public override GraphicMeshSet MeshSetFor(Pawn pawn)
        {
            Vector2 size = DrawSize(pawn);
            return MeshPool.GetMeshSetForSize(size.x, size.y);
        }

        public override Graphic GraphicFor(Pawn pawn) =>
            GraphicDatabase.Get<Graphic_Multi>(props.texPath, ShaderDatabase.TransparentPostLight, DrawSize(pawn), Color.white);

        /// <summary>Called once per drawn frame.</summary>
        public float UpdateStrength(Pawn pawn)
        {
            int frame = Time.frameCount;
            if (frame == lastFrame)
                return strength;
            Map map = pawn.MapHeld;
            float light = map == null ? 1f : map.glowGrid.GroundGlowAt(pawn.PositionHeld);
            float target = Mathf.InverseLerp(NoGlowLight, FullGlowLight, light);
            // Coming into view: start at the right strength instead of fading in.
            strength = frame - lastFrame > 1
                ? target
                : Mathf.MoveTowards(strength, target, Time.deltaTime / FadeSeconds);
            lastFrame = frame;
            return strength;
        }
    }

    public class PawnRenderNodeWorker_BoomGlow : PawnRenderNodeWorker
    {
        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms) =>
            !parms.dead && !parms.Portrait && !parms.Statue && !parms.flags.FlagSet(PawnRenderFlags.Invisible)
            && !parms.pawn.DrawNonHumanlikeSwimmingGraphic && base.CanDrawNow(node, parms);

        public override MaterialPropertyBlock GetMaterialPropertyBlock(PawnRenderNode node, Material material, PawnDrawParms parms)
        {
            MaterialPropertyBlock block = base.GetMaterialPropertyBlock(node, material, parms);
            if (block != null && node is PawnRenderNode_BoomGlow glow)
            {
                Color color = parms.tint * material.color;
                color.a *= glow.UpdateStrength(parms.pawn);
                block.SetColor(ShaderPropertyIDs.Color, color);
            }
            return block;
        }
    }
}
