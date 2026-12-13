using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NUnit.Framework;
using OneJS.Models;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.TestTools;

namespace OneJS.Tests.Models {
    /// <summary>
    /// A dressed actor's shown skinned parts drawn as one SkinnedMeshRenderer
    /// (ModelBridge.SkinMerge.cs): one submesh and material a part, in the parts' order, the
    /// same bounds and the same vertices posed, merged again whenever a part is shown or hidden,
    /// and one mesh for every actor showing the same parts. The fixture is dress.glb: five parts
    /// on a rig of two joints, Coat with two materials, Cape bound through a second skin that
    /// lists the joints the other way round. twins.glb has two joints named `hand`.
    /// </summary>
    public class SkinMergePlayModeTests {
        static readonly string[] AllParts = { "Body", "Hat", "Coat", "Boots", "Cape" };

        int _budget;

        [SetUp]
        public void OnTheCpu() {
            ModelBridge.GpuSkinning = false;
            _budget = ModelBridge.MergeVerticesPerFrame;
        }

        RenderTexture _screen;
        Texture2D _red;
        Material _glass;
        AtLateUpdate _late;

        // Runs `act` once, in the next LateUpdate.
        sealed class AtLateUpdate : MonoBehaviour {
            public System.Action act;

            void LateUpdate() {
                var now = act;
                act = null;
                now?.Invoke();
            }
        }

        [TearDown]
        public void Clean() {
            ModelBridge.DisposeAll();
            ModelBridge.GpuSkinning = false;
            ModelBridge.MergeVerticesPerFrame = _budget;
            if (_screen != null) Object.Destroy(_screen);
            if (_red != null) Object.Destroy(_red);
            if (_glass != null) Object.Destroy(_glass);
            _screen = null;
            _red = null;
            _glass = null;
            if (_late != null) Object.Destroy(_late.gameObject);
            _late = null;
        }

        static string Fixture(string file, [CallerFilePath] string here = "") =>
            Path.Combine(Path.GetDirectoryName(here), "Fixtures~", file);

        static IEnumerator Load(System.Action<int> done, string file = "dress.glb") {
            Task<int> task = ModelBridge.Load(Fixture(file));
            while (!task.IsCompleted) yield return null;
            Assert.That(task.Exception, Is.Null);
            done(task.Result);
        }

        void Screen() {
            ModelBridge.SetCamera(0, 1, -10, 0, 1, 0, 60);
            ModelBridge.SetSun(false, 0, -1, 1, 1, 1, 1, 1, false);
            _screen = new RenderTexture(320, 180, 24);
            ModelBridge.SceneCamera.targetTexture = _screen;
        }

        // Frames, each drawn, then more until no actor waits for its parts to be merged: a mesh
        // still to be made can wait a frame for another (MergeBudgetMs).
        static IEnumerator Draw(int frames = 2) {
            for (int i = 0; i < frames || ModelBridge.ActorsToDress > 0; i++) {
                Assert.That(i, Is.LessThan(30), "actors still wait to be dressed after 30 frames");
                yield return null;
                ModelBridge.SceneCamera.Render();
            }
        }

        // A part as it drew on its own: its materials, its bounds and its vertices where they are posed.
        sealed class Seen {
            public Material[] materials;
            public Bounds bounds;
            public Vector3[] vertices;
        }

        static Vector3[] Posed(SkinnedMeshRenderer skin) {
            var baked = new Mesh();
            skin.BakeMesh(baked, true);
            var m = skin.transform.localToWorldMatrix;
            var posed = baked.vertices.Select(v => m.MultiplyPoint3x4(v)).ToArray();
            Object.Destroy(baked);
            return posed;
        }

        static SkinnedMeshRenderer[] Skins(int actor) =>
            ModelBridge.ActorObject(actor).GetComponentsInChildren<SkinnedMeshRenderer>(true);

        static SkinnedMeshRenderer[] Drawn(int actor) =>
            Skins(actor).Where(skin => skin.enabled && !skin.forceRenderingOff && skin.gameObject.activeInHierarchy).ToArray();

        static string[] DrawnMaterials(int actor) =>
            Drawn(actor).SelectMany(skin => skin.sharedMaterials).Select(material => material.name).OrderBy(name => name).ToArray();

        static SkinnedMeshRenderer Part(int actor, string part) => Skins(actor).Single(skin => skin.name == part);

        static Dictionary<string, Seen> Look(int actor) =>
            Skins(actor).ToDictionary(skin => skin.name, skin => new Seen {
                materials = skin.sharedMaterials, bounds = skin.bounds, vertices = Posed(skin),
            });

        // The actor draws `shown` as one renderer, exactly as those parts drew apart.
        static void DrawsAsOne(int actor, Dictionary<string, Seen> apart, params string[] shown) {
            var drawn = Drawn(actor);
            Assert.That(drawn.Length, Is.EqualTo(1),
                $"showing {string.Join(", ", shown)}, it drew {drawn.Length} skinned renderers: {string.Join(", ", drawn.Select(skin => skin.name))}");
            var one = drawn[0];
            Assert.That(one.sharedMaterials, Is.EqualTo(shown.SelectMany(part => apart[part].materials).ToArray()),
                "a submesh and material a part, in the parts' order");
            Assert.That(one.sharedMesh.subMeshCount, Is.EqualTo(one.sharedMaterials.Length));
            var bounds = apart[shown[0]].bounds;
            foreach (var part in shown.Skip(1)) bounds.Encapsulate(apart[part].bounds);
            Assert.That(Vector3.Distance(one.bounds.min, bounds.min), Is.LessThan(1e-4f), $"bounds {one.bounds} against {bounds}");
            Assert.That(Vector3.Distance(one.bounds.max, bounds.max), Is.LessThan(1e-4f), $"bounds {one.bounds} against {bounds}");
            var expected = shown.SelectMany(part => apart[part].vertices).ToArray();
            var posed = Posed(one);
            Assert.That(posed.Length, Is.EqualTo(expected.Length));
            for (int v = 0; v < posed.Length; v++) {
                Assert.That(Vector3.Distance(posed[v], expected[v]), Is.LessThan(1e-4f), $"vertex {v} is drawn at {posed[v]}, and was at {expected[v]}");
            }
        }

        // Spawned, held in a pose that moves the arm, and read part by part before anything is hidden.
        IEnumerator Dressed(int model, float x, System.Action<int, Dictionary<string, Seen>> done) {
            int actor = ModelBridge.Spawn(model, x, 0, 0, 0, 1, false, false);
            Assert.That(ModelBridge.Play(actor, "Reach", false, 0), Is.True);
            ModelBridge.SetSpeed(actor, 0);
            var anim = ModelBridge.ActorObject(actor).GetComponentInChildren<Animation>(true);
            anim["Reach"].time = 0.5f;
            anim.Sample();
            yield return Draw();
            Assert.That(Skins(actor).Select(skin => skin.name), Is.EqualTo(AllParts));
            done(actor, Look(actor));
        }

        [UnityTest]
        public IEnumerator ShownParts_DrawAsOneSkinnedRenderer_AndMergeAgainWhenShownOrHidden() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = 0;
            Dictionary<string, Seen> apart = null;
            yield return Dressed(model, 0, (a, look) => (actor, apart) = (a, look));

            Assert.That(ModelBridge.ShowPart(actor, "Boots", false), Is.True);
            yield return Draw();
            DrawsAsOne(actor, apart, "Body", "Hat", "Coat", "Cape");

            Assert.That(ModelBridge.ShowPart(actor, "Boots", true), Is.True);
            Assert.That(ModelBridge.ShowPart(actor, "Hat", false), Is.True);
            yield return Draw();
            DrawsAsOne(actor, apart, "Body", "Coat", "Boots", "Cape");

            // Hiding the part whose renderer draws the rest.
            Assert.That(ModelBridge.ShowPart(actor, "Body", false), Is.True);
            yield return Draw();
            DrawsAsOne(actor, apart, "Coat", "Boots", "Cape");

            foreach (var part in new[] { "Boots", "Cape" }) ModelBridge.ShowPart(actor, part, false);
            yield return Draw();
            DrawsAsOne(actor, apart, "Coat");
            Assert.That(Drawn(actor)[0].name, Is.EqualTo("Coat"), "one part shown draws as itself");

            foreach (var part in AllParts) ModelBridge.ShowPart(actor, part, true);
            yield return Draw();
            DrawsAsOne(actor, apart, AllParts);

            foreach (var part in AllParts) ModelBridge.ShowPart(actor, part, false);
            yield return Draw();
            Assert.That(Drawn(actor), Is.Empty, "with every part hidden nothing is drawn");
        }

        [UnityTest]
        public IEnumerator AMergedActor_KeepsPlayingItsClip() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            ModelBridge.ShowPart(actor, "Boots", false);
            yield return Draw();
            Assert.That(Drawn(actor).Length, Is.EqualTo(1));
            Assert.That(ModelBridge.Play(actor, "Reach", true, 0), Is.True);
            yield return Draw();
            float before = Posed(Drawn(actor)[0]).Max(v => Mathf.Abs(v.x));
            float waited = Time.time + 0.3f;
            while (Time.time < waited) yield return Draw(1);
            float after = Posed(Drawn(actor)[0]).Max(v => Mathf.Abs(v.x));
            Assert.That(after, Is.Not.EqualTo(before).Within(0.05f), "the merged renderer is still sampled, so the arm moves");
        }

        [UnityTest]
        public IEnumerator ActorsShowingTheSameParts_ShareOneMesh_AndItGoesWithTheLast() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int a = ModelBridge.Spawn(model, -2, 0, 0, 0, 1, false, false);
            int b = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            int c = ModelBridge.Spawn(model, 2, 0, 0, 0, 1, false, false);
            ModelBridge.ShowPart(a, "Hat", false);
            ModelBridge.ShowPart(b, "Hat", false);
            ModelBridge.ShowPart(c, "Cape", false);
            yield return Draw();
            Assert.That(Drawn(a).Length, Is.EqualTo(1));
            Assert.That(Drawn(b).Length, Is.EqualTo(1));
            Assert.That(Drawn(c).Length, Is.EqualTo(1));
            var shared = Drawn(a)[0].sharedMesh;
            Assert.That(Drawn(b)[0].sharedMesh, Is.SameAs(shared), "the same parts shown, one mesh");
            Assert.That(Drawn(c)[0].sharedMesh, Is.Not.SameAs(shared));
            var other = Drawn(c)[0].sharedMesh;

            ModelBridge.Destroy(a);
            yield return Draw();
            Assert.That(shared != null, Is.True, "b still draws it");
            ModelBridge.Destroy(b);
            ModelBridge.ShowPart(c, "Cape", true);
            yield return Draw();
            Assert.That(shared == null, Is.True, "the last actor showing those parts let it go");
            Assert.That(other == null, Is.True, "and c, dressed again, let go of the mesh it no longer draws");
        }

        [UnityTest]
        public IEnumerator APictureOnAPartsMaterial_DrawsOnItsSubmesh() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            _red = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            int actor = 0;
            Dictionary<string, Seen> apart = null;
            yield return Dressed(model, 0, (a, look) => (actor, apart) = (a, look));
            ModelBridge.ShowPart(actor, "Boots", false);
            yield return Draw();

            Assert.That(ModelBridge.SetMaterialTexture(actor, _red, "felt"), Is.EqualTo(""));
            yield return Draw();
            var shown = new[] { "Body", "Hat", "Coat", "Cape" };
            var drawn = Drawn(actor);
            Assert.That(drawn.Length, Is.EqualTo(1));
            var materials = drawn[0].sharedMaterials;
            var own = shown.SelectMany(part => apart[part].materials).ToArray();
            int felt = System.Array.FindIndex(own, m => m.name == "felt");
            Assert.That(materials[felt], Is.Not.SameAs(own[felt]), "the hat's submesh wears the picture");
            Assert.That(materials[felt].GetTexture("_BaseMap"), Is.Not.SameAs(own[felt].GetTexture("_BaseMap")));
            for (int k = 0; k < own.Length; k++) {
                if (k != felt) Assert.That(materials[k], Is.SameAs(own[k]), $"submesh {k} keeps its own material");
            }

            // Hidden and shown again, the hat still wears it.
            ModelBridge.ShowPart(actor, "Hat", false);
            yield return Draw();
            ModelBridge.ShowPart(actor, "Hat", true);
            yield return Draw();
            Assert.That(Drawn(actor)[0].sharedMaterials[felt], Is.SameAs(materials[felt]));

            Assert.That(ModelBridge.SetMaterialTexture(actor, null, "felt"), Is.EqualTo(""));
            yield return Draw();
            Assert.That(Drawn(actor)[0].sharedMaterials, Is.EqualTo(own), "null gives every submesh its own material back");
        }

        [UnityTest]
        public IEnumerator WhatIsAttached_StaysARendererOfItsOwn() {
            int model = 0, hat = 0;
            yield return Load(m => model = m);
            yield return Load(m => hat = m, "reach.glb");
            Screen();
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            int held = ModelBridge.Spawn(hat, 0, 0, 0, 0, 0.25f, false, false);
            Assert.That(ModelBridge.Attach(held, actor, "arm", 0, 1, 0, 0, 0, 0, 0.25f), Is.EqualTo(""));
            var carried = ModelBridge.ActorObject(held).GetComponentInChildren<SkinnedMeshRenderer>(true);
            var carriedMesh = carried.sharedMesh;
            ModelBridge.ShowPart(actor, "Boots", false);
            yield return Draw();
            var own = Drawn(actor).Where(skin => skin != carried).ToArray();
            Assert.That(own.Length, Is.EqualTo(1), "the actor's own parts draw as one");
            Assert.That(carried.enabled, Is.True, "what it carries is drawn");
            Assert.That(carried.sharedMesh, Is.SameAs(carriedMesh), "as its own mesh");
        }

        [UnityTest]
        public IEnumerator APartOnAnInactiveObject_StaysOutOfTheMerge_AsItWas() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int a = 0, b = 0;
            Dictionary<string, Seen> lookA = null, lookB = null;
            yield return Dressed(model, -2, (actor, look) => (a, lookA) = (actor, look));
            yield return Dressed(model, 2, (actor, look) => (b, lookB) = (actor, look));
            // On a, a part another's renderer would draw; on b, the part whose renderer would draw the rest.
            var hat = Part(a, "Hat");
            var body = Part(b, "Body");
            var hatMesh = hat.sharedMesh;
            var bodyMesh = body.sharedMesh;
            hat.gameObject.SetActive(false);
            body.gameObject.SetActive(false);
            ModelBridge.ShowPart(a, "Boots", false);
            ModelBridge.ShowPart(b, "Boots", false);
            yield return Draw();
            DrawsAsOne(a, lookA, "Body", "Coat", "Cape");
            DrawsAsOne(b, lookB, "Hat", "Coat", "Cape");
            Assert.That(hat.gameObject.activeSelf || body.gameObject.activeSelf, Is.False, "both stay inactive");
            Assert.That(hat.enabled && body.enabled, Is.True, "and as they were");
            Assert.That(hat.sharedMesh, Is.SameAs(hatMesh));
            Assert.That(body.sharedMesh, Is.SameAs(bodyMesh));
        }

        [UnityTest]
        public IEnumerator ActorsDressedAgain_DrawWhatTheyShow_TheNextFrame_WhileTheirMeshesWait() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            var actors = new int[4];
            var looks = new Dictionary<string, Seen>[4];
            for (int i = 0; i < actors.Length; i++) {
                int at = i;
                yield return Dressed(model, -3 + 2 * at, (actor, look) => (actors[at], looks[at]) = (actor, look));
            }
            foreach (var actor in actors) ModelBridge.ShowPart(actor, "Boots", false);
            yield return Draw();
            foreach (var actor in actors) Assert.That(Drawn(actor).Length, Is.EqualTo(1));

            // One actor dressed a frame, so three of four wait for theirs.
            ModelBridge.MergeVerticesPerFrame = 1;
            foreach (var actor in actors) {
                ModelBridge.ShowPart(actor, "Boots", true);
                ModelBridge.ShowPart(actor, "Hat", false);
            }
            yield return null;
            ModelBridge.SceneCamera.Render();
            Assert.That(ModelBridge.ActorsToDress, Is.GreaterThan(0), "some actors still wait for their meshes");
            var shown = new[] { "Body", "Coat", "Boots", "Cape" };
            for (int i = 0; i < actors.Length; i++) {
                Assert.That(Drawn(actors[i]).SelectMany(skin => skin.sharedMaterials), Is.EqualTo(shown.SelectMany(part => looks[i][part].materials)),
                    $"actor {i} draws what it shows, merged or apart");
            }
            yield return Draw();
            for (int i = 0; i < actors.Length; i++) DrawsAsOne(actors[i], looks[i], shown);
        }

        [UnityTest]
        public IEnumerator PartsDrawnDifferently_KeepRenderersOfTheirOwn() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = 0;
            Dictionary<string, Seen> apart = null;
            yield return Dressed(model, 0, (a, look) => (actor, apart) = (a, look));
            // Skinned with fewer joints a vertex, lit by other lights, and seen through.
            var hat = Part(actor, "Hat");
            var cape = Part(actor, "Cape");
            var boots = Part(actor, "Boots");
            hat.quality = SkinQuality.Bone1;
            cape.renderingLayerMask = Part(actor, "Body").renderingLayerMask == 2u ? 4u : 2u;
            _glass = new Material(boots.sharedMaterial) { name = "glass", renderQueue = 3000 };
            boots.sharedMaterial = _glass;
            var own = new[] { hat, cape, boots }.ToDictionary(skin => skin, skin => skin.sharedMesh);
            ModelBridge.ShowPart(actor, "Body", false);
            ModelBridge.ShowPart(actor, "Body", true);
            yield return Draw();
            var drawn = Drawn(actor);
            Assert.That(drawn.Select(skin => skin.name), Is.EqualTo(new[] { "Body", "Hat", "Boots", "Cape" }), "Coat drawn with Body, the rest apart");
            Assert.That(drawn[0].sharedMaterials, Is.EqualTo(apart["Body"].materials.Concat(apart["Coat"].materials)));
            foreach (var (skin, mesh) in own) Assert.That(skin.sharedMesh, Is.SameAs(mesh), $"{skin.name} draws its own mesh");
            Assert.That(hat.quality, Is.EqualTo(SkinQuality.Bone1));
            Assert.That(boots.sharedMaterial, Is.SameAs(_glass));
        }

        [UnityTest]
        public IEnumerator AnActorAttachedAfterDressing_HangsOnTheJointItWouldHaveBefore() {
            int model = 0, carried = 0;
            yield return Load(m => model = m, "twins.glb");
            yield return Load(m => carried = m, "reach.glb");
            Screen();
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            var first = ModelBridge.ActorObject(actor).GetComponentsInChildren<Transform>(true)
                .Single(t => t.name == "hand" && t.parent.name == "root");
            ModelBridge.ShowPart(actor, "Left", false);
            yield return Draw();
            Assert.That(Drawn(actor).Select(skin => skin.name), Is.EqualTo(new[] { "Head" }), "Head and Right draw as one");
            int held = ModelBridge.Spawn(carried, 0, 0, 0, 0, 0.25f, false, false);
            Assert.That(ModelBridge.Attach(held, actor, "hand", 0, 0, 0, 0, 0, 0, 0.25f), Is.EqualTo(""));
            Assert.That(ModelBridge.ActorObject(held).transform.parent, Is.SameAs(first),
                "the first hand its parts name in their order, as before they were merged");
        }

        // The camera square on, 20 pixels a metre, so an actor at x = -2 is drawn 80 pixels left of one at x = 2.
        void SquareScreen() {
            if (_screen != null) Object.Destroy(_screen);
            Screen();
            ModelBridge.SceneCamera.orthographic = true;
            ModelBridge.SceneCamera.orthographicSize = 4.5f;
        }

        // The camera sees the actor at x = -2 as it sees the one at x = 2, and sees something of it. In
        // the pose they are held in, each is drawn over 50 pixels from 5 left of where it stands, so
        // pixels 60 to 140 hold the first and nothing of the second.
        void SeenAlike(string when) {
            ModelBridge.SceneCamera.Render();
            var was = RenderTexture.active;
            RenderTexture.active = _screen;
            int w = _screen.width, h = _screen.height;
            var shot = new Texture2D(w, h, TextureFormat.RGBA32, false);
            shot.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            RenderTexture.active = was;
            var pixels = shot.GetPixels32();
            Object.Destroy(shot);
            var back = pixels[0];
            int drawn = 0, differ = 0;
            for (int y = 0; y < h; y++) {
                for (int x = 60; x < 140; x++) {
                    Color32 left = pixels[y * w + x], right = pixels[y * w + x + 80];
                    if (!Alike(right, back)) drawn++;
                    if (!Alike(left, right)) differ++;
                }
            }
            Assert.That(drawn, Is.GreaterThan(0), $"{when}: the camera sees nothing of the actor drawn apart");
            Assert.That(differ, Is.LessThanOrEqualTo(drawn / 50), $"{when}: {differ} of {drawn} pixels differ from the actor drawn apart");
        }

        static bool Alike(Color32 a, Color32 b) => Mathf.Abs(a.r - b.r) <= 8 && Mathf.Abs(a.g - b.g) <= 8 && Mathf.Abs(a.b - b.b) <= 8;

        // Two actors in a pose showing Body and Hat, at x = -2 and x = 2: the first through ShowPart,
        // so merged, the second never, its other parts switched off by hand. `before` runs on each first.
        IEnumerator Pair(System.Action<int, int> done, System.Action<int> before = null) {
            int model = 0, merged = 0, apart = 0;
            yield return Load(m => model = m);
            yield return Dressed(model, -2, (a, _) => merged = a);
            yield return Dressed(model, 2, (a, _) => apart = a);
            before?.Invoke(merged);
            before?.Invoke(apart);
            foreach (var part in new[] { "Coat", "Boots", "Cape" }) {
                ModelBridge.ShowPart(merged, part, false);
                Part(apart, part).enabled = false;
            }
            yield return Draw();
            done(merged, apart);
        }

        // Body and Hat merged, then `change` on both actors with no ShowPart: the next frame the camera
        // sees the merged one as the one never merged, and it draws the same materials. Then `undo`, the
        // same again, and the merged one stays drawn apart.
        IEnumerator Watched(System.Action<int> change, System.Action<int> undo = null, System.Action<int> before = null) {
            SquareScreen();
            int merged = 0, apart = 0;
            yield return Pair((a, b) => (merged, apart) = (a, b), before);
            Assert.That(Drawn(merged).Select(skin => skin.name), Is.EqualTo(new[] { "Body" }), "Body and Hat draw as one");
            SeenAlike("merged");
            change(merged);
            change(apart);
            yield return null;
            SeenAlike("the next frame");
            Assert.That(DrawnMaterials(merged), Is.EqualTo(DrawnMaterials(apart)), "it draws the materials it would apart");
            if (undo == null) yield break;
            undo(merged);
            undo(apart);
            yield return null;
            SeenAlike("put back");
            Assert.That(DrawnMaterials(merged), Is.EqualTo(DrawnMaterials(apart)));
            Assert.That(Drawn(merged).Length, Is.EqualTo(2), "and it stays drawn apart");
        }

        [UnityTest]
        public IEnumerator AMergedPartSwitchedOff_IsDrawnApart_TheNextFrame() =>
            Watched(a => Part(a, "Hat").gameObject.SetActive(false), a => Part(a, "Hat").gameObject.SetActive(true));

        [UnityTest]
        public IEnumerator ThePartDrawingTheMerge_SwitchedOff_LeavesTheOthersDrawn() =>
            Watched(a => Part(a, "Body").gameObject.SetActive(false), a => Part(a, "Body").gameObject.SetActive(true));

        [UnityTest]
        public IEnumerator AMergedPartsParent_SwitchedOff_HidesItAlone() =>
            Watched(a => Part(a, "Hat").transform.parent.gameObject.SetActive(false),
                a => Part(a, "Hat").transform.parent.gameObject.SetActive(true),
                a => {
                    var hat = Part(a, "Hat").transform;
                    var brim = new GameObject("Brim").transform;
                    brim.SetParent(hat.parent, false);
                    hat.SetParent(brim, true);
                });

        // Plays on `actor`, over the clip it holds, a legacy clip holding `property` of `part`'s renderer at `value`.
        static void Clip(int actor, string part, string property, float value) {
            var anim = ModelBridge.ActorObject(actor).GetComponentInChildren<Animation>(true);
            var t = Part(actor, part).transform;
            var path = t.name;
            for (t = t.parent; t != anim.transform; t = t.parent) path = $"{t.name}/{path}";
            var clip = new AnimationClip { legacy = true, wrapMode = WrapMode.ClampForever };
            clip.SetCurve(path, typeof(SkinnedMeshRenderer), property, AnimationCurve.Constant(0, 1, value));
            anim.AddClip(clip, property);
            anim[property].layer = 1;
            anim.Play(property, PlayMode.StopSameLayer);
        }

        [UnityTest]
        public IEnumerator AClipSwitchingOffTheRendererDrawingTheMerge_LeavesTheOthersDrawn() =>
            Watched(a => Clip(a, "Body", "m_Enabled", 0));

        [UnityTest]
        public IEnumerator AClipSwitchingOffAMergedPartsRenderer_HidesIt() =>
            Watched(a => Clip(a, "Hat", "m_Enabled", 0));

        // A clip switches Body's renderer off, and later in the same frame another part is shown.
        [UnityTest]
        public IEnumerator AClipsChange_ThenAPartShown_InOneFrame_KeepsTheClipsChange() {
            _late = new GameObject("late").AddComponent<AtLateUpdate>();
            SquareScreen();
            int merged = 0, apart = 0;
            yield return Pair((a, b) => (merged, apart) = (a, b));
            SeenAlike("merged");
            Clip(merged, "Body", "m_Enabled", 0);
            Clip(apart, "Body", "m_Enabled", 0);
            _late.act = () => {
                ModelBridge.ShowPart(merged, "Coat", true);
                Part(apart, "Coat").enabled = true;
            };
            yield return null;
            Assert.That(_late.act, Is.Null, "Coat was shown in LateUpdate");
            SeenAlike("the next frame");
            Assert.That(DrawnMaterials(merged), Is.EqualTo(DrawnMaterials(apart)), "it draws the materials it would apart");
        }

        // So the merge hides the parts it draws through another's renderer with forceRenderingOff,
        // and a renderer's enabled stays whatever ShowPart, a clip or a cart last made it.
        [UnityTest]
        public IEnumerator AClipWritesARenderersEnabled_ButNotItsForceRenderingOff() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int a = ModelBridge.Spawn(model, -1, 0, 0, 0, 1, false, false);
            int b = ModelBridge.Spawn(model, 1, 0, 0, 0, 1, false, false);
            Clip(a, "Hat", "m_Enabled", 0);
            Clip(b, "Hat", "m_ForceRenderingOff", 1);
            yield return Draw();
            Assert.That(Part(a, "Hat").enabled, Is.False, "a clip writes a renderer's enabled");
            Assert.That(Part(b, "Hat").forceRenderingOff, Is.False, "and cannot write its forceRenderingOff");
        }

        [UnityTest]
        public IEnumerator PartsOnOtherLayers_KeepRenderersOfTheirOwn_ForEitherCamera() {
            SquareScreen();
            int merged = 0, apart = 0;
            yield return Pair((a, b) => (merged, apart) = (a, b), a => Part(a, "Hat").gameObject.layer = 9);
            Assert.That(Drawn(merged).Select(skin => skin.name), Is.EqualTo(new[] { "Body", "Hat" }), "Hat drawn by its own renderer");
            ModelBridge.SceneCamera.cullingMask = ~(1 << 9);
            SeenAlike("Hat's layer culled");
            ModelBridge.SceneCamera.cullingMask = 1 << 9;
            SeenAlike("only Hat's layer drawn");
        }

        [UnityTest]
        public IEnumerator PartsNotRendered_KeepRenderersOfTheirOwn() {
            foreach (var part in new[] { "Hat", "Body" }) {
                SquareScreen();
                int merged = 0, apart = 0;
                yield return Pair((a, b) => (merged, apart) = (a, b), a => Part(a, part).forceRenderingOff = true);
                Assert.That(Part(merged, part).sharedMesh, Is.SameAs(Part(apart, part).sharedMesh), $"{part} keeps its own mesh");
                SeenAlike($"{part} not rendered");
                Assert.That(DrawnMaterials(merged), Is.EqualTo(DrawnMaterials(apart)));
                ModelBridge.DisposeAll();
            }
        }

        // Legacy Animation writes in PreLateUpdate, before the step that dresses actors, which runs in
        // PostLateUpdate before Unity skins the frame: so a clip's writes are seen the frame they are made.
        [UnityTest]
        public IEnumerator TheDressingStep_RunsAfterLegacyAnimation_AndBeforeSkinning() {
            int model = 0;
            yield return Load(m => model = m);
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            ModelBridge.ShowPart(actor, "Hat", false);
            var loop = PlayerLoop.GetCurrentPlayerLoop().subSystemList;
            var phases = loop.Select(phase => phase.type).ToList();
            int pre = phases.IndexOf(typeof(PreLateUpdate)), post = phases.IndexOf(typeof(PostLateUpdate));
            Assert.That(pre, Is.GreaterThanOrEqualTo(0).And.LessThan(post));
            Assert.That(loop[pre].subSystemList.Select(step => step.type), Contains.Item(typeof(PreLateUpdate.LegacyAnimationUpdate)));
            var steps = loop[post].subSystemList.Select(step => step.type.Name).ToList();
            int dress = steps.IndexOf("DressSkins"), skinning = steps.IndexOf(nameof(PostLateUpdate.UpdateAllSkinnedMeshes));
            Assert.That(dress, Is.GreaterThanOrEqualTo(0).And.LessThan(skinning));
        }
    }
}
