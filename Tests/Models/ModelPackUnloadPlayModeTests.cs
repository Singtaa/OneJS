#if UNITY_EDITOR && ONEJS_ASSETBUNDLE
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NUnit.Framework;
using OneJS.Models;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace OneJS.Tests.Models {
    /// <summary>
    /// Freeing a whole model pack (ModelBridge.UnloadModelPack): all of it, or none while the scene
    /// uses any. The pack is built before play mode: two boxes, "a" with a clip, and the loose picture "red".
    /// </summary>
    public class ModelPackUnloadPlayModeTests : IPrebuildSetup, IPostBuildCleanup {
        const string AssetFolder = "Assets/ModelPackUnloadFixture";
        static string PackFolder => Path.GetFullPath("Temp/ModelPackUnloadFixture");
        static string PackFile => Path.Combine(PackFolder, "boxes");

        int[] _models;
        int _pictures;

        public void Setup() {
            Cleanup();
            AssetDatabase.CreateFolder("Assets", "ModelPackUnloadFixture");
            var picture = new Texture2D(4, 4) { name = "red" };
            picture.SetPixels(Enumerable.Repeat(Color.red, 16).ToArray());
            picture.Apply();
            AssetDatabase.CreateAsset(picture, $"{AssetFolder}/red.asset");
            var material = new Material(Resources.Load<Shader>("OneJS/ModelLit"));
            material.SetTexture("_BaseMap", picture);
            AssetDatabase.CreateAsset(material, $"{AssetFolder}/box.mat");
            var clip = new AnimationClip { legacy = true };
            clip.SetCurve("", typeof(Transform), "localPosition.y", AnimationCurve.Linear(0, 0, 1, 1));
            AssetDatabase.CreateAsset(clip, $"{AssetFolder}/hop.anim");
            foreach (var id in new[] { "a", "b" }) {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.DestroyImmediate(box.GetComponent<Collider>());
                var mesh = Object.Instantiate(box.GetComponent<MeshFilter>().sharedMesh);
                AssetDatabase.CreateAsset(mesh, $"{AssetFolder}/{id}-mesh.asset");
                box.GetComponent<MeshFilter>().sharedMesh = mesh;
                box.GetComponent<MeshRenderer>().sharedMaterial = material;
                if (id == "a") box.AddComponent<Animation>().AddClip(clip, "hop");
                PrefabUtility.SaveAsPrefabAsset(box, $"{AssetFolder}/{id}.prefab");
                Object.DestroyImmediate(box);
            }
            Directory.CreateDirectory(PackFolder);
            BuildPipeline.BuildAssetBundles(PackFolder, new[] {
                new AssetBundleBuild {
                    assetBundleName = "boxes",
                    assetNames = new[] { $"{AssetFolder}/a.prefab", $"{AssetFolder}/b.prefab", $"{AssetFolder}/red.asset" },
                    addressableNames = new[] { "models-v1/a", "models-v1/b", "textures-v1/red" },
                },
            }, BuildAssetBundleOptions.None, EditorUserBuildSettings.activeBuildTarget);
        }

        public void Cleanup() {
            AssetDatabase.DeleteAsset(AssetFolder);
            if (Directory.Exists(PackFolder)) Directory.Delete(PackFolder, true);
        }

        static IEnumerator Wait(Task task) {
            while (!task.IsCompleted) yield return null;
            Assert.That(task.Exception, Is.Null);
        }

        IEnumerator LoadPack() {
            var load = ModelBridge.LoadModelPackAssets(File.ReadAllBytes(PackFile), "a\nb", "red");
            yield return Wait(load);
            var parts = load.Result.Split(';');
            _models = parts[0].Split(',').Select(int.Parse).ToArray();
            _pictures = int.Parse(parts[1]);
        }

        static IEnumerator LoadFile(string name, System.Action<int> done, [CallerFilePath] string here = "") {
            var load = ModelBridge.Load(Path.Combine(Path.GetDirectoryName(here), "Fixtures~", name));
            yield return Wait(load);
            done(load.Result);
        }

        static int Spawn(int model) => ModelBridge.Spawn(model, 0, 0, 0, 0, 1, false, false);

        [UnitySetUp]
        public IEnumerator Load() {
            ModelBridge.BeginScene();
            yield return LoadPack();
        }

        [TearDown]
        public void Clean() => ModelBridge.DisposeAll();

        void AssertWhole() {
            Assert.That(ModelBridge.ModelTexture(_models[0]) != null, "a refused unload keeps the first model");
            Assert.That(ModelBridge.ModelTexture(_models[1]) != null, "and the second");
            Assert.That(ModelBridge.ModelPackTextures(_pictures).Single() != null, "and the loose picture");
        }

        [UnityTest]
        public IEnumerator AnUnusedPack_GoesWhole_AndLoadsAgain() {
            var picture = ModelBridge.ModelPackTextures(_pictures).Single();
            Assert.That(ModelBridge.UnloadModelPack(_models[0]), Is.EqualTo(""));
            Assert.That(picture == null, "the bundle's assets are destroyed with it");
            Assert.That(ModelBridge.ModelPackTextures(_pictures), Is.Empty);
            foreach (var model in _models) Assert.Throws<System.ArgumentException>(() => Spawn(model));
            Assert.That(ModelBridge.UnloadModelPack(_models[1]), Is.EqualTo(""), "a pack already gone is not an error");
            // Unity refuses to open a bundle that is still open, so this load also says the first was closed.
            yield return LoadPack();
            AssertWhole();
        }

        [UnityTest]
        public IEnumerator AnyHandleNamesThePack() {
            Assert.That(ModelBridge.UnloadModelPack(_pictures), Is.EqualTo(""));
            Assert.Throws<System.ArgumentException>(() => Spawn(_models[0]));
            yield break;
        }

        [UnityTest]
        public IEnumerator Bodies_KeepAllOfIt_UntilTheLastIsGone() {
            int first = Spawn(_models[1]), second = Spawn(_models[1]);
            Assert.That(ModelBridge.UnloadModelPack(_models[0]), Is.EqualTo("2 bodies of it are in the scene"));
            ModelBridge.Destroy(first);
            Assert.That(ModelBridge.UnloadModelPack(_models[0]), Is.EqualTo("a body of it is in the scene"));
            AssertWhole();
            ModelBridge.Destroy(second);
            Assert.That(ModelBridge.UnloadModelPack(_models[0]), Is.EqualTo(""));
            yield break;
        }

        [UnityTest]
        public IEnumerator AScatter_KeepsIt() {
            int scatter = ModelBridge.Scatter(_models[0], new float[] { 0, 0, 0, 0, 1 });
            Assert.That(ModelBridge.UnloadModelPack(_models[1]), Is.EqualTo("a scatter draws one of its models"));
            AssertWhole();
            ModelBridge.DestroyScatter(scatter);
            Assert.That(ModelBridge.UnloadModelPack(_models[1]), Is.EqualTo(""));
            yield break;
        }

        [UnityTest]
        public IEnumerator AModelPlayingItsClips_KeepsIt() {
            int other = 0;
            yield return LoadFile("cubes.glb", m => other = m);
            Assert.That(ModelBridge.TakeClips(other, _models[0]), Is.EqualTo(""));
            Assert.That(ModelBridge.UnloadModelPack(_models[0]), Is.EqualTo("another model plays its clips"));
            AssertWhole();
            Assert.That(ModelBridge.Unload(other), Is.True);
            Assert.That(ModelBridge.UnloadModelPack(_models[0]), Is.EqualTo(""));
        }

        [UnityTest]
        public IEnumerator AnotherBodyWearingItsPicture_KeepsIt() {
            int other = 0;
            yield return LoadFile("cubes.glb", m => other = m);
            int body = Spawn(other);
            Assert.That(ModelBridge.SetTexture(body, ModelBridge.ModelPackTextures(_pictures).Single()), Is.EqualTo(""));
            Assert.That(ModelBridge.UnloadModelPack(_models[0]), Is.EqualTo("another body wears one of its pictures"));
            AssertWhole();
            Assert.That(ModelBridge.SetTexture(body, null), Is.EqualTo(""));
            Assert.That(ModelBridge.UnloadModelPack(_models[0]), Is.EqualTo(""));
        }
    }
}
#endif
