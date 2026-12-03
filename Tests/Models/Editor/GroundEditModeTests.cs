using System.Linq;
using NUnit.Framework;
using OneJS.Models;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace OneJS.Tests.Models {
    /// <summary>
    /// Pictures on a mesh model (ModelBridge.Ground.cs): one texture tiled under its vertex colours
    /// (SetMeshTexture), and up to four painted by weights a vertex on GroundLit (SetMeshSplat).
    /// Before them a mesh model took uvs and had nothing to read them with: its base map stayed white.
    /// </summary>
    public class GroundEditModeTests {
        [SetUp]
        public void NewScene() {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            ModelBridge.BeginScene();
        }

        [TearDown]
        public void Dispose() => ModelBridge.DisposeAll();

        // A square in the XY plane facing the camera at -z.
        static readonly Vector3[] Square = { new(-1, -1, 0), new(-1, 1, 0), new(1, 1, 0), new(1, -1, 0) };
        static readonly Vector2[] Corners = { new(0, 0), new(0, 1), new(1, 1), new(1, 0) };
        static readonly uint[] TwoTriangles = { 0, 1, 2, 0, 2, 3 };

        static int WithUvs() => ModelBridge.CreateMesh(false, false, true, 1, 1, 1, 1);

        static void Set(int model, float[] weights = null) =>
            Assert.That(ModelBridge.SetMesh(model, Square, TwoTriangles, null, null, Corners, weights), Is.Empty);

        // A picture as a cart's loadTexture hands it over: clamped, and without mips on the web.
        static Texture2D Picture(Color color, int size = 4) {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            t.SetPixels(Enumerable.Repeat(color, size * size).ToArray());
            t.Apply();
            return t;
        }

        [Test]
        public void Texture_IsACopyThatRepeats_WithMips_TiledByItsScale() {
            var grass = Picture(Color.green);
            try {
                int model = WithUvs();
                Set(model);
                Assert.That(ModelBridge.SetMeshTexture(model, grass, 8, 4), Is.Empty);
                var material = ModelBridge.MaterialOf(model);
                var map = material.GetTexture("_BaseMap") as RenderTexture;
                Assert.That(map, Is.Not.Null, "the bridge's own copy, not the cart's picture");
                Assert.That(map.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
                Assert.That(map.useMipMap, Is.True, "a mip chain, or 64 m of ground shimmers in the distance");
                Assert.That(map.filterMode, Is.EqualTo(FilterMode.Trilinear));
                Assert.That(material.GetTextureScale("_BaseMap"), Is.EqualTo(new Vector2(8, 4)));
                Assert.That(grass.wrapMode, Is.EqualTo(TextureWrapMode.Clamp), "the cart's picture is left as it was");
            } finally {
                Object.DestroyImmediate(grass);
            }
        }

        // Twenty-five chunks of one grass are one copy, which goes with the last of them.
        [Test]
        public void Texture_ModelsGivenOnePictureShareOneCopy_UntilTheLastGoes() {
            var grass = Picture(Color.green);
            try {
                int a = WithUvs(), b = WithUvs();
                Set(a);
                Set(b);
                ModelBridge.SetMeshTexture(a, grass, 1, 1);
                ModelBridge.SetMeshTexture(b, grass, 2, 2);
                Assert.That(ModelBridge.GroundCopyCount, Is.EqualTo(1));
                var copy = ModelBridge.MeshTextureOf(a);
                Assert.That(ModelBridge.MeshTextureOf(b), Is.SameAs(copy));
                Assert.That(ModelBridge.Unload(a), Is.True);
                Assert.That(copy != null, Is.True, "b still draws it");
                Assert.That(ModelBridge.SetMeshTexture(b, null, 1, 1), Is.Empty, "taken off");
                Assert.That(copy == null, Is.True, "and gone with its last user");
                Assert.That(ModelBridge.GroundCopyCount, Is.Zero);
            } finally {
                Object.DestroyImmediate(grass);
            }
        }

        [Test]
        public void Texture_RefusesWhatItCannotDraw_SayingWhy() {
            var grass = Picture(Color.green);
            try {
                int bare = ModelBridge.CreateMesh(false, false, false, 1, 1, 1, 1);
                Assert.That(ModelBridge.SetMeshTexture(bare, grass, 1, 1), Does.Contain("without uvs"));
                int model = WithUvs();
                Assert.That(ModelBridge.SetMeshTexture(model, grass, 0, 1), Does.Contain("tiling is 0 by 1"));
                Assert.That(ModelBridge.SetMeshTexture(model, grass, float.NaN, 1), Does.Contain("tiling"));
                Assert.That(ModelBridge.SetMeshTexture(12345, grass, 1, 1), Does.Contain("no mesh model"));
                Assert.That(ModelBridge.GroundCopyCount, Is.Zero, "nothing was copied for a refusal");
            } finally {
                Object.DestroyImmediate(grass);
            }
        }

        [Test]
        public void Texture_IsWhatItDraws_TimesTheVertexColours() {
            var blue = Picture(Color.blue);
            try {
                int model = ModelBridge.CreateMesh(false, true, true, 1, 1, 1, 1);
                var white = Enumerable.Repeat(1f, 12).ToArray();
                Assert.That(ModelBridge.SetMesh(model, Square, TwoTriangles, null, white, Corners), Is.Empty);
                Assert.That(ModelBridge.SetMeshTexture(model, blue, 3, 3), Is.Empty);
                var centre = Draw(model);
                Assert.That(centre.b, Is.GreaterThan(0.9f), $"drew {centre}");
                Assert.That(centre.r + centre.g, Is.LessThan(0.1f), $"drew {centre}");
            } finally {
                Object.DestroyImmediate(blue);
            }
        }

        [Test]
        public void Splat_DrawsOnGroundLit_WithWeightsInTexcoord2_AndColoursFilledWhite() {
            var red = Picture(Color.red);
            var blue = Picture(Color.blue);
            try {
                int model = WithUvs();
                var before = ModelBridge.MaterialOf(model);
                Assert.That(ModelBridge.SetMeshSplat(model, red, blue, null, null, 8, 8, 0), Is.Empty);
                Set(model, new float[] { 0, 1, 0, 1, 0, 1, 0, 1 });
                var material = ModelBridge.MaterialOf(model);
                Assert.That(material.shader.name, Is.EqualTo("OneJS/GroundLit"));
                Assert.That(before == null, Is.True, "ModelLit's material went");
                Assert.That(material.GetTextureScale("_BaseMap"), Is.EqualTo(new Vector2(8, 8)), "the layers' tiling");
                Assert.That(ModelBridge.SplatLayersOf(model), Has.Length.EqualTo(2));
                var mesh = ModelBridge.MeshOf(model);
                Assert.That(mesh.HasVertexAttribute(VertexAttribute.TexCoord2), Is.True);
                var weights = new System.Collections.Generic.List<Vector4>();
                mesh.GetUVs(2, weights);
                Assert.That(weights, Is.All.EqualTo(new Vector4(0, 1, 0, 0)), "one a layer, padded to four");
                Assert.That(mesh.colors, Is.All.EqualTo(Color.white), "GroundLit always reads colours");

                var centre = Draw(model);
                Assert.That(centre.b, Is.GreaterThan(0.9f), $"weighted all blue, drew {centre}");
                Assert.That(centre.r, Is.LessThan(0.1f), $"weighted all blue, drew {centre}");
                Assert.That(ModelBridge.SetMesh(model, Square, null, null, null, null, new float[] { 1, 0, 1, 0, 1, 0, 1, 0 }), Is.Empty, "new weights alone");
                centre = Draw(model);
                Assert.That(centre.r, Is.GreaterThan(0.9f), $"weighted all red, drew {centre}");
                Assert.That(centre.b, Is.LessThan(0.1f), $"weighted all red, drew {centre}");
            } finally {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(blue);
            }
        }

        // Red stands a whole height above blue: at an even mix the weights alone draw purple, and a
        // height blend draws the red that stands out of it.
        [Test]
        public void Splat_HeightBlend_ShowsTheHigherLayer_WhereTheWeightsAloneMix() {
            var red = Picture(new Color(1, 0, 0, 1));
            var blue = Picture(new Color(0, 0, 1, 0));
            try {
                int model = WithUvs();
                ModelBridge.SetMeshSplat(model, red, blue, null, null, 1, 1, 0);
                Set(model, Enumerable.Repeat(0.5f, 8).ToArray());
                var mixed = Draw(model);
                Assert.That(mixed.r, Is.InRange(0.2f, 0.85f), $"an even mix, drew {mixed}");
                Assert.That(mixed.b, Is.InRange(0.2f, 0.85f), $"an even mix, drew {mixed}");
                Assert.That(Mathf.Abs(mixed.r - mixed.b), Is.LessThan(0.05f), $"an even mix, drew {mixed}");

                Assert.That(ModelBridge.SetMeshSplat(model, red, blue, null, null, 1, 1, 0.2f), Is.Empty, "a second splat keeps its layers' count");
                var blended = Draw(model);
                Assert.That(blended.r, Is.GreaterThan(0.9f), $"the higher layer, drew {blended}");
                Assert.That(blended.b, Is.LessThan(0.1f), $"the higher layer, drew {blended}");
            } finally {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(blue);
            }
        }

        [Test]
        public void Splat_RefusesWhatItCannotDraw_SayingWhy_AndChangesNothing() {
            var red = Picture(Color.red);
            var blue = Picture(Color.blue);
            try {
                int model = WithUvs();
                Assert.That(ModelBridge.SetMeshSplat(model, null, null, null, null, 1, 1, 0), Does.Contain("at least one layer"));
                Assert.That(ModelBridge.SetMeshSplat(model, red, null, blue, null, 1, 1, 0), Does.Contain("in order"));
                Assert.That(ModelBridge.SetMeshSplat(model, red, null, null, null, 1, 1, 2), Does.Contain("heightBlend is 2"));
                Assert.That(ModelBridge.SetMeshSplat(ModelBridge.CreateMesh(false, false, false, 1, 1, 1, 1), red, null, null, null, 1, 1, 0), Does.Contain("without uvs"));
                Assert.That(ModelBridge.GroundCopyCount, Is.Zero, "nothing was copied for a refusal");
                Assert.That(ModelBridge.MaterialOf(model).shader.name, Is.EqualTo("OneJS/ModelLit"), "and nothing changed");

                Set(model);
                Assert.That(ModelBridge.SetMeshSplat(model, red, null, null, null, 1, 1, 0), Does.Contain("before the model's first vertices"));
                Assert.That(ModelBridge.SetMesh(model, Square, null, null, null, null, new float[4]), Does.Contain("no splat"));

                int splat = WithUvs();
                ModelBridge.SetMeshSplat(splat, red, blue, null, null, 1, 1, 0);
                Assert.That(ModelBridge.SetMesh(splat, Square, TwoTriangles, null, null, Corners, null), Does.Contain("weights are required"));
                Assert.That(ModelBridge.SetMesh(splat, Square, TwoTriangles, null, null, Corners, new float[4]), Does.Contain("weights has 4 numbers, and a splat of 2 layers takes 2 a vertex: 8"));
                Set(splat, new float[8]);
                Assert.That(ModelBridge.SetMeshSplat(splat, red, null, null, null, 1, 1, 0), Does.Contain("keeps 2"));
                Assert.That(ModelBridge.SetMeshTexture(splat, red, 1, 1), Does.Contain("painted by a splat"));

                int textured = WithUvs();
                ModelBridge.SetMeshTexture(textured, red, 1, 1);
                Assert.That(ModelBridge.SetMeshSplat(textured, red, null, null, null, 1, 1, 0), Does.Contain("has a texture"));
            } finally {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(blue);
            }
        }

        // A layer projected from the sides still draws its picture, every projection of it, through
        // the branch that skips planes a face does not lean toward. That it repeats at its metres on a
        // steep face is onejs-play's cli/fixtures/triplanar, in a browser.
        [Test]
        public void Splat_Triplanar_SetsEachLayersRepeatsAMetre_AndDrawsItsPicture() {
            var red = Picture(Color.red);
            var blue = Picture(Color.blue);
            try {
                int model = WithUvs();
                Assert.That(ModelBridge.SetMeshSplatTriplanar(model, 4, 0, 0, 0), Does.Contain("no splat"));
                ModelBridge.SetMeshSplat(model, red, blue, null, null, 1, 1, 0);
                Set(model, new float[] { 0, 1, 0, 1, 0, 1, 0, 1 });
                Assert.That(ModelBridge.SetMeshSplatTriplanar(model, 0, 4, 0, 0), Is.Empty);
                Assert.That(ModelBridge.MaterialOf(model).GetVector("_SplatTriplanar"), Is.EqualTo(new Vector4(0, 0.25f, 0, 0)));
                var centre = Draw(model);
                Assert.That(centre.b, Is.GreaterThan(0.9f), $"the triplanar blue layer, drew {centre}");
                Assert.That(centre.r + centre.g, Is.LessThan(0.1f), $"the triplanar blue layer, drew {centre}");

                Assert.That(ModelBridge.SetMeshSplatTriplanar(model, 0, 0, 4, 0), Does.Contain("has 2 layers"));
                Assert.That(ModelBridge.SetMeshSplatTriplanar(model, -1, 0, 0, 0), Does.Contain("layer 0's triplanar is -1"));
                Assert.That(ModelBridge.SetMeshSplatTriplanar(model, float.NaN, 0, 0, 0), Does.Contain("layer 0's triplanar is NaN"));
                Assert.That(ModelBridge.MaterialOf(model).GetVector("_SplatTriplanar"), Is.EqualTo(new Vector4(0, 0.25f, 0, 0)), "a refusal changes nothing");
                Assert.That(ModelBridge.SetMeshSplatTriplanar(model, 0, 0, 0, 0), Is.Empty);
                Assert.That(ModelBridge.MaterialOf(model).GetVector("_SplatTriplanar"), Is.EqualTo(Vector4.zero), "and back to the uvs");
            } finally {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(blue);
            }
        }

        // The bake's unwrap rebuilds the mesh with its light's uv in TEXCOORD1; a splat's weights
        // are in TEXCOORD2, and a rebuild that dropped them drew the first layer alone once baked.
        [Test]
        public void Splat_TheLightsUnwrapKeepsTheWeights() {
            var red = Picture(Color.red);
            var blue = Picture(Color.blue);
            try {
                int model = WithUvs();
                ModelBridge.SetMeshSplat(model, red, blue, null, null, 1, 1, 0);
                Set(model, new float[] { 0.25f, 0.75f, 0.25f, 0.75f, 0.25f, 0.75f, 0.25f, 0.75f });
                int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, true, true);
                Assert.That(ModelBridge.SetLightUnwrap(model, new uint[] { 0, 1, 2, 3 }, new float[] { 0, 0, 0, 1, 1, 1, 1, 0 }, TwoTriangles), Is.Empty);
                var lit = ModelBridge.ActorObject(actor).GetComponent<MeshFilter>().sharedMesh;
                Assert.That(lit, Is.Not.SameAs(ModelBridge.MeshOf(model)), "the actor draws the rebuilt mesh");
                var weights = new System.Collections.Generic.List<Vector4>();
                lit.GetUVs(2, weights);
                Assert.That(weights, Has.Count.EqualTo(4));
                Assert.That(weights, Is.All.EqualTo(new Vector4(0.25f, 0.75f, 0, 0)));
            } finally {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(blue);
            }
        }

        // A ground 2 km square in the XZ plane, facing up, its uvs once across it.
        static int Ground(Texture layer, float tiling) {
            int model = ModelBridge.CreateMesh(true, false, true, 1, 1, 1, 1);
            var corners = new Vector3[] { new(-1000, 0, -1000), new(-1000, 0, 1000), new(1000, 0, 1000), new(1000, 0, -1000) };
            var up = Enumerable.Repeat(Vector3.up, 4).ToArray();
            Assert.That(ModelBridge.SetMeshSplat(model, layer, null, null, null, tiling, tiling, 0), Is.Empty);
            Assert.That(ModelBridge.SetMesh(model, corners, TwoTriangles, up, null, Corners, new float[] { 1, 1, 1, 1 }), Is.Empty);
            return model;
        }

        // A dark blot on white, 64 square: a motif whose mip still has contrast at the size a repeat
        // shrinks to on a far slope, as PrimoEden's rock does (8 m a repeat, about 20 px at 300 m).
        static Texture2D Blot() {
            var t = new Texture2D(64, 64, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
            var pixels = new Color[64 * 64];
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                    pixels[y * 64 + x] = (new Vector2(x - 31.5f, y - 31.5f).magnitude < 20) ? new Color(0.1f, 0.1f, 0.1f, 1) : Color.white;
            t.SetPixels(pixels);
            t.Apply();
            return t;
        }

        // The model drawn unlit at 512 square by a camera `height` metres up at `position`, pitched
        // by `pitch` degrees: for each row whose middle meets the ground between `near` and `far`
        // metres off, how much its pixels vary across the middle half, as their standard deviation
        // over their mean. Its mean over those rows, and how many rows it took.
        static (float contrast, int rows) Contrast(int model, Vector3 position, float pitch, float near, float far) {
            var target = new RenderTexture(512, 512, 24);
            var camera = new GameObject("Test Camera").AddComponent<Camera>();
            var read = new Texture2D(512, 512, TextureFormat.RGBA32, false);
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            try {
                ModelBridge.MaterialOf(model).SetFloat("_Unlit", 1);
                camera.transform.SetPositionAndRotation(position, Quaternion.Euler(pitch, 0, 0));
                camera.fieldOfView = 60;
                camera.farClipPlane = 3000;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.magenta;
                camera.targetTexture = target;
                camera.Render();
                var was = RenderTexture.active;
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 512, 512), 0, 0);
                RenderTexture.active = was;
                float sum = 0;
                int rows = 0;
                for (int y = 0; y < 512; y++) {
                    var ray = camera.ScreenPointToRay(new Vector3(256, y + 0.5f, 0));
                    if (ray.direction.y >= 0) continue;
                    float d = -ray.origin.y / ray.direction.y;
                    if (d < near || d > far) continue;
                    var row = Enumerable.Range(128, 256).Select(x => read.GetPixel(x, y).grayscale).ToArray();
                    float mean = row.Average();
                    float sd = Mathf.Sqrt(row.Select(v => (v - mean) * (v - mean)).Average());
                    sum += sd / mean;
                    rows++;
                }
                return (rows > 0 ? sum / rows : float.NaN, rows);
            } finally {
                ModelBridge.Destroy(actor);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(read);
                target.Release();
            }
        }

        // PrimoEden's cliffs at 100 to 300 m showed its 8 m rock in a grid: each repeat's blots, a
        // few pixels across, still had their contrast at the mip they read. Past the fade distance a
        // layer reads coarser mips until a repeat is its mean colour, at the uvs and projected alike,
        // and the ground near the camera keeps its detail. The control at fadeDistance 0 is the
        // lattice this measures, so a fade that drew nothing different could not pass.
        [TestCase(false)]
        [TestCase(true)]
        public void Splat_Far_FadesTheLatticeOfAFarRepeat_AndKeepsTheNearDetail(bool triplanar) {
            var blot = Blot();
            try {
                int model = Ground(blot, 250);
                if (triplanar) Assert.That(ModelBridge.SetMeshSplatTriplanar(model, 8, 0, 0, 0), Is.Empty);
                var eye = new Vector3(0, 12, -900);
                Assert.That(ModelBridge.SetMeshSplatFar(model, 0, 0), Is.Empty);
                var (farBefore, farRows) = Contrast(model, eye, 3, 150, 300);
                var (nearBefore, nearRows) = Contrast(model, eye, 3, 15, 30);
                Assert.That(farRows, Is.GreaterThan(10), "rows between 150 and 300 m");
                Assert.That(nearRows, Is.GreaterThan(10), "rows between 15 and 30 m");
                Assert.That(farBefore, Is.GreaterThan(0.1f), "the control: a repeat at 150 to 300 m still shows its blots");

                Assert.That(ModelBridge.SetMeshSplatFar(model, 60, 0), Is.Empty);
                var (farAfter, _) = Contrast(model, eye, 3, 150, 300);
                var (nearAfter, _) = Contrast(model, eye, 3, 15, 30);
                TestContext.Out.WriteLine($"150 to 300 m: {farBefore:0.000} to {farAfter:0.000}; 15 to 30 m: {nearBefore:0.000} to {nearAfter:0.000}");
                Assert.That(farAfter, Is.LessThan(0.04f), $"faded past 60 m, from {farBefore:0.000}");
                Assert.That(nearAfter, Is.GreaterThan(nearBefore * 0.8f), $"the near ground keeps its detail: {nearBefore:0.000} without the fade");
            } finally {
                Object.DestroyImmediate(blot);
            }
        }

        // Variation brightens and darkens the ground in patches across the world, by up to its
        // amount either way, and an even picture stays even without it.
        [Test]
        public void Splat_Variation_VariesTheGroundsBrightness_ByUpToItsAmount() {
            var grey = Picture(new Color(0.5f, 0.5f, 0.5f, 1));
            try {
                int model = Ground(grey, 1);
                Assert.That(ModelBridge.SetMeshSplatFar(model, 0, 0), Is.Empty);
                var even = Sample(model);
                float mean = even.Average();
                Assert.That(even.Max() - even.Min(), Is.LessThan(0.01f), "without variation an even picture draws even");

                Assert.That(ModelBridge.SetMeshSplatFar(model, 0, 0.15f), Is.Empty);
                var varied = Sample(model);
                TestContext.Out.WriteLine($"even {mean:0.000}; varied {varied.Min():0.000} to {varied.Max():0.000}");
                Assert.That((varied.Max() - varied.Min()) / mean, Is.GreaterThan(0.08f), $"varied between {varied.Min():0.000} and {varied.Max():0.000}");
                Assert.That(varied.Min(), Is.GreaterThan(mean * 0.8f), "by no more than its amount, darker");
                Assert.That(varied.Max(), Is.LessThan(mean * 1.2f), "by no more than its amount, brighter");
            } finally {
                Object.DestroyImmediate(grey);
            }
        }

        // The model drawn unlit from 400 m straight above at 64 square: every pixel's grey.
        static float[] Sample(int model) {
            var target = new RenderTexture(64, 64, 24);
            var camera = new GameObject("Test Camera").AddComponent<Camera>();
            var read = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            try {
                ModelBridge.MaterialOf(model).SetFloat("_Unlit", 1);
                camera.transform.SetPositionAndRotation(new Vector3(0, 400, 0), Quaternion.Euler(90, 0, 0));
                camera.farClipPlane = 1000;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.magenta;
                camera.targetTexture = target;
                camera.Render();
                var was = RenderTexture.active;
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
                RenderTexture.active = was;
                return read.GetPixels().Select(c => c.grayscale).ToArray();
            } finally {
                ModelBridge.Destroy(actor);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(read);
                target.Release();
            }
        }

        [Test]
        public void Splat_Far_RefusesWhatItCannotDraw_SayingWhy_AndChangesNothing() {
            var red = Picture(Color.red);
            try {
                int model = WithUvs();
                Assert.That(ModelBridge.SetMeshSplatFar(model, 60, 0.15f), Does.Contain("no splat"));
                ModelBridge.SetMeshSplat(model, red, null, null, null, 1, 1, 0);
                Assert.That(ModelBridge.SetMeshSplatFar(model, 50, 0.25f), Is.Empty);
                Assert.That(ModelBridge.MaterialOf(model).GetVector("_SplatFar"), Is.EqualTo(new Vector4(0.02f, 0.25f, 0, 0)));
                Assert.That(ModelBridge.SetMeshSplatFar(model, -1, 0), Does.Contain("fadeDistance is -1"));
                Assert.That(ModelBridge.SetMeshSplatFar(model, float.PositiveInfinity, 0), Does.Contain("fadeDistance is"));
                Assert.That(ModelBridge.SetMeshSplatFar(model, 60, 1.5f), Does.Contain("variation is 1.5"));
                Assert.That(ModelBridge.SetMeshSplatFar(model, 60, float.NaN), Does.Contain("variation is NaN"));
                Assert.That(ModelBridge.MaterialOf(model).GetVector("_SplatFar"), Is.EqualTo(new Vector4(0.02f, 0.25f, 0, 0)), "a refusal changes nothing");
                Assert.That(ModelBridge.SetMeshSplatFar(model, 0, 0), Is.Empty);
                Assert.That(ModelBridge.MaterialOf(model).GetVector("_SplatFar"), Is.EqualTo(Vector4.zero), "and back to none");
                Assert.That(ModelBridge.SetMeshSplatFar(12345, 60, 0), Does.Contain("no mesh model 12345"));
            } finally {
                Object.DestroyImmediate(red);
            }
        }

        // A triplanar layer on a steep face takes its picture from the side alone: a face at 65
        // degrees or steeper gave the projection from above 4.5% and 1.7%, which drew that picture
        // stretched down the wall at 2.4 and 2.9 times its length. The control at 45 degrees is
        // the instrument seeing both projections, so a measure that saw only one could not pass.
        [TestCase(45f, 0.45f, 0.55f)]
        [TestCase(65f, 0f, 0.01f)]
        [TestCase(70f, 0f, 0.01f)]
        public void Splat_Triplanar_ASteepFaceTakesNothingFromAbove(float slope, float least, float most) {
            float r = slope * Mathf.Deg2Rad;
            // Bands across v: from above a pixel reads the band at its z, from the front at its y.
            var (above, front) = ProjectionShares(new Vector3(0, Mathf.Cos(r), -Mathf.Sin(r)), false);
            TestContext.Out.WriteLine($"{slope} degrees: above {above:0.0000}, front {front:0.0000}");
            Assert.That(above, Is.InRange(least, most), $"the share from above on a face at {slope} degrees");
        }

        // A wall turning between two axes, as round a column, shows two pictures at once only near
        // the diagonal, where any blend must: 12 degrees off it the weaker gave 15%, a second grid
        // drawn over a third of the way round. At the diagonal itself the two are even, the control.
        [TestCase(45f, 0.45f, 0.55f)]
        [TestCase(33f, 0f, 0.05f)]
        [TestCase(57f, 0f, 0.05f)]
        public void Splat_Triplanar_AWallShowsTwoPicturesOnlyNearTheDiagonal(float turn, float least, float most) {
            float r = turn * Mathf.Deg2Rad;
            // Bands across u: from the side a pixel reads the band at its z, from the front at its x.
            var (side, front) = ProjectionShares(new Vector3(-Mathf.Sin(r), 0, -Mathf.Cos(r)), true);
            TestContext.Out.WriteLine($"{turn} degrees round: side {side:0.0000}, front {front:0.0000}");
            Assert.That(Mathf.Min(side, front), Is.InRange(least, most), $"the weaker of the two side projections {turn} degrees round");
        }

        // How much of a triplanar layer two projections give on a flat face 38 m square facing
        // `normal`, drawn unlit to a float target from 30 m in front of it. The layer is a white
        // band and a black one, 4 m a repeat, across u (`acrossU`, read from the side at z and from
        // the front at x) or across v (from above at z, from the front at y), so a pixel's colour is
        // the sum of the shares of the projections that read white there, each known from where the
        // pixel's ray meets the face. Where only one reads white measures its share, scaled between
        // the pixels where neither and both do. The face's centre sits where each pair of bands
        // overlaps by a metre, and pixels within 0.2 m of an edge are passed over, so the texture's
        // filtering cannot blur the answer.
        static (float first, float second) ProjectionShares(Vector3 normal, bool acrossU) {
            const int size = 256;
            const float repeat = 4, half = 20, margin = 0.05f;
            var bands = new Texture2D(64, 64, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
            var pixels = new Color[64 * 64];
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                    pixels[y * 64 + x] = ((acrossU ? x : y) < 32) ? Color.white : Color.black;
            bands.SetPixels(pixels);
            bands.Apply();
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBFloat);
            var camera = new GameObject("Test Camera").AddComponent<Camera>();
            var read = new Texture2D(size, size, TextureFormat.RGBAFloat, false);
            int actor = 0;
            try {
                normal = normal.normalized;
                var centre = new Vector3(100, 52, 81);
                var along = Vector3.Cross(normal, Vector3.up).normalized;
                var across = Vector3.Cross(along, normal);
                var corners = new[] { centre - along * half - across * half, centre + along * half - across * half,
                    centre + along * half + across * half, centre - along * half + across * half };
                int model = ModelBridge.CreateMesh(true, false, true, 1, 1, 1, 1);
                Assert.That(ModelBridge.SetMeshSplat(model, bands, null, null, null, 1, 1, 0), Is.Empty);
                // Both windings, so the face draws whichever way the camera sees it.
                var indices = new uint[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
                Assert.That(ModelBridge.SetMesh(model, corners, indices, Enumerable.Repeat(normal, 4).ToArray(), null, Corners, new float[] { 1, 1, 1, 1 }), Is.Empty);
                Assert.That(ModelBridge.SetMeshSplatTriplanar(model, repeat, 0, 0, 0), Is.Empty);
                actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
                ModelBridge.MaterialOf(model).SetFloat("_Unlit", 1);
                camera.transform.position = centre + normal * 30;
                camera.transform.LookAt(centre, across);
                camera.fieldOfView = 60;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.magenta;
                camera.targetTexture = target;
                camera.Render();
                var was = RenderTexture.active;
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                RenderTexture.active = was;

                // Whether a projection reads the white band at `t` metres, and how far from an edge in repeats.
                static bool White(float t) => Mathf.Repeat(t / repeat, 1) < 0.5f;
                static float Edge(float t) => Mathf.Abs(Mathf.Repeat(t / repeat * 2 + 0.5f, 1) - 0.5f) / 2;
                var sums = new float[4];
                var counts = new int[4];
                var plane = new Plane(normal, centre);
                for (int y = 0; y < size; y++) {
                    for (int x = 0; x < size; x++) {
                        var ray = camera.ScreenPointToRay(new Vector3(x + 0.5f, y + 0.5f, 0));
                        if (!plane.Raycast(ray, out float d)) continue;
                        var p = ray.GetPoint(d);
                        var local = p - centre;
                        if (Mathf.Abs(Vector3.Dot(local, along)) > half - 1 || Mathf.Abs(Vector3.Dot(local, across)) > half - 1) continue;
                        float a = p.z, b = acrossU ? p.x : p.y;
                        if (Mathf.Min(Edge(a), Edge(b)) < margin) continue;
                        int combo = (White(a) ? 1 : 0) | (White(b) ? 2 : 0);
                        sums[combo] += read.GetPixel(x, y).g;
                        counts[combo]++;
                    }
                }
                float Mean(int combo) {
                    Assert.That(counts[combo], Is.GreaterThan(50), $"pixels where the projections read white as {combo}");
                    return sums[combo] / counts[combo];
                }
                float none = Mean(0), both = Mean(3);
                Assert.That(both - none, Is.GreaterThan(0.9f), $"white over black on the face: {both:0.000} and {none:0.000}");
                return ((Mean(1) - none) / (both - none), (Mean(2) - none) / (both - none));
            } finally {
                if (actor != 0) ModelBridge.Destroy(actor);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(read);
                Object.DestroyImmediate(bands);
                target.Release();
            }
        }

        // An actor of the model, unlit, drawn at 32 by 32 from straight in front: the colour at its centre.
        static Color Draw(int model) {
            var target = new RenderTexture(32, 32, 24);
            var camera = new GameObject("Test Camera").AddComponent<Camera>();
            var read = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            try {
                ModelBridge.MaterialOf(model).SetFloat("_Unlit", 1);
                camera.transform.position = new Vector3(0, 0, -2);
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.magenta;
                camera.targetTexture = target;
                camera.Render();
                var was = RenderTexture.active;
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 32, 32), 0, 0);
                RenderTexture.active = was;
                return read.GetPixel(16, 16);
            } finally {
                ModelBridge.Destroy(actor);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(read);
                target.Release();
            }
        }
    }
}
