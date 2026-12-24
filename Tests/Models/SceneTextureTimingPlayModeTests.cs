using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OneJS.Models;
using OneJS.ShaderFX;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace OneJS.Tests.Models {
    /// <summary>
    /// What a program reads through ModelBridge.AcquireSceneTexture is this frame's scene, its
    /// moving bodies and what hangs on their joints included. Unity poses a frame's animations
    /// after every Update, and a skin the CPU deforms later still, so a scene drawn while the
    /// effects tick shows a body where it stood the frame before.
    /// </summary>
    public class SceneTextureTimingPlayModeTests {
        public enum What { Body, BodyOnGpu, Held }

        static string Fixture(string file, [CallerFilePath] string here = "") =>
            Path.Combine(Path.GetDirectoryName(here), "Fixtures~", file);

        [TearDown]
        public void Clean() {
            Time.captureFramerate = 0;
            ModelBridge.DisposeAll();
            ModelBridge.GpuSkinning = false;
        }

        static IEnumerator Load(string name, Action<int> done) {
            var task = ModelBridge.Load(Fixture(name));
            while (!task.IsCompleted) yield return null;
            Assert.That(task.Exception, Is.Null);
            done(task.Result);
        }

        static Color32[] Read(RenderTexture from) {
            var t = new Texture2D(from.width, from.height, TextureFormat.RGBA32, false);
            var was = RenderTexture.active;
            RenderTexture.active = from;
            t.ReadPixels(new Rect(0, 0, from.width, from.height), 0, 0);
            RenderTexture.active = was;
            var px = t.GetPixels32();
            Object.Destroy(t);
            return px;
        }

        static int Changed(Color32[] a, Color32[] b) =>
            a.Where((p, i) => Math.Abs(p.r - b[i].r) + Math.Abs(p.g - b[i].g) + Math.Abs(p.b - b[i].b) > 12).Count();

        [UnityTest]
        public IEnumerator TheLastFrameThatMoves_IsTheLastPictureThatChanges([Values] What what) {
            const int frames = 18, stop = 9;
            Time.captureFramerate = 30;
            ModelBridge.GpuSkinning = what == What.BodyOnGpu;
            int body = 0, hat = 0;
            yield return Load("reach.glb", m => body = m);
            yield return Load("cubes.glb", m => hat = m);
            ModelBridge.BeginScene();
            ModelBridge.SetSun(false, 0, -1, 1, 1, 1, 1, 1, false);
            ModelBridge.SetCamera(0, 1, -12, 0, 1, 0, 60);
            int actor = ModelBridge.Spawn(body, 0, 0, 0, 0, 1, false, false);
            if (what == What.Held) {
                int held = ModelBridge.Spawn(hat, 0, 0, 0, 0, 1, false, false);
                Assert.That(ModelBridge.Attach(held, actor, "arm", 0, 0, 0, 0, 0, 0, 1), Is.EqualTo(""));
                foreach (var part in ModelBridge.Parts(body).Split('\n')) ModelBridge.ShowPart(actor, part, false);
            }
            var texture = ModelBridge.AcquireSceneTexture();
            var animation = ModelBridge.ActorObject(actor).GetComponentInChildren<Animation>(true);
            Assert.That(ModelBridge.Play(actor, "Reach", true, 0), Is.True);
            animation.cullingType = AnimationCullingType.AlwaysAnimate;

            // changed[i] is the picture frame i + 1 drew against the one frame i drew.
            var changed = new List<int>();
            Color32[] before = null;
            for (int f = 0; f <= frames; f++) {
                // The picture the frame before this one left, read before this frame draws.
                if (f > 0) {
                    var picture = Read(texture);
                    if (before != null) changed.Add(Changed(picture, before));
                    before = picture;
                }
                if (f == stop) animation.enabled = false;    // frame stop - 1 is the last that moves it
                System.Threading.Thread.Sleep(2);            // TickAll takes a call sooner than this for the same frame
                ShaderEffectBridge.TickAll();
                yield return null;
            }
            string seen = string.Join(" ", changed);
            Assert.That(changed.Take(stop - 1).Count(n => n > 0), Is.GreaterThan(4), $"it moved in the picture: {seen}");
            Assert.That(changed.FindLastIndex(n => n > 0) + 1, Is.EqualTo(stop - 1), $"the picture that last changed: {seen}");
        }
    }
}
