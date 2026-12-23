#if ONEJS_ASSETBUNDLE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace OneJS.Models {
    public static partial class ModelBridge {
        const string PackedModelPrefix = "models-v1/";
        const string PackedTexturePrefix = "textures-v1/";
        static readonly Regex PackedModelId = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9_-]*\z");
        static readonly Dictionary<Texture, Pack> _packedTextureOwners = new();
        static readonly Dictionary<int, Pack> _packTextures = new();
        // By every handle a pack gave out: its models' and its texture directory's.
        static readonly Dictionary<int, Pack> _packs = new();

        sealed class Pack {
            public AssetBundle bundle;
            public string file;
            public Texture2D[] textures;
            public HashSet<Texture2D> pictures;
            public int[] models;
            // Its texture directory's handle, 0 without one.
            public int directory;
            public int users;

            public void Release() {
                if (--users > 0) return;
                foreach (var picture in pictures) _packedTextureOwners.Remove(picture);
                foreach (var model in models) _packs.Remove(model);
                _packs.Remove(directory);
                Close();
            }

            public void Close() {
                if (bundle != null) bundle.Unload(true);
                File.Delete(file);
            }
        }

        public static int ModelPackVersion => 1;

        /// <summary>Loads the requested model handles in ID order.</summary>
        public static async Task<string> LoadModelPack(TypedArrayView bytes, string directory) =>
            (await ReadModelPack(bytes, directory, "")).models;

        /// <summary>Loads the requested models and textures as a unit, returning model handles and the texture directory handle.</summary>
        public static async Task<string> LoadModelPackAssets(TypedArrayView bytes, string directory, string textureDirectory) {
            var loaded = await ReadModelPack(bytes, directory, textureDirectory);
            return $"{loaded.models};{loaded.textures}";
        }

        /// <summary>The requested pack textures in ID order, owned by the current scene.</summary>
        public static Texture2D[] ModelPackTextures(int handle) =>
            _packTextures.TryGetValue(handle, out var pack) ? pack.textures : Array.Empty<Texture2D>();

        /// <summary>Releases the scene's lease on this texture directory.</summary>
        public static void UnloadModelPackTextures(int handle) {
            if (_packTextures.Remove(handle, out var pack)) pack.Release();
        }

        /// <summary>
        /// Frees a whole pack, named by any handle it gave out: its models and its texture directory
        /// together, and with them its bundle. While the scene still uses any of it nothing is freed,
        /// and the answer says what does; "" when it was freed or was already gone.
        /// </summary>
        public static string UnloadModelPack(int handle) {
            if (!_packs.TryGetValue(handle, out var pack)) return "";
            var use = UseOf(pack);
            if (use != "") return use;
            foreach (var model in pack.models) if (_models.Remove(model, out var m)) Free(m);
            UnloadModelPackTextures(pack.directory);
            return "";
        }

        static string UseOf(Pack pack) {
            bool Holds(int model) => Array.IndexOf(pack.models, model) >= 0;
            int bodies = _actors.Values.Count(a => Holds(a.model));
            if (bodies > 0) return bodies == 1 ? "a body of it is in the scene" : $"{bodies} bodies of it are in the scene";
            if (pack.models.Any(Scatters)) return "a scatter draws one of its models";
            if (_models.Any(other => Holds(other.Value.clipsFrom) && !Holds(other.Key))) return "another model plays its clips";
            // Past its own models and directory, a pack's users are the materials that wear its pictures.
            int own = pack.models.Count(_models.ContainsKey) + (_packTextures.ContainsKey(pack.directory) ? 1 : 0);
            return pack.users > own ? "another body wears one of its pictures" : "";
        }

        static void ReleasePackTextures() {
            foreach (var pack in _packTextures.Values) pack.Release();
            _packTextures.Clear();
        }

        static string[] ReadPackIds(string directory, string kind) {
            var ids = directory.Length == 0 ? Array.Empty<string>() : directory.Split('\n');
            if (ids.Any(id => !PackedModelId.IsMatch(id)) || ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Length) {
                throw new ArgumentException($"a model pack needs unique {kind} IDs");
            }
            return ids;
        }

        /// <summary>
        /// The pack as a file, there while its bundle is open. A browser keeps files outside the 2 GB the
        /// game has, where a bundle opened from memory is in it twice: the array it came in and Unity's
        /// own copy.
        /// </summary>
        static string WritePackFile(TypedArrayView bytes) {
            var path = Path.Combine(Application.temporaryCachePath, $"model-pack-{Guid.NewGuid():N}");
            try {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
                var data = bytes.As<byte>();
                file.SetLength(data.Length);
                // A piece at a time through one array: a stream copies a span whole before writing it.
                var piece = new byte[Math.Min(data.Length, 1 << 20)];
                for (int at = 0; at < data.Length; at += piece.Length) {
                    var part = data.Slice(at, Math.Min(piece.Length, data.Length - at));
                    part.CopyTo(piece);
                    file.Write(piece, 0, part.Length);
                }
                return path;
            } catch {
                File.Delete(path);
                throw;
            }
        }

        static async Task<(string models, int textures)> ReadModelPack(TypedArrayView bytes, string directory, string textureDirectory) {
            var ids = ReadPackIds(directory, "model");
            var textureIds = ReadPackIds(textureDirectory, "texture");
            if (ids.Length + textureIds.Length == 0) throw new ArgumentException("a model pack needs at least one model or texture ID");

            int generation = _generation;
            var defer = LoadAgent();
            var templates = new List<Model>(ids.Length);
            var pack = new Pack { file = WritePackFile(bytes), textures = new Texture2D[textureIds.Length], pictures = new HashSet<Texture2D>() };
            try {
                var bundleLoad = AssetBundle.LoadFromFileAsync(pack.file);
                await Awaitable.FromAsyncOperation(bundleLoad);
                var bundle = pack.bundle = bundleLoad.assetBundle;
                if (bundle == null) throw new ArgumentException("could not open the Unity model pack for this platform");
                CheckModelGeneration(generation);
                if (bundle.isStreamedSceneAssetBundle) throw new ArgumentException("a model pack must contain assets");
                foreach (var id in ids) {
                    var request = bundle.LoadAssetAsync<GameObject>(PackedModelPrefix + id);
                    await Awaitable.FromAsyncOperation(request);
                    CheckModelGeneration(generation);
                    if (request.asset is not GameObject prefab) throw new ArgumentException($"model pack has no prefab for {id}");
                    bool painted = PreparePackedPrefab(prefab, id, pack.pictures);
                    var template = NewModelTemplate();
                    try {
                        var instance = Object.Instantiate(prefab, template.transform, false);
                        instance.SetActive(true);
                        var model = await PrepareModel(template, defer, generation);
                        model.hasColorMask = painted;
                        templates.Add(model);
                    } catch {
                        Kill(template);
                        throw;
                    }
                }
                for (int i = 0; i < textureIds.Length; i++) {
                    var request = bundle.LoadAssetAsync<Texture2D>(PackedTexturePrefix + textureIds[i]);
                    await Awaitable.FromAsyncOperation(request);
                    CheckModelGeneration(generation);
                    if (request.asset is not Texture2D texture) throw new ArgumentException($"model pack has no texture for {textureIds[i]}");
                    pack.textures[i] = texture;
                    pack.pictures.Add(texture);
                }
                CheckModelGeneration(generation);
            } catch {
                foreach (var template in templates) Free(template);
                pack.Close();
                throw;
            }

            var handles = new int[templates.Count];
            for (int i = 0; i < templates.Count; i++) {
                var model = templates[i];
                model.releasePack = pack.Release;
                handles[i] = ++_next;
                _models.Add(handles[i], model);
            }
            int textures = 0;
            if (textureIds.Length > 0) {
                textures = ++_next;
                _packTextures.Add(textures, pack);
            }
            pack.models = handles;
            pack.directory = textures;
            foreach (var handle in handles) _packs.Add(handle, pack);
            if (textures != 0) _packs.Add(textures, pack);
            pack.users = templates.Count + (textures == 0 ? 0 : 1);
            foreach (var picture in pack.pictures) _packedTextureOwners.Add(picture, pack);
            return (string.Join(",", handles), textures);
        }

        static bool PreparePackedPrefab(GameObject prefab, string id, HashSet<Texture2D> pictures) {
            bool painted = false;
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
                    if (material.GetTexture(BaseMapId) is Texture2D picture) pictures.Add(picture);
                    bool masked = material.GetTexture(PaintMaskId) != null;
                    material.SetFloat(PaintedId, masked ? 1 : 0);
                    painted |= masked;
                }
            }
            return painted;
        }
    }
}
#endif
