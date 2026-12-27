using System;
using System.Linq;
using NUnit.Framework;
using OneJS.Models;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace OneJS.Tests.Models {
    /// <summary>
    /// A splat painted from a picture (ModelBridge.SplatPicture.cs) rather than by its vertices alone.
    /// Everything is drawn unlit on a square of two triangles, whose four corners can only say one
    /// even mix or a slope: whatever else is seen came from the picture.
    /// </summary>
    public class SplatPictureEditModeTests {
        const int Pixels = 64;

        Texture2D _red, _blue, _green;

        [SetUp]
        public void NewScene() {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            ModelBridge.BeginScene();
            _red = Picture(Color.red);
            _blue = Picture(Color.blue);
            _green = Picture(Color.green);
        }

        [TearDown]
        public void Dispose() {
            ModelBridge.DisposeAll();
            Assert.That(ModelBridge.SplatPictureCount, Is.Zero, "the scene's teardown lets its pictures go");
            Assert.That(ModelBridge.ArrivingCount, Is.Zero);
            foreach (var t in new[] { _red, _blue, _green }) Object.DestroyImmediate(t);
        }

        static Texture2D Picture(Color color) {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
            t.SetPixels(Enumerable.Repeat(color, 16).ToArray());
            t.Apply();
            return t;
        }

        // A square in the XY plane that fills the camera's view, its uv 0 to 1 from the lower left, with
        // these weights at every corner and, if given, one colour.
        static int Square(Texture2D[] layers, float[] weights, float[] color = null, float tiling = 1, float heightBlend = 0) {
            int model = ModelBridge.CreateMesh(false, color != null, true, 1, 1, 1, 1);
            Assert.That(ModelBridge.SetMeshSplat(model, layers[0], layers.ElementAtOrDefault(1), layers.ElementAtOrDefault(2), layers.ElementAtOrDefault(3), tiling, tiling, heightBlend), Is.Empty);
            var corners = new Vector3[] { new(-1, -1, 0), new(-1, 1, 0), new(1, 1, 0), new(1, -1, 0) };
            var uvs = new Vector2[] { new(0, 0), new(0, 1), new(1, 1), new(1, 0) };
            T[] four<T>(T[] one) => Enumerable.Range(0, 4).SelectMany(_ => one).ToArray();
            Assert.That(ModelBridge.SetMesh(model, corners, new uint[] { 0, 1, 2, 0, 2, 3 }, null, color == null ? null : four(color), uvs, four(weights)), Is.Empty);
            return model;
        }

        static byte[] Dots(int size, Func<int, int, (int, int, int, int)> at) {
            var bytes = new byte[size * size * 4];
            for (int row = 0; row < size; row++) {
                for (int column = 0; column < size; column++) {
                    var (a, b, c, d) = at(column, row);
                    int i = (row * size + column) * 4;
                    (bytes[i], bytes[i + 1], bytes[i + 2], bytes[i + 3]) = ((byte)a, (byte)b, (byte)c, (byte)d);
                }
            }
            return bytes;
        }

        static int Paint(int size, Func<int, int, (int, int, int, int)> weights, Func<int, int, (int, int, int, int)> colors = null) {
            int picture = ModelBridge.CreateSplatPicture(size);
            Assert.That(ModelBridge.SetSplatPicture(picture, Dots(size, weights), colors == null ? null : Dots(size, colors)), Is.Empty);
            return picture;
        }

        static void Show(int model, int picture, int c0 = 0, int c1 = 1, int c2 = -1, int c3 = -1, float from = 0, float to = 0, float seconds = 0) =>
            Assert.That(ModelBridge.SetMeshSplatPicture(model, picture, c0, c1, c2, c3, from, to, seconds), Is.Empty);

        // The square from two metres off, filling the view, as its bytes.
        static Color32[] Draw(int model) {
            var target = new RenderTexture(Pixels, Pixels, 24);
            var camera = new GameObject("Test Camera").AddComponent<Camera>();
            var read = new Texture2D(Pixels, Pixels, TextureFormat.RGBA32, false);
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            try {
                ModelBridge.MaterialOf(model).SetFloat("_Unlit", 1);
                camera.orthographic = true;
                camera.orthographicSize = 1;
                camera.transform.position = new Vector3(0, 0, -2);
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.magenta;
                camera.targetTexture = target;
                camera.Render();
                var was = RenderTexture.active;
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, Pixels, Pixels), 0, 0);
                RenderTexture.active = was;
                return read.GetPixels32();
            } finally {
                ModelBridge.Destroy(actor);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(read);
                target.Release();
            }
        }

        static Color32 At(Color32[] drawn, float u, float v) => drawn[(int)(v * Pixels) * Pixels + (int)(u * Pixels)];

        static void IsRed(Color32 c, string where) => Assert.That(c.r > 230 && c.b < 25, Is.True, $"{where} is red, drew {c}");
        static void IsBlue(Color32 c, string where) => Assert.That(c.b > 230 && c.r < 25, Is.True, $"{where} is blue, drew {c}");

        // Blue in the lower right quarter alone, which no weights at four corners can say.
        static (int, int, int, int) LowerRight(int column, int row) => column >= 5 && row <= 3 ? (0, 255, 0, 0) : (255, 0, 0, 0);

        [Test]
        public void PaintsWhatTheVerticesCannotSay_FirstRowAtVZero_WhateverTheTiling() {
            foreach (float tiling in new[] { 1f, 8f }) {
                int model = Square(new[] { _red, _blue }, new float[] { 1, 0 }, tiling: tiling);
                Show(model, Paint(9, LowerRight));
                var drawn = Draw(model);
                IsBlue(At(drawn, 0.8f, 0.2f), $"lower right at tiling {tiling}");
                IsRed(At(drawn, 0.2f, 0.2f), $"lower left at tiling {tiling}");
                IsRed(At(drawn, 0.2f, 0.8f), $"upper left at tiling {tiling}");
                IsRed(At(drawn, 0.8f, 0.8f), $"upper right at tiling {tiling}");
            }
        }

        // Tiling given again after the picture must not move it.
        [Test]
        public void StaysWhereItLies_WhenTheLayersAreTiledAgain() {
            int model = Square(new[] { _red, _blue }, new float[] { 1, 0 });
            Show(model, Paint(9, LowerRight));
            var before = Draw(model);
            Assert.That(ModelBridge.SetMeshSplat(model, _red, _blue, null, null, 6, 3, 0), Is.Empty);
            Assert.That(Draw(model), Is.EqualTo(before));
        }

        // The outer dots lie on the uvs' ends, so two chunks whose edge dots agree meet without a step.
        [Test]
        public void OuterDotsLieOnTheEdges() {
            int model = Square(new[] { _red, _blue }, new float[] { 1, 0 });
            Show(model, Paint(3, (column, _) => column == 0 ? (0, 255, 0, 0) : (255, 0, 0, 0)));
            var drawn = Draw(model);
            float Blue(int x) => Mathf.GammaToLinearSpace(drawn[32 * Pixels + x].b / 255f);
            // The first dot at u 0 and the next at 0.5: the share falls evenly over the left half.
            for (int x = 2; x < 32; x += 6) Assert.That(Blue(x), Is.EqualTo(1 - (x + 0.5f) / 32).Within(0.02f), $"column {x}");
            Assert.That(Blue(40), Is.Zero.Within(0.01f));
        }

        // Every splat made before there were pictures: the same bytes with the feature there and unused,
        // and again after one was shown and taken off.
        [Test]
        public void ASplatWithoutOne_DrawsItsVerticesPaint_AndTheSameBytesOnceAPictureIsTakenOff() {
            foreach (float heightBlend in new[] { 0f, 0.3f }) {
                int model = ModelBridge.CreateMesh(false, true, true, 0.9f, 0.8f, 1, 1);
                Assert.That(ModelBridge.SetMeshSplat(model, _red, _blue, _green, null, 2, 2, heightBlend), Is.Empty);
                var corners = new Vector3[] { new(-1, -1, 0), new(-1, 1, 0), new(1, 1, 0), new(1, -1, 0) };
                var uvs = new Vector2[] { new(0, 0), new(0, 1), new(1, 1), new(1, 0) };
                var weights = new[] { 1f, 0, 0, 0, 1, 0, 0, 0, 1, 0.2f, 0.5f, 0.3f };
                var colors = new[] { 1f, 1, 1, 0.5f, 1, 1, 1, 0.5f, 1, 1, 1, 0.5f };
                Assert.That(ModelBridge.SetMesh(model, corners, new uint[] { 0, 1, 2, 0, 2, 3 }, null, colors, uvs, weights), Is.Empty);
                Assert.That(ModelBridge.MaterialOf(model).GetVector("_SplatPicture"), Is.EqualTo(Vector4.zero), "off, which reads neither texture");
                var plain = Draw(model);
                if (heightBlend == 0) {
                    // Worked out from the corners: the lower left triangle's middle, a third of each.
                    var c = At(plain, 1 / 3f, 2 / 3f);
                    Assert.That(c.r, Is.GreaterThan(60), $"drew {c}");
                    Assert.That(c.g, Is.GreaterThan(60), $"drew {c}");
                    Assert.That(c.b, Is.GreaterThan(60), $"drew {c}");
                }
                int picture = Paint(5, (_, _) => (0, 0, 255, 0), (_, _) => (10, 200, 30, 255));
                Show(model, picture, 0, 1, 2);
                Assert.That(Draw(model), Is.Not.EqualTo(plain), "the picture shows");
                Assert.That(ModelBridge.SetMeshSplatPicture(model, 0, 0, 0, 0, 0, 0, 0, 0), Is.Empty);
                Assert.That(Draw(model), Is.EqualTo(plain), "taken off, it draws the same bytes");
            }
        }

        [Test]
        public void ALayerWithoutAChannelKeepsItsVerticesShare_AndTheOthersDivideTheRest() {
            // Half green by the vertices, and the picture says blue for the rest.
            int model = Square(new[] { _red, _blue, _green }, new[] { 0.5f, 0, 0.5f });
            Show(model, Paint(3, (_, _) => (0, 0, 0, 80)), 0, 3);
            var c = At(Draw(model), 0.5f, 0.5f);
            Assert.That(c.r, Is.LessThan(5), $"red's vertices' share went to blue, drew {c}");
            Assert.That(c.b, Is.EqualTo(188).Within(4), $"half blue, drew {c}");
            Assert.That(c.g, Is.EqualTo(188).Within(4), $"half green still, drew {c}");
        }

        [Test]
        public void ItsColoursAreInPlaceOfTheVertices_AsFarAsItsPaintIs() {
            var white = Picture(Color.white);
            try {
                float[] tan = { 200 / 255f, 100 / 255f, 50 / 255f };
                var byVertices = At(Draw(Square(new[] { white }, new[] { 1f }, tan)), 0.5f, 0.5f);
                int model = Square(new[] { white }, new[] { 1f }, new[] { 0f, 0, 1 });
                int picture = Paint(3, (_, _) => (255, 0, 0, 0));
                Show(model, picture, 0, -1);
                Assert.That((int)At(Draw(model), 0.5f, 0.5f).b, Is.GreaterThan(250), "without colours the vertices' stay");
                Assert.That(ModelBridge.SetSplatPicture(picture, null, Dots(3, (_, _) => (200, 100, 50, 0))), Is.Empty, "colours alone, later");
                var c = At(Draw(model), 0.5f, 0.5f);
                Assert.That(new[] { (int)c.r, c.g, c.b }, Is.EqualTo(new[] { (int)byVertices.r, byVertices.g, byVertices.b }).Within(1), "the same sRGB numbers draw the same colour");

                // Half the ground is a layer it does not paint: that half keeps the vertices' colour.
                int half = Square(new[] { white, white }, new[] { 0.5f, 0.5f }, new[] { 0f, 0, 0 });
                Show(half, Paint(3, (_, _) => (255, 0, 0, 0), (_, _) => (255, 255, 255, 0)), 0, -1);
                Assert.That((int)At(Draw(half), 0.5f, 0.5f).r, Is.EqualTo(188).Within(3));
            } finally {
                Object.DestroyImmediate(white);
            }
        }

        [Test]
        public void WhereItSaysNothing_TheVerticesPaint() {
            // The vertices' is the second layer: no weights at all would draw the first.
            int model = Square(new[] { _red, _blue }, new[] { 0f, 1 });
            Show(model, Paint(9, (column, _) => column >= 5 ? (255, 0, 0, 0) : (0, 0, 0, 0)));
            var drawn = Draw(model);
            IsBlue(At(drawn, 0.2f, 0.5f), "the empty left");
            IsRed(At(drawn, 0.8f, 0.5f), "the painted right");
        }

        [Test]
        public void FadesToTheVerticesWithDistance() {
            int model = Square(new[] { _red, _blue }, new[] { 1f, 0 });
            int picture = Paint(3, (_, _) => (0, 255, 0, 0));
            Show(model, picture, from: 3, to: 5);
            IsBlue(At(Draw(model), 0.5f, 0.5f), "nearer than the fade");
            Show(model, picture, from: 0.5f, to: 1.5f);
            IsRed(At(Draw(model), 0.5f, 0.5f), "past it");
            Show(model, picture, from: 1, to: 3);
            var c = At(Draw(model), 0.5f, 0.5f);
            Assert.That(c.r, Is.EqualTo(188).Within(4), $"half way at 2 m, drew {c}");
            Assert.That(c.b, Is.EqualTo(188).Within(4), $"half way at 2 m, drew {c}");
        }

        [Test]
        public void HeightBlend_BlendsWhatThePictureSays() {
            var low = Picture(new Color(0, 0, 1, 0));
            try {
                int model = Square(new[] { _red, low }, new[] { 0f, 1 }, heightBlend: 0.2f);
                Show(model, Paint(3, (_, _) => (128, 128, 0, 0)));
                IsRed(At(Draw(model), 0.5f, 0.5f), "an even mix, where red stands out of blue,");
            } finally {
                Object.DestroyImmediate(low);
            }
        }

        [Test]
        public void FadesInOnAMeshThatShowedNone_AndAnotherInItsPlaceShowsAtOnce() {
            int model = Square(new[] { _red, _blue }, new[] { 1f, 0 });
            Show(model, Paint(3, (_, _) => (0, 255, 0, 0)), seconds: 0.4f);
            float Shown() => ModelBridge.MaterialOf(model).GetVector("_SplatPicture").x;
            Assert.That(Shown(), Is.Zero);
            Assert.That(ModelBridge.ArrivingCount, Is.EqualTo(1));
            ModelBridge.ArriveSplatPictures(0.1f);
            Assert.That(Shown(), Is.EqualTo(0.25f).Within(1e-4f));
            Show(model, Paint(3, (_, _) => (0, 200, 0, 0)), seconds: 0.4f);
            Assert.That(Shown(), Is.EqualTo(0.25f).Within(1e-4f), "one put in another's place starts nothing over");
            ModelBridge.ArriveSplatPictures(1);
            Assert.That(Shown(), Is.EqualTo(1));
            Assert.That(ModelBridge.ArrivingCount, Is.Zero, "and nothing is left to move each frame");
            Show(model, Paint(3, (_, _) => (0, 255, 0, 0)), seconds: 0.4f);
            Assert.That(Shown(), Is.EqualTo(1));

            // Gone while it fades in: nothing is left behind.
            int other = Square(new[] { _red, _blue }, new[] { 1f, 0 });
            Show(other, Paint(3, (_, _) => (0, 255, 0, 0)), seconds: 0.4f);
            Assert.That(ModelBridge.Unload(other), Is.True);
            Assert.That(ModelBridge.ArrivingCount, Is.Zero);
        }

        [Test]
        public void OnePictureIsEveryMeshesThatShowsIt_AndGoesFromAllAtOnce() {
            int a = Square(new[] { _red, _blue }, new[] { 1f, 0 }), b = Square(new[] { _blue, _red }, new[] { 0f, 1 });
            int picture = Paint(3, (_, _) => (0, 255, 0, 0));
            Show(a, picture);
            Show(b, picture, 1, 0);
            Texture Of(int model) => ModelBridge.MaterialOf(model).GetTexture("_SplatWeights");
            Assert.That(Of(a), Is.Not.Null.And.SameAs(Of(b)), "one upload");
            IsBlue(At(Draw(a), 0.5f, 0.5f), "a");
            IsBlue(At(Draw(b), 0.5f, 0.5f), "b, whose layers come the other way round,");
            var texture = Of(a);
            Assert.That(ModelBridge.SetSplatPicture(picture, Dots(3, (_, _) => (255, 0, 0, 0)), null), Is.Empty);
            Assert.That(Of(a), Is.SameAs(texture), "written over in place");
            IsRed(At(Draw(a), 0.5f, 0.5f), "a, painted again,");
            IsRed(At(Draw(b), 0.5f, 0.5f), "b, painted again,");
            Assert.That(ModelBridge.SetSplatPicture(picture, Dots(3, (_, _) => (0, 255, 0, 0)), null), Is.Empty);
            Assert.That(ModelBridge.DestroySplatPicture(picture), Is.True);
            Assert.That(texture == null, Is.True);
            IsRed(At(Draw(a), 0.5f, 0.5f), "a, by its vertices,");
            IsRed(At(Draw(b), 0.5f, 0.5f), "b, by its vertices,");
            Assert.That(ModelBridge.DestroySplatPicture(picture), Is.False);
        }

        [Test]
        public void RefusesWhatItCannotShow_SayingWhy_AndChangesNothing() {
            Assert.That(ModelBridge.CreateSplatPicture(1), Is.Zero);
            Assert.That(ModelBridge.CreateSplatPicture(ModelBridge.MaxSplatPicture + 1), Is.Zero);
            int picture = ModelBridge.CreateSplatPicture(3);
            var dots = new byte[36];
            Assert.That(ModelBridge.SetSplatPicture(picture, null, dots), Does.Contain("weights come first"));
            Assert.That(ModelBridge.SetSplatPicture(picture, new byte[35], null), Does.Contain("weights has 35 bytes").And.Contain("36"));
            Assert.That(ModelBridge.SetSplatPicture(picture, new float[36], null), Does.Contain("Uint8Array"));
            Assert.That(ModelBridge.SetSplatPicture(picture, dots, new byte[9]), Does.Contain("colors has 9 bytes"));
            Assert.That(ModelBridge.SetSplatPicture(picture + 1, dots, null), Does.Contain("no splat picture"));

            string To(int model, int p, int c0, int c1, float from = 0, float to = 0, float seconds = 0, int c2 = -1) =>
                ModelBridge.SetMeshSplatPicture(model, p, c0, c1, c2, -1, from, to, seconds);
            int splat = Square(new[] { _red, _blue }, new[] { 1f, 0 });
            Assert.That(To(splat, picture, 0, 1), Does.Contain("no weights yet"), "a refused set gave it none");
            Assert.That(ModelBridge.SetSplatPicture(picture, dots, null), Is.Empty);
            Assert.That(To(12345, picture, 0, 1), Does.Contain("no mesh model"));
            Assert.That(To(ModelBridge.CreateMesh(false, false, true, 1, 1, 1, 1), picture, 0, 1), Does.Contain("no splat"));
            Assert.That(To(splat, 999, 0, 1), Does.Contain("no splat picture"));
            Assert.That(To(splat, picture, 4, 1), Does.Contain("channel is 4"));
            Assert.That(To(splat, picture, 0, 1, c2: 2), Does.Contain("has 2 layers"));
            Assert.That(To(splat, picture, -1, -1), Does.Contain("none of this splat's layers"));
            Assert.That(To(splat, picture, 0, 1, 5, 3), Does.Contain("fade is 5 to 3"));
            Assert.That(To(splat, picture, 0, 1, 5, 5), Does.Contain("no distance"));
            Assert.That(To(splat, picture, 0, 1, float.NaN, 5), Does.Contain("fade is"));
            Assert.That(To(splat, picture, 0, 1, seconds: -1), Does.Contain("fades in over"));
            Assert.That(ModelBridge.MaterialOf(splat).GetVector("_SplatPicture"), Is.EqualTo(Vector4.zero), "none of them showed it");
        }
    }
}
