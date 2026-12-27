using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OneJS.Models {
    /// <summary>
    /// How a mesh model draws besides its colours and pictures: cut out by its alpha, seen from both
    /// sides, and swayed by the scene's wind (onejs-play's `scene.mesh({ cutout, twoSided, sway })`
    /// and `scene.wind`). Foliage wants all three: a leaf card is a quad cut to a leaf's outline, lit
    /// alike from either side, that moves in the wind. Each holds through scatter, since its copies
    /// draw the model's own material.
    /// </summary>
    public static partial class ModelBridge {
        static readonly int SwayId = Shader.PropertyToID("_Sway");
        static readonly int KeepBackNormalId = Shader.PropertyToID("_KeepBackNormal");
        static readonly int CullId = Shader.PropertyToID("_Cull");
        static readonly int CutoffId = Shader.PropertyToID("_Cutoff");
        static readonly int AlphaClipId = Shader.PropertyToID("_AlphaClip");
        static readonly int WindId = Shader.PropertyToID("_OjWind");
        static readonly int WindClockId = Shader.PropertyToID("_OjWindClock");

        /// <summary>A swaying mesh model's first stream: each vertex's position, then how far it may sway (TEXCOORD3).</summary>
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct PositionSway {
            public Vector3 position;
            public float sway;
        }

        /// <summary>A layered sway's first stream: each vertex's position, then its trunk, limb, leaf and phase (TEXCOORD3).</summary>
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct PositionSwayLayers {
            public Vector3 position;
            public Vector4 sway;
        }

        /// <summary>
        /// Cuts a mesh model's pixels away where its alpha (picture, colour and vertex colours
        /// multiplied) is below `cutout`, in its shadow and depth as in its colour. It draws opaque,
        /// with no sorting, even where an alpha below 1 would have drawn it see-through. "" when it
        /// took it, or what was wrong.
        /// </summary>
        public static string SetMeshCutout(int model, float cutout) {
            if (!Look(model, out var m, out var problem)) return problem;
            if (!(cutout >= 0 && cutout <= 1)) return $"cutout is {cutout}, and runs from 0 to 1";
            var b = m.built;
            if (b.splat) return "a splat has no alpha to cut out";
            if (b.Blended) return $"a model that blends {BlendName(b.blend)} draws after the opaques, and has nothing to cut out";
            b.cutout = cutout;
            ApplyLook(b);
            return "";
        }

        /// <summary>
        /// Draws both faces of a mesh model's triangles, in its shadow too, and lights a back face
        /// with its normal as given rather than flipped: a foliage card's normals bend out from its
        /// crown, and flipped, half the crown would darken. "" when it took it, or what was wrong.
        /// </summary>
        public static string SetMeshTwoSided(int model) {
            if (!Look(model, out var m, out var problem)) return problem;
            m.built.twoSided = true;
            ApplyLook(m.built);
            return "";
        }

        /// <summary>
        /// Draws a mesh model in its colour, picture and vertex colours alone, with no sun, ambient,
        /// shadow or point light on it, as a glTF file's unlit material draws. Fog still falls on it.
        /// "" when it took it, or what was wrong.
        /// </summary>
        public static string SetMeshUnlit(int model) {
            if (!Look(model, out var m, out var problem)) return problem;
            if (m.built.depthOnly) return "a depth-only mesh draws no colour to light";
            m.built.unlit = true;
            ApplyLook(m.built);
            return "";
        }

        /// <summary>
        /// Adds a mesh model to what is behind it, by its alpha, as light is: a spell's glow, a
        /// spark, a beam. It draws after the opaques, writes no depth, casts no shadow, for its
        /// actors now and later and for its scatters, and fog fades it out rather than toward its
        /// colour. An alpha below 1 dims it rather than making it see-through, so it never flips to
        /// the alpha blend. "" when it took it, or what was wrong.
        /// </summary>
        public static string SetMeshAdditive(int model) => Blend(model, MeshBlend.Add);

        /// <summary>
        /// Blends a mesh model premultiplied: its colour is added to what is behind it, and what is
        /// behind is dimmed by its alpha (source One, destination OneMinusSrcAlpha). Its colour, its
        /// vertex colours and its picture's colour are not multiplied by their alphas, except that a
        /// straight picture's colour is multiplied by its own alpha; with `premultipliedTexture` the
        /// picture is taken as already multiplied. So an alpha is a dial: 1 lays the mesh over what
        /// is behind it, 0 adds it as light is, between is between, and black at any alpha draws
        /// nothing. A heart that covers and a halo that glows draw in one mesh. Otherwise as the
        /// additive blend: after the opaques, no depth written, no shadow cast, left out of a bake,
        /// and fog fades the added part out while it fogs the covering part. "" when it took it, or
        /// what was wrong.
        /// </summary>
        public static string SetMeshPremultiplied(int model, bool premultipliedTexture) =>
            Blend(model, premultipliedTexture ? MeshBlend.PremultipliedTexture : MeshBlend.Premultiplied);

        static string Blend(int model, MeshBlend blend) {
            if (!Look(model, out var m, out var problem)) return problem;
            var b = m.built;
            if (b.depthOnly) return "a depth-only mesh draws no colour to blend";
            if (b.cutout >= 0) return $"a cut out model draws opaque, and cannot also blend {BlendName(blend)}";
            if (b.splat) return $"a splat's ground cannot blend {BlendName(blend)}";
            if (b.blend == blend) return "";
            if (b.Blended) return $"this model already blends {BlendName(b.blend)}";
            b.blend = blend;
            ApplyLook(b);
            foreach (var r in m.template.GetComponentsInChildren<Renderer>(true)) r.shadowCastingMode = ShadowCastingMode.Off;
            foreach (var a in _actors.Values) if (a.model == model) Shadows(a, false, a.receive);
            return "";
        }

        /// <summary>
        /// Draws a see-through mesh model after the opaques and before every other see-through thing,
        /// whatever their distances: a layer on the ground, which water in front of it or behind it
        /// must cover. Among several such models the farthest draws first, as ever. For its actors now
        /// and later and for scatters made after it, and while its alpha makes it see-through: at an
        /// alpha of 1 without a blend it draws opaque. "" when it took it, or what was wrong.
        /// </summary>
        public static string SetMeshUnder(int model) {
            if (!Look(model, out var m, out var problem)) return problem;
            var b = m.built;
            if (b.depthOnly) return "a depth-only mesh draws before the opaques already";
            if (b.cutout >= 0) return "a cut out model draws opaque, and has no place among the see-through";
            if (b.splat) return "a splat's ground draws opaque, and has no place among the see-through";
            b.under = true;
            ApplyLook(b);
            return "";
        }

        /// <summary>
        /// Gives a mesh model a sway a vertex, which every SetMesh then carries (its last argument):
        /// how far, in the model's own units, the scene's wind moves that vertex at a strength of 1.
        /// 0 at a trunk's foot, more toward a crown's rim. Before the model's first vertices, since
        /// it adds a stream to them. "" when it took it, or what was wrong.
        /// </summary>
        public static string SetMeshSway(int model) => GiveSway(model, false);

        /// <summary>
        /// Gives a mesh model a layered sway (ModelWind.hlsl's ModelSwayedLayered), four numbers a
        /// vertex that every SetMesh then carries: how far the trunk bends it, how far a limb swings
        /// it and a leaf flutters it along its normal, each in the model's own units at a wind
        /// strength of 1, and its phase in turns, which sets a limb's and a leaf's beat apart from
        /// its neighbours'. The trunk bends, keeping each vertex's distance from the copy's foot,
        /// and a gust is a patch blowing across the ground. Before the model's first vertices, and
        /// not on one already given a plain sway. "" when it took it, or what was wrong.
        /// </summary>
        public static string SetMeshSwayLayers(int model) => GiveSway(model, true);

        static string GiveSway(int model, bool layers) {
            if (!Look(model, out var m, out var problem)) return problem;
            var b = m.built;
            if (b.sways && b.swayLayers == layers) return "";
            if (b.sways) return layers ? "this model sways by one number a vertex, and takes no layers" : "this model sways in layers, four numbers a vertex";
            if (b.written) return "sway is given before the model's first vertices";
            b.sways = true;
            b.swayLayers = layers;
            var layout = new List<VertexAttributeDescriptor>(b.layout) {
                // Beside the position, in its stream: a mesh has four streams, and a splat with uvs and colours uses them all.
                new(VertexAttribute.TexCoord3, VertexAttributeFormat.Float32, layers ? 4 : 1, 0),
            };
            layout.Sort((x, y) => x.attribute.CompareTo(y.attribute));
            b.layout = layout.ToArray();
            ApplyLook(b);
            return "";
        }

        /// <summary>How a mesh model meets what is behind it, as onejs-play's `blend` names it.</summary>
        internal static string BlendName(MeshBlend blend) => blend switch {
            MeshBlend.Add => "\"add\"",
            MeshBlend.Premultiplied => "\"premultiplied\"",
            MeshBlend.PremultipliedTexture => "\"premultipliedTexture\"",
            _ => "\"alpha\"",
        };

        static bool Look(int model, out Model m, out string problem) {
            problem = null;
            if (!_models.TryGetValue(model, out m) || m.built == null) problem = $"there is no mesh model {model}";
            else if (ModelMaterialGenerator.ModelShader == null) problem = "this host draws models with a renderer OneJS's ModelLit has no pass for (HDRP)";
            return problem == null;
        }

        /// <summary>A mesh model's cutout, sides, sway, light, blend and surface, onto its material: again whenever the material is replaced (BecomeSplat).</summary>
        static void ApplyLook(BuiltMesh b) {
            var material = b.material;
            if (material == null || ModelMaterialGenerator.ModelShader == null) return;
            if (b.cutout >= 0) {
                if (b.seeThrough) {
                    ModelMaterialGenerator.SetSeeThrough(material, false);
                    b.seeThrough = false;
                }
                material.SetFloat(AlphaClipId, 1);
                material.SetFloat(CutoffId, b.cutout);
                if (!b.depthOnly) material.renderQueue = (int)RenderQueue.AlphaTest;
            }
            if (b.twoSided) {
                material.SetFloat(CullId, (float)CullMode.Off);
                material.SetFloat(KeepBackNormalId, 1);
            }
            if (b.sways) material.SetFloat(SwayId, b.swayLayers ? 2 : 1);
            if (b.unlit) ModelMaterialGenerator.SetUnlit(material);
            if (b.Blended) {
                ModelMaterialGenerator.SetBlend(material, b.blend, b.under);
                b.seeThrough = true;
            } else if (b.under && b.seeThrough) {
                ModelMaterialGenerator.SetSeeThrough(material, true, true);
            }
            ApplySurface(b);
        }

        /// <summary>
        /// The scene's wind, which moves every swaying mesh model: `dx` and `dz` the way it blows over
        /// the ground (any length but 0), `strength` how far it pushes (1 moves a vertex by its sway),
        /// and `gust` how much a slow swell passing along it adds and takes away (0 to 1). "" when it
        /// took it, or what was wrong.
        /// </summary>
        public static string SetWind(float dx, float dz, float strength, float gust) {
            var way = new Vector2(dx, dz);
            if (!(way.magnitude > 0) || float.IsInfinity(way.magnitude)) return $"the wind's direction is [{dx}, {dz}], which points nowhere";
            if (!(strength >= 0) || float.IsInfinity(strength)) return $"the wind's strength is {strength}, and is 0 or more";
            if (!(gust >= 0 && gust <= 1)) return $"the wind's gust is {gust}, and runs from 0 to 1";
            way.Normalize();
            Shader.SetGlobalVector(WindId, new Vector4(way.x, way.y, strength, gust));
            return "";
        }

        /// <summary>The scene's clock the wind sways by, in seconds: onejs-play's own, so a paused scene's trees stand still.</summary>
        public static void SetWindClock(float seconds) {
            Shader.SetGlobalVector(WindClockId, new Vector4(seconds, 0, 0, 0));
            // A flipbook plays by the same clock (ModelBridge.Flipbook.cs).
            PlayFlipbooks(seconds);
        }

        /// <summary>No wind, as before any scene: the scene's teardown.</summary>
        static void StopWind() {
            Shader.SetGlobalVector(WindId, Vector4.zero);
            Shader.SetGlobalVector(WindClockId, Vector4.zero);
            _flipbookClock = 0;
        }

        /// <summary>The wind the shaders read (ModelWind.hlsl): direction x and z, strength, gust.</summary>
        internal static Vector4 Wind => Shader.GetGlobalVector(WindId);
    }

    /// <summary>
    /// How a mesh model's colour meets what is behind it: by its alpha, which an alpha of 1 draws
    /// opaque; added, as light is; or premultiplied, its alpha a dial from laid over (1) to added (0),
    /// with a straight picture's colour multiplied by its alpha or a premultiplied one's taken as it is.
    /// </summary>
    public enum MeshBlend { Alpha, Add, Premultiplied, PremultipliedTexture }
}
