using System;
using System.Linq;
using NUnit.Framework;
using OneJS.GPU;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace OneJS.Tests {
    /// <summary>
    /// LiveObjects.Count tells what one more object costs, where, and that it went: every case counts
    /// before, makes something, counts again, and lets it go.
    /// </summary>
    public class LiveObjectsTests {
        const int All = int.MaxValue;

        static LiveObjects.Entry Named(LiveObjects.Kind kind, string name) => kind.largest.FirstOrDefault(e => e.name == name);

        [Test]
        public void AMesh_CountsItsBytes_InMemoryOnlyWhileReadable() {
            var before = LiveObjects.Count(All).meshes;
            var mesh = new Mesh { name = "live objects test", vertices = new Vector3[100], normals = new Vector3[100], triangles = Enumerable.Repeat(0, 300).ToArray() };
            try {
                const long bytes = 100 * 24 + 300 * 2;
                var with = LiveObjects.Count(All).meshes;
                Assert.That(with.count, Is.EqualTo(before.count + 1));
                Assert.That(with.gpuBytes - before.gpuBytes, Is.EqualTo(bytes));
                Assert.That(with.heapBytes - before.heapBytes, Is.EqualTo(bytes));
                Assert.That(Named(with, "live objects test").heapBytes, Is.EqualTo(bytes));

                mesh.UploadMeshData(true);
                with = LiveObjects.Count(All).meshes;
                Assert.That(with.gpuBytes - before.gpuBytes, Is.EqualTo(bytes));
                Assert.That(with.heapBytes, Is.EqualTo(before.heapBytes), "its copy in memory went");
            } finally {
                Object.DestroyImmediate(mesh);
            }
            Assert.That(LiveObjects.Count(All).meshes.count, Is.EqualTo(before.count));
        }

        [Test]
        public void AClip_IsCountedByName_WithNoBytes() {
            var before = LiveObjects.Count(All);
            var moves = new AnimationClip { name = "live moves" };
            var sound = AudioClip.Create("live sound", 100, 1, 44100, false);
            try {
                var with = LiveObjects.Count(All);
                Assert.That(with.animationClips.count, Is.EqualTo(before.animationClips.count + 1));
                Assert.That(with.audioClips.count, Is.EqualTo(before.audioClips.count + 1));
                Assert.That(Named(with.animationClips, "live moves").heapBytes, Is.Zero);
                Assert.That(Named(with.audioClips, "live sound").count, Is.EqualTo(1));
            } finally {
                Object.DestroyImmediate(moves);
                Object.DestroyImmediate(sound);
            }
            var after = LiveObjects.Count(All);
            Assert.That(after.animationClips.count, Is.EqualTo(before.animationClips.count));
            Assert.That(after.audioClips.count, Is.EqualTo(before.audioClips.count));
        }

        [Test]
        public void ATexture_CountsEveryMip_AndIsNamedByItsSizeWhenItHasNoName() {
            var before = LiveObjects.Count(All);
            var plain = new Texture2D(64, 32, TextureFormat.RGBA32, false);
            var mipped = new Texture2D(4, 4, TextureFormat.RGBA32, true) { name = "mipped" };
            var target = new RenderTexture(16, 16, 0, GraphicsFormat.R8G8B8A8_UNorm) { name = "live target" };
            try {
                plain.Apply(false, true);
                var none = LiveObjects.Count(All);
                Assert.That(none.textures.count, Is.EqualTo(before.textures.count + 2));
                Assert.That(Named(none.textures, $"64x32 {plain.graphicsFormat}"), Is.Not.Null);
                Assert.That(none.textures.heapBytes - before.textures.heapBytes, Is.EqualTo((16 + 4 + 1) * 4), "only the one C# can still read");
                Assert.That(none.textures.gpuBytes - before.textures.gpuBytes, Is.EqualTo(64 * 32 * 4 + (16 + 4 + 1) * 4));
                Assert.That(Named(none.renderTextures, "live target").gpuBytes, Is.Zero, "not made on the GPU yet");
                target.Create();
                var made = Named(LiveObjects.Count(All).renderTextures, "live target");
                Assert.That(made.gpuBytes, Is.EqualTo(target.IsCreated() ? 16 * 16 * 4 : 0));
                Assert.That(made.heapBytes, Is.Zero);
            } finally {
                Object.DestroyImmediate(plain);
                Object.DestroyImmediate(mipped);
                Object.DestroyImmediate(target);
            }
            var after = LiveObjects.Count(All);
            Assert.That(after.textures.count, Is.EqualTo(before.textures.count));
            Assert.That(after.renderTextures.count, Is.EqualTo(before.renderTextures.count));
        }

        [Test]
        public void AScriptsBuffer_IsCountedUntilItIsDisposed() {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("needs compute buffers");
            var before = LiveObjects.Count(0).buffers;
            int handle = GPUBridge.CreateBuffer(10, 16);
            var with = LiveObjects.Count(0).buffers;
            GPUBridge.DisposeBuffer(handle);
            Assert.That(with.count, Is.EqualTo(before.count + 1));
            Assert.That(with.gpuBytes, Is.EqualTo(before.gpuBytes + 160));
            Assert.That(LiveObjects.Count(0).buffers.count, Is.EqualTo(before.count));
        }

        [Test]
        public void Handles_AreCountedByType_AndSayWhichHoldSomethingDestroyed() {
            var before = LiveObjects.Count(All).handles;
            var go = new GameObject("live objects test");
            int kept = QuickJSNative.RegisterObject(go), other = QuickJSNative.RegisterObject(new Version(1, 2));
            try {
                var with = LiveObjects.Count(All).handles;
                Assert.That(with.count, Is.EqualTo(before.count + 2));
                Assert.That(with.destroyed, Is.EqualTo(before.destroyed));
                Assert.That(with.largest.Single(e => e.name == "System.Version").count, Is.EqualTo(1));
                Object.DestroyImmediate(go);
                Assert.That(LiveObjects.Count(All).handles.destroyed, Is.EqualTo(before.destroyed + 1));
            } finally {
                QuickJSNative.UnregisterObjectForTest(kept);
                QuickJSNative.UnregisterObjectForTest(other);
                if (go != null) Object.DestroyImmediate(go);
            }
            Assert.That(LiveObjects.Count(All).handles.count, Is.EqualTo(before.count));
        }

        [Test]
        public void Largest_IsTheCostliestFirst_AndNoMoreThanAsked() {
            var small = new Mesh { name = "live small", vertices = new Vector3[3] };
            var big = new Mesh { name = "live big", vertices = new Vector3[60000] };
            try {
                var all = LiveObjects.Count(All).meshes.largest;
                Assert.That(Array.FindIndex(all, e => e.name == "live big"), Is.LessThan(Array.FindIndex(all, e => e.name == "live small")));
                Assert.That(LiveObjects.Count(2).meshes.largest.Length, Is.LessThanOrEqualTo(2));
                Assert.That(LiveObjects.Count(0).meshes.largest, Is.Empty);
                Assert.That(LiveObjects.Count(-1).meshes.largest, Is.Empty);
            } finally {
                Object.DestroyImmediate(small);
                Object.DestroyImmediate(big);
            }
        }

        // What ojplay's memoryCounts reads.
        [Test]
        public void FromJs_TheReportIsPlainNumbers_AndLeavesNoHandle() {
            var ctx = new QuickJSContext();
            try {
                ctx.Eval("CS.OneJS.LiveObjects.CountJson(1)");
                int handles = QuickJSNative.GetHandleCount();
                var answer = ctx.Eval(@"
                    var r = JSON.parse(CS.OneJS.LiveObjects.CountJson(3));
                    [typeof r.meshes.count, typeof r.textures.heapBytes, typeof r.renderTextures.gpuBytes, typeof r.materials.count, typeof r.gameObjects.count,
                     typeof r.buffers.count, typeof r.handles.destroyed, typeof r.heap.engineFree, typeof r.heap.scriptUsed, Array.isArray(r.meshes.largest)].join()
                ");
                Assert.That(answer, Is.EqualTo(string.Join(",", Enumerable.Repeat("number", 9)) + ",true"));
                Assert.That(QuickJSNative.GetHandleCount(), Is.EqualTo(handles));
            } finally {
                ctx.Dispose();
                QuickJSNative.ClearAllHandles();
            }
        }
    }
}
