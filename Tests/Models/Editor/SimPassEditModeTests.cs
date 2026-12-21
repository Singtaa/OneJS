using System;
using NUnit.Framework;
using OneJS.Models;
using UnityEditor.SceneManagement;

namespace OneJS.Tests.Models {
    /// <summary>
    /// ModelBridge's sim passes outside a WebGPU page: what they refuse, and that a pass made where
    /// it cannot run says why rather than throwing, so a game draws its fallback. What a pass does
    /// on a graphics card is checked in a browser (Tools/sim-pass-check).
    /// </summary>
    public class SimPassEditModeTests {
        const string Wgsl = "@compute @workgroup_size(64) fn simulate() {}";

        [SetUp]
        public void NewScene() {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            ModelBridge.BeginScene();
        }

        [TearDown]
        public void Dispose() => ModelBridge.DisposeAll();

        [Test]
        public void HereAPass_IsMadeAndSaysItCannotRun_HoldingNothing() {
            Assert.That(ModelBridge.SimPassSupport(), Does.StartWith("unavailable: "));
            int id = ModelBridge.CreateSimPass(Wgsl, 128, 48, 80);
            Assert.That(id, Is.GreaterThan(0));
            var ready = ModelBridge.SimPassReady(id);
            Assert.That(ready.IsCompleted, Is.True, "nothing to wait for where it cannot run");
            Assert.That(ready.Result, Does.StartWith("unavailable: "));
            Assert.That(ModelBridge.SceneDepthReaders, Is.EqualTo(0), "a pass that cannot run reads no depth");
            Assert.DoesNotThrow(() => ModelBridge.StepSimPass(id, "0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0", 1));
            Assert.That(ModelBridge.ReadSimPass(id, 0, 48).Result, Does.StartWith("!unavailable: "));
        }

        [Test]
        public void SizesNoPageCouldMake_AreRefused() {
            Assert.Throws<ArgumentException>(() => ModelBridge.CreateSimPass("", 128, 48, 80));
            Assert.Throws<ArgumentException>(() => ModelBridge.CreateSimPass(Wgsl, 128, 50, 80));
            Assert.Throws<ArgumentException>(() => ModelBridge.CreateSimPass(Wgsl, 0, 48, 80));
            Assert.Throws<ArgumentException>(() => ModelBridge.CreateSimPass(Wgsl, 1 << 20, 48, 80), "48 MiB is over the 32 a pass may hold");
            Assert.Throws<ArgumentException>(() => ModelBridge.CreateSimPass(Wgsl, 128, 48, 70));
            Assert.That(ModelBridge.SimPassCount, Is.EqualTo(0));
        }

        [Test]
        public void DestroyingAPass_OrItsScene_FreesIt() {
            int a = ModelBridge.CreateSimPass(Wgsl, 128, 48, 80);
            ModelBridge.CreateSimPass(Wgsl, 128, 48, 80);
            ModelBridge.DestroySimPass(a);
            ModelBridge.DestroySimPass(a);
            Assert.That(ModelBridge.SimPassCount, Is.EqualTo(1));
            Assert.That(ModelBridge.SimPassReady(a).Result, Is.EqualTo("this sim pass was destroyed"));
            ModelBridge.DisposeAll();
            Assert.That(ModelBridge.SimPassCount, Is.EqualTo(0));
        }
    }
}
