using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OneJS.Lighting;
using OneJS.Models;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace OneJS.Tests.Models {
    /// <summary>
    /// What a drawn mesh and a loaded picture leave in memory: ModelBridge.SetMeshOnce, which keeps no
    /// copy of the vertices it uploads, the SetMesh after it, and Network.LoadTextureFromUrl's
    /// `readable`. In a browser each copy is in the 2 GB heap the whole game has.
    /// </summary>
    public class MeshMemoryEditModeTests {
        [SetUp]
        public void NewScene() {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            ModelBridge.BeginScene();
        }

        [TearDown]
        public void Dispose() => ModelBridge.DisposeAll();

        static readonly float[] Square = { -1, -1, 0, -1, 1, 0, 1, 1, 0, 1, -1, 0 };
        static readonly uint[] TwoTriangles = { 0, 1, 2, 0, 2, 3 };
        static readonly float[] Normals = { 0, 0, -1, 0, 1, 0, 1, 0, 0, 0, 0, 1 };
        static readonly float[] Colors = { 0.1f, 0.2f, 0.3f, 1, 0.4f, 0.5f, 0.6f, 1, 0.7f, 0.8f, 0.9f, 1, 1, 0, 0.5f, 1 };
        static readonly float[] Uvs = { 0, 0, 0, 1, 1, 1, 1, 0 };
        static readonly float[] Weights = { 1, 0, 0.5f, 0.5f, 0, 1, 0.25f, 0.75f };

        public enum Kind { Plain, NormalsComputed, Colours, Splat, SplatWithColours, Sway, LayeredSway }

        // A model of each kind with nothing in it yet, and the streams it takes.
        static int Make(Kind kind, Texture picture, out float[] normals, out float[] colors, out float[] uvs, out float[] weights, out float[] sway) {
            bool splat = kind is Kind.Splat or Kind.SplatWithColours;
            normals = kind == Kind.NormalsComputed ? null : Normals;
            colors = kind is Kind.Colours or Kind.SplatWithColours ? Colors : null;
            uvs = splat || kind == Kind.Plain ? Uvs : null;
            weights = splat ? Weights : null;
            sway = kind == Kind.Sway ? new[] { 0, 0.25f, 0.5f, 1 } : kind == Kind.LayeredSway ? Enumerable.Range(0, 16).Select(i => i / 16f).ToArray() : null;
            int model = ModelBridge.CreateMesh(normals != null, colors != null, uvs != null, 1, 1, 1, 1);
            if (splat) Assert.That(ModelBridge.SetMeshSplat(model, picture, picture, null, null, 1, 1, 0), Is.Empty);
            if (kind == Kind.Sway) Assert.That(ModelBridge.SetMeshSway(model), Is.Empty);
            if (kind == Kind.LayeredSway) Assert.That(ModelBridge.SetMeshSwayLayers(model), Is.Empty);
            return model;
        }

        static Vector3[] V3(float[] f) => f == null ? null : Enumerable.Range(0, f.Length / 3).Select(i => new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2])).ToArray();
        static Vector2[] V2(float[] f) => f == null ? null : Enumerable.Range(0, f.Length / 2).Select(i => new Vector2(f[i * 2], f[i * 2 + 1])).ToArray();

        // Every byte the GPU holds for a mesh, stream by stream and then the indices.
        static string OnTheGpu(Mesh mesh) {
            var said = "";
            for (int s = 0; s < mesh.vertexBufferCount; s++) {
                using var buffer = mesh.GetVertexBuffer(s);
                var bytes = new byte[buffer.count * buffer.stride];
                buffer.GetData(bytes);
                said += $"stream {s}, {buffer.stride} a vertex: {BitConverter.ToString(bytes)}\n";
            }
            using var indices = mesh.GetIndexBuffer();
            var drawn = new byte[indices.count * indices.stride];
            indices.GetData(drawn);
            return said + $"indices, {indices.stride} each: {BitConverter.ToString(drawn)}, bounds {mesh.bounds}, sub mesh {mesh.GetSubMesh(0)}";
        }

        static Texture2D Picture() {
            var t = new Texture2D(4, 4);
            t.SetPixels(Enumerable.Repeat(Color.red, 16).ToArray());
            t.Apply();
            return t;
        }

        static void NeedsAGpu() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("reads the GPU's own buffers");
        }

        [Test]
        public void Once_PutsOnTheGpuWhatSetDoes_AndLeavesNothingToRead([Values] Kind kind) {
            NeedsAGpu();
            var picture = Picture();
            try {
                int kept = Make(kind, picture, out var normals, out var colors, out var uvs, out var weights, out var sway);
                Assert.That(ModelBridge.SetMesh(kept, V3(Square), TwoTriangles, V3(normals), colors, V2(uvs), weights, sway), Is.Empty);
                int once = Make(kind, picture, out _, out _, out _, out _, out _);
                Assert.That(ModelBridge.SetMeshOnce(once, Square, TwoTriangles, normals, colors, uvs, weights, sway), Is.Empty);

                Assert.That(ModelBridge.MeshOf(kept).isReadable, Is.True, "SetMesh's can be written again");
                Assert.That(ModelBridge.MeshOf(once).isReadable, Is.False, "SetMeshOnce's is on the GPU alone");
                Assert.That(ModelBridge.KeptBytes(once), Is.Zero, "and nothing is kept beside it");
                Assert.That(ModelBridge.KeptBytes(kept), Is.GreaterThan(0), "where SetMesh keeps what a set may leave out");
                Assert.That(OnTheGpu(ModelBridge.MeshOf(once)), Is.EqualTo(OnTheGpu(ModelBridge.MeshOf(kept))));
                Assert.That(ModelBridge.Height(once), Is.EqualTo(2).Within(1e-5f));
            } finally {
                Object.DestroyImmediate(picture);
            }
        }

        [Test]
        public void Once_TakesEveryKindOfIndices_AtTheMeshsWidth() {
            NeedsAGpu();
            foreach (var indices in new TypedArrayView[] { TwoTriangles, new[] { 0, 1, 2, 0, 2, 3 }, new ushort[] { 0, 1, 2, 0, 2, 3 } }) {
                int small = ModelBridge.CreateMesh(false, false, false, 1, 1, 1, 1);
                Assert.That(ModelBridge.SetMeshOnce(small, Square, indices, null, null, null, null, null), Is.Empty);
                Assert.That(Indices(small), Is.EqualTo(new uint[] { 0, 1, 2, 0, 2, 3 }), indices.ElementType.Name);
                Assert.That(ModelBridge.MeshOf(small).indexFormat, Is.EqualTo(IndexFormat.UInt16));

                int large = ModelBridge.CreateMesh(false, false, false, 1, 1, 1, 1);
                Assert.That(ModelBridge.SetMeshOnce(large, new float[70000 * 3], indices, null, null, null, null, null), Is.Empty);
                Assert.That(ModelBridge.MeshOf(large).indexFormat, Is.EqualTo(IndexFormat.UInt32));
                Assert.That(Indices(large), Is.EqualTo(new uint[] { 0, 1, 2, 0, 2, 3 }), indices.ElementType.Name);
            }
        }

        static uint[] Indices(int model) {
            using var buffer = ModelBridge.MeshOf(model).GetIndexBuffer();
            if (buffer.stride == 4) {
                var wide = new uint[buffer.count];
                buffer.GetData(wide);
                return wide;
            }
            var narrow = new ushort[buffer.count];
            buffer.GetData(narrow);
            return narrow.Select(i => (uint)i).ToArray();
        }

        // The mesh a cart did set again: every actor and scatter of it follows, and it is an ordinary mesh from then on.
        [Test]
        public void SetAfterOnce_DrawsTheNewVertices_InEveryActor_AndKeepsWhatSetKeeps([Values] Kind kind) {
            NeedsAGpu();
            var picture = Picture();
            try {
                int model = Make(kind, picture, out var normals, out var colors, out var uvs, out var weights, out var sway);
                Assert.That(ModelBridge.SetMeshOnce(model, Square, TwoTriangles, normals, colors, uvs, weights, sway), Is.Empty);
                var actors = new[] { ModelBridge.Spawn(model, 0, 0, 0, 0, 1, true, true), ModelBridge.Spawn(model, 3, 0, 0, 0, 1, true, true) };
                var first = ModelBridge.MeshOf(model);
                var filters = actors.SelectMany(a => ModelBridge.ActorObject(a).GetComponentsInChildren<MeshFilter>(true)).ToArray();
                Assert.That(filters.Length, Is.EqualTo(2));
                Assert.That(filters.Select(f => f.sharedMesh), Is.All.EqualTo(first));

                var tall = V3(Square).Select(p => p * 2).ToArray();
                Assert.That(ModelBridge.SetMesh(model, tall, TwoTriangles, V3(normals), colors, V2(uvs), weights, sway), Is.Empty);
                var second = ModelBridge.MeshOf(model);
                Assert.That(first == null, Is.True, "the first mesh went");
                Assert.That(filters.Select(f => f.sharedMesh), Is.All.EqualTo(second));
                Assert.That(ModelBridge.Height(model), Is.EqualTo(4).Within(1e-5f));

                // Everything but the positions left out, which is what SetMesh allows.
                Assert.That(ModelBridge.SetMesh(model, V3(Square), null, null, null, null), Is.Empty);
                Assert.That(ModelBridge.MeshOf(model), Is.EqualTo(second), "and is written in place from here");
                int kept = Make(kind, picture, out _, out _, out _, out _, out _);
                Assert.That(ModelBridge.SetMesh(kept, V3(Square), TwoTriangles, V3(normals), colors, V2(uvs), weights, sway), Is.Empty);
                Assert.That(OnTheGpu(second), Is.EqualTo(OnTheGpu(ModelBridge.MeshOf(kept))), "as if it had always been set");
            } finally {
                Object.DestroyImmediate(picture);
            }
        }

        [Test]
        public void SetAfterOnce_SaysWhichStreamIsMissing_AndChangesNothing() {
            int model = ModelBridge.CreateMesh(true, true, true, 1, 1, 1, 1);
            Assert.That(ModelBridge.SetMeshOnce(model, Square, TwoTriangles, Normals, Colors, Uvs, null, null), Is.Empty);
            var mesh = ModelBridge.MeshOf(model);
            const string Again = "again, since this mesh kept no copy of its first";
            Assert.That(ModelBridge.SetMesh(model, V3(Square), TwoTriangles, null, Colors, V2(Uvs)), Does.StartWith($"normals are required {Again}"));
            Assert.That(ModelBridge.SetMesh(model, V3(Square), TwoTriangles, V3(Normals), null, V2(Uvs)), Does.StartWith($"colors are required {Again}"));
            Assert.That(ModelBridge.SetMesh(model, V3(Square), TwoTriangles, V3(Normals), Colors, null), Does.StartWith($"uvs are required {Again}"));
            Assert.That(ModelBridge.SetMesh(model, V3(Square), null, V3(Normals), Colors, V2(Uvs)), Does.StartWith($"indices are required {Again}"));
            Assert.That(ModelBridge.MeshOf(model), Is.EqualTo(mesh));
            Assert.That(mesh.vertexCount, Is.EqualTo(4), "still drawn");
        }

        [Test]
        public void Once_IsTheFirstVerticesOnly_AndRefusesPartOfAVertex() {
            int model = ModelBridge.CreateMesh(false, false, false, 1, 1, 1, 1);
            Assert.That(ModelBridge.SetMeshOnce(model, new float[4], TwoTriangles, null, null, null, null, null), Is.EqualTo("positions has 4 numbers, which is not 3 a vertex"));
            Assert.That(ModelBridge.SetMeshOnce(model, null, TwoTriangles, null, null, null, null, null), Is.EqualTo("positions are required"));
            Assert.That(ModelBridge.SetMeshOnce(model, Square, null, null, null, null, null, null), Is.EqualTo("indices are required"));
            Assert.That(ModelBridge.SetMeshOnce(model, new uint[12], TwoTriangles, null, null, null, null, null), Is.EqualTo("positions are a UInt32[]; give a Float32Array"));
            Assert.That(ModelBridge.SetMeshOnce(model, Square, Square, null, null, null, null, null), Is.EqualTo("indices are a Single[]; give a Uint32Array or a Uint16Array"));
            Assert.That(ModelBridge.SetMeshOnce(model, Square, new[] { 0, 1, -2 }, null, null, null, null, null), Does.StartWith("index 2 is -2, and there are"));
            Assert.That(ModelBridge.SetMeshOnce(model, Square, TwoTriangles, null, null, null, null, null), Is.Empty);
            Assert.That(ModelBridge.SetMeshOnce(model, Square, TwoTriangles, null, null, null, null, null), Does.Contain("with SetMesh"));
            Assert.That(ModelBridge.SetMeshOnce(-1, null, null, null, null, null, null, null), Is.EqualTo("there is no mesh model -1"), "how onejs-play asks whether it is here");
        }

        [Test]
        public void VertexAlphaBelowOne_IsStillSeeThrough_WhenTheColourChanges() {
            int model = ModelBridge.CreateMesh(false, true, false, 1, 1, 1, 1);
            var clear = Enumerable.Repeat(0.5f, 16).ToArray();
            Assert.That(ModelBridge.SetMeshOnce(model, Square, TwoTriangles, null, clear, null, null, null), Is.Empty);
            int queue = ModelBridge.MaterialOf(model).renderQueue;
            Assert.That(queue, Is.GreaterThanOrEqualTo((int)RenderQueue.Transparent));
            Assert.That(ModelBridge.SetMeshColor(model, 1, 0, 0, 1), Is.Empty);
            Assert.That(ModelBridge.MaterialOf(model).renderQueue, Is.EqualTo(queue), "its vertices are what is clear");
        }

        [Test]
        public void ABake_IsToldToSetTheTrianglesFirst_AndThenReadsThem() {
            int model = ModelBridge.CreateMesh(false, false, false, 1, 1, 1, 1);
            Assert.That(ModelBridge.SetMeshOnce(model, Square, TwoTriangles, null, null, null, null, null), Is.Empty);
            LogAssert.Expect(LogType.Error, new Regex("kept no copy of its triangles.*SetMesh first"));
            Assert.That(ModelBridge.LightMesh(model), Is.Empty);
            Assert.That(ModelBridge.SetLightUnwrap(model, new uint[] { 0, 1, 2, 3 }, Uvs, TwoTriangles), Does.Contain("SetMesh first"));
            Assert.That(ModelBridge.SetMesh(model, V3(Square), TwoTriangles, null, null, null), Is.Empty);
            Assert.That(ModelBridge.LightMesh(model), Is.Not.Empty);
            Assert.That(ModelBridge.SetLightUnwrap(model, new uint[] { 0, 1, 2, 3 }, Uvs, TwoTriangles), Is.Empty);
        }

        // A level made, drawn and let go, five times over: nothing of it may stay.
        [Test]
        public void MakingAndUnloadingALevel_LeavesNoMeshMaterialOrPicture() {
            var before = Held();
            for (int visit = 0; visit < 5; visit++) {
                var picture = Picture();
                int model = Make(Kind.SplatWithColours, picture, out var normals, out var colors, out var uvs, out var weights, out _);
                Assert.That(ModelBridge.SetMeshOnce(model, Square, TwoTriangles, normals, colors, uvs, weights, null), Is.Empty);
                int flames = Make(Kind.Colours, picture, out normals, out colors, out _, out _, out _);
                Assert.That(ModelBridge.SetMeshOnce(flames, Square, TwoTriangles, normals, colors, null, null, null), Is.Empty);
                Assert.That(ModelBridge.SetMesh(flames, V3(Square), TwoTriangles, V3(normals), colors, null), Is.Empty);
                int a = ModelBridge.Spawn(model, 0, 0, 0, 0, 1, true, true), b = ModelBridge.Spawn(flames, 0, 0, 0, 0, 1, true, true);
                ModelBridge.Destroy(a);
                ModelBridge.Destroy(b);
                Assert.That(ModelBridge.Unload(model), Is.True);
                Assert.That(ModelBridge.Unload(flames), Is.True);
                Object.DestroyImmediate(picture);
            }
            Assert.That(ModelBridge.GroundCopyCount, Is.Zero);
            Assert.That(Held(), Is.EqualTo(before));
        }

        static string Held() =>
            $"{Resources.FindObjectsOfTypeAll<Mesh>().Count(m => m.name.StartsWith("mesh"))} meshes, "
            + $"{Resources.FindObjectsOfTypeAll<Material>().Count(m => m.name == "mesh" || m.shader.name.StartsWith("OneJS/"))} materials, "
            + $"{Resources.FindObjectsOfTypeAll<RenderTexture>().Length} render textures, {Resources.FindObjectsOfTypeAll<Texture2D>().Count(t => t.width == 4 && t.height == 4 && t.name == "")} pictures";

        // The way tex.image(picture).pixels() reads one: drawn into a target, and the target read back.
        [UnityTest]
        public IEnumerator APicture_KeepsNoPixels_UnlessAsked_AndIsReadOnTheGpuEitherWay() {
            NeedsAGpu();
            var file = Path.Combine(Path.GetTempPath(), $"onejs-picture-{Guid.NewGuid():N}.png");
            var made = Picture();
            File.WriteAllBytes(file, made.EncodeToPNG());
            Object.DestroyImmediate(made);
            var url = new Uri(file).AbsoluteUri;
            try {
                foreach (var readable in new[] { false, true }) {
                    var loading = Network.LoadTextureFromUrl(url, readable);
                    while (!loading.IsCompleted) yield return null;
                    var picture = loading.Result;
                    Assert.That(picture.isReadable, Is.EqualTo(readable));
                    var target = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                    Graphics.Blit(picture, target);
                    var read = TextureRead.Start(target);
                    while (!read.Done) {
                        AsyncGPUReadback.WaitAllRequests();
                        yield return null;
                    }
                    Assert.That(read.Error, Is.Null.Or.Empty);
                    Assert.That(read.Texels.Take(4), Is.EqualTo(new[] { 1f, 0, 0, 1 }).Within(1e-3f), $"readable {readable}");
                    Object.DestroyImmediate(target);
                    Object.DestroyImmediate(picture);
                }
                var plain = Network.LoadTextureFromUrl(url);
                while (!plain.IsCompleted) yield return null;
                Assert.That(plain.Result.isReadable, Is.True, "the call without it is as it was");
                Object.DestroyImmediate(plain.Result);
            } finally {
                File.Delete(file);
            }
        }

        // What onejs-play sends.
        [Test]
        public void FromJs_FlatArraysAndNullsArrive() {
            var ctx = new QuickJSContext();
            try {
                var answer = ctx.Eval(@"
                    var b = CS.OneJS.Models.ModelBridge;
                    var id = b.CreateMesh(true, true, true, 1, 1, 1, 1);
                    id + '|' + b.SetMeshOnce(-1, null, null, null, null, null, null, null)
                       + '|' + b.SetMeshOnce(id, new Float32Array(12), new Uint16Array([0, 1, 2, 0, 2, 3]), new Float32Array(12), new Float32Array(12).fill(0.5), new Float32Array(8), null, null);
                ");
                var parts = answer.Split('|');
                Assert.That(parts[1], Is.EqualTo("there is no mesh model -1"));
                Assert.That(parts[2], Is.Empty);
                Assert.That(ModelBridge.MeshOf(int.Parse(parts[0])).isReadable, Is.False);
            } finally {
                ctx.Dispose();
                QuickJSNative.ClearAllHandles();
            }
        }
    }
}
