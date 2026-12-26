using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OneJS.Models {
    /// <summary>
    /// A splat's paint from a picture (onejs-play's `scene.splatPicture`): a small square of weights,
    /// and the ground's own colour if given, laid across a mesh's uvs of 0 to 1. A splat's vertices
    /// can only say what the ground is every couple of metres, so the edge of a path runs in teeth
    /// along the triangles; a picture says it as finely as it has dots, whatever the mesh.
    ///
    /// The picture is an object of its own, one upload for every mesh that shows it. GroundLit reads
    /// it by a material value (_SplatPicture), so a splat without one reads nothing more and draws
    /// as it did, and no variant is added. The vertices keep their weights: they paint past the
    /// distance the picture fades by, the layers it has no channel for, and where it says nothing.
    /// </summary>
    public static partial class ModelBridge {
        static readonly int SplatWeightsId = Shader.PropertyToID("_SplatWeights");
        static readonly int SplatColorsId = Shader.PropertyToID("_SplatColors");
        static readonly int SplatPictureId = Shader.PropertyToID("_SplatPicture");
        static readonly int SplatPictureFadeId = Shader.PropertyToID("_SplatPictureFade");
        static readonly int SplatChannelsId = Shader.PropertyToID("_SplatChannels");

        /// <summary>The most dots a splat picture has along a side.</summary>
        public const int MaxSplatPicture = 513;

        sealed class SplatPicture {
            public int size;
            public Texture2D weights, colors;
        }

        static readonly Dictionary<int, SplatPicture> _splatPictures = new();
        static int _nextSplatPicture = 1;

        // The meshes whose picture is fading in, and the frame they were last moved on.
        static readonly List<BuiltMesh> _arriving = new();
        static int _arrivedOn = -1;

        /// <summary>
        /// A picture to paint splats with, `size` dots along each side, from 2 to MaxSplatPicture. It
        /// holds nothing until SetSplatPicture gives it weights. Returns its handle, or 0 for a size
        /// it cannot be.
        /// </summary>
        public static int CreateSplatPicture(int size) {
            if (size < 2 || size > MaxSplatPicture) return 0;
            int id = _nextSplatPicture++;
            _splatPictures[id] = new SplatPicture { size = size };
            return id;
        }

        /// <summary>
        /// Gives a picture its dots, or new ones: every mesh showing it changes at once. Both are four
        /// bytes a dot, row by row from uv (0, 0) along u, and the outer dots lie on uv 0 and 1, so two
        /// neighbours' edges are the same dots. `weights` are up to four layers' (SetMeshSplatPicture
        /// says which), and need not sum to 255; `colors` are the ground's own colour in sRGB, in place
        /// of its vertex colours, their fourth byte unused. Null leaves either as it was. "" when it
        /// took them, or what was wrong, with nothing changed.
        /// </summary>
        public static string SetSplatPicture(int picture, TypedArrayView weights, TypedArrayView colors) {
            if (!_splatPictures.TryGetValue(picture, out var p)) return $"there is no splat picture {picture}";
            if (weights == null && p.weights == null) return "a splat picture's weights come first";
            var problem = Dots("weights", weights, p.size) ?? Dots("colors", colors, p.size);
            if (problem != null) return problem;
            bool firstColors = colors != null && p.colors == null;
            Upload(ref p.weights, weights, p.size, true);
            Upload(ref p.colors, colors, p.size, false);
            if (firstColors) foreach (var m in _models.Values) if (m.built != null && m.built.splatPicture == picture) ShowSplatPicture(m.built);
            return "";
        }

        /// <summary>Lets a picture go. A mesh that shows it paints from its vertices again. False for one that is gone.</summary>
        public static bool DestroySplatPicture(int picture) {
            if (!_splatPictures.TryGetValue(picture, out var p)) return false;
            foreach (var m in _models.Values) if (m.built != null && m.built.splatPicture == picture) TakeOffSplatPicture(m.built);
            _splatPictures.Remove(picture);
            Free(p);
            return true;
        }

        /// <summary>
        /// Paints a splat from a picture, over its vertices' weights. `channel0` to `channel3` are each
        /// layer's byte in the picture's weights, 0 to 3, or -1 for a layer it does not paint, which
        /// keeps its vertices' share; the others divide what is left as the picture says. The picture
        /// fades to the vertices' paint from `fadeFrom` to `fadeTo` metres from the camera, 0 and 0 for
        /// no fade. `seconds` is how long it takes to fade in on a mesh that showed none, 0 for at once;
        /// one put in place of another shows at once. A picture of 0 takes it off. "" when it took it, or
        /// what was wrong.
        /// </summary>
        public static string SetMeshSplatPicture(int model, int picture, int channel0, int channel1, int channel2, int channel3, float fadeFrom, float fadeTo, float seconds) {
            if (!_models.TryGetValue(model, out var m) || m.built == null) return $"there is no mesh model {model}";
            var b = m.built;
            if (!b.splat) return "this model has no splat: give its layers first";
            if (picture == 0) {
                TakeOffSplatPicture(b);
                return "";
            }
            if (!_splatPictures.TryGetValue(picture, out var p)) return $"there is no splat picture {picture}";
            if (p.weights == null) return "this splat picture has no weights yet";
            var channels = new[] { channel0, channel1, channel2, channel3 };
            var asked = Vector4.one * -1;
            bool any = false;
            for (int i = 0; i < SplatLayers; i++) {
                int c = channels[i];
                if (c < -1 || c > 3) return $"layer {i}'s channel is {c}: 0 to 3, or -1 for none";
                if (c >= 0 && i >= b.layerCount) return $"layer {i} has a channel, and this splat has {b.layerCount} layers";
                asked[i] = c;
                any |= c >= 0;
            }
            if (!any) return "the picture paints none of this splat's layers: give one a channel";
            if (!(fadeFrom >= 0 && fadeTo >= fadeFrom) || float.IsInfinity(fadeTo)) return $"the picture's fade is {fadeFrom} to {fadeTo}: metres from the camera, the nearer first, or 0 and 0 for none";
            if (fadeTo > 0 && fadeTo == fadeFrom) return $"the picture fades from {fadeFrom} to {fadeTo} metres, which is no distance to fade over";
            if (!(seconds >= 0) || float.IsInfinity(seconds)) return $"the picture fades in over {seconds} seconds, and takes 0 or more";

            bool first = b.splatPicture == 0;
            b.splatPicture = picture;
            b.splatChannels = asked;
            b.splatPictureFade = fadeTo > 0 ? new Vector2(1 / (fadeTo - fadeFrom), fadeTo / (fadeTo - fadeFrom)) : new Vector2(0, 1);
            if (first) {
                b.splatPictureShown = seconds > 0 ? 0 : 1;
                b.splatPictureRate = seconds > 0 ? 1 / seconds : 0;
                if (seconds > 0) Arrive(b);
            }
            ShowSplatPicture(b);
            return "";
        }

        static string Dots(string name, TypedArrayView given, int size) =>
            given == null ? null
            : given.ElementType != typeof(byte) ? $"{name} are a {given.ElementType.Name}[]; give a Uint8Array"
            : given.Length != size * size * 4 ? $"{name} has {given.Length} bytes, and a picture {size} by {size} takes 4 a dot: {size * size * 4}" : null;

        // Kept readable, so a dot changed later is written over in place and a lost graphics device
        // gets it back. No mips: they would blend dots across a chunk's edge that its neighbour does not
        // have, and draw the seam. The picture's fade is what keeps it from shimmering far off.
        static void Upload(ref Texture2D texture, TypedArrayView given, int size, bool linear) {
            if (given == null) return;
            if (texture == null) {
                texture = new Texture2D(size, size, TextureFormat.RGBA32, false, linear) {
                    name = linear ? "splat weights" : "splat colors",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                if (!Playing) texture.hideFlags = HideFlags.DontSave;
            }
            given.As<byte>().CopyTo(texture.GetRawTextureData<byte>().AsSpan());
            texture.Apply(false, false);
        }

        // A mesh's picture onto its material, as GroundLit reads it: how much of it shows, whether it has
        // colours, and what puts the uvs, which reach the shader tiled, on its outer dots' middles.
        static void ShowSplatPicture(BuiltMesh b) {
            var material = b.material;
            if (material == null || !material.HasVector(SplatPictureId)) return;
            if (b.splatPicture == 0 || !_splatPictures.TryGetValue(b.splatPicture, out var p)) {
                material.SetVector(SplatPictureId, Vector4.zero);
                material.SetTexture(SplatWeightsId, null);
                material.SetTexture(SplatColorsId, null);
                return;
            }
            material.SetTexture(SplatWeightsId, p.weights);
            material.SetTexture(SplatColorsId, p.colors);
            material.SetVector(SplatChannelsId, b.splatChannels);
            var tiling = material.GetTextureScale(BaseMapId);
            float span = (p.size - 1f) / p.size;
            material.SetVector(SplatPictureFadeId, new Vector4(b.splatPictureFade.x, b.splatPictureFade.y, span / tiling.x, span / tiling.y));
            material.SetVector(SplatPictureId, new Vector4(b.splatPictureShown, p.colors != null ? 1 : 0, 0.5f / p.size, 0));
        }

        static void TakeOffSplatPicture(BuiltMesh b) {
            if (b.splatPicture == 0) return;
            b.splatPicture = 0;
            b.splatPictureShown = 0;
            Arrived(b);
            ShowSplatPicture(b);
        }

        static void Arrive(BuiltMesh b) {
            if (_arriving.Contains(b)) return;
            if (_arriving.Count == 0) {
                RenderPipelineManager.beginContextRendering += ArriveFor;
                Camera.onPreCull += ArriveFor;
            }
            _arriving.Add(b);
        }

        static void Arrived(BuiltMesh b) {
            if (_arriving.Remove(b) && _arriving.Count == 0) StopArriving();
        }

        static void StopArriving() {
            _arriving.Clear();
            RenderPipelineManager.beginContextRendering -= ArriveFor;
            Camera.onPreCull -= ArriveFor;
        }

        static void ArriveFor(ScriptableRenderContext context, List<Camera> cameras) => ArriveOncePerFrame();

        static void ArriveFor(Camera camera) => ArriveOncePerFrame();

        static void ArriveOncePerFrame() {
            if (_arrivedOn == Time.frameCount) return;
            _arrivedOn = Time.frameCount;
            ArriveSplatPictures(Time.deltaTime);
        }

        /// <summary>Every picture that is fading in, `dt` seconds further.</summary>
        internal static void ArriveSplatPictures(float dt) {
            for (int i = _arriving.Count - 1; i >= 0; i--) {
                var b = _arriving[i];
                b.splatPictureShown = Mathf.Min(1, b.splatPictureShown + dt * b.splatPictureRate);
                ShowSplatPicture(b);
                if (b.splatPictureShown >= 1) _arriving.RemoveAt(i);
            }
            if (_arriving.Count == 0) StopArriving();
        }

        static void Free(SplatPicture p) {
            if (p.weights != null) Kill(p.weights);
            if (p.colors != null) Kill(p.colors);
        }

        /// <summary>Every picture gone: the scene's teardown, after its models.</summary>
        static void StopSplatPictures() {
            StopArriving();
            foreach (var p in _splatPictures.Values) Free(p);
            _splatPictures.Clear();
        }

        /// <summary>How many splat pictures the bridge holds, and how many are fading in: for its tests.</summary>
        internal static int SplatPictureCount => _splatPictures.Count;
        internal static int ArrivingCount => _arriving.Count;
    }
}
