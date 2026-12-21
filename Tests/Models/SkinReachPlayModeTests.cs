using System.Collections;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NUnit.Framework;
using OneJS.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace OneJS.Tests.Models {
    /// <summary>
    /// The fixed bounds a skinned model is given at load (ModelBridge.Skin.cs) are the ones the
    /// straightforward measure gives: every clip sampled at the same times, each joint's box
    /// carried through the joints' world matrices and gathered as Bounds. That measure is kept
    /// here, as it was written, and run on a spawned copy of each skinned fixture.
    /// </summary>
    public class SkinReachPlayModeTests {
        // On the CPU: it bakes the skinned renderer to measure its reach.
        [SetUp]
        public void OnTheCpu() => ModelBridge.GpuSkinning = false;

        [TearDown]
        public void StillOnTheCpu() => ModelBridge.GpuSkinning = false;


        // As in ModelBridge.Skin.cs.
        const float ReachRate = 30;
        const int ReachSamples = 240;
        const float ReachMargin = 0.1f;

        static string Fixture(string name, [CallerFilePath] string here = "") =>
            Path.Combine(Path.GetDirectoryName(here), "Fixtures~", name);

        static IEnumerator Load(string name, System.Action<int> done) {
            Task<int> task = ModelBridge.Load(Fixture(name));
            while (!task.IsCompleted) yield return null;
            Assert.That(task.Exception, Is.Null);
            done(task.Result);
        }

        [TearDown]
        public void Clean() => ModelBridge.DisposeAll();

        [UnityTest]
        public IEnumerator AModelsOwnClips_GiveTheMeasuredBounds() {
            int model = 0;
            yield return Load("reach.glb", m => model = m);
            AssertMeasured(model, 2);
        }

        [UnityTest]
        public IEnumerator AModelWithABlendShape_GivesTheMeasuredBounds() {
            int model = 0;
            yield return Load("skinned.glb", m => model = m);
            AssertMeasured(model, 1);
        }

        [UnityTest]
        public IEnumerator TakenClips_GiveTheMeasuredBounds() {
            int moves = 0, body = 0;
            yield return Load("reach.glb", m => moves = m);
            yield return Load("reach-body.glb", m => body = m);
            Assert.That(ModelBridge.TakeClips(body, moves), Is.EqualTo(""));
            AssertMeasured(body, 2);
        }

        // A budget spreads the import and the reach's samples over frames (ModelBridge.LoadBudget.cs),
        // and the bounds come out as they do in one go.
        [UnityTest]
        public IEnumerator ALoadUnderABudget_TakesMoreFrames_AndGivesTheMeasuredBounds() {
            int model = 0, whole = 0, budgeted = 0;
            int start = Time.frameCount;
            yield return Load("reach.glb", m => model = m);
            whole = Time.frameCount - start;
            ModelBridge.DisposeAll();

            ModelBridge.LoadBudget = 0.01f;
            start = Time.frameCount;
            yield return Load("reach.glb", m => model = m);
            budgeted = Time.frameCount - start;
            TestContext.WriteLine($"reach.glb in {whole} frames, and in {budgeted} under a 0.01 ms budget");
            Assert.That(budgeted, Is.GreaterThan(whole + 10), "a step a frame: the import's and each of the reach's samples");
            Assert.That(ModelBridge.LoadBudget, Is.EqualTo(0.01f));
            AssertMeasured(model, 2);
            ModelBridge.DisposeAll();
            Assert.That(ModelBridge.LoadBudget, Is.Zero, "a new scene starts with glTFast's own agent");
        }

        [Test]
        public void ALoadBudget_IsZeroOrMoreMilliseconds() {
            foreach (var bad in new[] { -1f, float.NaN, float.PositiveInfinity }) {
                Assert.Throws<System.ArgumentException>(() => ModelBridge.LoadBudget = bad, $"{bad}");
            }
            ModelBridge.LoadBudget = 4;
            Assert.That(ModelBridge.LoadBudget, Is.EqualTo(4f));
            ModelBridge.LoadBudget = 0;
        }

        // A model's parts are measured once a space, not once a part: parts.glb's 41 parts sit on
        // two joints that carry vertices, so a pose moves those two boxes' corners into each space
        // the parts are kept in (root bones, and parents for their own spaces), not each part's.
        // Measured a part at a time it moved 41 parts' boxes into two spaces each, 656 corners.
        [UnityTest]
        public IEnumerator ManyPartsOnOneSkeleton_CostOneReachASpace() {
            long poses = ModelBridge.ReachPoses, corners = ModelBridge.ReachCorners;
            int model = 0;
            yield return Load("parts.glb", m => model = m);
            poses = ModelBridge.ReachPoses - poses;
            corners = ModelBridge.ReachCorners - corners;
            Assert.That(poses, Is.GreaterThan(30), "Reach's poses were not gathered, so nothing was counted");
            TestContext.WriteLine($"{corners / poses} corners a pose over {poses} poses");
            const int joints = 2, mostSpaces = 6;
            Assert.That(corners / poses, Is.LessThanOrEqualTo(8 * joints * mostSpaces), "the parts were measured one at a time");
        }

        // What is drawn never leaves the bounds it is culled by: every part of a model of many parts,
        // at every pose of its clips sampled four times as often as the reach is, baked on the CPU,
        // lies inside its renderer's fixed bounds, and on the graphics card inside its part's.
        [UnityTest]
        public IEnumerator ManyParts_StayInsideTheirBounds_AtEveryPose() {
            foreach (var file in new[] { "parts.glb", "reach-parts.glb", "reach.glb" }) {
                int model = 0;
                yield return Load(file, m => model = m);
                var cpu = ModelBridge.ActorObject(ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false));
                var skins = cpu.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                Bounds[] onGpu = null;
                if (GpuSkins()) {
                    ModelBridge.GpuSkinning = true;
                    var gpu = ModelBridge.ActorObject(ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false));
                    ModelBridge.GpuSkinning = false;
                    var drawn = gpu.GetComponentsInChildren<MeshRenderer>(true);
                    if (drawn.Length == skins.Length) {
                        onGpu = new Bounds[drawn.Length];
                        for (int i = 0; i < drawn.Length; i++) onGpu[i] = drawn[i].localBounds;
                    }
                }
                var anim = cpu.GetComponentInChildren<Animation>(true);
                Assert.That(anim, Is.Not.Null, $"{file} has no clips");
                var baked = new Mesh();
                int checkedPoses = 0;
                foreach (AnimationState state in anim) {
                    var clip = state.clip;
                    int steps = Mathf.CeilToInt(clip.length * ReachRate * 4);
                    for (int k = 0; k <= steps; k++) {
                        clip.SampleAnimation(anim.gameObject, clip.length * k / steps);
                        checkedPoses++;
                        for (int i = 0; i < skins.Length; i++) {
                            var skin = skins[i];
                            skin.BakeMesh(baked, true);
                            var root = skin.rootBone != null ? skin.rootBone : skin.transform;
                            var toRoot = root.worldToLocalMatrix * skin.transform.localToWorldMatrix;
                            foreach (var v in baked.vertices) {
                                var p = toRoot.MultiplyPoint3x4(v);
                                if (!Inside(skin.localBounds, p)) Assert.Fail($"{file} {skin.name} culled by its root bone's bounds at {clip.name} {k}/{steps}: {p:F4} outside {skin.localBounds.min:F4}..{skin.localBounds.max:F4}");
                                if (onGpu != null && !Inside(onGpu[i], v)) Assert.Fail($"{file} {skin.name} culled by its own bounds on the graphics card at {clip.name} {k}/{steps}: {v:F4} outside {onGpu[i].min:F4}..{onGpu[i].max:F4}");
                            }
                        }
                    }
                }
                Object.Destroy(baked);
                Assert.That(checkedPoses, Is.GreaterThan(100), $"{file}: too few poses checked");
                ModelBridge.DisposeAll();
            }
        }

        static bool GpuSkins() => UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null && SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat);

        static bool Inside(Bounds b, Vector3 p) {
            b.Expand(1e-4f * Mathf.Max(1, b.size.magnitude));
            return b.Contains(p);
        }

        static void AssertMeasured(int model, int clips) {
            var go = ModelBridge.ActorObject(ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false));
            var skins = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            Assert.That(skins.Length, Is.GreaterThan(0));
            var given = new Bounds[skins.Length];
            for (int i = 0; i < skins.Length; i++) given[i] = skins[i].localBounds;
            var anim = go.GetComponentInChildren<Animation>(true);
            int sampled = 0;
            if (anim != null) foreach (AnimationState state in anim) if (state.clip != null) sampled++;
            Assert.That(sampled, Is.EqualTo(clips), "the fixture's clips");

            var measured = Measure(skins, anim);
            for (int i = 0; i < skins.Length; i++) {
                AssertNear(given[i].min, measured[i].min, $"{skins[i].name} min");
                AssertNear(given[i].max, measured[i].max, $"{skins[i].name} max");
            }
        }

        static void AssertNear(Vector3 a, Vector3 b, string what) {
            float tolerance = 1e-5f * Mathf.Max(1, b.magnitude);
            Assert.That(Vector3.Distance(a, b), Is.LessThanOrEqualTo(tolerance), $"{what}: given {a:F6}, measured {b:F6}");
        }

        // The measure as it was first written: Bounds? per skin, the joints and the root read on
        // every pose.
        static Bounds[] Measure(SkinnedMeshRenderer[] skins, Animation anim) {
            var parts = new Bounds?[skins.Length][];
            var reach = new Bounds?[skins.Length];
            for (int i = 0; i < skins.Length; i++) parts[i] = JointBounds(skins[i]);
            void Grow() {
                for (int i = 0; i < skins.Length; i++) Reach(skins[i], parts[i], ref reach[i]);
            }
            Grow();
            if (anim != null) {
                var transforms = anim.GetComponentsInChildren<Transform>(true);
                var rest = new (Vector3, Quaternion, Vector3)[transforms.Length];
                for (int i = 0; i < transforms.Length; i++) rest[i] = (transforms[i].localPosition, transforms[i].localRotation, transforms[i].localScale);
                foreach (AnimationState state in anim) {
                    var clip = state.clip;
                    if (clip == null) continue;
                    int steps = Mathf.Clamp(Mathf.CeilToInt(clip.length * ReachRate), 1, ReachSamples);
                    for (int k = 0; k <= steps; k++) {
                        clip.SampleAnimation(anim.gameObject, clip.length * k / steps);
                        Grow();
                    }
                }
                for (int i = 0; i < transforms.Length; i++) {
                    (transforms[i].localPosition, transforms[i].localRotation, transforms[i].localScale) = rest[i];
                }
            }
            var result = new Bounds[skins.Length];
            for (int i = 0; i < skins.Length; i++) {
                var skin = skins[i];
                var b = reach[i] ?? (skin.sharedMesh != null ? skin.sharedMesh.bounds : new Bounds());
                b.Expand(b.size * (2 * ReachMargin) + Vector3.one * (2 * MorphReach(skin.sharedMesh)));
                result[i] = b;
            }
            return result;
        }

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

        static void Reach(SkinnedMeshRenderer skin, Bounds?[] boxes, ref Bounds? reach) {
            if (boxes == null) return;
            var root = skin.rootBone != null ? skin.rootBone : skin.transform;
            var toRoot = root.worldToLocalMatrix;
            var bones = skin.bones;
            for (int j = 0; j < boxes.Length; j++) {
                if (!(boxes[j] is Bounds box) || bones[j] == null) continue;
                var m = toRoot * bones[j].localToWorldMatrix;
                Vector3 min = box.min, max = box.max;
                for (int c = 0; c < 8; c++) {
                    var corner = m.MultiplyPoint3x4(new Vector3((c & 1) == 0 ? min.x : max.x, (c & 2) == 0 ? min.y : max.y, (c & 4) == 0 ? min.z : max.z));
                    if (reach is Bounds b) {
                        b.Encapsulate(corner);
                        reach = b;
                    } else reach = new Bounds(corner, Vector3.zero);
                }
            }
        }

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
