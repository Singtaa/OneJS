using System.Collections;
using NUnit.Framework;
using OneJS.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace OneJS.Tests.Models {
    /// <summary>
    /// The ambient light as it is drawn, against the light ModelBridge.SetAmbient was asked for. The
    /// probe read back from RenderSettings was right while floors drew at under half of it: Unity
    /// made its own from the three trilight colours. A white matt square with no sun, facing up and
    /// facing down, so what is drawn is the ambient and nothing else.
    /// </summary>
    public class AskedLightPlayModeTests {
        const int Size = 17;
        static readonly Color Sky = new(0.55f, 0.62f, 0.72f), Ground = new(0.3f, 0.2f, 0.1f);
        float _intensity;

        [SetUp]
        public void Remember() => _intensity = RenderSettings.ambientIntensity;

        [TearDown]
        public void Clean() {
            ModelBridge.DisposeAll();
            RenderSettings.ambientIntensity = _intensity;
        }

        // The middle pixel of a square facing up or down, seen square on.
        static Color Drawn(bool up) {
            float y = up ? 1 : -1;
            int model = ModelBridge.CreateMesh(true, false, false, 1, 1, 1, 1);
            var corners = new[] { new Vector3(-5, 0, -5), new Vector3(-5, 0, 5), new Vector3(5, 0, 5), new Vector3(5, 0, -5) };
            var normal = new Vector3(0, y, 0);
            Assert.That(ModelBridge.SetMesh(model, corners, up ? new uint[] { 0, 1, 2, 0, 2, 3 } : new uint[] { 0, 2, 1, 0, 3, 2 }, new[] { normal, normal, normal, normal }, null, null), Is.Empty);
            Assert.That(ModelBridge.SetMeshSurface(model, 1, 0), Is.Empty);
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);
            var camera = ModelBridge.SceneCamera;
            camera.transform.SetPositionAndRotation(new Vector3(0, 4 * y, 0), Quaternion.Euler(90 * y, 0, 0));
            var target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var read = new Texture2D(Size, Size, TextureFormat.RGBAHalf, false, true);
            try {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                RenderTexture.active = null;
                return read.GetPixel(Size / 2, Size / 2);
            } finally {
                camera.targetTexture = null;
                ModelBridge.Destroy(actor);
                Object.Destroy(target);
                Object.Destroy(read);
            }
        }

        // 12% either way, and up to 4% of the light from all round: a matt surface still reflects that much of
        // it, which on a ceiling over a dark ground is more than 12% of what the ground gives.
        static void Matches(Color drawn, Color asked, Color round, string what) {
            for (int c = 0; c < 3; c++) Assert.That(drawn[c], Is.EqualTo(asked[c]).Within(0.12f * asked[c] + 0.04f * round[c]), $"{what}: drawn {drawn}, asked {asked}");
        }

        [UnityTest]
        public IEnumerator SetAmbient_LightsAFloorWithItsSkyAndACeilingWithItsGround([Values(1f, 0.4f)] float ambientIntensity) {
            // The open scene's own multiplier for its skybox light, which is no part of what a cart asks.
            RenderSettings.ambientIntensity = ambientIntensity;
            ModelBridge.BeginScene();
            ModelBridge.SetAmbient(Sky.r, Sky.g, Sky.b, Ground.r, Ground.g, Ground.b, 0.8f);
            // Unity works an ambient out again between frames, not at once.
            yield return null;
            yield return null;
            Color sky = Sky.linear * 0.8f, ground = Ground.linear * 0.8f, round = (sky + ground) / 2;
            Matches(Drawn(true), sky, round, "a floor under the sky");
            Matches(Drawn(false), ground, round, "a ceiling over the ground");
        }
    }
}
