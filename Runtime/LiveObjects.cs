using System;
using System.Collections.Generic;
using OneJS.GPU;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;

namespace OneJS {
    /// <summary>
    /// What is alive right now and what it costs, for finding what a program forgot to let go of:
    /// count, do the thing, undo it, count again.
    ///
    /// Bytes are told apart by where they are. `heapBytes` is this program's own memory, which in a
    /// browser is the 2 GB everything shares; `gpuBytes` is the graphics side's, which is not. A
    /// readable mesh or texture is in both. They are worked out from each object's own sizes, since
    /// a release player does not report them.
    ///
    /// It walks every loaded object, so it is for a check or a test and not for every frame.
    /// Unity's own meshes, textures and materials are counted too: compare two counts.
    /// </summary>
    public static class LiveObjects {
        [Serializable]
        public class Entry {
            /// <summary>The object's name, a material's shader, or a handle's C# type.</summary>
            public string name;
            public int count;
            public long heapBytes, gpuBytes;
        }

        [Serializable]
        public class Kind {
            public int count;
            public long heapBytes, gpuBytes;
            /// <summary>The entries that cost or number the most, objects of one name together.</summary>
            public Entry[] largest;
        }

        [Serializable]
        public class Handles {
            /// <summary>The C# objects JavaScript holds.</summary>
            public int count;
            /// <summary>How many of them are Unity objects destroyed since: a script still holds what is gone.</summary>
            public int destroyed;
            public Entry[] largest;
        }

        [Serializable]
        public class Heap {
            /// <summary>Unity's allocators: in use, taken from the system, and taken but free.</summary>
            public long engineUsed, engineReserved, engineFree;
            /// <summary>The C# heap: in use, and taken from the system.</summary>
            public long scriptUsed, scriptReserved;
        }

        [Serializable]
        public class Report {
            public Kind meshes, textures, renderTextures, materials, gameObjects;
            /// <summary>The compute buffers a script made and has not disposed.</summary>
            public Kind buffers;
            /// <summary>How many clips are loaded, by name. Unity has no size for one, so their bytes are 0.</summary>
            public Kind animationClips, audioClips;
            public Handles handles;
            public Heap heap;
        }

        /// <summary>A <see cref="Report"/> as JSON, which crosses to JavaScript in one call and holds no handle.</summary>
        public static string CountJson(int largest) => JsonUtility.ToJson(Count(largest));

        /// <summary>Everything alive, with the `largest` entries of each kind.</summary>
        public static Report Count(int largest) {
            var types = new Dictionary<Type, int>();
            var handles = new Handles { count = QuickJSNative.CountHandles(types, out int destroyed), destroyed = destroyed };
            var held = new Tally();
            foreach (var t in types) held.Add(t.Key.FullName, 0, 0, t.Value);
            handles.largest = held.Kind(largest).largest;

            GPUBridge.CountBuffers(out int buffers, out long bufferBytes);
            return new Report {
                meshes = All<Mesh>(largest, m => m.name, MeshBytes, m => m.isReadable),
                textures = All<Texture>(largest, Label, TextureBytes, t => t.isReadable, t => t is not RenderTexture),
                renderTextures = All<RenderTexture>(largest, Label, TextureBytes, _ => false),
                materials = All<Material>(largest, m => m.shader != null ? m.shader.name : m.name, _ => 0, _ => false),
                gameObjects = All<GameObject>(largest, g => g.name, _ => 0, _ => false),
                buffers = new Kind { count = buffers, gpuBytes = bufferBytes, largest = Array.Empty<Entry>() },
                animationClips = All<AnimationClip>(largest, c => c.name, _ => 0, _ => false),
                audioClips = All<AudioClip>(largest, c => c.name, _ => 0, _ => false),
                handles = handles,
                heap = new Heap {
                    engineUsed = Profiler.GetTotalAllocatedMemoryLong(),
                    engineReserved = Profiler.GetTotalReservedMemoryLong(),
                    engineFree = Profiler.GetTotalUnusedReservedMemoryLong(),
                    scriptUsed = Profiler.GetMonoUsedSizeLong(),
                    scriptReserved = Profiler.GetMonoHeapSizeLong(),
                },
            };
        }

        sealed class Tally {
            readonly Dictionary<string, Entry> _byName = new();
            int _count;
            long _heap, _gpu;

            public void Add(string name, long heap, long gpu, int count = 1) {
                if (!_byName.TryGetValue(name, out var e)) _byName[name] = e = new Entry { name = name };
                e.count += count;
                e.heapBytes += heap;
                e.gpuBytes += gpu;
                _count += count;
                _heap += heap;
                _gpu += gpu;
            }

            public Kind Kind(int largest) {
                var entries = new List<Entry>(_byName.Values);
                entries.Sort((a, b) => {
                    int bytes = (b.heapBytes + b.gpuBytes).CompareTo(a.heapBytes + a.gpuBytes);
                    if (bytes != 0) return bytes;
                    int count = b.count.CompareTo(a.count);
                    return count != 0 ? count : string.CompareOrdinal(a.name, b.name);
                });
                if (entries.Count > largest) entries.RemoveRange(Math.Max(0, largest), entries.Count - Math.Max(0, largest));
                return new Kind { count = _count, heapBytes = _heap, gpuBytes = _gpu, largest = entries.ToArray() };
            }
        }

        static Kind All<T>(int largest, Func<T, string> name, Func<T, long> bytes, Func<T, bool> readable, Func<T, bool> wanted = null) where T : UnityEngine.Object {
            var tally = new Tally();
            foreach (var o in Resources.FindObjectsOfTypeAll<T>()) {
                if (wanted != null && !wanted(o)) continue;
                long size = bytes(o);
                tally.Add(name(o), readable(o) ? size : 0, size);
            }
            return tally.Kind(largest);
        }

        /// <summary>A texture's name, or its size and format for the many that have none: a picture from a URL.</summary>
        static string Label(Texture t) => t.name != "" ? t.name : $"{t.width}x{t.height} {t.graphicsFormat}";

        internal static long MeshBytes(Mesh m) {
            long bytes = 0;
            for (int s = 0; s < m.vertexBufferCount; s++) bytes += (long)m.vertexCount * m.GetVertexBufferStride(s);
            long indices = 0;
            for (int s = 0; s < m.subMeshCount; s++) indices += m.GetIndexCount(s);
            return bytes + indices * (m.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16 ? 2 : 4);
        }

        internal static long TextureBytes(Texture t) {
            int slices = t switch { Texture2DArray a => a.depth, Cubemap => 6, CubemapArray c => c.cubemapCount * 6, _ => 1 };
            int depth = t is Texture3D v ? v.depth : 1;
            if (t is not RenderTexture rt) return slices * Mips(t.width, t.height, depth, t.mipmapCount, t.graphicsFormat);
            if (!rt.IsCreated()) return 0;
            bool volume = rt.dimension == UnityEngine.Rendering.TextureDimension.Tex3D;
            slices = rt.dimension == UnityEngine.Rendering.TextureDimension.Cube ? 6 : volume ? 1 : Math.Max(1, rt.volumeDepth);
            long color = rt.graphicsFormat == GraphicsFormat.None ? 0 : Mips(rt.width, rt.height, volume ? rt.volumeDepth : 1, rt.useMipMap ? rt.mipmapCount : 1, rt.graphicsFormat);
            long behind = rt.depthStencilFormat == GraphicsFormat.None ? 0 : Mips(rt.width, rt.height, 1, 1, rt.depthStencilFormat);
            return slices * (color + behind) * Math.Max(1, rt.antiAliasing);
        }

        static long Mips(int width, int height, int depth, int mips, GraphicsFormat format) {
            long bytes = 0;
            for (int m = 0; m < mips; m++) {
                bytes += (long)GraphicsFormatUtility.ComputeMipmapSize(Math.Max(1, width >> m), Math.Max(1, height >> m), format) * Math.Max(1, depth >> m);
            }
            return bytes;
        }
    }
}
