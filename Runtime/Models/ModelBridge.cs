using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using GLTFast;
using OneJS.Utils;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

[assembly: InternalsVisibleTo("OneJS.Tests.Models")]
[assembly: InternalsVisibleTo("OneJS.Tests.Models.Editor")]
[assembly: InternalsVisibleTo("OneJS.Runtime.Models.URP")]
[assembly: InternalsVisibleTo("OneJS.Tests.Models.URP")]

namespace OneJS.Models {
    /// <summary>
    /// A 3D scene for JS: load a .glb once, spawn it many times, move, animate, pick and dissolve
    /// the copies, under a sun, ambient light, fog and point lights. Everything is addressed by an
    /// integer handle, so JS never holds a GameObject and a game never names C#: oj's models module
    /// is the only caller.
    ///
    /// The bridge always draws through a camera of its own, placed above every other. What else it
    /// does depends on the mode:
    ///
    /// - In play mode and in a player the cart's scene is the scene. The bridge switches off the
    ///   cameras drawing to the screen and the suns already there, so nothing draws or lights
    ///   twice, sets the ambient light and fog the cart asked for, and gives all of it back when
    ///   the scene is disposed.
    /// - In the edit-mode preview a cart runs inside somebody's open scene, which a save would
    ///   keep. There the bridge only adds objects of its own, marked not to save, and changes
    ///   nothing that was already there: the scene's own sun and ambient light the models.
    ///
    /// Compiled only when com.unity.cloud.gltfast is installed (see the asmdef). JS looks the type
    /// up by name and says what to install when it is absent.
    /// </summary>
    public static partial class ModelBridge {
        const string RootName = "OneJS Models";
        // ModelLit's per-actor values, apart from the material's own _Dissolve and _ReceiveShadows.
        static readonly int ActorDissolveId = Shader.PropertyToID("_ActorDissolve");
        // Bit 0 of a renderer's user value (Renderer.SetShaderUserValue): it keeps no shadow on itself.
        const uint ShadowlessBit = 1u;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int MetallicId = Shader.PropertyToID("_Metallic");
        static readonly int ColorMaskId = Shader.PropertyToID("_ColorMask");

        class Model {
            public GltfImport import;
            // Packed templates share the bundle that owns their assets.
            public Action releasePack;
            public GameObject template;
            public Bounds bounds;
            public string[] clips;
            public BuiltMesh built;
            // The template's meshes, part by part, as loaded, and the same rebuilt with the light's
            // uv in TEXCOORD1 once an unwrap has been given (ModelBridge.Light.cs). Null until then.
            public Mesh[] unlit, lit;
            // The model whose clips it plays (ModelBridge.TakeClips), 0 for its own.
            public int clipsFrom;
            // Copies of its materials that read vertex colours, for the parts whose meshes have them
            // (VertexColored). Its own to free: glTFast's import frees only the materials it made.
            public List<Material> colored;
            // A linear copy of its colour mask (ModelBridge.Colors.cs), null without one.
            public RenderTexture paintMask;
            public bool hasColorMask;
            // Each skinned renderer's reach in its own space (PrepareSkins), and whether its actors
            // skin on the graphics card, asked at its first spawn, with the copies of its materials
            // that do, and how its actors lay out their range of the palette (ModelBridge.GpuSkin.cs).
            public Bounds[] skinSpaces;
            public bool? gpuSkinned;
            public SkinLayout skinLayout;
            // Its joints as Joints lists them (ModelBridge.JointTurns.cs), read when first asked for.
            public JointList jointList;
            public Dictionary<Material, SkinMaterial> skinMaterials;
        }

        /// <summary>
        /// A model made from arrays (CreateMesh): the mesh and material it owns, which vertex
        /// streams it has, and the buffers SetMesh writes into. The buffers hold a capacity, so a
        /// mesh redrawn every frame at varying sizes allocates a handful of times and then never.
        /// </summary>
        sealed class BuiltMesh {
            public Mesh mesh;
            public Material material;
            public bool givesNormals, givesColors, givesUvs;
            public int colorStream = -1, uvStream = -1;
            public VertexAttributeDescriptor[] layout;
            public int vertexCount, indexCount, vertexCapacity, indexCapacity;
            public IndexFormat format = IndexFormat.UInt16;
            // What a later set may leave out, kept for it: the indices as given, and the streams two
            // of its arrays share (positionSway and colorWeights below). Empty for a mesh written by
            // SetMeshOnce, whose next set brings everything.
            public uint[] indices = Array.Empty<uint>();
            public Color baseColor;
            public bool seeThrough, written, dynamic, depthOnly;
            // Written by SetMeshOnce: the Mesh is on the GPU alone, and nothing here or in it can be read.
            public bool once;
            // Whether any vertex colour it was last given has an alpha below 1.
            public bool clearVertices;
            // Its look (ModelBridge.Look.cs): the alpha it cuts below (-1 for none), both sides, and a sway a vertex.
            public float cutout = -1;
            public bool twoSided, sways;
            // Drawn in its own colours with no light on it, and how it meets what is behind it (ModelBridge.Look.cs).
            public bool unlit;
            public MeshBlend blend;
            // Added or premultiplied: drawn after the opaques with no depth and no shadow, whatever its alpha.
            public bool Blended => blend != MeshBlend.Alpha;
            // Drawn before every other see-through thing while it is see-through itself (ModelBridge.Look.cs).
            public bool under;
            // Its surface (ModelBridge.Material.cs): a rough non-metal unless given one.
            public float roughness = 1, metallic;
            // Its leaf light (ModelBridge.Material.cs): how far the sun wraps round it (x), how much
            // shows through it from behind (y), each 0 for none, and the power that light gathers by
            // (z); the light through's tint in sRGB; and the fade where its faces turn edge on, where
            // it starts and ends, 0 and 0 for none.
            public Vector3 leafLight = new(0, 0, 4);
            public Color leafTint = Color.white;
            public Vector2 edgeFade;
            // Its shine (ModelBridge.Shine.cs): add's strength in x, multiply's in y, 0 and 0 for none.
            public Vector4 shine;
            // Its fade by the depth behind it (ModelBridge.Material.cs): 1 over soften's metres and 3
            // over the deep colour's, each 0 for none, and the deep colour in sRGB.
            public Vector4 depthFade;
            public Color deepColor;
            // Its normal map (ModelBridge.Material.cs): the picture's linear copy, shared as ground
            // copies are, its repeats a uv, how far it bends, and its flow in uvs a second.
            public RenderTexture normalMap;
            public Vector2 normalTiling = Vector2.one, normalFlow;
            public float normalScale = 1;
            // Its flipbook (ModelBridge.Flipbook.cs): each frame's ground copy, null until given, and
            // the seconds the loop takes; null and 0 for none.
            public RenderTexture[] frames;
            public float frameSeconds;
            public PositionSway[] positionSway = Array.Empty<PositionSway>();
            // A layered sway (SetMeshSwayLayers): four numbers a vertex, trunk, limb, leaf and phase,
            // and its first stream of position and all four.
            public bool swayLayers;
            public PositionSwayLayers[] positionSwayLayers = Array.Empty<PositionSwayLayers>();
            // The ground copy its base map draws (ModelBridge.Ground.cs), shared with every model given the same picture.
            public RenderTexture texture;
            // A splat's layers' copies, and its colour stream: each vertex's colour, then its weights,
            // layerCount of them padded to four. They share one because a mesh has four streams, and
            // a splat with uvs and colours would need a fifth.
            public bool splat;
            public int layerCount;
            public RenderTexture[] layers;
            // The picture its paint is read from (ModelBridge.SplatPicture.cs), 0 for none: each layer's
            // channel in it, how it fades with distance, and how much of it shows while it fades in.
            public int splatPicture;
            public Vector4 splatChannels;
            public Vector2 splatPictureFade;
            public float splatPictureShown, splatPictureRate;
            public ColorWeights[] colorWeights = Array.Empty<ColorWeights>();
        }

        /// <summary>A splat's colour stream: its colour, then its weights in TEXCOORD2.</summary>
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct ColorWeights {
            public Color color;
            public Vector4 weights;
        }

        class Actor {
            public int model;
            public GameObject go;
            public Animation anim;
            // The clip it was last told to play, whose time ModelBridge.Skin.cs runs while it is unseen.
            public AnimationState clip;
            public Renderer[] renderers;
            // Made the first time this actor needs one (see Apply).
            public MaterialPropertyBlock block;
            public float dissolve;
            public bool receive = true;
            // The actor whose joint it is attached to (ModelBridge.Attach.cs), 0 for none, and the actors attached to it.
            public int attachedTo;
            public List<int> attached;
            // Its colours (ModelBridge.Colors.cs): the row of the colours texture it reads, 0 for none.
            public int colorRow;
            public Color tint = Color.white;
            public Color[] colors;
            // Added after its light, black for none: a body flashing bright when struck.
            public Color flash = Color.black;
            // Source materials and per-slot overrides, made the first time it wears a picture.
            public TextureSlot[][] textureSlots;
            // Applied to every clip, including one played after it was set.
            public float speed = 1;
            // Its renderers skinned on the graphics card, null for none, the joints it writes to its
            // range of the palette and that range, its clips' states, and the pose its palette was
            // last written in (ModelBridge.GpuSkin.cs).
            public GpuSkin[] gpuSkins;
            public GpuJoints[] gpuWritten;
            public int gpuBase, gpuJoints;
            public AnimationState[] states;
            public float[] pose;
            // Its joints turned on top of its clips (ModelBridge.JointTurns.cs), null until one is asked for.
            public JointTurns turns;
            // Its rectangle of the baked light's atlas, as a uv scale and offset; zero when it has none.
            public Vector4 atlas;
            // The light at its middle from the probe grid, and where its middle was when it was taken.
            public SphericalHarmonicsL2 probe;
            public bool probed;
            public Vector3 probedAt;
            // Its own light (ModelBridge.ActorLight.cs), in place of the ambient, the probes and the
            // baked light, while `lit`.
            public SphericalHarmonicsL2 light;
            public bool lit;
        }

        /// <summary>The lighting a play-mode scene changed, to put back.</summary>
        struct Lighting {
            public AmbientMode mode;
            public SphericalHarmonicsL2 probe;
            public Color ambient, sky, equator, ground;
            public bool fog;
            public FogMode fogMode;
            public Color fogColor;
            public float fogStart, fogEnd, fogDensity, fogHeightBase, fogThickness;
            public Light sun;

            public static Lighting Capture() => new Lighting {
                mode = RenderSettings.ambientMode, probe = RenderSettings.ambientProbe,
                ambient = RenderSettings.ambientLight, sky = RenderSettings.ambientSkyColor,
                equator = RenderSettings.ambientEquatorColor, ground = RenderSettings.ambientGroundColor,
                fog = RenderSettings.fog, fogMode = RenderSettings.fogMode, fogColor = RenderSettings.fogColor,
                fogStart = RenderSettings.fogStartDistance, fogEnd = RenderSettings.fogEndDistance,
                fogDensity = RenderSettings.fogDensity, fogHeightBase = ModelFog.HeightBase, fogThickness = ModelFog.HeightThickness,
                sun = RenderSettings.sun,
            };

            public void Restore() {
                RenderSettings.ambientMode = mode;
                RenderSettings.ambientLight = ambient;
                RenderSettings.ambientSkyColor = sky;
                RenderSettings.ambientEquatorColor = equator;
                RenderSettings.ambientGroundColor = ground;
                RenderSettings.ambientProbe = probe;
                RenderSettings.fog = fog;
                RenderSettings.fogMode = fogMode;
                RenderSettings.fogColor = fogColor;
                RenderSettings.fogStartDistance = fogStart;
                RenderSettings.fogEndDistance = fogEnd;
                RenderSettings.fogDensity = fogDensity;
                ModelFog.HeightBase = fogHeightBase;
                ModelFog.HeightThickness = fogThickness;
                RenderSettings.sun = sun;
            }
        }

        static readonly Dictionary<int, Model> _models = new();
        static readonly Dictionary<int, Actor> _actors = new();
        static readonly Dictionary<int, Light> _lights = new();
        static readonly List<Behaviour> _switchedOff = new();
        static Lighting? _saved;
        static int _next;
        // Bumped by DisposeAll, so a load that outlives its scene knows to throw its work away.
        static int _generation;
        static Transform _root;
        // The context that made the root: the scene is one per player, and goes with it.
        static int _sceneOwner;
        static Camera _camera;
        static Light _sun;

        static bool Playing => Application.isPlaying;

        static Transform Root {
            get {
                if (_root == null) {
                    // A domain reload forgets the root but not the objects, which are marked not to
                    // save in edit mode and so outlive it; a second camera would draw over this one.
                    foreach (var stale in Resources.FindObjectsOfTypeAll<Transform>()) {
                        if (stale.parent == null && stale.name == RootName && stale.gameObject.scene.IsValid()) Kill(stale.gameObject);
                    }
                    var go = new GameObject(RootName);
                    Mark(go);
                    _root = go.transform;
                    _sceneOwner = QuickJSNative.CurrentContextId;
                }
                return _root;
            }
        }

        /// <summary>The camera the scene draws through. Null before BeginScene.</summary>
        public static Camera SceneCamera => _camera;

        // Models

        /// <summary>
        /// Loads a .glb or .gltf from a URL or a file path and keeps it as an inactive template.
        /// Resolves to the model's handle, and rejects with glTFast's reason when it fails.
        /// </summary>
        public static async Task<int> Load(string url) {
            // glTFast's default agent spreads work over frames from a DontDestroyOnLoad object,
            // which edit mode refuses; the edit-mode preview loads in one go instead. Under a
            // LoadBudget, the budget's agent (ModelBridge.LoadBudget.cs).
            var defer = LoadAgent();
            var import = new ModelImport(defer, new ModelMaterialGenerator());
            // Mipmaps, which glTFast leaves off: without them a picture shimmers on anything far
            // enough for a texel to be smaller than a pixel. A third more memory a picture.
            var settings = new ImportSettings { AnimationMethod = AnimationMethod.Legacy, GenerateMipMaps = true };
            var generation = _generation;
            GameObject template = null;
            try {
                if (!await import.Load(url, settings)) throw new Exception($"could not load the model at {url}");
                CheckModelGeneration(generation);
                template = NewModelTemplate();
                if (!await import.InstantiateMainSceneAsync(template.transform)) {
                    throw new Exception($"could not instantiate the model at {url}");
                }
                var model = await PrepareModel(template, defer, generation);
                model.import = import;
                var id = ++_next;
                _models.Add(id, model);
                return id;
            } catch {
                if (template != null) Kill(template);
                import.Dispose();
                throw;
            }
        }

        static GameObject NewModelTemplate() {
            var template = new GameObject("model");
            template.SetActive(false);
            template.transform.SetParent(Root, false);
            return template;
        }

        static async Task<Model> PrepareModel(GameObject template, IDeferAgent defer, int generation) {
            CheckModelGeneration(generation);
            Mark(template);
            var clips = new List<string>();
            var anim = template.GetComponentInChildren<Animation>(true);
            if (anim != null) {
                foreach (AnimationState state in anim) clips.Add(state.name);
                anim.playAutomatically = false;
            }
            SkinPrep prep;
            if (defer is LoadBudgetAgent budgeted) {
                prep = new SkinPrep();
                foreach (var _ in SkinSteps(template, anim, prep)) {
                    await budgeted.BreakPoint();
                    CheckModelGeneration(generation);
                }
            } else {
                prep = PrepareSkins(template, anim);
            }

            return new Model {
                template = template, bounds = MeasureBounds(template, prep.drawn), clips = clips.ToArray(),
                colored = VertexColored(template), skinSpaces = prep.spaces,
            };
        }

        /// <summary>
        /// Gives each part whose mesh carries vertex colours (a glTF COLOR_0, which ModelImport keeps
        /// on every mesh but a skinned one) a copy of its ModelLit materials with _VERTEX_COLOR on, so
        /// the colours multiply its base colour as glTF means them, and a bake reads them into the
        /// surface's colour (BakeSceneBuilder). One copy a material, shared by every part that has
        /// colours; a part without them keeps the material as it was, which reads no COLOR. Null for
        /// a model with none.
        /// </summary>
        static List<Material> VertexColored(GameObject template) {
            if (ModelMaterialGenerator.ModelShader == null) return null;
            Dictionary<Material, Material> copies = null;
            foreach (var r in template.GetComponentsInChildren<MeshRenderer>(true)) {
                var mesh = r.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null || !mesh.HasVertexAttribute(VertexAttribute.Color)) continue;
                var materials = r.sharedMaterials;
                for (int i = 0; i < materials.Length; i++) {
                    var source = materials[i];
                    if (source == null || source.shader != ModelMaterialGenerator.ModelShader) continue;
                    copies ??= new Dictionary<Material, Material>();
                    if (!copies.TryGetValue(source, out var copy)) {
                        copy = new Material(source) { name = source.name };
                        copy.EnableKeyword("_VERTEX_COLOR");
                        copies[source] = copy;
                    }
                    materials[i] = copy;
                }
                r.sharedMaterials = materials;
            }
            return copies == null ? null : new List<Material>(copies.Values);
        }

        // A load can resume after the scene it started in was disposed.
        static void CheckModelGeneration(int generation) {
            if (generation != _generation) throw new OperationCanceledException("the scene was disposed while the model loaded");
        }

        /// <summary>
        /// Frees a loaded model: its template and everything glTFast made for it (meshes,
        /// materials, textures). False, and nothing freed, while an actor or a scatter of it is
        /// still in the world, since those share the model's meshes and materials; true when it was freed or
        /// was never there. onejs-play's unload calls it.
        /// </summary>
        public static bool Unload(int model) {
            if (!_models.TryGetValue(model, out var m)) return true;
            foreach (var a in _actors.Values) if (a.model == model) return false;
            if (Scatters(model)) return false;
            // Its clips are still another model's to play.
            foreach (var other in _models.Values) if (other.clipsFrom == model) return false;
            _models.Remove(model);
            Free(m);
            return true;
        }

        static void Free(Model m) {
            FreeLit(m);
            FreeColorMask(m);
            if (m.template != null) Kill(m.template);
            m.import?.Dispose();
            if (m.colored != null) foreach (var copy in m.colored) Kill(copy);
            m.colored = null;
            FreeSkinMaterials(m);
            m.releasePack?.Invoke();
            if (m.built != null) {
                WantDepth(m.built, false);
                StopFlipbook(m.built);
                ReleaseNormalCopy(m.built.normalMap);
                m.built.normalMap = null;
                ReleaseGroundCopy(m.built.texture);
                m.built.texture = null;
                if (m.built.layers != null) foreach (var layer in m.built.layers) ReleaseGroundCopy(layer);
                m.built.layers = null;
                Arrived(m.built);
                if (m.built.mesh != null) Kill(m.built.mesh);
                if (m.built.material != null) Kill(m.built.material);
            }
        }

        // Models made from arrays

        /// <summary>
        /// A model made from arrays rather than a file, spawned like a loaded one. It holds no
        /// vertices until <see cref="SetMesh"/> gives them, and keeps the vertex streams it is made
        /// with: positions always, normals (computed from the triangles unless `normals` says they
        /// are given), per-vertex colours and UVs. `r, g, b, a` is its colour in sRGB, multiplied by
        /// the vertex colours; an alpha below 1 draws it see-through. Returns the model's handle.
        /// </summary>
        public static int CreateMesh(bool normals, bool colors, bool uvs, float r, float g, float b, float a) {
            var built = new BuiltMesh { givesNormals = normals, givesColors = colors, givesUvs = uvs, baseColor = new Color(r, g, b, a) };
            var layout = new List<VertexAttributeDescriptor> {
                new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 1),
            };
            if (colors) {
                built.colorStream = layout.Count;
                layout.Add(new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4, built.colorStream));
            }
            if (uvs) {
                built.uvStream = layout.Count;
                layout.Add(new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, built.uvStream));
            }
            built.layout = layout.ToArray();
            built.mesh = EmptyMesh();

            if (ModelMaterialGenerator.ModelShader != null) {
                built.material = new Material(ModelMaterialGenerator.ModelShader) { name = "mesh", enableInstancing = true };
                // SetColor takes the sRGB value and keeps it linear in a linear project.
                built.material.SetColor(BaseColorId, built.baseColor);
                // ModelLit's default is glTF's metallic factor of 1, which a glTF material sets for
                // itself; a mesh from arrays is a rough non-metal, so it takes diffuse light.
                built.material.SetFloat(MetallicId, 0);
                if (colors) built.material.EnableKeyword("_VERTEX_COLOR");
            } else {
                // HDRP, where ModelLit has no SubShader: glTFast's default material, without vertex colours.
                built.material = new Material(new ModelMaterialGenerator().GetDefaultMaterial()) { name = "mesh" };
                built.material.color = built.baseColor;
            }
            if (!Playing) built.material.hideFlags = HideFlags.DontSave;

            var template = new GameObject("mesh");
            template.SetActive(false);
            template.transform.SetParent(Root, false);
            template.AddComponent<MeshFilter>().sharedMesh = built.mesh;
            template.AddComponent<MeshRenderer>().sharedMaterial = built.material;
            Mark(template);

            var id = ++_next;
            _models[id] = new Model { template = template, bounds = new Bounds(), clips = Array.Empty<string>(), built = built };
            return id;
        }

        /// <summary>
        /// Makes a mesh model write depth and no colour (onejs-play's `scene.mesh(data, { depthOnly:
        /// true })`): Gunyard's shadow fan, which hides what is behind it without being seen. Its
        /// material draws with `_ColorMask` 0 just before the opaque queue, so its depth is down
        /// before anything it hides, and it casts no shadow, for its actors now and later and for
        /// its scatters. An alpha below 1 no longer draws it see-through. False for a model not
        /// made from arrays, or where ModelLit has no SubShader (HDRP), which cannot mask colour.
        /// </summary>
        public static bool SetDepthOnly(int model) {
            if (!_models.TryGetValue(model, out var m) || m.built == null || ModelMaterialGenerator.ModelShader == null) return false;
            var b = m.built;
            if (b.depthOnly) return true;
            b.depthOnly = true;
            if (b.seeThrough) {
                ModelMaterialGenerator.SetSeeThrough(b.material, false);
                b.seeThrough = false;
            }
            b.material.SetFloat(ColorMaskId, 0);
            b.material.renderQueue = (int)RenderQueue.Geometry - 1;
            foreach (var r in m.template.GetComponentsInChildren<Renderer>(true)) r.shadowCastingMode = ShadowCastingMode.Off;
            foreach (var a in _actors.Values) if (a.model == model) Shadows(a, false, a.receive);
            return true;
        }

        /// <summary>
        /// Gives a mesh model its vertices and triangles, or new ones. Positions are three floats a
        /// vertex; indices three a triangle, a Uint32Array or a Uint16Array, and left out they stay
        /// what they were. Normals (three floats), colours (sRGB, three or four floats) and UVs (two)
        /// come with every set that changes the number of vertices, if the model was made with them;
        /// otherwise they may be left out and stay. Every actor of the model changes with it.
        ///
        /// Returns "" when it took them, and otherwise what was wrong, with nothing changed: the
        /// arrays come from a cart, and the reason is worth more to it than an exception's text.
        /// </summary>
        public static string SetMesh(int model, Vector3[] positions, object indices, Vector3[] normals, float[] colors, Vector2[] uvs) =>
            SetMesh(model, positions, indices, normals, colors, uvs, null);

        /// <summary>
        /// SetMesh for a model painted by a splat (SetMeshSplat): `weights` are one a layer a vertex,
        /// which come with every set that changes the number of vertices, and otherwise may be left
        /// out and stay. A model without a splat takes none.
        /// </summary>
        public static string SetMesh(int model, Vector3[] positions, object indices, Vector3[] normals, float[] colors, Vector2[] uvs, float[] weights) =>
            SetMesh(model, positions, indices, normals, colors, uvs, weights, null);

        /// <summary>
        /// SetMesh for a model that sways (SetMeshSway): `sway` is one a vertex (four, trunk, limb,
        /// leaf and phase, for a layered sway, SetMeshSwayLayers), and comes with every
        /// set that changes the number of vertices, and otherwise may be left out and stay. `weights`
        /// is null for a model without a splat. A model that does not sway takes none.
        /// </summary>
        public static string SetMesh(int model, Vector3[] positions, object indices, Vector3[] normals, float[] colors, Vector2[] uvs, float[] weights, float[] sway) =>
            WriteMesh(model, new MeshStreams {
                positions = positions, normals = normals, uvs = uvs,
                hasPositions = positions != null, hasNormals = normals != null, hasUvs = uvs != null,
                hasColors = colors != null, hasWeights = weights != null, hasSway = sway != null,
                indices = Indices.Of(indices), colors = colors, weights = weights, sway = sway,
            }, false);

        /// <summary>
        /// A mesh model's first vertices, keeping no copy of them: for one that may never be given
        /// others, which is most. SetMesh keeps what a later set may leave out, and leaves the Mesh
        /// readable, which is a second and a third copy in memory (in a browser, in the 2 GB the
        /// whole game has). This one uploads the Mesh and lets both go.
        ///
        /// It takes the streams SetMesh does, all as flat numbers read where JavaScript has them
        /// (TypedArrayView), so a level's meshes made in one frame leave no garbage. A SetMesh after it works, and has to bring every stream the model was made with,
        /// and its indices, even when the number of vertices stays: it says which one is missing.
        /// From then on the model keeps what SetMesh keeps. A bake reads the triangles back
        /// (LightMesh), so a model baked into is given them again with SetMesh first; onejs-play
        /// does both from the arrays it holds. "" when it took them, or what was wrong.
        /// </summary>
        public static string SetMeshOnce(int model, TypedArrayView positions, TypedArrayView indices, TypedArrayView normals, TypedArrayView colors, TypedArrayView uvs, TypedArrayView weights, TypedArrayView sway) {
            if (_models.TryGetValue(model, out var m) && m.built != null && m.built.written) return "SetMeshOnce gives a mesh its first vertices, and this one has some: give it others with SetMesh";
            string problem = Numbers("positions", positions, 3) ?? Numbers("normals", normals, 3) ?? Numbers("uvs", uvs, 2)
                ?? Numbers("colors", colors, 1) ?? Numbers("weights", weights, 1) ?? Numbers("sway", sway, 1);
            if (problem != null) return problem;
            return WriteMesh(model, new MeshStreams {
                positions = Read<Vector3>(positions), normals = Read<Vector3>(normals), uvs = Read<Vector2>(uvs),
                hasPositions = positions != null, hasNormals = normals != null, hasUvs = uvs != null,
                hasColors = colors != null, hasWeights = weights != null, hasSway = sway != null,
                indices = Indices.Of(indices), colors = Read<float>(colors), weights = Read<float>(weights), sway = Read<float>(sway),
            }, true);

            static ReadOnlySpan<T> Read<T>(TypedArrayView given) where T : unmanaged => given == null ? default : given.As<T>();
        }

        static string Numbers(string name, TypedArrayView given, int width) =>
            given == null ? null
            : given.ElementType != typeof(float) ? $"{name} are a {given.ElementType.Name}[]; give a Float32Array"
            : given.Length % width != 0 ? $"{name} has {given.Length} numbers, which is not {width} a vertex" : null;

        /// <summary>One set's arrays. A span cannot be null, so each has a bool for whether it was given.</summary>
        ref struct MeshStreams {
            public ReadOnlySpan<Vector3> positions, normals;
            public ReadOnlySpan<Vector2> uvs;
            public ReadOnlySpan<float> colors, weights, sway;
            public bool hasPositions, hasNormals, hasUvs, hasColors, hasWeights, hasSway;
            public Indices indices;
        }

        /// <summary>A set's indices, 16 bits each in `shorts` or 32 in `longs`.</summary>
        ref struct Indices {
            public bool given, narrow, signed;
            public ReadOnlySpan<ushort> shorts;
            public ReadOnlySpan<uint> longs;
            /// <summary>What they were, when that is no indices.</summary>
            public string wrong;
            public int Length => narrow ? shorts.Length : longs.Length;

            // By the exact type: the CLR lets an int[] pass `is uint[]` (and a uint[] `is int[]`),
            // which would read a negative index as four billion.
            public static Indices Of(object indices) {
                if (indices == null) return default;
                var type = indices.GetType();
                if (type == typeof(uint[])) return Of((TypedArrayView)(uint[])indices);
                if (type == typeof(int[])) return Of((TypedArrayView)(int[])indices);
                if (type == typeof(ushort[])) return Of((TypedArrayView)(ushort[])indices);
                return new Indices { given = true, wrong = type.Name };
            }

            public static Indices Of(TypedArrayView indices) {
                if (indices == null) return default;
                var type = indices.ElementType;
                if (type == typeof(ushort)) return new Indices { given = true, narrow = true, shorts = indices.As<ushort>() };
                if (type == typeof(uint) || type == typeof(int)) return new Indices { given = true, signed = type == typeof(int), longs = indices.As<uint>() };
                return new Indices { given = true, wrong = type.Name + "[]" };
            }

            /// <summary>The first that is no vertex of `count`, or null.</summary>
            public string Check(int count) {
                for (int i = 0; i < shorts.Length; i++) if (shorts[i] >= count) return Past(i, shorts[i], count);
                // A negative one reads as past two billion.
                for (int i = 0; i < longs.Length; i++) if (longs[i] >= count) return Past(i, signed ? (int)longs[i] : longs[i], count);
                return null;
            }
        }

        const MeshUpdateFlags Quiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;

        // SetMesh and SetMeshOnce: `once` is a first write that keeps nothing.
        static string WriteMesh(int model, MeshStreams given, bool once) {
            if (!_models.TryGetValue(model, out var m) || m.built == null) return $"there is no mesh model {model}";
            var b = m.built;
            if (!given.hasPositions) return "positions are required";
            var positions = given.positions;
            var indices = given.indices;
            ReadOnlySpan<float> colors = given.colors, weights = given.weights, sway = given.sway;
            bool hasColors = given.hasColors, hasWeights = given.hasWeights, hasSway = given.hasSway;
            int count = positions.Length;
            // Whether the last set's buffers and kept arrays are there to write into and fall back on.
            bool kept = b.written && !b.once;
            bool whole = !kept || count != b.vertexCount;
            string when = b.once && count == b.vertexCount
                ? "again, since this mesh kept no copy of its first vertices (SetMeshOnce)"
                : "whenever the number of vertices changes";

            string problem = Stream("normals", given.hasNormals ? given.normals.Length : null, b.givesNormals, count, whole, when)
                ?? Stream("uvs", given.hasUvs ? given.uvs.Length : null, b.givesUvs, count, whole, when);
            if (problem != null) return problem;
            if (hasColors && !b.givesColors) return "this model was made without colors, so it takes none";
            if (!hasColors && b.givesColors && whole) return $"colors are required {when}";
            int colorWidth = !hasColors ? 0 : colors.Length == count * 4 ? 4 : colors.Length == count * 3 ? 3 : -1;
            if (colorWidth < 0) return $"colors has {colors.Length} numbers, which is neither 3 nor 4 a vertex for {count} vertices";
            if (hasWeights && !b.splat) return "this model has no splat, so it takes no weights";
            if (!hasWeights && b.splat && whole) return $"weights are required {when}";
            if (hasWeights && weights.Length != count * b.layerCount) {
                return $"weights has {weights.Length} numbers, and a splat of {b.layerCount} layers takes {b.layerCount} a vertex: {count * b.layerCount} for {count} vertices";
            }
            if (hasSway && !b.sways) return "this model was made without sway, so it takes none";
            if (!hasSway && b.sways && whole) return $"sway is required {when}";
            int swayWidth = b.swayLayers ? 4 : 1;
            if (hasSway && sway.Length != count * swayWidth) {
                return b.swayLayers
                    ? $"sway has {sway.Length} numbers, and a layered sway takes 4 a vertex (trunk, limb, leaf, phase): {count * 4} for {count} positions"
                    : $"there are {sway.Length} sways for {count} positions";
            }

            int indexCount;
            if (!indices.given) {
                if (!kept) return b.once ? "indices are required again, since this mesh kept no copy of its first (SetMeshOnce)" : "indices are required";
                indexCount = b.indexCount;
            } else if (indices.wrong != null) {
                return $"indices are a {indices.wrong}; give a Uint32Array or a Uint16Array";
            } else {
                indexCount = indices.Length;
            }
            if (indexCount % 3 != 0) return $"there are {indexCount} indices, which is not three a triangle";
            problem = indices.given ? indices.Check(count) : Reach(b.indices, b.indexCount, count);
            if (problem != null) return problem;

            // Everything is valid: from here nothing returns early.
            // The unwrap was made from the old triangles, so its actors draw unbaked until the next bake.
            DropUnwrap(model, m);
            if (b.once) Renew(model, m);
            if (b.written && !b.dynamic) {
                b.mesh.MarkDynamic();
                b.dynamic = true;
            }
            if (count > b.vertexCapacity) {
                // A mesh set once is exactly its size; one that grows again doubles.
                b.vertexCapacity = b.written ? Math.Max(count, b.vertexCapacity * 2) : count;
                b.mesh.SetVertexBufferParams(b.vertexCapacity, b.layout);
            }
            var format = b.vertexCapacity > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            bool rewrite = indices.given;
            if (indexCount > b.indexCapacity || format != b.format) {
                b.indexCapacity = b.written ? Math.Max(indexCount, b.indexCapacity * 2) : indexCount;
                b.format = format;
                b.mesh.SetIndexBufferParams(b.indexCapacity, format);
                rewrite = true;
            }
            if (!once && indices.given) CopyIndices(b, indices);
            if (rewrite) UploadIndices(b.mesh, once ? indices : new Indices { longs = b.indices.AsSpan(0, indexCount) }, format);

            if (!b.sways) Upload(b.mesh, positions, 0);
            else if (b.swayLayers) {
                using var scratch = Scratch<PositionSwayLayers>(once ? count : 0);
                var into = once ? scratch.AsSpan() : Room(ref b.positionSwayLayers, b.vertexCapacity);
                for (int v = 0; v < count; v++) {
                    into[v].position = positions[v];
                    if (hasSway) into[v].sway = new Vector4(sway[v * 4], sway[v * 4 + 1], sway[v * 4 + 2], sway[v * 4 + 3]);
                }
                Upload<PositionSwayLayers>(b.mesh, into.Slice(0, count), 0);
            } else {
                using var scratch = Scratch<PositionSway>(once ? count : 0);
                var into = once ? scratch.AsSpan() : Room(ref b.positionSway, b.vertexCapacity);
                for (int v = 0; v < count; v++) {
                    into[v].position = positions[v];
                    if (hasSway) into[v].sway = sway[v];
                }
                Upload<PositionSway>(b.mesh, into.Slice(0, count), 0);
            }
            if (given.hasNormals) Upload(b.mesh, given.normals, 1);
            if (given.hasUvs) Upload(b.mesh, given.uvs, b.uvStream);

            if (hasColors) {
                b.clearVertices = false;
                for (int v = 3; colorWidth == 4 && v < colors.Length && !b.clearVertices; v += 4) b.clearVertices = colors[v] < 1;
            }
            // sRGB as everywhere in oj; the shader reads vertex colours as they are, so a linear
            // project needs them linear or they come out washed out.
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (b.splat) {
                if (hasColors || hasWeights || whole) {
                    using var scratch = Scratch<ColorWeights>(once ? count : 0);
                    var into = once ? scratch.AsSpan() : Room(ref b.colorWeights, b.vertexCapacity);
                    for (int v = 0; v < count; v++) {
                        if (hasColors) into[v].color = VertexColor(colors, v * colorWidth, colorWidth, linear);
                        // A splat made without colours draws them white, since GroundLit always reads them.
                        else if (!b.givesColors) into[v].color = Color.white;
                        if (!hasWeights) continue;
                        var w = Vector4.zero;
                        for (int k = 0; k < b.layerCount; k++) w[k] = weights[v * b.layerCount + k];
                        into[v].weights = w;
                    }
                    Upload<ColorWeights>(b.mesh, into.Slice(0, count), b.colorStream);
                }
            } else if (hasColors) {
                using var scratch = Scratch<Color>(count);
                var into = scratch.AsSpan();
                for (int v = 0; v < count; v++) into[v] = VertexColor(colors, v * colorWidth, colorWidth, linear);
                Upload<Color>(b.mesh, into, b.colorStream);
            }

            var bounds = Measure(positions);
            b.mesh.SetSubMesh(0, new SubMeshDescriptor(0, indexCount) { bounds = bounds, firstVertex = 0, vertexCount = count }, Quiet);
            b.mesh.bounds = bounds;
            if (!b.givesNormals) b.mesh.RecalculateNormals(Quiet);
            if (once) b.mesh.UploadMeshData(true);
            b.vertexCount = count;
            b.indexCount = indexCount;
            b.written = true;
            b.once = once;
            bool seeThrough = b.baseColor.a < 1 || b.clearVertices;
            if (seeThrough != b.seeThrough && !b.depthOnly && b.cutout < 0 && !b.Blended && ModelMaterialGenerator.ModelShader != null) {
                ModelMaterialGenerator.SetSeeThrough(b.material, seeThrough, b.under);
                b.seeThrough = seeThrough;
            }

            // A click on an actor hits a box the size of its model.
            m.bounds = bounds;
            foreach (var a in _actors.Values) {
                if (a.model != model || !a.go.TryGetComponent<BoxCollider>(out var box)) continue;
                box.center = bounds.center;
                box.size = bounds.size;
            }
            return "";
        }

        /// <summary>
        /// A mesh SetMeshOnce wrote, about to be given others: its Mesh cannot be written again, so
        /// the template and every actor draw a new one, empty until WriteMesh fills it. A scatter
        /// draws the template's.
        /// </summary>
        static void Renew(int model, Model m) {
            var b = m.built;
            var old = b.mesh;
            b.mesh = EmptyMesh();
            b.vertexCapacity = b.indexCapacity = 0;
            b.once = b.dynamic = false;
            Redraw(m.template);
            foreach (var a in _actors.Values) if (a.model == model) Redraw(a.go);
            Kill(old);

            void Redraw(GameObject root) {
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true)) if (filter.sharedMesh == old) filter.sharedMesh = b.mesh;
            }
        }

        static Mesh EmptyMesh() {
            var mesh = new Mesh { name = "mesh", subMeshCount = 1 };
            if (!Playing) mesh.hideFlags = HideFlags.DontSave;
            return mesh;
        }

        static Color VertexColor(ReadOnlySpan<float> colors, int at, int width, bool linear) {
            var c = new Color(colors[at], colors[at + 1], colors[at + 2], width == 4 ? colors[at + 3] : 1);
            return linear ? c.linear : c;
        }

        // Room for one write, given back as it ends rather than at the next collection, which in a
        // browser waits for the frame to end: a level's meshes made in one frame would all still be held.
        static NativeArray<T> Scratch<T>(int count) where T : unmanaged => new(count, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);

        static Span<T> Room<T>(ref T[] kept, int capacity) {
            if (kept.Length < capacity) Array.Resize(ref kept, capacity);
            return kept;
        }

        static unsafe void Upload<T>(Mesh mesh, ReadOnlySpan<T> data, int stream) where T : unmanaged {
            if (data.Length == 0) return;
            fixed (T* at = data) mesh.SetVertexBufferData(View(at, data.Length), 0, 0, data.Length, stream, Quiet);
        }

        static unsafe void UploadIndices<T>(Mesh mesh, ReadOnlySpan<T> data) where T : unmanaged {
            if (data.Length == 0) return;
            fixed (T* at = data) mesh.SetIndexBufferData(View(at, data.Length), 0, 0, data.Length, Quiet);
        }

        // Memory that is pinned while it is read, as the NativeArray the mesh calls take.
        static unsafe NativeArray<T> View<T>(T* at, int length) where T : unmanaged {
            var view = NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<T>(at, length, Allocator.None);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            NativeArrayUnsafeUtility.SetAtomicSafetyHandle(ref view, AtomicSafetyHandle.GetTempUnsafePtrSliceHandle());
#endif
            return view;
        }

        // Indices, as they are where the mesh takes their width and at its width where it does not.
        static void UploadIndices(Mesh mesh, Indices indices, IndexFormat format) {
            if (format == IndexFormat.UInt16) {
                if (indices.narrow) { UploadIndices(mesh, indices.shorts); return; }
                using var scratch = Scratch<ushort>(indices.Length);
                var into = scratch.AsSpan();
                for (int i = 0; i < into.Length; i++) into[i] = (ushort)indices.longs[i];
                UploadIndices<ushort>(mesh, into);
            } else {
                if (!indices.narrow) { UploadIndices(mesh, indices.longs); return; }
                using var scratch = Scratch<uint>(indices.Length);
                var into = scratch.AsSpan();
                for (int i = 0; i < into.Length; i++) into[i] = indices.shorts[i];
                UploadIndices<uint>(mesh, into);
            }
        }

        /// <summary>Whether an optional stream came as the model takes it, or why not.</summary>
        static string Stream(string name, int? length, bool takes, int count, bool whole, string when) {
            if (length != null && !takes) return $"this model was made without {name}, so it takes none";
            if (length == null && takes && whole) return $"{name} are required {when}";
            if (length != null && length != count) return $"there are {length} {name} for {count} positions";
            return null;
        }

        // Indices kept from the last set, against a new number of vertices.
        static string Reach(uint[] kept, int n, int count) {
            for (int i = 0; i < n; i++) if (kept[i] >= count) return $"the indices kept from the last set reach vertex {kept[i]}, and there are {count} vertices now: give indices with them";
            return null;
        }

        static string Past(int at, long value, int count) =>
            $"index {at} is {value}, and there are {count} vertices (0 to {count - 1})";

        static void CopyIndices(BuiltMesh b, Indices indices) {
            if (b.indices.Length < b.indexCapacity) b.indices = new uint[b.indexCapacity];
            if (!indices.narrow) indices.longs.CopyTo(b.indices);
            else for (int i = 0; i < indices.shorts.Length; i++) b.indices[i] = indices.shorts[i];
        }

        static Bounds Measure(ReadOnlySpan<Vector3> positions) {
            if (positions.Length == 0) return new Bounds();
            Vector3 min = positions[0], max = positions[0];
            for (int i = 1; i < positions.Length; i++) {
                min = Vector3.Min(min, positions[i]);
                max = Vector3.Max(max, positions[i]);
            }
            var bounds = new Bounds();
            bounds.SetMinMax(min, max);
            return bounds;
        }

        /// <summary>How many vertices and indices a mesh model's buffers hold room for: what SetMesh writes into.</summary>
        internal static Vector2Int MeshCapacity(int model) =>
            _models.TryGetValue(model, out var m) && m.built != null ? new Vector2Int(m.built.vertexCapacity, m.built.indexCapacity) : default;

        /// <summary>The bytes a mesh model's arrays keep for a later set to leave out.</summary>
        internal static long KeptBytes(int model) {
            if (!_models.TryGetValue(model, out var m) || m.built == null) return 0;
            var b = m.built;
            return (long)b.indices.Length * sizeof(uint) + (long)b.positionSway.Length * Marshal.SizeOf<PositionSway>()
                + (long)b.positionSwayLayers.Length * Marshal.SizeOf<PositionSwayLayers>() + (long)b.colorWeights.Length * Marshal.SizeOf<ColorWeights>();
        }

        internal static Mesh MeshOf(int model) => _models.TryGetValue(model, out var m) ? m.built?.mesh : null;

        internal static Material MaterialOf(int model) => _models.TryGetValue(model, out var m) ? m.built?.material : null;

        public static int ModelCount => _models.Count;

        /// <summary>The model's animation clip names, one per line.</summary>
        public static string Clips(int model) =>
            _models.TryGetValue(model, out var m) ? string.Join("\n", m.clips) : "";

        /// <summary>The model's height in its own units, for placing a label above it.</summary>
        public static float Height(int model) => _models.TryGetValue(model, out var m) ? m.bounds.size.y : 0;

        // Actors

        /// <summary>A copy of a model in the world. Returns the actor's handle.</summary>
        public static int Spawn(int model, float x, float y, float z, float yaw, float scale, bool castShadows, bool receiveShadows) {
            if (!_models.TryGetValue(model, out var m)) throw new ArgumentException($"no model {model}");
            var go = Object.Instantiate(m.template, Root);
            go.name = m.template.name;
            go.transform.SetPositionAndRotation(new Vector3(x, y, z), Quaternion.Euler(0, yaw, 0));
            go.transform.localScale = Vector3.one * scale;

            // One box from the template's bounds is what a click needs: a skinned mesh has no
            // collider of its own, and a mesh collider per copy costs far more than it buys.
            var box = go.AddComponent<BoxCollider>();
            box.center = m.bounds.center;
            box.size = m.bounds.size;
            Mark(go);
            // While it is inactive, so its Animation is enabled with the renderers it will have.
            var (gpuSkins, gpuWritten, gpuJoints) = SkinOnGpu(go, m);
            go.SetActive(true);

            var id = ++_next;
            var actor = new Actor {
                model = model,
                go = go,
                anim = go.GetComponentInChildren<Animation>(true),
                renderers = go.GetComponentsInChildren<Renderer>(true),
                gpuSkins = gpuSkins,
                gpuWritten = gpuWritten,
                gpuJoints = gpuJoints,
            };
            StartGpuSkins(actor);
            _actors[id] = actor;
            Shadows(actor, castShadows, receiveShadows);
            return id;
        }

        /// <summary>Moves an actor and turns it about the up axis. Moving with Move keeps a pitch and a roll.</summary>
        public static void Place(int actor, float x, float y, float z, float yaw) {
            if (!_actors.TryGetValue(actor, out var a)) return;
            a.go.transform.SetLocalPositionAndRotation(new Vector3(x, y, z), Quaternion.Euler(0, yaw, 0));
        }

        /// <summary>
        /// Moves and turns many actors in one call, which is how a physics world puts every
        /// body's actor where its body is each frame without a crossing per actor. Eight floats
        /// an actor: its id, its position, then its rotation as a quaternion (x, y, z, w).
        /// An id that names no actor is skipped.
        /// </summary>
        public static void PlaceMany(float[] data) {
            if (data == null) return;
            for (int i = 0; i + 7 < data.Length; i += 8) {
                if (!_actors.TryGetValue((int)data[i], out var a)) continue;
                // From its parent: the scene's root, which never moves, or the joint it is attached to.
                a.go.transform.SetLocalPositionAndRotation(
                    new Vector3(data[i + 1], data[i + 2], data[i + 3]),
                    new Quaternion(data[i + 4], data[i + 5], data[i + 6], data[i + 7]));
            }
        }

        /// <summary>
        /// Scales many actors in one call: two floats an actor, its id and its even scale.
        /// An id that is not an actor is skipped.
        /// </summary>
        public static void ScaleMany(float[] data) {
            if (data == null) return;
            for (int i = 0; i + 1 < data.Length; i += 2) {
                if (_actors.TryGetValue((int)data[i], out var a)) a.go.transform.localScale = Vector3.one * data[i + 1];
            }
        }

        /// <summary>Moves an actor without turning it.</summary>
        public static void Move(int actor, float x, float y, float z) {
            if (_actors.TryGetValue(actor, out var a)) a.go.transform.localPosition = new Vector3(x, y, z);
        }

        /// <summary>Turns an actor, in degrees: yaw about the up axis, pitch about its right, roll about its forward.</summary>
        public static void SetRotation(int actor, float yaw, float pitch, float roll) {
            if (_actors.TryGetValue(actor, out var a)) a.go.transform.localRotation = Quaternion.Euler(pitch, yaw, roll);
        }

        /// <summary>Scales an actor evenly; 1 is the model's own size.</summary>
        public static void SetScale(int actor, float scale) {
            if (_actors.TryGetValue(actor, out var a)) a.go.transform.localScale = Vector3.one * scale;
        }

        /// <summary>How fast an actor's clips play: 1 as authored, 0 held where they are.</summary>
        public static void SetSpeed(int actor, float speed) {
            if (!_actors.TryGetValue(actor, out var a)) return;
            a.speed = speed;
            if (a.anim == null) return;
            foreach (AnimationState state in a.anim) state.speed = speed;
        }

        /// <summary>Whether an actor casts shadows and has shadows cast on it.</summary>
        public static void SetShadows(int actor, bool castShadows, bool receiveShadows) {
            if (_actors.TryGetValue(actor, out var a)) Shadows(a, castShadows, receiveShadows);
        }

        /// <summary>Plays a clip, crossfading from whatever was playing. Returns false for an unknown name.</summary>
        public static bool Play(int actor, string clip, bool loop, float fade) {
            if (!_actors.TryGetValue(actor, out var a) || a.anim == null) return false;
            var state = a.anim[clip];
            if (state == null) return false;
            state.wrapMode = loop ? WrapMode.Loop : WrapMode.ClampForever;
            state.speed = a.speed;
            // A crossfade only progresses in Animation's own update, which edit mode never runs.
            // An actor's first clip is sampled here: its clips are not sampled while it is unseen
            // (ModelBridge.Skin.cs), and one spawned this frame has not been seen yet, so it would
            // be drawn once as its model stands before it took the clip's pose.
            bool first = Playing && !a.anim.isPlaying;
            if (fade > 0 && Playing && !first) a.anim.CrossFade(clip, fade);
            else a.anim.Play(clip);
            if (first) {
                a.anim.Sample();
                // And a skin on the graphics card takes that pose now, since its palette is only
                // written for an actor already seen (ModelBridge.GpuSkin.cs).
                if (a.gpuSkins != null) WritePose(a);
                if (a.turns != null) a.turns.changed = true;
            }
            Clock(a, state);
            return true;
        }

        /// <summary>0 is whole, 1 is gone. Drawn by ModelLit's noise threshold.</summary>
        public static void SetDissolve(int actor, float amount) {
            if (!_actors.TryGetValue(actor, out var a)) return;
            a.dissolve = amount;
            Apply(a);
        }

        public static void Destroy(int actor) {
            if (!_actors.TryGetValue(actor, out var a)) return;
            // What is attached to it goes with it, and it leaves what it was attached to.
            if (a.attached != null) foreach (var child in a.attached.ToArray()) Destroy(child);
            Unhang(actor, a);
            _actors.Remove(actor);
            Unclock(a);
            FreeGpuSkins(a);
            FreeColorRow(a);
            TakeOffTexture(a);
            if (a.go != null) Kill(a.go);
        }

        /// <summary>
        /// Advances every actor's clip by `dt` seconds. Edit mode only, where Animation does not
        /// update itself: the models module calls it each frame of the edit-mode preview.
        /// </summary>
        public static void Step(float dt) {
            if (Playing) return;
            foreach (var a in _actors.Values) {
                if (a.anim == null) continue;
                foreach (AnimationState state in a.anim) {
                    if (state.enabled) state.time += dt * state.speed;
                }
                a.anim.Sample();
            }
        }

        internal static GameObject ActorObject(int actor) => _actors.TryGetValue(actor, out var a) ? a.go : null;

        // Screen

        /// <summary>
        /// Where a point `lift` units above the actor lands in `element`, in its own coordinates:
        /// what a label positioned absolutely inside it wants. NaN when behind the camera. Assumes
        /// the panel covers the camera's view, which a cart's stage does.
        /// </summary>
        public static Vector2 PanelPoint(VisualElement element, int actor, float lift) {
            var none = new Vector2(float.NaN, float.NaN);
            var size = PanelSize(element);
            if (_camera == null || size.x <= 0 || !_actors.TryGetValue(actor, out var a)) return none;
            var screen = _camera.WorldToScreenPoint(a.go.transform.position + Vector3.up * lift);
            if (screen.z < 0) return none;
            var rect = _camera.pixelRect;
            var panel = new Vector2((screen.x - rect.x) / rect.width * size.x, (rect.height - (screen.y - rect.y)) / rect.height * size.y);
            return element.WorldToLocal(panel);
        }

        /// <summary>The actor under a panel point (a pointer event's x and y), or 0.</summary>
        public static int Pick(VisualElement element, float x, float y) {
            var size = PanelSize(element);
            if (_camera == null || size.x <= 0) return 0;
            var rect = _camera.pixelRect;
            var screen = new Vector3(rect.x + x / size.x * rect.width, rect.y + rect.height - y / size.y * rect.height, 0);
            // Actors move by transform between physics steps, and a host may step physics by script.
            Physics.SyncTransforms();
            if (!Physics.Raycast(_camera.ScreenPointToRay(screen), out var hit, _camera.farClipPlane)) return 0;
            foreach (var pair in _actors) {
                if (pair.Value.go == hit.collider.gameObject) return pair.Key;
            }
            return 0;
        }

        // Stage

        /// <summary>
        /// Makes the camera the scene draws through, above every other. In play mode the cameras
        /// already drawing to the screen are switched off until the scene is disposed.
        /// </summary>
        public static void BeginScene() {
            if (_camera != null) return;
            var others = Camera.allCameras;
            float depth = 0;
            foreach (var c in others) depth = Mathf.Max(depth, c.depth + 1);

            var go = new GameObject("OneJS Camera");
            go.transform.SetParent(Root, false);
            Mark(go);
            _camera = go.AddComponent<Camera>();
            _camera.depth = depth;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.nearClipPlane = 0.1f;
            _camera.farClipPlane = 1000f;
            ApplyDepth();

            if (!Playing) return;
            foreach (var c in others) {
                if (c != _camera && c.enabled && c.targetTexture == null) SwitchOff(c);
            }
        }

        public static void SetCamera(float x, float y, float z, float lookX, float lookY, float lookZ, float fov) =>
            SetCameraRolled(x, y, z, lookX, lookY, lookZ, fov, 0);

        /// <summary>
        /// SetCamera turned `roll` degrees about the line it looks along after it looks at its
        /// point: anticlockwise as seen from behind the camera, so the picture turns clockwise. A
        /// shake's twist, or a banked flight.
        /// </summary>
        public static void SetCameraRolled(float x, float y, float z, float lookX, float lookY, float lookZ, float fov, float roll) {
            BeginScene();
            _camera.transform.position = new Vector3(x, y, z);
            _camera.transform.LookAt(new Vector3(lookX, lookY, lookZ));
            if (roll != 0 && Finite(roll)) _camera.transform.Rotate(0, 0, roll, Space.Self);
            if (fov > 0) _camera.fieldOfView = fov;
        }

        /// <summary>The colour behind the world, as an sRGB colour.</summary>
        public static void SetBackground(float r, float g, float b) {
            BeginScene();
            _camera.backgroundColor = new Color(r, g, b, 1);
        }

        /// <summary>
        /// The sun: one directional light shining along (dx, dy, dz), an sRGB colour, and soft
        /// shadows or none. In play mode it replaces the scene's suns; in the edit-mode preview a
        /// scene that has a sun keeps it, and only a scene without one gets this.
        /// </summary>
        public static void SetSun(bool enabled, float dx, float dy, float dz, float r, float g, float b, float intensity, bool shadows) {
            BeginScene();
            if (Playing) {
                Save();
                foreach (var light in FindCompat.FindObjectsByType<Light>()) {
                    if (light != _sun && light.type == LightType.Directional && light.enabled) SwitchOff(light);
                }
            } else if (SceneHasASun()) {
                return;
            }
            if (!enabled) {
                if (_sun != null) _sun.enabled = false;
                if (Playing) RenderSettings.sun = null;
                return;
            }
            if (_sun == null) {
                var go = new GameObject("OneJS Sun");
                go.transform.SetParent(Root, false);
                Mark(go);
                _sun = go.AddComponent<Light>();
                _sun.type = LightType.Directional;
            }
            _sun.enabled = true;
            var direction = new Vector3(dx, dy, dz);
            _sun.transform.rotation = Quaternion.LookRotation(direction.sqrMagnitude > 0 ? direction : Vector3.down);
            _sun.color = new Color(r, g, b, 1);
            _sun.intensity = intensity;
            _sun.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            _sun.shadowStrength = 1;
            if (Playing) RenderSettings.sun = _sun;
        }

        /// <summary>
        /// Light from every direction: an sRGB sky colour from above fading to a ground colour from
        /// below, times `intensity`. Play mode only; the edit-mode preview keeps the scene's.
        /// </summary>
        public static void SetAmbient(float skyR, float skyG, float skyB, float groundR, float groundG, float groundB, float intensity) {
            if (!Playing) return;
            Save();
            var sky = new Color(skyR, skyG, skyB, 1);
            var ground = new Color(groundR, groundG, groundB, 1);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = sky * intensity;
            RenderSettings.ambientEquatorColor = Color.Lerp(sky, ground, 0.5f) * intensity;
            RenderSettings.ambientGroundColor = ground * intensity;
            RenderSettings.ambientProbe = HemisphereProbe(sky, ground, intensity);
        }

        /// <summary>
        /// Linear fog from `near` to `far` in an sRGB colour, or none. Play mode only. SetFogLaw
        /// after it gives another law, or height.
        /// </summary>
        public static void SetFog(bool enabled, float r, float g, float b, float near, float far) {
            if (!Playing) return;
            Save();
            RenderSettings.fog = enabled;
            if (!enabled) return;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(r, g, b, 1);
            RenderSettings.fogStartDistance = near;
            RenderSettings.fogEndDistance = far;
            ModelFog.HeightThickness = 0;
        }

        /// <summary>
        /// The law of the fog SetFog turned on: "linear", its ramp from `near` to `far`; "exp" or
        /// "exp2", `density` a metre along each pixel's ray from `near`, squared in exp2. With
        /// <paramref name="thickness"/> above 0, exp and exp2 are height fog: `density` at
        /// <paramref name="heightBase"/> metres up, falling by e every `thickness` metres above.
        /// Play mode only, as SetFog is. Returns why it cannot, or "", and changes nothing on a refusal.
        /// </summary>
        public static string SetFogLaw(string mode, float density, float heightBase, float thickness) {
            var law = mode switch {
                "linear" => FogMode.Linear,
                "exp" => FogMode.Exponential,
                "exp2" => FogMode.ExponentialSquared,
                _ => (FogMode)0,
            };
            if (law == 0) return $"mode is \"{mode}\": \"linear\", \"exp\" or \"exp2\"";
            if (!(density >= 0) || float.IsInfinity(density)) return $"density is {density}: per metre, 0 or above";
            if (!(thickness >= 0) || float.IsInfinity(thickness)) return $"height thickness is {thickness}: metres, above 0, or 0 for no height";
            if (float.IsNaN(heightBase) || float.IsInfinity(heightBase)) return $"height base is {heightBase}: metres";
            if (thickness > 0 && law == FogMode.Linear) return "height fog needs mode \"exp\" or \"exp2\": a linear ramp has no density to thin with height";
            if (!Playing) return "";
            Save();
            RenderSettings.fogMode = law;
            RenderSettings.fogDensity = density;
            ModelFog.HeightBase = heightBase;
            ModelFog.HeightThickness = thickness;
            return "";
        }

        /// <summary>A point light at (x, y, z) in an sRGB colour, reaching `range` units. Returns its handle.</summary>
        public static int AddPointLight(float x, float y, float z, float r, float g, float b, float intensity, float range) {
            BeginScene();
            var go = new GameObject("OneJS Light");
            go.transform.SetParent(Root, false);
            go.transform.position = new Vector3(x, y, z);
            Mark(go);
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.shadows = LightShadows.None;
            var id = ++_next;
            _lights[id] = light;
            SetLight(id, r, g, b, intensity, range);
            return id;
        }

        public static void PlaceLight(int light, float x, float y, float z) {
            if (_lights.TryGetValue(light, out var l)) l.transform.position = new Vector3(x, y, z);
        }

        public static void SetLight(int light, float r, float g, float b, float intensity, float range) {
            if (!_lights.TryGetValue(light, out var l)) return;
            l.color = new Color(r, g, b, 1);
            l.intensity = intensity;
            l.range = range;
        }

        public static void DestroyLight(int light) {
            if (_lights.Remove(light, out var l) && l != null) Kill(l.gameObject);
        }

        /// <summary>
        /// The ambient probe for a sky colour above and a ground colour below (sRGB), blending
        /// through their average at the horizon. Two bands of SH hold that exactly. Unity keeps the
        /// basis constants inside its coefficients (AddAmbientLight(white) sets the first to 1), so
        /// the light is the average plus half the difference times the normal's height.
        /// </summary>
        public static SphericalHarmonicsL2 HemisphereProbe(Color sky, Color ground, float intensity) {
            var s = sky.linear * intensity;
            var g = ground.linear * intensity;
            var sh = new SphericalHarmonicsL2();
            for (var c = 0; c < 3; c++) {
                sh[c, 0] = (s[c] + g[c]) * 0.5f;
                sh[c, 1] = (s[c] - g[c]) * 0.5f;
            }
            return sh;
        }

        /// <summary>
        /// Destroys every actor, model and light, and gives back what play mode switched off or
        /// changed. The models module calls it when its scene unmounts.
        /// </summary>
        public static void DisposeAll() {
            _generation++;
            _loadBudget = 0;
            ClearLight();
            ClearScatters();
            // The camera goes with the root below, so there is no screen to give it back to.
            StopSceneTexture(restoreCamera: false);
            StopSimPasses();
            StopSceneDepth();
            StopSky();
            StopWind();
            StopTextures();
            StopDrawCounts();
            foreach (var a in _actors.Values) if (a.go != null) Kill(a.go);
            _actors.Clear();
            StopClocks();
            StopGpuSkins();
            StopTurns();
            StopColors();
            StopShine();
            StopOcclusion();
            StopWaterline();
            foreach (var m in _models.Values) Free(m);
            _models.Clear();
            StopSplatPictures();
#if ONEJS_ASSETBUNDLE
            ReleasePackTextures();
#endif
            _lights.Clear();
            if (_root != null) Kill(_root.gameObject);
            _root = null;
            _sceneOwner = 0;
            ForgetDepth();
            _camera = null;
            _sun = null;
            foreach (var b in _switchedOff) if (b != null) b.enabled = true;
            _switchedOff.Clear();
            _saved?.Restore();
            _saved = null;
            SunShadowPipeline?.Restore();
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void JoinTeardown() {
            QuickJSUIBridge.ContextTornDown -= DisposeOwnedBy;
            QuickJSUIBridge.ContextTornDown += DisposeOwnedBy;
            QuickJSUIBridge.LastContextTornDown -= DisposeAll;
            QuickJSUIBridge.LastContextTornDown += DisposeAll;
        }

        /// <summary>
        /// Safety net for one context's teardown: the scene goes with the context that
        /// made it, as it does when onejs-play's models module unmounts, and stays for
        /// any other.
        /// </summary>
        public static void DisposeOwnedBy(int contextId) {
            if (_root != null && _sceneOwner == contextId) DisposeAll();
        }

        public static int ActorCount => _actors.Count;

        public static int LightCount => _lights.Count;

        /// <summary>True while the scene's root, camera and lights exist.</summary>
        public static bool HasScene => _root != null;

        static void Shadows(Actor a, bool cast, bool receive) {
            a.receive = receive;
            // A depth-only model is never seen, so neither is its shadow, and a blended one (light added to the scene) casts none.
            if (cast && _models.TryGetValue(a.model, out var m) && m.built != null && (m.built.depthOnly || m.built.Blended)) cast = false;
            foreach (var r in a.renderers) {
                r.shadowCastingMode = cast ? ShadowCastingMode.On : ShadowCastingMode.Off;
                // The built-in pipeline reads the renderer's flag; ModelLit in URP reads the actor's value.
                r.receiveShadows = receive;
            }
            Apply(a);
        }

        /// <summary>
        /// An actor's dissolve, shadows and baked light, onto its renderers. A renderer with a
        /// property block falls out of URP's SRP Batcher and draws alone, in every shadow cascade
        /// too, so only an actor that needs one gets one: dissolving, or lit by a bake. Keeping no
        /// shadow on itself is the renderer's user value instead, which the SRP Batcher carries in
        /// its per-draw data, so a ground that keeps none still batches (primoeden-three measured
        /// 107 frames over 33 ms in 3,000 with it in a block, 44 without). ModelLit reads all of them per instance, so those actors still draw
        /// together where their material instances. The probe light is Unity's own per-renderer
        /// SH (LightProbeUsage.CustomProvided), which ModelLit's SampleSH already reads.
        /// </summary>
        static void Apply(Actor a) {
            // An actor's own light takes the place of the baked light and the probes.
            bool mapped = !a.lit && Lightmapped(a);
            bool probed = !a.lit && !mapped && a.probed;
            // The built-in pipeline adds the ambient probe itself, so a lightmapped actor's is zero there.
            bool customSH = a.lit || probed || (mapped && BuiltInPipeline);
            foreach (var r in a.renderers) SetUserValue(r, (a.receive ? 0u : ShadowlessBit) | ((uint)a.colorRow << 1) | SkinBaseBits(a, r));
            if (a.dissolve <= 0 && !mapped && !customSH) {
                foreach (var r in a.renderers) {
                    r.SetPropertyBlock(null);
                    r.lightProbeUsage = LightProbeUsage.BlendProbes;
                }
                return;
            }
            a.block ??= new MaterialPropertyBlock();
            a.block.Clear();
            a.block.SetFloat(ActorDissolveId, a.dissolve);
            if (mapped) a.block.SetVector(ActorLightmapId, a.atlas);
            if (customSH) {
                _oneProbe[0] = a.lit ? a.light : probed ? a.probe : default;
                a.block.CopySHCoefficientArraysFrom(_oneProbe);
            }
            foreach (var r in a.renderers) {
                r.lightProbeUsage = customSH ? LightProbeUsage.CustomProvided : LightProbeUsage.BlendProbes;
                r.SetPropertyBlock(a.block);
            }
        }

        // A renderer's user value, which Unity has on MeshRenderer and SkinnedMeshRenderer alone.
        static void SetUserValue(Renderer r, uint value) {
            if (r is MeshRenderer mesh) mesh.SetShaderUserValue(value);
            else if (r is SkinnedMeshRenderer skinned) skinned.SetShaderUserValue(value);
        }

        static Vector2 PanelSize(VisualElement element) => element?.panel?.visualTree.layout.size ?? Vector2.zero;

        static bool SceneHasASun() {
            // FindObjectsByType skips objects marked DontSave, so this sees the scene's lights, not ours.
            foreach (var light in FindCompat.FindObjectsByType<Light>()) {
                if (light.type == LightType.Directional && light.isActiveAndEnabled) return true;
            }
            return false;
        }

        static void SwitchOff(Behaviour b) {
            b.enabled = false;
            _switchedOff.Add(b);
        }

        static void Save() => _saved ??= Lighting.Capture();

        // The edit-mode preview builds its world in the open scene, which must not save it.
        static void Mark(GameObject go) {
            if (Playing) return;
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.DontSave;
        }

        static void Kill(Object o) {
            if (Playing) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }

        /// <summary>
        /// A model's bounds as it stands, which Model.height, the box a click hits and the point its
        /// probes are read at all come from: its meshes where their renderers draw them, and its
        /// skins where their joints draw them, measured as the skins are prepared (`skins`,
        /// <see cref="DrawnBounds"/>). The template sits at the origin unrotated, so its world bounds
        /// are its local ones.
        /// </summary>
        static Bounds MeasureBounds(GameObject template, Bounds? skins) {
            var b = skins;
            foreach (var r in template.GetComponentsInChildren<Renderer>(true)) {
                if (r is SkinnedMeshRenderer) continue;
                if (b is Bounds sofar) {
                    sofar.Encapsulate(r.bounds);
                    b = sofar;
                } else b = r.bounds;
            }
            return b ?? new Bounds(Vector3.zero, Vector3.one);
        }
    }
}
