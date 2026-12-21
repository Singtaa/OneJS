using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OneJS.Models {
    // What a loaded model's skinned meshes cost while nobody sees them.
    //
    // glTFast makes every SkinnedMeshRenderer with updateWhenOffscreen on, and Unity then deforms
    // the mesh on the CPU, uploads its vertices and remeasures its bounds from the joints every
    // frame, drawn or not: 12 of the 16 ms a thousand people cost a frame were paid with all of
    // them behind the camera (PlaySite docs/engine-findings.md, "A skinned actor nobody sees").
    // So it is turned off, and since Unity then culls by the bounds the renderer was given rather
    // than ones it measures, the bounds are fixed here to hold every pose the model's clips reach.
    // The clips follow the same rule (BasedOnRenderers): unseen, the joints are left where they
    // were, and they are sampled again once any renderer under the actor is seen, by the camera
    // or by a light that casts its shadow. Unity also stops an unseen clip's time, which a player
    // would see as a villager who sat down out of view still sitting down a minute later, so the
    // clip an actor was last told to play has its time run here while the actor is unseen.
    public static partial class ModelBridge {
        // How often a clip is sampled for its reach, and the most samples one clip gets.
        const float ReachRate = 30;
        const int ReachSamples = 240;
        // Added on every side, as a share of the size: a crossfade passes through poses between
        // two clips, which no clip's own samples hold.
        const float ReachMargin = 0.1f;

        // What measuring the skins' reach has cost since the scene began, for the tests: poses
        // gathered, and joint box corners carried into a space.
        internal static long ReachPoses { get; private set; }
        internal static long ReachCorners { get; private set; }

        // The actors with a clip playing, and the frame their unseen clocks last ran in.
        static readonly HashSet<Actor> _clocked = new();
        static int _clockedFrame = -1;

        static void Clock(Actor a, AnimationState clip) {
            a.clip = clip;
            if (!Playing || !_clocked.Add(a) || _clocked.Count > 1) return;
            _clockedFrame = -1;
            RenderPipelineManager.beginContextRendering += ClocksFor;
            Camera.onPreCull += ClocksFor;
        }

        static void Unclock(Actor a) {
            if (_clocked.Remove(a) && _clocked.Count == 0) StopClocks();
        }

        // Only while an actor plays a clip, so a scene without one has no callback at all.
        static void StopClocks() {
            _clocked.Clear();
            RenderPipelineManager.beginContextRendering -= ClocksFor;
            Camera.onPreCull -= ClocksFor;
        }

        static void ClocksFor(ScriptableRenderContext _, List<Camera> __) => RunUnseenClocks();
        static void ClocksFor(Camera _) => RunUnseenClocks();

        // Once a frame, however many cameras draw it (see ProbesOnce). Whether a renderer is seen
        // is what the last frame's culling found, the same answer Unity's own clip culling uses.
        static void RunUnseenClocks() {
            if (Time.frameCount == _clockedFrame) return;
            _clockedFrame = Time.frameCount;
            float dt = Time.deltaTime;
            foreach (var a in _clocked) {
                if (a.go == null || !a.clip.enabled || Seen(a)) continue;
                a.clip.time += dt * a.clip.speed;
            }
        }

        // An actor is seen when any renderer under it is, which is Unity's rule for sampling its
        // clips, and what is attached to its joints is under it.
        static bool Seen(Actor a) {
            foreach (var r in a.renderers) if (r != null && r.isVisible) return true;
            if (a.attached != null) {
                foreach (var id in a.attached) if (_actors.TryGetValue(id, out var child) && Seen(child)) return true;
            }
            return false;
        }

        /// <summary>
        /// Fixes the bounds of a template's skinned renderers to cover every clip's reach, and
        /// stops them and its clips updating while unseen. Called once, when the model loads, and
        /// again when it takes another model's clips. Returns the same reach in each renderer's own
        /// space, and where the skins are drawn as the model stands (<see cref="SkinPrep"/>).
        /// </summary>
        static SkinPrep PrepareSkins(GameObject template, Animation anim) {
            var prep = new SkinPrep();
            foreach (var _ in SkinSteps(template, anim, prep)) { }
            return prep;
        }

        /// <summary>What <see cref="SkinSteps"/> comes to once it has run to its end.</summary>
        sealed class SkinPrep {
            /// <summary>
            /// Each skin's reach in its own space, one a skinned renderer in GetComponentsInChildren's
            /// order, which a renderer skinned on the graphics card is culled by
            /// (ModelBridge.GpuSkin.cs); null for none.
            /// </summary>
            public Bounds[] spaces;
            /// <summary>Where the skins are drawn as the model stands, in world space (<see cref="DrawnBounds"/>); null for none.</summary>
            public Bounds? drawn;
        }

        /// <summary>
        /// <see cref="PrepareSkins"/> in steps, so a load under a budget (ModelBridge.LoadBudget.cs)
        /// can spread it over frames: a step a skin's joints, and a step a sample of a clip. The
        /// template is posed between steps and put back at the end; it is inactive, so nothing shows.
        /// </summary>
        static IEnumerable<object> SkinSteps(GameObject template, Animation anim, SkinPrep prep) {
            var skins = template.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (skins.Length == 0) yield break;
            // One reach a space, not one a skin: a model's parts share a skeleton, so the parts
            // kept in one space are measured together, each joint carrying the box round every
            // part's vertices it holds. A villager is 147 parts on one skeleton: measured a part
            // at a time, a pose cost 147 times the joints, 2.9 s a load (PrimoEden, 21 Dec 2026).
            // A part's bounds are then its space's, which hold it and the parts beside it: never
            // smaller than its own, so nothing is culled that is in view.
            var reaches = new Dictionary<Transform, SkinReach>();
            var owns = new Dictionary<Transform, SkinReach>();
            var reach = new SkinReach[skins.Length];
            var own = new SkinReach[skins.Length];
            for (int i = 0; i < skins.Length; i++) {
                var boxes = JointBounds(skins[i]);
                if (boxes != null) {
                    reach[i] = SkinReach.Join(reaches, skins[i].rootBone != null ? skins[i].rootBone : skins[i].transform, skins[i], boxes);
                    own[i] = SkinReach.Join(owns, OwnSpace(skins[i]), skins[i], boxes);
                }
                // Now, as the model stands, before its clips move the joints.
                var drawn = DrawnBounds(skins[i]);
                if (prep.drawn is Bounds sofar) {
                    sofar.Encapsulate(drawn);
                    prep.drawn = sofar;
                } else prep.drawn = drawn;
                yield return null;
            }
            // A part's own reach is kept in its parent's space, shared with its siblings, and
            // brought into its own space at the end: that holds while no clip moves the part's
            // node, which is checked at every pose. A part a clip moves keeps a reach of its own,
            // measured in a second pass.
            var rests = new (Vector3 position, Quaternion rotation, Vector3 scale)[skins.Length];
            for (int i = 0; i < skins.Length; i++) rests[i] = Local(skins[i].transform);
            var moved = new bool[skins.Length];

            void Grow() {
                ReachPoses++;
                foreach (var r in reaches.Values) r.Grow();
                foreach (var r in owns.Values) r.Grow();
                for (int i = 0; i < skins.Length; i++) if (!moved[i] && Local(skins[i].transform) != rests[i]) moved[i] = true;
            }

            Grow();
            if (anim != null) {
                var transforms = template.GetComponentsInChildren<Transform>(true);
                var rest = new (Vector3 position, Quaternion rotation, Vector3 scale)[transforms.Length];
                for (int i = 0; i < transforms.Length; i++) rest[i] = Local(transforms[i]);
                void Restore() {
                    for (int i = 0; i < transforms.Length; i++) {
                        transforms[i].localPosition = rest[i].position;
                        transforms[i].localRotation = rest[i].rotation;
                        transforms[i].localScale = rest[i].scale;
                    }
                }
                foreach (var _ in Poses(anim)) {
                    Grow();
                    yield return null;
                }
                Restore();
                // The parts a clip moved: each measured on its own, in its own space, as before.
                var alone = new SkinReach[skins.Length];
                bool any = false;
                for (int i = 0; i < skins.Length; i++) {
                    if (!moved[i] || own[i] == null) continue;
                    alone[i] = SkinReach.Of(skins[i], skins[i].transform);
                    any |= alone[i] != null;
                }
                if (any) {
                    foreach (var a in alone) a?.Grow();
                    foreach (var _ in Poses(anim)) {
                        foreach (var a in alone) a?.Grow();
                        yield return null;
                    }
                    Restore();
                }
                for (int i = 0; i < skins.Length; i++) if (moved[i]) own[i] = alone[i];
                anim.cullingType = AnimationCullingType.BasedOnRenderers;
            }

            var spaces = new Bounds[skins.Length];
            for (int i = 0; i < skins.Length; i++) {
                var skin = skins[i];
                float morph = MorphReach(skin.sharedMesh);
                skin.localBounds = Reached(reach[i], skin, morph, Matrix4x4.identity);
                skin.updateWhenOffscreen = false;
                // A shared own reach is in the parent's space: into the part's own, by its node's
                // place under the parent.
                var into = !moved[i] && own[i] != null && own[i].Space != skin.transform
                    ? Matrix4x4.TRS(rests[i].position, rests[i].rotation, rests[i].scale).inverse
                    : Matrix4x4.identity;
                spaces[i] = Reached(own[i], skin, morph, into);
            }
            prep.spaces = spaces;
        }

        // Each clip posed at its samples in turn: a pose a step.
        static IEnumerable<object> Poses(Animation anim) {
            foreach (AnimationState state in anim) {
                var clip = state.clip;
                if (clip == null) continue;
                int steps = Mathf.Clamp(Mathf.CeilToInt(clip.length * ReachRate), 1, ReachSamples);
                for (int k = 0; k <= steps; k++) {
                    clip.SampleAnimation(anim.gameObject, clip.length * k / steps);
                    yield return null;
                }
            }
        }

        static (Vector3, Quaternion, Vector3) Local(Transform t) => (t.localPosition, t.localRotation, t.localScale);

        // Where a part's own reach is gathered: its parent's space, shared with its siblings, or
        // its own where it has no parent.
        static Transform OwnSpace(SkinnedMeshRenderer skin) => skin.transform.parent != null ? skin.transform.parent : skin.transform;

        /// <summary>
        /// Where a skin is drawn as its model stands, in world space: each vertex through the joints
        /// that carry it, as Unity skins it. The renderer's own transform takes no part in that, so
        /// the mesh's bounds in the renderer's space are no measure of a skin. Blender writes a rig
        /// scaled to size as a skin under an armature scaled to a third, its vertices already where
        /// they are drawn, and the renderer's scale counted the armature's twice: PrimoEden's wolf,
        /// drawn 0.91 m tall, measured 0.304 (18 Nov 2026). A mesh no joint carries is drawn where
        /// its renderer is.
        /// </summary>
        static Bounds DrawnBounds(SkinnedMeshRenderer skin) {
            var mesh = skin.sharedMesh;
            if (mesh == null) return new Bounds(skin.transform.position, Vector3.zero);
            var bones = skin.bones;
            var poses = mesh.bindposes;
            var weights = mesh.boneWeights;
            var vertices = mesh.vertices;
            if (bones == null || bones.Length == 0 || poses.Length < bones.Length || weights.Length != vertices.Length) {
                return Transformed(mesh.bounds, skin.transform.localToWorldMatrix);
            }
            var skinning = new Matrix4x4[bones.Length];
            var carries = new bool[bones.Length];
            for (int j = 0; j < bones.Length; j++) {
                if (bones[j] == null) continue;
                skinning[j] = bones[j].localToWorldMatrix * poses[j];
                carries[j] = true;
            }
            var bounds = new Bounds();
            bool any = false;
            for (int v = 0; v < vertices.Length; v++) {
                var w = weights[v];
                Vector3 sum = Vector3.zero;
                float total = 0;
                Carry(skinning, carries, w.boneIndex0, w.weight0, vertices[v], ref sum, ref total);
                Carry(skinning, carries, w.boneIndex1, w.weight1, vertices[v], ref sum, ref total);
                Carry(skinning, carries, w.boneIndex2, w.weight2, vertices[v], ref sum, ref total);
                Carry(skinning, carries, w.boneIndex3, w.weight3, vertices[v], ref sum, ref total);
                if (total <= 0) continue;
                var p = sum / total;
                if (any) bounds.Encapsulate(p);
                else {
                    bounds = new Bounds(p, Vector3.zero);
                    any = true;
                }
            }
            return any ? bounds : Transformed(mesh.bounds, skin.transform.localToWorldMatrix);
        }

        static void Carry(Matrix4x4[] skinning, bool[] carries, int bone, float weight, Vector3 vertex, ref Vector3 sum, ref float total) {
            if (weight <= 0 || bone < 0 || bone >= carries.Length || !carries[bone]) return;
            sum += weight * skinning[bone].MultiplyPoint3x4(vertex);
            total += weight;
        }

        // A box through a matrix, as the box round its eight corners.
        static Bounds Transformed(Bounds b, Matrix4x4 m) {
            var result = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero);
            Vector3 min = b.min, max = b.max;
            for (int c = 0; c < 8; c++) {
                result.Encapsulate(m.MultiplyPoint3x4(new Vector3((c & 1) == 0 ? min.x : max.x, (c & 2) == 0 ? min.y : max.y, (c & 4) == 0 ? min.z : max.z)));
            }
            return result;
        }

        // A reach with its margin, or the mesh's own bounds where no joint carries a vertex.
        static Bounds Reached(SkinReach reach, SkinnedMeshRenderer skin, float morph, Matrix4x4 into) {
            var b = reach != null && reach.Measured(out var reached) ? Transformed(reached, into) : (skin.sharedMesh != null ? skin.sharedMesh.bounds : new Bounds());
            b.Expand(b.size * (2 * ReachMargin) + Vector3.one * (2 * morph));
            return b;
        }

        // The box round the vertices each joint carries, in that joint's own space, or null for a
        // joint that carries none. Null for a mesh without joints (blend shapes alone).
        static Bounds?[] JointBounds(SkinnedMeshRenderer skin) {
            var mesh = skin.sharedMesh;
            var bones = skin.bones;
            if (mesh == null || bones == null || bones.Length == 0) return null;
            var poses = mesh.bindposes;
            var weights = mesh.boneWeights;
            var vertices = mesh.vertices;
            if (poses.Length < bones.Length || weights.Length != vertices.Length) return null;
            var boxes = new Bounds?[bones.Length];
            void Add(int bone, float weight, Vector3 vertex) {
                if (weight <= 0 || bone < 0 || bone >= boxes.Length) return;
                var p = poses[bone].MultiplyPoint3x4(vertex);
                if (boxes[bone] is Bounds b) {
                    b.Encapsulate(p);
                    boxes[bone] = b;
                } else boxes[bone] = new Bounds(p, Vector3.zero);
            }
            for (int v = 0; v < vertices.Length; v++) {
                var w = weights[v];
                Add(w.boneIndex0, w.weight0, vertices[v]);
                Add(w.boneIndex1, w.weight1, vertices[v]);
                Add(w.boneIndex2, w.weight2, vertices[v]);
                Add(w.boneIndex3, w.weight3, vertices[v]);
            }
            return boxes;
        }

        // Where joints carry the vertices they hold, gathered over the poses the clips are sampled
        // in, in one space (a root bone's, or a node's). One reach can gather several skins on the
        // same joints: each joint's box is the box round every vertex it holds in any of them, in
        // the joint's own space, which the bind poses put every skin's vertices in alike. What does
        // not change between poses is read once, at the first: the joints, and each box as its
        // eight corners.
        sealed class SkinReach {
            Transform _root;
            readonly List<Transform> _joints = new();
            readonly List<Bounds> _boxes = new();
            readonly Dictionary<Transform, int> _at = new();
            Vector3[] _corners; // eight per joint, once the first pose is gathered
            Vector3 _min, _max;
            bool _any;

            public Transform Space => _root;

            // One skin's reach, alone in its space.
            public static SkinReach Of(SkinnedMeshRenderer skin, Transform space) {
                var boxes = JointBounds(skin);
                if (boxes == null) return null;
                var reach = new SkinReach { _root = space };
                reach.Add(skin, boxes);
                return reach;
            }

            // The reach a space has in `reaches`, made the first time, with this skin's boxes
            // joined to it. Before its first pose only.
            public static SkinReach Join(Dictionary<Transform, SkinReach> reaches, Transform space, SkinnedMeshRenderer skin, Bounds?[] boxes) {
                if (!reaches.TryGetValue(space, out var reach)) reaches[space] = reach = new SkinReach { _root = space };
                reach.Add(skin, boxes);
                return reach;
            }

            void Add(SkinnedMeshRenderer skin, Bounds?[] boxes) {
                var bones = skin.bones;
                for (int j = 0; j < boxes.Length; j++) {
                    if (!(boxes[j] is Bounds box) || bones[j] == null) continue;
                    if (_at.TryGetValue(bones[j], out int at)) {
                        var b = _boxes[at];
                        b.Encapsulate(box);
                        _boxes[at] = b;
                    } else {
                        _at[bones[j]] = _joints.Count;
                        _joints.Add(bones[j]);
                        _boxes.Add(box);
                    }
                }
            }

            // Grows the reach by where the joints carry their boxes now.
            public void Grow() {
                if (_corners == null) {
                    _corners = new Vector3[_boxes.Count * 8];
                    for (int j = 0; j < _boxes.Count; j++) {
                        Vector3 min = _boxes[j].min, max = _boxes[j].max;
                        for (int c = 0; c < 8; c++) {
                            _corners[j * 8 + c] = new Vector3((c & 1) == 0 ? min.x : max.x, (c & 2) == 0 ? min.y : max.y, (c & 4) == 0 ? min.z : max.z);
                        }
                    }
                }
                ReachCorners += _corners.Length;
                var toRoot = _root.worldToLocalMatrix;
                for (int j = 0, c = 0; j < _joints.Count; j++, c += 8) {
                    var m = toRoot * _joints[j].localToWorldMatrix;
                    for (int k = c; k < c + 8; k++) {
                        var p = m.MultiplyPoint3x4(_corners[k]);
                        if (_any) {
                            _min = Vector3.Min(_min, p);
                            _max = Vector3.Max(_max, p);
                        } else {
                            _min = _max = p;
                            _any = true;
                        }
                    }
                }
            }

            public bool Measured(out Bounds bounds) {
                bounds = default;
                if (!_any) return false;
                bounds.SetMinMax(_min, _max);
                return true;
            }
        }

        // The furthest a blend shape moves any vertex, which no joint's box knows about.
        static float MorphReach(Mesh mesh) {
            if (mesh == null || mesh.blendShapeCount == 0) return 0;
            var deltas = new Vector3[mesh.vertexCount];
            float most = 0;
            for (int s = 0; s < mesh.blendShapeCount; s++) {
                for (int f = 0; f < mesh.GetBlendShapeFrameCount(s); f++) {
                    mesh.GetBlendShapeFrameVertices(s, f, deltas, null, null);
                    foreach (var d in deltas) most = Mathf.Max(most, d.magnitude);
                }
            }
            return most;
        }
    }
}
