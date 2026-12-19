using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace OneJS.Models {
    public static partial class ModelBridge {
        struct TextureSlot {
            public Material source;
            public Worn worn;
        }

        sealed class Worn {
            public Material material;
            public Texture picture;
            public Action releasePicture;
            public int users;
        }

        // Original material (including its shader variant) and the picture the cart gave.
        sealed class ByPair : IEqualityComparer<(Material, Texture)> {
            public bool Equals((Material, Texture) a, (Material, Texture) b) => ReferenceEquals(a.Item1, b.Item1) && ReferenceEquals(a.Item2, b.Item2);
            public int GetHashCode((Material, Texture) k) => RuntimeHelpers.GetHashCode(k.Item1) * 31 + RuntimeHelpers.GetHashCode(k.Item2);
        }

        static readonly Dictionary<(Material, Texture), Worn> _worn = new(new ByPair());

        /// <summary>Replaces the base map on every actor material, or restores all originals with null.</summary>
        public static string SetTexture(int actor, Texture texture) => SetActorTexture(actor, texture, null);

        /// <summary>Replaces or restores base maps on this actor's ModelLit materials with the given original name.</summary>
        public static string SetMaterialTexture(int actor, Texture texture, string material) {
            if (string.IsNullOrEmpty(material)) return "give the original name of a material";
            return SetActorTexture(actor, texture, material);
        }

        static string SetActorTexture(int actor, Texture texture, string material) {
            if (!_actors.TryGetValue(actor, out var a) || a.go == null) return "";
            if (texture == null && material == null && a.textureSlots == null) return "";
            if (_models.TryGetValue(a.model, out var m) && m.built != null) return "a mesh model takes its texture through scene.mesh, which every actor of it shares";

            var shader = ModelMaterialGenerator.ModelShader;
            if (shader == null) return "this project draws models with glTFast's own materials, which take no texture of an actor's own";
            if (texture != null && Pixels(texture, "the texture") is string problem) return problem;

            var slots = a.textureSlots ?? ReadTextureSlots(a);
            bool found = false;
            for (int i = 0; i < slots.Length; i++) {
                var r = a.renderers[i];
                if (r == null) continue;
                Material[] materials = null;
                for (int k = 0; k < slots[i].Length; k++) {
                    ref var slot = ref slots[i][k];
                    var source = slot.source;
                    if (source == null || source.shader != shader || (material != null && source.name != material)) continue;
                    found = true;
                    if (slot.worn?.picture == texture) continue;
                    var old = slot.worn;
                    slot.worn = texture == null ? null : Wear(source, texture);
                    materials ??= r.sharedMaterials;
                    materials[k] = slot.worn?.material ?? source;
                    Unwear(source, old);
                }
                if (materials != null) r.sharedMaterials = materials;
            }
            if (material != null && !found) return $"there is no ModelLit material named {material}";
            a.textureSlots = texture == null && material == null ? null : slots;
            return "";
        }

        static TextureSlot[][] ReadTextureSlots(Actor a) {
            var slots = new TextureSlot[a.renderers.Length][];
            for (int i = 0; i < slots.Length; i++) {
                var materials = a.renderers[i] == null ? Array.Empty<Material>() : a.renderers[i].sharedMaterials;
                slots[i] = new TextureSlot[materials.Length];
                for (int k = 0; k < materials.Length; k++) slots[i][k].source = materials[k];
            }
            return slots;
        }

        /// <summary>
        /// The base map of the model's first material that has one, in the file's order.
        /// The model's own picture, so it goes when the model is unloaded.
        /// </summary>
        public static Texture ModelTexture(int model) {
            if (!_models.TryGetValue(model, out var m) || m.template == null || m.built != null) return null;
            foreach (var r in m.template.GetComponentsInChildren<Renderer>(true)) {
                foreach (var material in r.sharedMaterials) {
                    if (material == null) continue;
                    var t = material.HasTexture(BaseMapId) ? material.GetTexture(BaseMapId) : material.mainTexture;
                    if (t != null) return t;
                }
            }
            return null;
        }

        internal static Texture TextureOf(int actor) {
            if (!_actors.TryGetValue(actor, out var a) || a.textureSlots == null) return null;
            foreach (var renderer in a.textureSlots) {
                foreach (var slot in renderer) {
                    if (slot.worn != null) return slot.worn.material.GetTexture(BaseMapId);
                }
            }
            return null;
        }

        internal static int WornMaterialCount => _worn.Count;

        static Worn Wear(Material source, Texture picture) {
            var key = (source, picture);
            if (!_worn.TryGetValue(key, out var worn)) {
                var material = new Material(source) { name = $"{source.name} ({picture.name})" };
                if (!Playing) material.hideFlags = HideFlags.DontSave;
                var bound = WearPicture(picture, out var release);
                material.SetTexture(BaseMapId, bound);
                worn = new Worn { material = material, picture = picture, releasePicture = release };
                _worn.Add(key, worn);
            }
            worn.users++;
            return worn;
        }

        // A pack owns the Texture2D and its sampling settings. Other pictures keep the
        // shared mipmapped copy that procedural textures can refresh after drawing.
        static Texture WearPicture(Texture picture, out Action release) {
#if ONEJS_ASSETBUNDLE
            if (_packedTextureOwners.TryGetValue(picture, out var owner)) {
                owner.users++;
                release = owner.Release;
                return picture;
            }
#endif
            var copy = TakeGroundCopy(picture);
            release = () => ReleaseGroundCopy(copy);
            return copy;
        }

        static void Unwear(Material source, Worn worn) {
            if (worn == null || --worn.users > 0) return;
            _worn.Remove((source, worn.picture));
            Kill(worn.material);
            worn.releasePicture();
        }

        // The actor is going away, so there is no renderer to restore.
        static void TakeOffTexture(Actor a) {
            if (a.textureSlots == null) return;
            foreach (var renderer in a.textureSlots) {
                foreach (var slot in renderer) Unwear(slot.source, slot.worn);
            }
            a.textureSlots = null;
        }

        static void StopTextures() {
            foreach (var a in _actors.Values) TakeOffTexture(a);
        }
    }
}
