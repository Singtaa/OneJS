#if ONEJS_ASSETBUNDLE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace OneJS.Models {
    public static partial class ModelBridge {
        const string PackedModelPrefix = "models-v1/";
        static readonly Regex PackedModelId = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9_-]*\z");

        public static int ModelPackVersion => 1;

        /// <summary>Loads all requested actor templates from a verified Unity AssetBundle, in ID order.</summary>
        public static async Task<string> LoadModelPack(byte[] bytes, string directory) {
            var ids = directory.Split('\n');
            if (ids.Any(id => !PackedModelId.IsMatch(id)) || ids.Select(id => id.ToLowerInvariant()).Distinct().Count() != ids.Length) {
                throw new ArgumentException("a model pack needs unique model IDs");
            }

            int generation = _generation;
            var defer = LoadAgent();
            var bundleLoad = AssetBundle.LoadFromMemoryAsync(bytes);
            await Awaitable.FromAsyncOperation(bundleLoad);
            var bundle = bundleLoad.assetBundle;
            if (bundle == null) throw new ArgumentException("could not open the Unity model pack for this platform");

            var templates = new List<Model>(ids.Length);
            try {
                CheckModelGeneration(generation);
                if (bundle.isStreamedSceneAssetBundle) throw new ArgumentException("a model pack must contain prefabs");
                foreach (var id in ids) {
                    var request = bundle.LoadAssetAsync<GameObject>(PackedModelPrefix + id);
                    await Awaitable.FromAsyncOperation(request);
                    CheckModelGeneration(generation);
                    if (request.asset is not GameObject prefab) throw new ArgumentException($"model pack has no prefab for {id}");
                    PreparePackedPrefab(prefab, id);
                    var template = NewModelTemplate();
                    try {
                        var instance = Object.Instantiate(prefab, template.transform, false);
                        instance.SetActive(true);
                        templates.Add(await PrepareModel(template, defer, generation));
                    } catch {
                        Kill(template);
                        throw;
                    }
                }
                CheckModelGeneration(generation);
            } catch {
                foreach (var template in templates) Free(template);
                bundle.Unload(true);
                throw;
            }

            int remaining = templates.Count;
            Action release = () => {
                if (--remaining == 0) bundle.Unload(true);
            };
            var handles = new int[templates.Count];
            for (int i = 0; i < templates.Count; i++) {
                var model = templates[i];
                model.releasePack = release;
                handles[i] = ++_next;
                _models.Add(handles[i], model);
            }
            return string.Join(",", handles);
        }

        static void PreparePackedPrefab(GameObject prefab, string id) {
            foreach (var component in prefab.GetComponentsInChildren<Component>(true)) {
                if (component is Transform or MeshFilter or MeshRenderer or SkinnedMeshRenderer or Animation) continue;
                throw new ArgumentException($"model pack prefab {id} contains a component other than meshes and legacy animation");
            }
            var renderers = prefab.GetComponentsInChildren<Renderer>(true);
            var shader = ModelMaterialGenerator.ModelShader;
            if (renderers.Length == 0 || shader == null) throw new ArgumentException($"could not render model pack prefab {id}");
            foreach (var renderer in renderers) {
                var mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null || !mesh.isReadable) throw new ArgumentException($"model pack prefab {id} needs readable meshes");
                var materials = renderer.sharedMaterials;
                if (materials.Length == 0) throw new ArgumentException($"model pack prefab {id} needs a material");
                foreach (var material in materials) {
                    if (material == null || material.shader == null || material.shader.name != shader.name) {
                        throw new ArgumentException($"model pack prefab {id} needs {shader.name} materials");
                    }
                    // Use the shader and variants shipped with the player for actors.
                    material.shader = shader;
                }
            }
        }
    }
}
#endif
