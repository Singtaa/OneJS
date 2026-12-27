using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace OneJS.Models {
    // Skinning on the graphics card.
    //
    // A SkinnedMeshRenderer on the web player is skinned on the CPU, one thread of wasm, and
    // every seen vertex's position and normal is written to the graphics card each frame, whether
    // the pose moved or not: 13 to 16 us a seen 1,600 triangle person on an M4 Pro, the same
    // standing, held or walking (PrimoEden's crowd finding, 16 Nov 2026). So an actor's skinned
    // renderers are made MeshRenderers over the same mesh at spawn, and ModelLit's _OJ_SKIN
    // variant skins each vertex from a palette: one texture of every such actor's joints, three
    // texels a joint (its 3x4 matrix, from the renderer's space to the renderer's space posed).
    //
    // An actor takes one range of the palette, laid out once a model (SkinLayout). A model of many
    // parts on one skeleton, as a character dressed in separate meshes is, lists each joint of each
    // part, and a joint two parts both list with the same bind pose, their renderers in the same
    // place, is the same matrix: it is written once and both read it. A part that lists its joints
    // in another order than the range has them draws from a copy of its mesh whose vertices name
    // the range's joints, one copy a model. So such a model costs its skeleton once an actor, not
    // once a part.
    // The palette is a texture rather than a storage buffer so the same variant runs on WebGL 2,
    // which has no storage buffers, and on a WebGPU device that allows none in the vertex stage.
    //
    // A joint's matrix is written only when the actor's pose moved: a clip's time or weight
    // changed while it is seen. Moving, turning or scaling the actor moves its renderer and its
    // joints alike, so it leaves the palette as it was. A still actor then costs what a rigid one
    // does. Its joints stay Transforms, played by its Animation as before, so attachTo, the clips'
    // culling and everything that reads a joint are unchanged.
    //
    // Where a skin cannot be drawn this way it stays a SkinnedMeshRenderer: blend shapes, more
    // than four joints a vertex, a material that is not ModelLit, the built-in pipeline, edit mode,
    // and a palette that is full.
    public static partial class ModelBridge {
        // Texels a row of the palette. ModelSkin.hlsl has the same number.
        internal const int PaletteWide = 1024;
        // Where a renderer's first joint sits in the palette rides in its user value above the
        // shadow bit and the colour row (13 bits for MostColorRows). An instanced draw carries
        // the user value as a float's bits, so the base stays under where those bits would read
        // as a NaN, which a graphics card may rewrite: 130,000 joints, 3,900 people of 33.
        internal const int SkinBaseShift = 14;
        internal const int MostPaletteJoints = 130000;
        // Joint 0 of the palette is never given out, so a renderer's base is never 0.
        const int FirstPaletteJoint = 1;
        const string SkinKeyword = "_OJ_SKIN";
        static readonly int SkinPaletteId = Shader.PropertyToID("_OjSkinPalette");

        /// <summary>
        /// Whether actors spawned from now skin on the graphics card where they can. Off by default:
        /// every skin stays a SkinnedMeshRenderer, as before, until a caller that has measured its
        /// platform turns this on. Actors already spawned keep the way they were made with.
        /// </summary>
        public static bool GpuSkinning { get; set; }

        // Null outside tests, which have no device without float textures to run on.
        internal static bool? FloatTexturesForTests;

        // The joint palette and a scatter's copy texture are both RGBAFloat.
        static bool FloatTextures => FloatTexturesForTests ?? SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat);

        /// <summary>How many actors' renderers are skinned on the graphics card now.</summary>
        public static int GpuSkinCount => _gpuSkinned.Count;

        // How many times an actor's pose has been written to the palette, for the tests.
        internal static int PosesWritten { get; private set; }
        // How many joints those poses wrote, for the tests.
        internal static int JointsWritten { get; private set; }

        /// <summary>
        /// One renderer of an actor skinned on the graphics card, its joints, and where its vertices'
        /// joint 0 is in the actor's range of the palette.
        /// </summary>
        internal sealed class GpuSkin {
            public MeshRenderer renderer;
            public Transform[] bones;
            public int offset;
            public int run;
        }

        /// <summary>
        /// Joints of an actor written to its range of the palette, in the space of the renderers that
        /// read them, from `offset` on.
        /// </summary>
        internal sealed class GpuJoints {
            public Transform space;
            public Transform[] bones;
            public List<Matrix4x4> bindposes;
            public int offset;
            public bool wanted;
        }

        /// <summary>
        /// How each actor of a model lays out its range of the palette (see the top of this file):
        /// its length, each skin's offset in it and the mesh it draws (null for its own), and the
        /// runs of joints written, each in one skin's space.
        /// </summary>
        internal sealed class SkinLayout {
            public int joints;
            public int[] offsets;
            public int[] runOf;
            public Mesh[] meshes;
            public JointRun[] runs;
        }

        /// <summary>
        /// A run of a layout: the skin whose renderer's space it is in, where it starts, and for each
        /// joint the skin and the place in that skin's bones it is found at, and its bind pose.
        /// </summary>
        internal sealed class JointRun {
            public int space;
            public int offset;
            public List<int> skins = new();
            public List<int> joints = new();
            public List<Matrix4x4> bindposes = new();
            // The entries listing each joint, to find one again.
            public Dictionary<Transform, List<int>> byJoint = new();
        }

        /// <summary>A model's material as its skins on the graphics card draw it: a copy with _OJ_SKIN on.</summary>
        internal sealed class SkinMaterial {
            public Material copy;
            public int crc;
        }

        static readonly HashSet<Actor> _gpuSkinned = new();
        static Vector4[] _palette = new Vector4[0];
        static Texture2D _paletteTexture;
        static int _paletteJoints = FirstPaletteJoint;
        // Freed ranges, by their length in joints.
        static readonly Dictionary<int, Stack<int>> _freePalette = new();
        static bool _paletteChanged;
        static int _posedFrame = -1;

        // Whether this model's skins can all be drawn by ModelLit's skin variant. Asked once.
        static bool GpuSkinnable(Model m) {
            if (m.gpuSkinned is bool known) return known;
            bool can = m.built == null && m.template != null && m.skinSpaces != null && ModelMaterialGenerator.ModelShader != null;
            if (can) {
                var skins = m.template.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                can = skins.Length == m.skinSpaces.Length;
                foreach (var skin in skins) {
                    if (!can) break;
                    can = SkinnableOnGpu(skin);
                }
            }
            m.gpuSkinned = can;
            if (can) m.skinLayout = LayOutSkins(m.template.transform, m.template.GetComponentsInChildren<SkinnedMeshRenderer>(true));
            return can;
        }

        // A model's layout (SkinLayout). The skins listing the most joints go first, so a part that
        // lists the whole skeleton keeps its own numbering and draws its own mesh.
        static SkinLayout LayOutSkins(Transform root, SkinnedMeshRenderer[] skins) {
            int n = skins.Length;
            var bones = new Transform[n][];
            var bindposes = new Matrix4x4[n][];
            var places = new Matrix4x4[n];
            var order = new int[n];
            var lengths = new int[n];
            for (int i = 0; i < n; i++) {
                bones[i] = skins[i].bones;
                bindposes[i] = skins[i].sharedMesh.bindposes;
                places[i] = root.worldToLocalMatrix * skins[i].transform.localToWorldMatrix;
                order[i] = i;
                lengths[i] = -bones[i].Length * n + i;
            }
            System.Array.Sort(lengths, order);

            var runs = new List<JointRun>();
            var runOf = new JointRun[n];
            var maps = new int[n][];
            foreach (int i in order) {
                // A mesh that cannot be read cannot be renumbered, so it keeps a run of its own.
                bool shares = skins[i].sharedMesh.isReadable;
                JointRun run = null;
                if (shares) {
                    foreach (var r in runs) {
                        var at = skins[r.space].transform;
                        if (at.parent == skins[i].transform.parent && places[r.space] == places[i] && skins[r.space].sharedMesh.isReadable) { run = r; break; }
                    }
                }
                if (run == null) runs.Add(run = new JointRun { space = i });
                runOf[i] = run;
                var map = maps[i] = new int[bones[i].Length];
                for (int j = 0; j < map.Length; j++) {
                    var joint = bones[i][j];
                    int found = -1;
                    if (shares && joint != null && run.byJoint.TryGetValue(joint, out var listed)) {
                        foreach (int e in listed) if (run.bindposes[e] == bindposes[i][j]) { found = e; break; }
                    }
                    if (found < 0) {
                        found = run.joints.Count;
                        run.skins.Add(i);
                        run.joints.Add(j);
                        run.bindposes.Add(bindposes[i][j]);
                        if (joint != null) {
                            if (!run.byJoint.TryGetValue(joint, out listed)) run.byJoint[joint] = listed = new List<int>();
                            listed.Add(found);
                        }
                    }
                    map[j] = found;
                }
            }

            var layout = new SkinLayout { offsets = new int[n], runOf = new int[n], meshes = new Mesh[n], runs = runs.ToArray() };
            foreach (var run in runs) {
                run.offset = layout.joints;
                run.byJoint = null;
                layout.joints += run.joints.Count;
            }
            for (int i = 0; i < n; i++) {
                var map = maps[i];
                layout.runOf[i] = runs.IndexOf(runOf[i]);
                bool inOrder = true;
                for (int j = 1; j < map.Length && inOrder; j++) inOrder = map[j] == map[0] + j;
                if (inOrder) {
                    layout.offsets[i] = runOf[i].offset + map[0];
                } else {
                    layout.offsets[i] = runOf[i].offset;
                    layout.meshes[i] = Renumbered(skins[i].sharedMesh, map);
                }
            }
            return layout;
        }

        // A copy of a skinned mesh whose vertices name joints by `map`.
        static Mesh Renumbered(Mesh mesh, int[] map) {
            var copy = Object.Instantiate(mesh);
            copy.name = mesh.name + " (joints renumbered)";
            var perVertex = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            var renumbered = new NativeArray<BoneWeight1>(weights.Length, Allocator.Temp);
            for (int k = 0; k < weights.Length; k++) {
                var w = weights[k];
                w.boneIndex = map[w.boneIndex];
                renumbered[k] = w;
            }
            copy.SetBoneWeights(perVertex, renumbered);
            renumbered.Dispose();
            return copy;
        }

        static bool SkinnableOnGpu(SkinnedMeshRenderer skin) {
            var mesh = skin.sharedMesh;
            var bones = skin.bones;
            if (mesh == null || bones == null || bones.Length == 0 || mesh.blendShapeCount > 0) return false;
            if (mesh.bindposeCount < bones.Length) return false;
            if (!mesh.HasVertexAttribute(VertexAttribute.BlendIndices) || !mesh.HasVertexAttribute(VertexAttribute.BlendWeight)) return false;
            if (mesh.GetVertexAttributeDimension(VertexAttribute.BlendIndices) > 4) return false;
            foreach (var material in skin.sharedMaterials) {
                if (material == null || material.shader != ModelMaterialGenerator.ModelShader) return false;
            }
            return true;
        }

        static bool GpuSkinsHere =>
            GpuSkinning && Playing && !BuiltInPipeline && FloatTextures;

        /// <summary>
        /// Makes a new actor's skinned renderers MeshRenderers that ModelLit skins, before it is
        /// active, with the joints it writes and the length of its range. No skins where it keeps
        /// them (see the top of this file).
        /// </summary>
        static (GpuSkin[] skins, GpuJoints[] written, int joints) SkinOnGpu(GameObject go, Model m) {
            if (!GpuSkinsHere || !GpuSkinnable(m)) return default;
            var layout = m.skinLayout;
            if (_paletteJoints + layout.joints > MostPaletteJoints && !(_freePalette.TryGetValue(layout.joints, out var free) && free.Count > 0)) return default;
            var skins = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var bonesOf = new Transform[skins.Length][];
            for (int i = 0; i < skins.Length; i++) bonesOf[i] = skins[i].bones;
            var written = new GpuJoints[layout.runs.Length];
            for (int k = 0; k < written.Length; k++) {
                var run = layout.runs[k];
                var bones = new Transform[run.joints.Count];
                for (int e = 0; e < bones.Length; e++) bones[e] = bonesOf[run.skins[e]][run.joints[e]];
                written[k] = new GpuJoints { space = skins[run.space].transform, bones = bones, bindposes = run.bindposes, offset = run.offset };
            }
            var made = new GpuSkin[skins.Length];
            for (int i = 0; i < skins.Length; i++) {
                var skin = skins[i];
                var host = skin.gameObject;
                var mesh = layout.meshes[i] != null ? layout.meshes[i] : skin.sharedMesh;
                var materials = SkinMaterials(m, skin.sharedMaterials);
                var cast = skin.shadowCastingMode;
                bool receive = skin.receiveShadows, enabled = skin.enabled;
                var probes = skin.lightProbeUsage;
                var reflections = skin.reflectionProbeUsage;
                uint layers = skin.renderingLayerMask;
                Object.DestroyImmediate(skin);
                host.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = host.AddComponent<MeshRenderer>();
                r.sharedMaterials = materials;
                r.shadowCastingMode = cast;
                r.receiveShadows = receive;
                r.lightProbeUsage = probes;
                r.reflectionProbeUsage = reflections;
                r.renderingLayerMask = layers;
                r.enabled = enabled;
                r.localBounds = m.skinSpaces[i];
                made[i] = new GpuSkin { renderer = r, bones = bonesOf[i], offset = layout.offsets[i], run = layout.runOf[i] };
            }
            return (made, written, layout.joints);
        }

        // The copies of a skin's materials with the skin variant on, one a material a model.
        static Material[] SkinMaterials(Model m, Material[] sources) {
            m.skinMaterials ??= new Dictionary<Material, SkinMaterial>();
            var copies = new Material[sources.Length];
            for (int i = 0; i < sources.Length; i++) {
                var source = sources[i];
                if (!m.skinMaterials.TryGetValue(source, out var held)) {
                    var copy = new Material(source) { name = source.name };
                    copy.EnableKeyword(SkinKeyword);
                    held = new SkinMaterial { copy = copy, crc = source.ComputeCRC() };
                    m.skinMaterials[source] = held;
                }
                copies[i] = held.copy;
            }
            return copies;
        }

        // A model's copies for its skins on the graphics card: its materials and renumbered meshes.
        static void FreeSkinMaterials(Model m) {
            if (m.skinLayout != null) foreach (var mesh in m.skinLayout.meshes) if (mesh != null) Kill(mesh);
            m.skinLayout = null;
            if (m.skinMaterials == null) return;
            foreach (var held in m.skinMaterials.Values) Kill(held.copy);
            m.skinMaterials = null;
        }

        // A model's material changed after its skins were copied: the copy takes it again.
        static void FollowSkinMaterials() {
            foreach (var m in _models.Values) {
                if (m.skinMaterials == null) continue;
                foreach (var pair in m.skinMaterials) {
                    if (pair.Key == null) continue;
                    int crc = pair.Key.ComputeCRC();
                    if (crc == pair.Value.crc) continue;
                    pair.Value.crc = crc;
                    var copy = pair.Value.copy;
                    if (copy.shader != pair.Key.shader) copy.shader = pair.Key.shader;
                    copy.CopyMatchingPropertiesFromMaterial(pair.Key);
                    copy.renderQueue = pair.Key.renderQueue;
                    copy.EnableKeyword(SkinKeyword);
                }
            }
        }

        /// <summary>Gives a new actor its range of the palette and writes its pose there.</summary>
        static void StartGpuSkins(Actor a) {
            if (a.gpuSkins == null) return;
            a.gpuBase = TakePalette(a.gpuJoints);
            if (a.anim != null) {
                var states = new List<AnimationState>();
                foreach (AnimationState state in a.anim) states.Add(state);
                a.states = states.ToArray();
                a.pose = new float[a.states.Length * 3];
            }
            WritePose(a);
            if (_gpuSkinned.Add(a) && _gpuSkinned.Count == 1) {
                _posedFrame = -1;
                RenderPipelineManager.beginContextRendering += PosesFor;
            }
        }

        static void FreeGpuSkins(Actor a) {
            if (a.gpuSkins == null) return;
            GivePalette(a.gpuBase, a.gpuJoints);
            a.gpuSkins = null;
            a.gpuWritten = null;
            if (_gpuSkinned.Remove(a) && _gpuSkinned.Count == 0) RenderPipelineManager.beginContextRendering -= PosesFor;
        }

        static void StopGpuSkins() {
            if (_gpuSkinned.Count > 0) RenderPipelineManager.beginContextRendering -= PosesFor;
            _gpuSkinned.Clear();
            _freePalette.Clear();
            _paletteJoints = FirstPaletteJoint;
            _palette = new Vector4[0];
            _paletteChanged = false;
            if (_paletteTexture != null) Kill(_paletteTexture);
            _paletteTexture = null;
            Shader.SetGlobalTexture(SkinPaletteId, null);
        }

        static int TakePalette(int joints) {
            if (_freePalette.TryGetValue(joints, out var free) && free.Count > 0) return free.Pop();
            int at = _paletteJoints;
            _paletteJoints += joints;
            int texels = _paletteJoints * 3;
            if (_palette.Length < texels) {
                int rows = Mathf.NextPowerOfTwo((texels + PaletteWide - 1) / PaletteWide);
                System.Array.Resize(ref _palette, rows * PaletteWide);
            }
            return at;
        }

        static void GivePalette(int at, int joints) {
            if (!_freePalette.TryGetValue(joints, out var free)) _freePalette[joints] = free = new Stack<int>();
            free.Push(at);
        }

        // The bits of a renderer's user value that say where its palette starts, 0 for a renderer
        // that is not skinned on the graphics card.
        static uint SkinBaseBits(Actor a, Renderer r) {
            if (a.gpuSkins == null) return 0;
            foreach (var s in a.gpuSkins) if (s.renderer == r) return (uint)(a.gpuBase + s.offset) << SkinBaseShift;
            return 0;
        }

        static void PosesFor(ScriptableRenderContext _, List<Camera> __) => PoseGpuSkins();

        /// <summary>
        /// Once a frame, before anything draws: writes the joints of every actor whose pose moved,
        /// then sends the palette when any did.
        /// </summary>
        internal static void PoseGpuSkins() {
            if (Time.frameCount == _posedFrame) return;
            _posedFrame = Time.frameCount;
            FollowSkinMaterials();
            foreach (var a in _gpuSkinned) {
                if (a.go == null) continue;
                if (a.attached != null) CullByWhatItCarries(a);
                // Both are asked: each forgets what it answers.
                if (Moved(a) | TurnsChanged(a)) WritePose(a);
            }
            if (!_paletteChanged) return;
            _paletteChanged = false;
            int rows = _palette.Length / PaletteWide;
            if (_paletteTexture == null || _paletteTexture.height != rows) {
                if (_paletteTexture != null) Kill(_paletteTexture);
                _paletteTexture = new Texture2D(PaletteWide, rows, TextureFormat.RGBAFloat, false, true) {
                    name = "joint palette", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
                };
                Shader.SetGlobalTexture(SkinPaletteId, _paletteTexture);
            }
            _paletteTexture.SetPixelData(_palette, 0);
            _paletteTexture.Apply(false);
        }

        // Unity culls an actor's clips by its renderers (BasedOnRenderers). With SkinnedMeshRenderers
        // a hat seen on the arm of a body that is not keeps the body's clip sampled; with the
        // MeshRenderers here it does not, and the hat hangs on a joint left still (measured by
        // AttachedActorPlayModeTests). So while only what it carries is seen, its clips always play.
        static void CullByWhatItCarries(Actor a) {
            if (a.anim == null) return;
            bool own = false;
            foreach (var r in a.renderers) if (r != null && r.isVisible) { own = true; break; }
            var culling = !own && Seen(a) ? AnimationCullingType.AlwaysAnimate : AnimationCullingType.BasedOnRenderers;
            if (a.anim.cullingType != culling) a.anim.cullingType = culling;
        }

        // Whether a seen actor's clips are somewhere else than when its palette was written: an
        // unseen one is not sampled (BasedOnRenderers), so its joints have not moved.
        static bool Moved(Actor a) {
            if (a.states == null || !Seen(a)) return false;
            bool moved = false;
            var pose = a.pose;
            for (int i = 0, k = 0; i < a.states.Length; i++, k += 3) {
                var state = a.states[i];
                float on = state.enabled ? 1 : 0;
                float time = on > 0 ? state.time : 0;
                float weight = on > 0 ? state.weight : 0;
                if (pose[k] != on || pose[k + 1] != time || pose[k + 2] != weight) {
                    pose[k] = on;
                    pose[k + 1] = time;
                    pose[k + 2] = weight;
                    moved = true;
                }
            }
            return moved;
        }

        // A newly shown part needs the current pose even if the clip is paused: the joints it reads.
        static void RefreshGpuSkin(Actor a, Renderer renderer) {
            foreach (var skin in a.gpuSkins) {
                if (skin.renderer != renderer) continue;
                WriteJoints(a, a.gpuWritten[skin.run]);
                // Written before this frame's turns: again once they are made.
                if (a.turns != null) a.turns.changed = true;
                return;
            }
        }

        // The joints a shown part reads. A run only hidden parts read is left until one is shown
        // (RefreshGpuSkin).
        static void WritePose(Actor a) {
            bool wrote = false;
            foreach (var run in a.gpuWritten) run.wanted = false;
            foreach (var s in a.gpuSkins) {
                if (s.renderer != null && s.renderer.enabled) a.gpuWritten[s.run].wanted = true;
            }
            foreach (var run in a.gpuWritten) {
                if (!run.wanted) continue;
                WriteJoints(a, run);
                wrote = true;
            }
            if (wrote) PosesWritten++;
        }

        // Each joint of a run as a 3x4 matrix from its renderers' space to the same space posed:
        // the renderer's inverse, the joint, and the joint's bind pose.
        static void WriteJoints(Actor a, GpuJoints run) {
            if (run.space == null) return;
            var toSpace = run.space.worldToLocalMatrix;
            int t = (a.gpuBase + run.offset) * 3;
            for (int j = 0; j < run.bones.Length; j++, t += 3) {
                var bone = run.bones[j];
                var m = bone != null ? toSpace * bone.localToWorldMatrix * run.bindposes[j] : Matrix4x4.identity;
                _palette[t] = new Vector4(m.m00, m.m01, m.m02, m.m03);
                _palette[t + 1] = new Vector4(m.m10, m.m11, m.m12, m.m13);
                _palette[t + 2] = new Vector4(m.m20, m.m21, m.m22, m.m23);
            }
            JointsWritten += run.bones.Length;
            _paletteChanged = true;
        }
    }
}
