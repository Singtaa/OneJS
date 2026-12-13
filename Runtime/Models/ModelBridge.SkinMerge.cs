using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;

namespace OneJS.Models {
    // A dressed actor's shown parts drawn as one skinned renderer.
    //
    // A villager wearing a look is one file of many parts, each a SkinnedMeshRenderer bound to
    // the whole rig, with the parts its look leaves out hidden. Unity skins every enabled renderer
    // on its own, its joints and its vertices, so 115 villagers showing six parts each skinned 711
    // renderers where 115 would do (PrimoEden's crowd on the PC, 12 Dec 2026: 21.3 ms a frame,
    // against 13.1 for one baked mesh a villager). So once an actor's parts are shown or hidden,
    // the parts it shows that can be drawn together are merged: one mesh of their vertices, with a
    // submesh and a material a part in the parts' order and a joint for each joint and bind pose
    // they share, worn by the renderer of the first of them. The others are hidden with
    // forceRenderingOff, which a clip cannot write, so a renderer's enabled stays whatever
    // ShowPart, a clip or a cart last made it and the merge never changes it. The mesh
    // is kept by its model and the parts shown, so every actor showing the same parts draws the
    // same mesh, and it goes with the last of them.
    //
    // A part is merged when it is skinned on the CPU (a skin on the graphics card costs the CPU
    // no skinning: ModelBridge.GpuSkin.cs), its object is active under the actor, its mesh can be
    // read, it has no blend shapes, a material a submesh and every material opaque or cut out (one
    // renderer draws its submeshes in one order, so a see-through part would lose its sorting),
    // its bounds are kept in the first part's root joint's space, and its renderer is set as the
    // first part's is (joints a vertex, rendering layers, probes, sorting): the merged mesh is drawn
    // the way the first part's renderer is, on the first part's layer and not switched off from
    // rendering (forceRenderingOff). The others stay renderers of their own, as does what
    // is attached to the actor, which is an actor of its own. A part's own mesh, joints, materials
    // and bounds are kept here, so a picture worn by one of its materials (ModelBridge.Texture.cs)
    // lands on its submesh and stays with it, and a joint is found by name in the joints the parts
    // were spawned with (ModelBridge.Attach.cs).
    //
    // The parts are merged once a frame, not as each is shown or hidden: a look hides twenty parts
    // a call at a time, and each set on the way would be a mesh of its own. That is a step of the
    // player loop after every script's Update and LateUpdate, where a cart's frame runs, and before
    // Unity skins the frame's meshes (PostLateUpdate.UpdateAllSkinnedMeshes): a renderer given
    // another mesh after it was skinned is drawn from buffers the size of the old one, and Unity
    // stops drawing it. Dressing takes at most MergeBudgetMs a frame and MergeVerticesPerFrame of
    // merged meshes put on renderers, and at least one actor, so a crowd dressed at once is dressed
    // over a few frames. The vertices are Unity's side of it, which no clock here sees: a renderer
    // given a larger mesh than it skinned before makes its skinning buffers again as it skins (115
    // villagers of 6,355 vertices each, dressed in one frame, added 34 ms to it on the web player
    // on an M4 Pro, 12 Dec 2026). An actor whose shown parts change draws them apart at once, as an
    // actor never merged does, until its turn comes, so it never draws a look it no longer wears.
    //
    // A part can be shown or hidden by more than ShowPart: a clip can write its object's active
    // state or its renderer's enabled one, and which properties a clip writes cannot be read in a
    // player. So the same step looks at every merged actor's parts each frame first. A part whose
    // object, or one above it in the actor, is no longer active, or whose renderer was switched
    // otherwise than ShowPart left it, leaves the merge for good and keeps its own renderer as it
    // was left, and the actor draws apart that frame and is dressed again without it. Drawing
    // apart undoes only what the merge did (the host's mesh, the others' forceRenderingOff),
    // never a flag someone else set. Legacy Animation writes in
    // PreLateUpdate.LegacyAnimationUpdate and a cart's frame runs in Update and LateUpdate, all
    // before this step in PostLateUpdate, so what any of them changes is seen before the frame is
    // skinned and drawn.
    public static partial class ModelBridge {
        const double MergeBudgetMs = 2;
        internal static int MergeVerticesPerFrame = 60000;

        /// <summary>An actor's parts that can be merged, as it was spawned with them, and what it shows.</summary>
        sealed class Outfit {
            // Where each part is in the actor's renderers.
            public int[] parts;
            public SkinnedMeshRenderer[] skins;
            public GameObject[] objects;
            public Mesh[] meshes;
            public Transform[][] bones;
            public Material[][] materials;
            public Bounds[] bounds;
            public bool[] shown;
            // Parts shown or hidden by something other than ShowPart (WatchWorn): out of the merge
            // for good, drawn by their own renderers as they were left.
            public bool[] own;
            // The part whose renderer draws the merged mesh, -1 while none does.
            public int host = -1;
            public MergedSkin worn;
            // The parts in it, by their place here, in order.
            public int[] wornParts;
        }

        // An actor with fewer than two parts to merge.
        static readonly Outfit Unmerged = new() { parts = Array.Empty<int>() };

        /// <summary>
        /// One merged mesh, kept by its model and the renderers whose parts it holds, and the actors
        /// drawing it. Actors of one model can leave different parts out of their outfits (an
        /// inactive object, a renderer set otherwise), so nothing here counts by an outfit's places.
        /// </summary>
        sealed class MergedSkin {
            public string key;
            public Mesh mesh;
            // Each of its joints, as the place of its part among the parts it holds, and that part's joint.
            public int[] jointPart, jointIndex;
            public int users;
        }

        static readonly Dictionary<string, MergedSkin> _mergedSkins = new();
        static readonly HashSet<Actor> _toDress = new();
        // Actors drawing a merged mesh.
        static readonly HashSet<Actor> _wearing = new();
        static readonly List<Actor> _changed = new();
        static readonly ProfilerMarker WatchMarker = new("OneJS.SkinMerge.Watch");
        static readonly List<Actor> _dressing = new();
        static readonly List<int> _shownParts = new();
        static readonly List<int> _shownRenderers = new();

        internal static int MergedSkinCount => _mergedSkins.Count;
        internal static int ActorsToDress => _toDress.Count;

        // What `a` can merge, read the first time one of its parts is shown or hidden. Nothing in
        // edit mode, or for an actor skinned on the graphics card.
        static Outfit OutfitOf(Actor a) {
            if (a.outfit != null) return a.outfit;
            if (!Playing || a.gpuSkins != null) return a.outfit = Unmerged;
            var parts = new List<int>();
            Transform space = null;
            // Unity hands out a copy of a renderer's joints each time they are asked for.
            var bones = new List<Transform[]>();
            SkinnedMeshRenderer first = null;
            for (int i = 0; i < a.renderers.Length; i++) {
                if (a.renderers[i] is not SkinnedMeshRenderer skin || !ActiveUnder(skin.transform, a.go.transform)) continue;
                var joints = skin.bones;
                if (!Mergeable(skin, joints)) continue;
                var root = skin.rootBone != null ? skin.rootBone : skin.transform;
                if (first == null) {
                    first = skin;
                    space = root;
                } else if (root != space || !DrawnAlike(first, skin)) {
                    continue;
                }
                parts.Add(i);
                bones.Add(joints);
            }
            if (parts.Count < 2) return a.outfit = Unmerged;
            int n = parts.Count;
            var d = new Outfit {
                parts = parts.ToArray(), skins = new SkinnedMeshRenderer[n], objects = new GameObject[n], meshes = new Mesh[n],
                bones = bones.ToArray(), materials = new Material[n][], bounds = new Bounds[n], shown = new bool[n],
                own = new bool[n],
            };
            for (int k = 0; k < n; k++) {
                var skin = (SkinnedMeshRenderer)a.renderers[parts[k]];
                d.skins[k] = skin;
                d.objects[k] = skin.gameObject;
                d.meshes[k] = skin.sharedMesh;
                d.materials[k] = skin.sharedMaterials;
                d.bounds[k] = skin.localBounds;
                d.shown[k] = skin.enabled;
            }
            return a.outfit = d;
        }

        static bool Mergeable(SkinnedMeshRenderer skin, Transform[] bones) {
            var mesh = skin.sharedMesh;
            if (skin.forceRenderingOff) return false;
            if (mesh == null || !mesh.isReadable || mesh.blendShapeCount > 0 || bones == null || bones.Length == 0) return false;
            if (mesh.bindposeCount < bones.Length || !mesh.HasVertexAttribute(VertexAttribute.BlendIndices)) return false;
            var materials = skin.sharedMaterials;
            if (materials.Length != mesh.subMeshCount) return false;
            foreach (var material in materials) if (material == null || material.renderQueue > (int)RenderQueue.GeometryLast) return false;
            foreach (var bone in bones) if (bone == null) return false;
            return true;
        }

        // Whether `t` and every object above it up to the actor's own is active.
        static bool ActiveUnder(Transform t, Transform actor) {
            for (; t != null && t != actor; t = t.parent) if (!t.gameObject.activeSelf) return false;
            return t == actor;
        }

        // Whether two renderers draw what they are given alike, so one can draw the other's mesh.
        static bool DrawnAlike(SkinnedMeshRenderer a, SkinnedMeshRenderer b) =>
            a.gameObject.layer == b.gameObject.layer
            && a.quality == b.quality && a.renderingLayerMask == b.renderingLayerMask
            && a.shadowCastingMode == b.shadowCastingMode && a.receiveShadows == b.receiveShadows
            && a.lightProbeUsage == b.lightProbeUsage && a.reflectionProbeUsage == b.reflectionProbeUsage
            && a.probeAnchor == b.probeAnchor && a.motionVectorGenerationMode == b.motionVectorGenerationMode
            && a.skinnedMotionVectors == b.skinnedMotionVectors && a.allowOcclusionWhenDynamic == b.allowOcclusionWhenDynamic
            && a.sortingLayerID == b.sortingLayerID && a.sortingOrder == b.sortingOrder
            && a.rendererPriority == b.rendererPriority && a.updateWhenOffscreen == b.updateWhenOffscreen;

        /// <summary>
        /// The joints a renderer of the actor was spawned with: for a merged part its own, whichever
        /// renderer draws it now.
        /// </summary>
        static Transform[] SpawnedBones(Actor a, int renderer, SkinnedMeshRenderer skin) {
            int k = a.outfit == null ? -1 : Array.IndexOf(a.outfit.parts, renderer);
            return k < 0 ? skin.bones : a.outfit.bones[k];
        }

        // Shows or hides one of an actor's parts that can be merged. False for any other part.
        static bool ShowMergeablePart(Actor a, int renderer, bool show) {
            var d = OutfitOf(a);
            int k = Array.IndexOf(d.parts, renderer);
            if (k < 0 || d.own[k]) return false;
            if (d.shown[k] == show) {
                d.skins[k].enabled = show;
                return true;
            }
            d.shown[k] = show;
            // Apart until it is dressed again, so the part shows or hides at once, as one that
            // cannot be merged does.
            if (d.host >= 0) DrawApart(a);
            d.skins[k].enabled = show;
            if (_toDress.Add(a) && _toDress.Count == 1) JoinPlayerLoop(true);
            return true;
        }

        // The player loop step that runs WatchWorn and DressWaiting, there from the first part shown
        // or hidden until the scene is disposed; it returns at once while no actor is merged or waits.
        struct DressSkins { }

        static void DressStep() {
            WatchWorn();
            DressWaiting();
        }

        static void JoinPlayerLoop(bool join) {
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            if (loop.subSystemList == null) return;
            for (int i = 0; i < loop.subSystemList.Length; i++) {
                ref var phase = ref loop.subSystemList[i];
                if (phase.type != typeof(PostLateUpdate)) continue;
                var steps = new List<PlayerLoopSystem>(phase.subSystemList ?? Array.Empty<PlayerLoopSystem>());
                int there = steps.FindIndex(step => step.type == typeof(DressSkins));
                if (join == there >= 0) return;
                if (join) {
                    int skinning = steps.FindIndex(step => step.type == typeof(PostLateUpdate.UpdateAllSkinnedMeshes));
                    steps.Insert(skinning >= 0 ? skinning : 0, new PlayerLoopSystem { type = typeof(DressSkins), updateDelegate = DressStep });
                } else {
                    steps.RemoveAt(there);
                }
                phase.subSystemList = steps.ToArray();
                PlayerLoop.SetPlayerLoop(loop);
                return;
            }
        }

        /// <summary>
        /// Draws apart, and queues to be dressed again, every merged actor a part of whose merge
        /// something other than ShowPart has shown or hidden since it was dressed. An actor that
        /// is not itself active draws nothing and is looked at the frame it is active again, before
        /// it is skinned, so while it is, a part active in the hierarchy is active under the actor:
        /// two reads a part.
        /// </summary>
        static void WatchWorn() {
            if (_wearing.Count == 0) return;
            using var _ = WatchMarker.Auto();
            _changed.Clear();
            foreach (var a in _wearing) {
                if (a.go == null) {
                    _changed.Add(a);
                    continue;
                }
                if (!a.go.activeInHierarchy) continue;
                var d = a.outfit;
                bool changed = false;
                foreach (var k in d.wornParts) changed |= Disowned(d, k, d.objects[k].activeInHierarchy);
                if (changed) _changed.Add(a);
            }
            foreach (var a in _changed) {
                if (a.go == null) {
                    ForgetOutfit(a);
                    continue;
                }
                DrawApart(a);
                _toDress.Add(a);
            }
            _changed.Clear();
        }

        // Whether something other than ShowPart showed or hid part `k` since ShowPart last did: its
        // object or one above it in the actor switched off (`active` false), or its renderer
        // switched otherwise than ShowPart left it. If so the part leaves the merge for good.
        static bool Disowned(Outfit d, int k, bool active) {
            if (active && d.skins[k].enabled == d.shown[k]) return false;
            d.own[k] = true;
            return true;
        }

        /// <summary>
        /// Dresses the actors whose shown parts changed, for up to MergeBudgetMs and
        /// MergeVerticesPerFrame, and at least one actor; the rest wait for the next frame.
        /// </summary>
        internal static void DressWaiting() {
            if (_toDress.Count == 0) return;
            long start = Stopwatch.GetTimestamp();
            int vertices = 0;
            _dressing.Clear();
            _dressing.AddRange(_toDress);
            foreach (var a in _dressing) {
                vertices += WearShown(a);
                _toDress.Remove(a);
                if (vertices >= MergeVerticesPerFrame) break;
                if ((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency >= MergeBudgetMs) break;
            }
            _dressing.Clear();
        }

        // Draws what `a` shows: merged when it shows two parts or more. The vertices of the merged
        // mesh it put on, 0 when it put none on.
        static int WearShown(Actor a) {
            var d = a.outfit;
            if (a.go == null || d == null || d.parts.Length == 0) return 0;
            _shownParts.Clear();
            for (int k = 0; k < d.shown.Length; k++) if (d.shown[k] && !d.own[k] && !Disowned(d, k, ActiveUnder(d.objects[k].transform, a.go.transform))) _shownParts.Add(k);
            if (_shownParts.Count < 2) {
                DrawApart(a);
                return 0;
            }
            _shownRenderers.Clear();
            foreach (var k in _shownParts) _shownRenderers.Add(d.parts[k]);
            var key = $"{a.model}:{string.Join(",", _shownRenderers)}";
            if (!_mergedSkins.TryGetValue(key, out var merged)) {
                merged = MergeSkins(key, d, _shownParts);
                _mergedSkins.Add(key, merged);
            }
            merged.users++;
            var old = d.worn;
            int host = _shownParts[0];
            if (d.host >= 0) {
                foreach (var k in d.wornParts) d.skins[k].forceRenderingOff = false;
                if (d.host != host) WearOwn(d, d.host);
            }
            var skin = d.skins[host];
            var bones = new Transform[merged.jointPart.Length];
            for (int j = 0; j < bones.Length; j++) bones[j] = d.bones[_shownParts[merged.jointPart[j]]][merged.jointIndex[j]];
            var parts = _shownParts.ToArray();
            skin.sharedMesh = merged.mesh;
            skin.bones = bones;
            skin.sharedMaterials = MergedMaterials(d, parts);
            var bounds = d.bounds[host];
            foreach (var k in parts) bounds.Encapsulate(d.bounds[k]);
            skin.localBounds = bounds;
            foreach (var k in parts) d.skins[k].forceRenderingOff = k != host;
            d.host = host;
            d.worn = merged;
            d.wornParts = parts;
            _wearing.Add(a);
            LetGo(old);
            return merged.mesh.vertexCount;
        }

        // Back to drawing the parts it shows apart, by undoing what the merge did and nothing else.
        static void DrawApart(Actor a) {
            var d = a.outfit;
            _wearing.Remove(a);
            if (d.host >= 0) {
                WearOwn(d, d.host);
                foreach (var k in d.wornParts) d.skins[k].forceRenderingOff = false;
            }
            d.host = -1;
            LetGo(d.worn);
            d.worn = null;
            d.wornParts = null;
        }

        static void WearOwn(Outfit d, int k) {
            var skin = d.skins[k];
            skin.sharedMesh = d.meshes[k];
            skin.bones = d.bones[k];
            skin.sharedMaterials = d.materials[k];
            skin.localBounds = d.bounds[k];
        }

        static void LetGo(MergedSkin merged) {
            if (merged == null || --merged.users > 0) return;
            _mergedSkins.Remove(merged.key);
            Kill(merged.mesh);
        }

        static Material[] MergedMaterials(Outfit d, int[] parts) {
            int n = 0;
            foreach (var k in parts) n += d.materials[k].Length;
            var all = new Material[n];
            int at = 0;
            foreach (var k in parts) {
                d.materials[k].CopyTo(all, at);
                at += d.materials[k].Length;
            }
            return all;
        }

        /// <summary>
        /// The materials a renderer of the actor draws its own submeshes with: the renderer's, or,
        /// for a part merged into another's, those its submeshes in the merged mesh draw with. A copy.
        /// </summary>
        static Material[] PartMaterials(Actor a, int renderer) {
            var r = a.renderers[renderer];
            if (r == null) return Array.Empty<Material>();
            int k = a.outfit == null ? -1 : Array.IndexOf(a.outfit.parts, renderer);
            return k < 0 ? r.sharedMaterials : (Material[])a.outfit.materials[k].Clone();
        }

        static void SetPartMaterials(Actor a, int renderer, Material[] materials) {
            var d = a.outfit;
            int k = d == null ? -1 : Array.IndexOf(d.parts, renderer);
            if (k < 0) {
                a.renderers[renderer].sharedMaterials = materials;
                return;
            }
            d.materials[k] = materials;
            if (k != d.host) d.skins[k].sharedMaterials = materials;
            if (d.host >= 0) d.skins[d.host].sharedMaterials = MergedMaterials(d, d.wornParts);
        }

        // The actor is going away, so there is nothing to put back on its renderers.
        static void ForgetOutfit(Actor a) {
            _toDress.Remove(a);
            _wearing.Remove(a);
            if (a.outfit != null) LetGo(a.outfit.worn);
            a.outfit = null;
        }

        static void StopSkinMerges() {
            _toDress.Clear();
            _wearing.Clear();
            JoinPlayerLoop(false);
            foreach (var merged in _mergedSkins.Values) Kill(merged.mesh);
            _mergedSkins.Clear();
        }

        /// <summary>
        /// One mesh of the parts' vertices, in the parts' order, with each part's submeshes after the
        /// last part's, and a joint for each joint and bind pose the parts share. Every attribute
        /// any part has, with the parts that lack it given what Unity reads for a missing one.
        /// </summary>
        static MergedSkin MergeSkins(string key, Outfit d, List<int> shown) {
            var joints = new Dictionary<(Transform, Matrix4x4), int>();
            var jointPart = new List<int>();
            var jointIndex = new List<int>();
            var bindposes = new List<Matrix4x4>();
            var remap = new int[shown.Count][];
            int vertices = 0, subMeshes = 0;
            bool normals = false, tangents = false, colors = false;
            var uvDimensions = new int[8];
            for (int s = 0; s < shown.Count; s++) {
                int k = shown[s];
                var mesh = d.meshes[k];
                var bones = d.bones[k];
                var poses = mesh.bindposes;
                remap[s] = new int[bones.Length];
                for (int j = 0; j < bones.Length; j++) {
                    var joint = (bones[j], poses[j]);
                    if (!joints.TryGetValue(joint, out var at)) {
                        at = bindposes.Count;
                        joints.Add(joint, at);
                        jointPart.Add(s);
                        jointIndex.Add(j);
                        bindposes.Add(poses[j]);
                    }
                    remap[s][j] = at;
                }
                vertices += mesh.vertexCount;
                subMeshes += mesh.subMeshCount;
                normals |= mesh.HasVertexAttribute(VertexAttribute.Normal);
                tangents |= mesh.HasVertexAttribute(VertexAttribute.Tangent);
                colors |= mesh.HasVertexAttribute(VertexAttribute.Color);
                for (int ch = 0; ch < 8; ch++) {
                    var uv = VertexAttribute.TexCoord0 + ch;
                    if (mesh.HasVertexAttribute(uv)) uvDimensions[ch] = Mathf.Max(uvDimensions[ch], mesh.GetVertexAttributeDimension(uv));
                }
            }

            var positions = new List<Vector3>(vertices);
            var normalList = normals ? new List<Vector3>(vertices) : null;
            var tangentList = tangents ? new List<Vector4>(vertices) : null;
            var colorList = colors ? new List<Color>(vertices) : null;
            var uvLists = new List<Vector4>[8];
            for (int ch = 0; ch < 8; ch++) if (uvDimensions[ch] > 0) uvLists[ch] = new List<Vector4>(vertices);
            var v3 = new List<Vector3>();
            var v4 = new List<Vector4>();
            var c4 = new List<Color>();
            var perVertex = new NativeArray<byte>(vertices, Allocator.Temp);
            var weights = new List<BoneWeight1>(vertices * 2);
            int first = 0;
            for (int s = 0; s < shown.Count; s++) {
                var mesh = d.meshes[shown[s]];
                int n = mesh.vertexCount;
                mesh.GetVertices(v3);
                positions.AddRange(v3);
                if (normalList != null) {
                    if (mesh.HasVertexAttribute(VertexAttribute.Normal)) {
                        mesh.GetNormals(v3);
                        normalList.AddRange(v3);
                    } else Pad(normalList, Vector3.zero, n);
                }
                if (tangentList != null) {
                    if (mesh.HasVertexAttribute(VertexAttribute.Tangent)) {
                        mesh.GetTangents(v4);
                        tangentList.AddRange(v4);
                    } else Pad(tangentList, new Vector4(1, 0, 0, 1), n);
                }
                if (colorList != null) {
                    if (mesh.HasVertexAttribute(VertexAttribute.Color)) {
                        mesh.GetColors(c4);
                        colorList.AddRange(c4);
                    } else Pad(colorList, Color.white, n);
                }
                for (int ch = 0; ch < 8; ch++) {
                    if (uvLists[ch] == null) continue;
                    if (mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + ch)) {
                        mesh.GetUVs(ch, v4);
                        uvLists[ch].AddRange(v4);
                    } else Pad(uvLists[ch], Vector4.zero, n);
                }
                var counts = mesh.GetBonesPerVertex();
                var all = mesh.GetAllBoneWeights();
                for (int v = 0; v < n && v < counts.Length; v++) perVertex[first + v] = counts[v];
                var map = remap[s];
                for (int w = 0; w < all.Length; w++) weights.Add(new BoneWeight1 { boneIndex = map[all[w].boneIndex], weight = all[w].weight });
                first += n;
            }

            var merged = new Mesh {
                name = $"{d.meshes[shown[0]].name} and {shown.Count - 1} more",
                indexFormat = vertices > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            merged.SetVertices(positions);
            if (normalList != null) merged.SetNormals(normalList);
            if (tangentList != null) merged.SetTangents(tangentList);
            if (colorList != null) merged.SetColors(colorList);
            for (int ch = 0; ch < 8; ch++) if (uvLists[ch] != null) SetMergedUVs(merged, ch, uvLists[ch], uvDimensions[ch]);
            merged.subMeshCount = subMeshes;
            var indices = new List<int>();
            int sub = 0;
            first = 0;
            for (int s = 0; s < shown.Count; s++) {
                var mesh = d.meshes[shown[s]];
                for (int m = 0; m < mesh.subMeshCount; m++) {
                    mesh.GetIndices(indices, m, true);
                    for (int i = 0; i < indices.Count; i++) indices[i] += first;
                    merged.SetIndices(indices, mesh.GetTopology(m), sub++, false);
                }
                first += mesh.vertexCount;
            }
            var weightArray = new NativeArray<BoneWeight1>(weights.ToArray(), Allocator.Temp);
            merged.SetBoneWeights(perVertex, weightArray);
            weightArray.Dispose();
            perVertex.Dispose();
            merged.bindposes = bindposes.ToArray();
            merged.RecalculateBounds();

            return new MergedSkin {
                key = key, mesh = merged, jointPart = jointPart.ToArray(), jointIndex = jointIndex.ToArray(),
            };
        }

        // A part's vertices with none of an attribute another part has: what Unity reads for a missing one.
        static void Pad<T>(List<T> into, T missing, int n) {
            for (int v = 0; v < n; v++) into.Add(missing);
        }

        // A uv channel at the width the parts gave it.
        static void SetMergedUVs(Mesh mesh, int channel, List<Vector4> uvs, int dimension) {
            if (dimension >= 4) {
                mesh.SetUVs(channel, uvs);
            } else if (dimension == 3) {
                var narrow = new List<Vector3>(uvs.Count);
                foreach (var uv in uvs) narrow.Add(uv);
                mesh.SetUVs(channel, narrow);
            } else {
                var narrow = new List<Vector2>(uvs.Count);
                foreach (var uv in uvs) narrow.Add(uv);
                mesh.SetUVs(channel, narrow);
            }
        }
    }
}
