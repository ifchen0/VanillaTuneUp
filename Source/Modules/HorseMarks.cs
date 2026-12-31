using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace VanillaTuneUp
{
    /// <summary>
    /// A mark clipped into a named horse's coat, on the hindquarters: the number at the end of the name, or a shape
    /// picked from the name when there is none. Purely visual: an extra layer on the pawn's render tree. The game finds
    /// this class by itself, so there is no Harmony patch.
    /// </summary>
    public class HorseMarkNodeSetup : DynamicPawnRenderNodeSetup
    {
        public override bool HumanlikeOnly => false;

        public override IEnumerable<(PawnRenderNode node, PawnRenderNode parent)> GetDynamicNodes(Pawn pawn, PawnRenderTree tree)
        {
            if (pawn.def.defName != "Horse" || !Modules.IsActive("HorseMarks"))
                yield break;
            // Child of the body, so it follows whatever moves or animates the body.
            var props = new PawnRenderNodeProperties
            {
                debugLabel = "VTU horse mark",
                nodeClass = typeof(PawnRenderNode_HorseMark),
                workerClass = typeof(PawnRenderNodeWorker_HorseMark),
                parentTagDef = PawnRenderNodeTagDefOf.Body,
                pawnType = PawnRenderNodeProperties.RenderNodePawnType.Any,
                rotDrawMode = RotDrawMode.Fresh,
                useGraphic = false,
                // Above the body (0), below wounds (3) and the pack (5).
                baseLayer = 2f,
            };
            yield return (new PawnRenderNode_HorseMark(pawn, props, tree), null);
        }
    }

    public class PawnRenderNode_HorseMark : PawnRenderNode
    {
        private Name readName;
        private bool read;

        // The number to show, at most HorseMarkArt.MaxDigits digits; empty when the name does not end in one.
        public string Digits { get; private set; } = "";
        // The shape to show instead; -1 for a horse without a name.
        public int Shape { get; private set; } = -1;

        public PawnRenderNode_HorseMark(Pawn pawn, PawnRenderNodeProperties props, PawnRenderTree tree) : base(pawn, props, tree)
        {
        }

        public override GraphicMeshSet MeshSetFor(Pawn pawn) => null;

        // Renaming replaces the Name object without redrawing the pawn, so it is noticed here.
        public override bool RecacheRequested => base.RecacheRequested || !read || !ReferenceEquals(readName, tree.pawn.Name);

        public void Refresh()
        {
            if (read && ReferenceEquals(readName, tree.pawn.Name)) return;
            readName = tree.pawn.Name;
            read = true;
            string name = readName?.ToStringShort;
            Digits = TrailingDigits(name);
            Shape = name.NullOrEmpty() ? -1 : (int)((uint)GenText.StableStringHash(name) % HorseMarkArt.ShapeCount);
        }

        // Read from the text: NameSingle.Number only knows names the game numbered, not ones the player typed.
        private static string TrailingDigits(string name)
        {
            if (name.NullOrEmpty()) return "";
            int start = name.Length;
            while (start > 0 && name.Length - start < HorseMarkArt.MaxDigits && name[start - 1] >= '0' && name[start - 1] <= '9') start--;
            return name.Substring(start);
        }
    }

    public class PawnRenderNodeWorker_HorseMark : PawnRenderNodeWorker
    {
        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms)
        {
            var mark = (PawnRenderNode_HorseMark)node;
            mark.Refresh();
            // Side views only: from the front the hindquarters are hidden, from the back they are a few pixels wide.
            return mark.Shape >= 0 && parms.facing.IsHorizontal && !parms.flags.FlagSet(PawnRenderFlags.Invisible)
                && HorseMarkArt.KnowsCoat(node.parent?.PrimaryGraphic) && base.CanDrawNow(node, parms);
        }

        public override void AppendDrawRequests(PawnRenderNode node, PawnDrawParms parms, List<PawnGraphicDrawRequest> requests)
        {
            var mark = (PawnRenderNode_HorseMark)node;
            Graphic coat = node.parent.PrimaryGraphic;
            if (mark.Digits.Length == 0)
            {
                requests.Add(new PawnGraphicDrawRequest(node, HorseMarkArt.ShapeMesh(parms.facing), HorseMarkArt.ShapeMaterial(coat, mark.Shape)));
                return;
            }
            for (int i = 0; i < mark.Digits.Length; i++)
                requests.Add(new PawnGraphicDrawRequest(node, HorseMarkArt.DigitMesh(parms.facing, mark.Digits.Length, i),
                    HorseMarkArt.DigitMaterial(coat, mark.Digits[i] - '0')));
        }

        // The base method returns null for a node without a graphic, which PawnRenderTree.Draw cannot handle.
        public override MaterialPropertyBlock GetMaterialPropertyBlock(PawnRenderNode node, Material material, PawnDrawParms parms)
        {
            MaterialPropertyBlock block = node.MatPropBlock;
            block.SetColor(ShaderPropertyIDs.Color, parms.tint * material.color);
            return block;
        }

        // The meshes are for a body of size 1; foals use the same texture at a smaller size.
        public override Vector3 ScaleFor(PawnRenderNode node, PawnDrawParms parms)
        {
            Vector2 size = node.parent?.PrimaryGraphic?.drawSize ?? Vector2.one;
            return base.ScaleFor(node, parms).ScaledBy(new Vector3(size.x, 1f, size.y));
        }
    }

    // Built once at startup: pawns are prepared for drawing off the main thread, where Unity objects cannot be made.
    [StaticConstructorOnStartup]
    public static class HorseMarkArt
    {
        public const int ShapeCount = 16;
        public const int MaxDigits = 3;

        private const string TexFolder = "Things/VanillaTuneUp/HorseMarks/";
        private const string HorseTex = "Things/Pawn/Animal/Horse/Horse";

        // Pale coats get a darker mark, the others a lighter one. See-through, so the shading of the body stays visible.
        private const float Opacity = 0.3f;
        private static readonly Color OnPale = new Color(74 / 255f, 52 / 255f, 40 / 255f, Opacity);
        private static readonly Color OnDark = new Color(1f, 238 / 255f, 212 / 255f, Opacity);

        // Vanilla horse coats -> is it pale. The plain one is white; 2 is cream and 3 grey; on 5 (tan) a lighter mark reads better.
        private static readonly Dictionary<string, bool> PaleCoats = new Dictionary<string, bool>
        {
            { HorseTex, true },
            { HorseTex + "1", false },
            { HorseTex + "2", true },
            { HorseTex + "3", true },
            { HorseTex + "4", false },
            { HorseTex + "5", false },
            { HorseTex + "6", false },
        };

        // Middle of the hindquarters in the east texture and sizes, as fractions of the texture, y down.
        private const float MarkX = 0.245f, MarkY = 0.485f, ShapeSize = 0.2f;
        private const float NumberX = 0.258f, NumberY = 0.5f;
        // Size of a digit's square cell for one, two and three digits; the digit fills about 0.6 of its width.
        private static readonly float[] DigitSize = { 0f, 0.19f, 0.18f, 0.15f };
        private const float DigitStep = 0.66f;
        // The back slopes down from the croup towards the saddle; marks lean with it, or they look like stickers.
        private const float Tilt = 6f;

        private static readonly Mesh[] ShapeMeshes = new Mesh[4];
        private static readonly Mesh[,,] DigitMeshes = new Mesh[4, MaxDigits + 1, MaxDigits];
        private static readonly Material[] PaleShapes, DarkShapes, PaleDigits, DarkDigits;

        static HorseMarkArt()
        {
            // With another mod's artwork the hindquarters are somewhere else; leave those coats plain.
            foreach (string coat in PaleCoats.Keys.ToList())
                if (LoadedModManager.RunningMods.Any(m => m.GetContentHolder<Texture2D>().Get(coat + "_east") != null))
                    PaleCoats.Remove(coat);

            PaleShapes = Materials("Shape", ShapeCount, OnPale);
            DarkShapes = Materials("Shape", ShapeCount, OnDark);
            PaleDigits = Materials("Digit", 10, OnPale);
            DarkDigits = Materials("Digit", 10, OnDark);
            foreach (Rot4 rot in new[] { Rot4.East, Rot4.West })
            {
                // The game mirrors the body for west. Digits must not be, so only the place is mirrored.
                bool mirror = rot == Rot4.West;
                ShapeMeshes[rot.AsInt] = MakeMesh(MarkX, MarkY, 0f, ShapeSize, mirror);
                for (int count = 1; count <= MaxDigits; count++)
                    for (int i = 0; i < count; i++)
                    {
                        float size = DigitSize[count];
                        float along = (i - (count - 1) / 2f) * size * DigitStep;
                        DigitMeshes[rot.AsInt, count, i] = MakeMesh(NumberX, NumberY, along, size, mirror);
                    }
            }
        }

        public static bool KnowsCoat(Graphic body) => body?.path != null && PaleCoats.ContainsKey(body.path);

        public static Mesh ShapeMesh(Rot4 facing) => ShapeMeshes[facing.AsInt];

        public static Mesh DigitMesh(Rot4 facing, int count, int index) => DigitMeshes[facing.AsInt, count, index];

        public static Material ShapeMaterial(Graphic coat, int shape) => (PaleCoats[coat.path] ? PaleShapes : DarkShapes)[shape];

        public static Material DigitMaterial(Graphic coat, int digit) => (PaleCoats[coat.path] ? PaleDigits : DarkDigits)[digit];

        private static Material[] Materials(string name, int count, Color color) =>
            Enumerable.Range(0, count).Select(i => MaterialPool.MatFrom(TexFolder + name + i, ShaderDatabase.Transparent, color)).ToArray();

        // A square centred "along" the leaning baseline from (x, y).
        private static Mesh MakeMesh(float x, float y, float along, float size, bool mirror)
        {
            float centerX = (mirror ? 1f - x : x) - 0.5f, centerZ = 0.5f - y, half = size / 2f;
            float angle = (mirror ? Tilt : -Tilt) * Mathf.Deg2Rad, cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
            Vector3 Corner(float dx, float dz) =>
                OnBody(centerX + (along + dx) * cos - dz * sin, centerZ + (along + dx) * sin + dz * cos);
            var mesh = new Mesh
            {
                name = "VTU horse mark",
                vertices = new[] { Corner(-half, -half), Corner(-half, half), Corner(half, half), Corner(half, -half) },
                uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // Vanilla body planes are tilted (MeshMakerPlanes, backLift). Following the tilt keeps the mark just above the body.
        private static Vector3 OnBody(float x, float z)
        {
            const float Back = 0.0018292684f, Right = 0.0007317074f;
            float y = z >= x ? Back * (z + 0.5f) : Right * (x + 0.5f) + (Back - Right) * (z + 0.5f);
            return new Vector3(x, y, z);
        }
    }
}
