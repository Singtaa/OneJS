using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NUnit.Framework;
using OneJS.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace OneJS.Tests.Models {
    /// <summary>
    /// A dressed actor's shown skinned parts drawn as one SkinnedMeshRenderer
    /// (ModelBridge.SkinMerge.cs): one submesh and material a part, in the parts' order, the
    /// same bounds and the same vertices posed, merged again whenever a part is shown or hidden,
    /// and one mesh for every actor showing the same parts. The fixture is dress.glb: five parts
    /// on a rig of two joints, Coat with two materials, Cape bound through a second skin that
    /// lists the joints the other way round.
    /// </summary>
    public class SkinMergePlayModeTests {
        static readonly string[] AllParts = { "Body", "Hat", "Coat", "Boots", "Cape" };

        [SetUp]
        public void OnTheCpu() => ModelBridge.GpuSkinning = false;

        RenderTexture _screen;
        Texture2D _red;

        [TearDown]
        public void Clean() {
            ModelBridge.DisposeAll();
            ModelBridge.GpuSkinning = false;
            if (_screen != null) Object.Destroy(_screen);
            if (_red != null) Object.Destroy(_red);
            _screen = null;
            _red = null;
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

        static SkinnedMeshRenderer[] Drawn(int actor) => Skins(actor).Where(skin => skin.enabled).ToArray();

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
    }
}
