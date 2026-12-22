using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace OneJS.GPU {
    /// <summary>
    /// Bridge class exposing compute shader functionality to JavaScript.
    /// All methods are static and designed to be called via the CS proxy.
    /// </summary>
    public static class GPUBridge {
        // Shader registry: name -> ComputeShader
        static readonly Dictionary<string, ComputeShader> _shaderRegistry = new Dictionary<string, ComputeShader>();

        // Handle tables for shaders, buffers, and render textures
        static int _nextShaderHandle = 1;
        static int _nextBufferHandle = 1;
        static int _nextReadbackHandle = 1;
        static int _nextRenderTextureHandle = 1;
        static readonly Dictionary<int, ComputeShader> _shaderHandles = new Dictionary<int, ComputeShader>();
        static readonly Dictionary<int, ComputeBuffer> _bufferHandles = new Dictionary<int, ComputeBuffer>();
        static readonly Dictionary<int, RenderTexture> _renderTextureHandles = new Dictionary<int, RenderTexture>();
        static readonly Dictionary<int, AsyncGPUReadbackRequest> _readbackRequests = new Dictionary<int, AsyncGPUReadbackRequest>();
        static readonly Dictionary<int, float[]> _readbackResults = new Dictionary<int, float[]>();

        // The context each handle was made in (QuickJSNative.CurrentContextId), so a
        // context's teardown releases what it made and leaves the rest (DisposeOwnedBy).
        static readonly Dictionary<int, int> _shaderOwners = new Dictionary<int, int>();
        static readonly Dictionary<int, int> _bufferOwners = new Dictionary<int, int>();
        static readonly Dictionary<int, int> _renderTextureOwners = new Dictionary<int, int>();
        static readonly object _lock = new object();

        // Platform capability properties (as properties for C# usage)
        public static bool SupportsCompute => SystemInfo.supportsComputeShaders;
        public static bool SupportsAsyncReadback => SystemInfo.supportsAsyncGPUReadback;
        public static int MaxComputeWorkGroupSizeX => SystemInfo.maxComputeWorkGroupSizeX;
        public static int MaxComputeWorkGroupSizeY => SystemInfo.maxComputeWorkGroupSizeY;
        public static int MaxComputeWorkGroupSizeZ => SystemInfo.maxComputeWorkGroupSizeZ;

        // Platform capability methods for JavaScript (CS proxy treats uppercase as methods)
        public static bool GetSupportsCompute() => SystemInfo.supportsComputeShaders;
        public static bool GetSupportsAsyncReadback() => SystemInfo.supportsAsyncGPUReadback;
        public static int GetMaxComputeWorkGroupSizeX() => SystemInfo.maxComputeWorkGroupSizeX;
        public static int GetMaxComputeWorkGroupSizeY() => SystemInfo.maxComputeWorkGroupSizeY;
        public static int GetMaxComputeWorkGroupSizeZ() => SystemInfo.maxComputeWorkGroupSizeZ;

        /// <summary>
        /// Register a compute shader with a name for JavaScript access.
        /// Call this from a MonoBehaviour to make shaders available.
        /// </summary>
        public static void Register(string name, ComputeShader shader) {
            if (shader == null) {
                Debug.LogWarning($"[GPUBridge] Cannot register null shader with name '{name}'");
                return;
            }
            lock (_lock) {
                _shaderRegistry[name] = shader;
            }
        }

        /// <summary>
        /// Unregister a shader by name.
        /// </summary>
        public static void Unregister(string name) {
            lock (_lock) {
                _shaderRegistry.Remove(name);
            }
        }

        /// <summary>
        /// Clear all registered shaders.
        /// </summary>
        public static void ClearRegistry() {
            lock (_lock) {
                _shaderRegistry.Clear();
            }
        }

        // ============ JS API Methods ============

        /// <summary>
        /// Load a shader by registered name. Returns handle or -1 if not found.
        /// </summary>
        public static int LoadShader(string name) {
            lock (_lock) {
                if (!_shaderRegistry.TryGetValue(name, out var shader)) {
                    Debug.LogWarning($"[GPUBridge] Shader '{name}' not found in registry");
                    return -1;
                }

                int handle = _nextShaderHandle++;
                _shaderHandles[handle] = shader;
                _shaderOwners[handle] = QuickJSNative.CurrentContextId;
                return handle;
            }
        }

        /// <summary>
        /// Register an externally-provided ComputeShader (e.g., from JSRunner globals).
        /// Returns handle or -1 if shader is null.
        /// </summary>
        public static int RegisterShader(ComputeShader shader) {
            if (shader == null) {
                Debug.LogWarning("[GPUBridge] Cannot register null shader");
                return -1;
            }

            lock (_lock) {
                int handle = _nextShaderHandle++;
                _shaderHandles[handle] = shader;
                _shaderOwners[handle] = QuickJSNative.CurrentContextId;
                return handle;
            }
        }

        /// <summary>
        /// Dispose a shader handle.
        /// </summary>
        public static void DisposeShader(int handle) {
            lock (_lock) {
                _shaderHandles.Remove(handle);
                _shaderOwners.Remove(handle);
            }
        }

        /// <summary>
        /// Find a kernel by name. Returns kernel index or -1 if not found.
        /// </summary>
        public static int FindKernel(int shaderHandle, string kernelName) {
            lock (_lock) {
                if (!_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    return -1;
                }
                try {
                    return shader.FindKernel(kernelName);
                } catch {
                    return -1;
                }
            }
        }

        // ============ Property ID (zero-alloc friendly) ============

        /// <summary>
        /// Convert a property name to an ID. Call once at init, use ID for all subsequent calls.
        /// This is the key to zero-alloc shader property access.
        /// </summary>
        public static int PropertyToID(string name) {
            return Shader.PropertyToID(name);
        }

        // ============ String-based setters (convenience, allocates) ============

        /// <summary>
        /// Set a float uniform by name (allocates string).
        /// </summary>
        public static void SetFloat(int shaderHandle, string name, float value) {
            lock (_lock) {
                if (_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    shader.SetFloat(name, value);
                }
            }
        }

        /// <summary>
        /// Set an int uniform by name (allocates string).
        /// </summary>
        public static void SetInt(int shaderHandle, string name, int value) {
            lock (_lock) {
                if (_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    shader.SetInt(name, value);
                }
            }
        }

        /// <summary>
        /// Set a bool uniform by name (allocates string).
        /// </summary>
        public static void SetBool(int shaderHandle, string name, bool value) {
            lock (_lock) {
                if (_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    shader.SetBool(name, value);
                }
            }
        }

        /// <summary>
        /// Set a vector uniform by name (allocates string).
        /// </summary>
        public static void SetVector(int shaderHandle, string name, float x, float y, float z, float w) {
            lock (_lock) {
                if (_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    shader.SetVector(name, new Vector4(x, y, z, w));
                }
            }
        }

        // ============ ID-based setters (zero-alloc) ============

        /// <summary>
        /// Set a float uniform by property ID. Zero allocation.
        /// </summary>
        public static void SetFloatById(int shaderHandle, int nameId, float value) {
            lock (_lock) {
                if (_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    shader.SetFloat(nameId, value);
                }
            }
        }

        /// <summary>
        /// Set an int uniform by property ID. Zero allocation.
        /// </summary>
        public static void SetIntById(int shaderHandle, int nameId, int value) {
            lock (_lock) {
                if (_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    shader.SetInt(nameId, value);
                }
            }
        }

        /// <summary>
        /// Set a vector uniform by property ID. Zero allocation.
        /// </summary>
        public static void SetVectorById(int shaderHandle, int nameId, float x, float y, float z, float w) {
            lock (_lock) {
                if (_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    shader.SetVector(nameId, new Vector4(x, y, z, w));
                }
            }
        }

        /// <summary>
        /// Set a matrix uniform from JSON array of 16 floats.
        /// </summary>
        public static void SetMatrix(int shaderHandle, string name, string matrixJson) {
            lock (_lock) {
                if (!_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    return;
                }

                var floats = ParseFloatArray(matrixJson);
                if (floats.Length != 16) {
                    Debug.LogWarning($"[GPUBridge] SetMatrix expects 16 floats, got {floats.Length}");
                    return;
                }

                var matrix = new Matrix4x4();
                for (int i = 0; i < 16; i++) {
                    matrix[i] = floats[i];
                }
                shader.SetMatrix(name, matrix);
            }
        }

        /// <summary>
        /// Create a compute buffer. Returns handle or -1 on failure.
        /// </summary>
        public static int CreateBuffer(int count, int stride) {
            if (count <= 0 || stride <= 0) {
                Debug.LogWarning($"[GPUBridge] Invalid buffer parameters: count={count}, stride={stride}");
                return -1;
            }

            lock (_lock) {
                try {
                    var buffer = new ComputeBuffer(count, stride);
                    int handle = _nextBufferHandle++;
                    _bufferHandles[handle] = buffer;
                    _bufferOwners[handle] = QuickJSNative.CurrentContextId;
                    return handle;
                } catch (Exception ex) {
                    // Expected failure: the sizes and formats come from the JS caller, which
                    // gets -1 back; a C# stack would only point into this bridge.
                    Debug.LogError($"[GPUBridge] Failed to create buffer: {ex.Message}");
                    return -1;
                }
            }
        }

        /// <summary>The buffers made here and not yet disposed, and their bytes, for LiveObjects.</summary>
        internal static void CountBuffers(out int count, out long bytes) {
            lock (_lock) {
                count = _bufferHandles.Count;
                bytes = 0;
                foreach (var b in _bufferHandles.Values) if (b.IsValid()) bytes += (long)b.count * b.stride;
            }
        }

        /// <summary>
        /// Dispose a buffer handle.
        /// </summary>
        public static void DisposeBuffer(int handle) {
            lock (_lock) {
                if (_bufferHandles.TryGetValue(handle, out var buffer)) {
                    buffer.Release();
                    _bufferHandles.Remove(handle);
                }
                _bufferOwners.Remove(handle);
            }
        }

        /// <summary>
        /// Set buffer data from JSON float array.
        /// </summary>
        public static void SetBufferData(int handle, string dataJson) {
            lock (_lock) {
                if (!_bufferHandles.TryGetValue(handle, out var buffer)) {
                    return;
                }

                var floats = ParseFloatArray(dataJson);
                buffer.SetData(floats);
            }
        }

        /// <summary>
        /// True in a runtime that has <see cref="SetBufferBits"/> and <see cref="GetReadbackBits"/>.
        /// onejs-unity reads it, and keeps to the JSON pair against a runtime from before them.
        /// </summary>
        public static bool HasBufferBits => true;

        /// <summary>
        /// Set buffer data from its 32-bit words as comma-separated int32 bit patterns
        /// (<see cref="BufferBits"/>): exact for float, int and uint buffers, and much cheaper
        /// than <see cref="SetBufferData"/>'s JSON.
        /// </summary>
        public static void SetBufferBits(int handle, string bits) {
            lock (_lock) {
                if (!_bufferHandles.TryGetValue(handle, out var buffer)) {
                    return;
                }
                buffer.SetData(BufferBits.Parse(bits));
            }
        }

        /// <summary>
        /// True in a runtime where a typed array crosses the bridge as its bytes, so
        /// <see cref="SetBufferWords"/> takes one directly. onejs-unity reads it, and keeps
        /// to <see cref="SetBufferBits"/> against a runtime from before.
        /// </summary>
        public static bool HasBufferWords => true;

        /// <summary>
        /// Set buffer data from a Float32Array, Int32Array or Uint32Array, which arrives
        /// as a float[], int[] or uint[] carrying the words exactly: no text either way.
        /// Anything else is refused with an error, since its elements are not the
        /// buffer's 32-bit words.
        /// </summary>
        public static void SetBufferWords(int handle, object words) {
            if (!(words is float[] || words is int[] || words is uint[])) {
                Debug.LogError($"[GPUBridge] SetBufferWords takes a Float32Array, Int32Array or Uint32Array, not {words?.GetType().Name ?? "null"}");
                return;
            }
            lock (_lock) {
                if (!_bufferHandles.TryGetValue(handle, out var buffer)) {
                    return;
                }
                buffer.SetData((Array)words);
            }
        }

        /// <summary>
        /// Bind a buffer to a shader kernel.
        /// </summary>
        public static void BindBuffer(int shaderHandle, int kernelIndex, string name, int bufferHandle) {
            lock (_lock) {
                if (!_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    return;
                }
                if (!_bufferHandles.TryGetValue(bufferHandle, out var buffer)) {
                    return;
                }

                shader.SetBuffer(kernelIndex, name, buffer);
            }
        }

        /// <summary>
        /// Dispatch a compute shader kernel.
        /// </summary>
        public static void Dispatch(int shaderHandle, int kernelIndex, int groupsX, int groupsY, int groupsZ) {
            lock (_lock) {
                if (!_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    return;
                }

                shader.Dispatch(kernelIndex, groupsX, groupsY, groupsZ);
            }
        }

        // ============ RenderTexture API ============

        /// <summary>
        /// Create a RenderTexture for compute shader output.
        /// </summary>
        /// <param name="width">Texture width</param>
        /// <param name="height">Texture height</param>
        /// <param name="enableRandomWrite">Enable for RWTexture2D in compute shaders</param>
        /// <returns>Handle or -1 on failure</returns>
        public static int CreateRenderTexture(int width, int height, bool enableRandomWrite = true) {
            if (width <= 0 || height <= 0) {
                Debug.LogWarning($"[GPUBridge] Invalid RenderTexture dimensions: {width}x{height}");
                return -1;
            }

            lock (_lock) {
                try {
                    var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) {
                        enableRandomWrite = enableRandomWrite,
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    rt.Create();

                    int handle = _nextRenderTextureHandle++;
                    _renderTextureHandles[handle] = rt;
                    _renderTextureOwners[handle] = QuickJSNative.CurrentContextId;
                    return handle;
                } catch (Exception ex) {
                    // Expected failure: the sizes and formats come from the JS caller, which
                    // gets -1 back; a C# stack would only point into this bridge.
                    Debug.LogError($"[GPUBridge] Failed to create RenderTexture: {ex.Message}");
                    return -1;
                }
            }
        }

        /// <summary>
        /// Resize an existing RenderTexture in-place.
        /// The same RenderTexture object is reused, preserving UI bindings.
        /// </summary>
        public static bool ResizeRenderTexture(int handle, int width, int height) {
            if (width <= 0 || height <= 0) {
                return false;
            }

            lock (_lock) {
                if (!_renderTextureHandles.TryGetValue(handle, out var rt)) {
                    return false;
                }

                // Skip if size unchanged
                if (rt.width == width && rt.height == height) {
                    return true;
                }

                try {
                    // Resize in-place: release GPU resources, update dimensions, recreate
                    // This keeps the same RenderTexture object, so UI bindings stay valid
                    rt.Release();
                    rt.width = width;
                    rt.height = height;
                    rt.Create();
                    return true;
                } catch (Exception ex) {
                    // Expected failure: the sizes and formats come from the JS caller, which
                    // gets false back; a C# stack would only point into this bridge.
                    Debug.LogError($"[GPUBridge] Failed to resize RenderTexture: {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>
        /// Dispose a RenderTexture by handle.
        /// </summary>
        public static void DisposeRenderTexture(int handle) {
            lock (_lock) {
                if (_renderTextureHandles.TryGetValue(handle, out var rt)) {
                    rt.Release();
                    Kill(rt);
                    _renderTextureHandles.Remove(handle);
                }
                _renderTextureOwners.Remove(handle);
            }
        }

        /// <summary>
        /// Get the actual RenderTexture object.
        /// Returns null if handle is invalid.
        /// </summary>
        public static RenderTexture GetRenderTextureObject(int handle) {
            lock (_lock) {
                _renderTextureHandles.TryGetValue(handle, out var rt);
                return rt;
            }
        }

        /// <summary>
        /// Get the RenderTexture wrapped as a StyleBackground for use with UI Toolkit's backgroundImage.
        /// Returns null if handle is invalid.
        /// </summary>
        public static UnityEngine.UIElements.StyleBackground? GetRenderTextureAsBackground(int handle) {
            lock (_lock) {
                if (!_renderTextureHandles.TryGetValue(handle, out var rt)) {
                    return null;
                }
                RenderTextureUtils.EnsureCreated(rt);
                return new UnityEngine.UIElements.StyleBackground(UnityEngine.UIElements.Background.FromRenderTexture(rt));
            }
        }

        /// <summary>
        /// Set the backgroundImage style property of a VisualElement directly from a RenderTexture handle.
        /// This avoids struct serialization issues with StyleBackground.
        /// </summary>
        public static void SetElementBackgroundImage(UnityEngine.UIElements.VisualElement element, int rtHandle) {
            if (element == null) return;
            lock (_lock) {
                if (!_renderTextureHandles.TryGetValue(rtHandle, out var rt)) {
                    return;
                }
                RenderTextureUtils.EnsureCreated(rt);
                element.style.backgroundImage = new UnityEngine.UIElements.StyleBackground(
                    UnityEngine.UIElements.Background.FromRenderTexture(rt)
                );
            }
        }

        /// <summary>
        /// Set the backgroundImage style property from any supported Unity Object
        /// (Texture2D, Sprite, VectorImage, or RenderTexture).
        /// </summary>
        public static void SetElementBackgroundFromObject(UnityEngine.UIElements.VisualElement element, UnityEngine.Object obj) {
            if (element == null || obj == null) return;
            switch (obj) {
                case Texture2D tex:
                    element.style.backgroundImage = new UnityEngine.UIElements.StyleBackground(
                        UnityEngine.UIElements.Background.FromTexture2D(tex));
                    break;
                case Sprite sprite:
                    element.style.backgroundImage = new UnityEngine.UIElements.StyleBackground(
                        UnityEngine.UIElements.Background.FromSprite(sprite));
                    break;
                case UnityEngine.UIElements.VectorImage vi:
                    element.style.backgroundImage = new UnityEngine.UIElements.StyleBackground(
                        UnityEngine.UIElements.Background.FromVectorImage(vi));
                    break;
                case RenderTexture rt:
                    element.style.backgroundImage = new UnityEngine.UIElements.StyleBackground(
                        UnityEngine.UIElements.Background.FromRenderTexture(rt));
                    break;
            }
        }

        /// <summary>
        /// Clear the backgroundImage style property of a VisualElement.
        /// </summary>
        public static void ClearElementBackgroundImage(UnityEngine.UIElements.VisualElement element) {
            if (element == null) return;
            element.style.backgroundImage = UnityEngine.UIElements.StyleKeyword.Null;
        }

        /// <summary>
        /// Get RenderTexture dimensions.
        /// </summary>
        public static int GetRenderTextureWidth(int handle) {
            lock (_lock) {
                return _renderTextureHandles.TryGetValue(handle, out var rt) ? rt.width : 0;
            }
        }

        /// <summary>
        /// Get RenderTexture dimensions.
        /// </summary>
        public static int GetRenderTextureHeight(int handle) {
            lock (_lock) {
                return _renderTextureHandles.TryGetValue(handle, out var rt) ? rt.height : 0;
            }
        }

        /// <summary>
        /// Bind a RenderTexture to a compute shader kernel.
        /// </summary>
        public static void SetTexture(int shaderHandle, int kernelIndex, string name, int textureHandle) {
            lock (_lock) {
                if (!_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    return;
                }
                if (!_renderTextureHandles.TryGetValue(textureHandle, out var rt)) {
                    return;
                }

                // A UAV bind is never an active render target, so a dropped
                // texture would stay dropped and the kernel would write nowhere.
                RenderTextureUtils.EnsureCreated(rt);
                shader.SetTexture(kernelIndex, name, rt);
            }
        }

        /// <summary>
        /// Set a texture by property ID. Zero allocation.
        /// </summary>
        public static void SetTextureById(int shaderHandle, int kernelIndex, int nameId, int textureHandle) {
            lock (_lock) {
                if (!_shaderHandles.TryGetValue(shaderHandle, out var shader)) {
                    return;
                }
                if (!_renderTextureHandles.TryGetValue(textureHandle, out var rt)) {
                    return;
                }

                RenderTextureUtils.EnsureCreated(rt);
                shader.SetTexture(kernelIndex, nameId, rt);
            }
        }

        // ============ Screen API ============

        /// <summary>
        /// Get current screen width.
        /// </summary>
        public static int GetScreenWidth() => Screen.width;

        /// <summary>
        /// Get current screen height.
        /// </summary>
        public static int GetScreenHeight() => Screen.height;

        /// <summary>
        /// Request async GPU readback. Returns request ID or -1 on failure.
        /// </summary>
        public static int RequestReadback(int bufferHandle) {
            lock (_lock) {
                if (!_bufferHandles.TryGetValue(bufferHandle, out var buffer)) {
                    return -1;
                }

                if (!SystemInfo.supportsAsyncGPUReadback) {
                    // Fallback: synchronous readback
                    int count = buffer.count;
                    int stride = buffer.stride;
                    int floatCount = (count * stride) / sizeof(float);
                    var data = new float[floatCount];
                    buffer.GetData(data);

                    int requestId = _nextReadbackHandle++;
                    _readbackResults[requestId] = data;
                    return requestId;
                }

                try {
                    var request = AsyncGPUReadback.Request(buffer);
                    int requestId = _nextReadbackHandle++;
                    _readbackRequests[requestId] = request;
                    return requestId;
                } catch (Exception ex) {
                    // Expected failure: the sizes and formats come from the JS caller, which
                    // gets -1 back; a C# stack would only point into this bridge.
                    Debug.LogError($"[GPUBridge] Failed to request readback: {ex.Message}");
                    return -1;
                }
            }
        }

        /// <summary>
        /// Check if a readback request is complete.
        /// </summary>
        public static bool IsReadbackComplete(int requestId) {
            lock (_lock) {
                // Check if we already have the result
                if (_readbackResults.ContainsKey(requestId)) {
                    return true;
                }

                if (!_readbackRequests.TryGetValue(requestId, out var request)) {
                    return true; // Not found = treat as complete (error case)
                }

                if (request.done) {
                    // Process the result
                    if (request.hasError) {
                        Debug.LogError("[GPUBridge] Readback request failed");
                        _readbackResults[requestId] = Array.Empty<float>();
                    } else {
                        var data = request.GetData<float>();
                        var result = new float[data.Length];
                        data.CopyTo(result);
                        _readbackResults[requestId] = result;
                    }
                    _readbackRequests.Remove(requestId);
                    return true;
                }

                return false;
            }
        }

        /// <summary>
        /// Get readback data as JSON array. Returns empty array if not ready.
        /// </summary>
        public static string GetReadbackData(int requestId) {
            lock (_lock) {
                if (!_readbackResults.TryGetValue(requestId, out var data)) {
                    return "[]";
                }

                _readbackResults.Remove(requestId);
                return FloatArrayToJson(data);
            }
        }

        /// <summary>
        /// Get readback data as <see cref="BufferBits"/> text, the counterpart of
        /// <see cref="SetBufferBits"/>. Empty if not ready.
        /// </summary>
        public static string GetReadbackBits(int requestId) {
            lock (_lock) {
                if (!_readbackResults.TryGetValue(requestId, out var data)) {
                    return "";
                }

                _readbackResults.Remove(requestId);
                return BufferBits.Format(data);
            }
        }

        /// <summary>Compute buffers created and not yet disposed.</summary>
        public static int LiveBufferCount { get { lock (_lock) return _bufferHandles.Count; } }

        /// <summary>Render textures created and not yet disposed.</summary>
        public static int LiveRenderTextureCount { get { lock (_lock) return _renderTextureHandles.Count; } }

        /// <summary>
        /// Safety net for one context's teardown, after its JS cleanups: releases the
        /// buffers and render textures that context made, and leaves the rest.
        /// </summary>
        public static void DisposeOwnedBy(int contextId) {
            lock (_lock) {
                foreach (var handle in OwnedBy(_bufferOwners, contextId)) DisposeBuffer(handle);
                foreach (var handle in OwnedBy(_renderTextureOwners, contextId)) DisposeRenderTexture(handle);
                foreach (var handle in OwnedBy(_shaderOwners, contextId)) DisposeShader(handle);
            }
        }

        static List<int> OwnedBy(Dictionary<int, int> owners, int contextId) {
            var handles = new List<int>();
            foreach (var kv in owners) if (kv.Value == contextId) handles.Add(kv.Key);
            return handles;
        }

        /// <summary>
        /// Clean up all resources. The last context's teardown calls it.
        /// </summary>
        public static void Cleanup() {
            lock (_lock) {
                foreach (var buffer in _bufferHandles.Values) {
                    buffer.Release();
                }
                foreach (var rt in _renderTextureHandles.Values) {
                    rt.Release();
                    Kill(rt);
                }
                _bufferHandles.Clear();
                _renderTextureHandles.Clear();
                _shaderHandles.Clear();
                _bufferOwners.Clear();
                _renderTextureOwners.Clear();
                _shaderOwners.Clear();
                _readbackRequests.Clear();
                _readbackResults.Clear();
            }
        }

        // Teardown also runs in edit-mode preview, where Destroy is refused.
        static void Kill(UnityEngine.Object o) {
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }

        // ============ Zero-Alloc Bindings ============

        /// <summary>
        /// Struct returned to JavaScript with pre-registered binding IDs.
        /// </summary>
        public struct ZeroAllocBindingIds {
            // String-based (convenience API, allocates for the string param)
            public int setFloat;
            public int setInt;
            public int setBool;
            public int setVector;
            public int setTexture;

            // ID-based hot-path bindings (truly zero-alloc: no generics, no boxing)
            // Use these for per-frame calls. PropertyToID caches string->int mapping.
            public int dispatch;
            public int getScreenWidth;
            public int getScreenHeight;
            public int propertyToId;
            public int setFloatById;
            public int setIntById;
            public int setVectorById;
            public int setTextureById;
        }

        static ZeroAllocBindingIds _bindingIds;
        static bool _bindingsRegistered;

        /// <summary>
        /// Initialize zero-alloc bindings. Call once at startup.
        ///
        /// All bindings now use the generic Bind&lt;T&gt; methods which are truly zero-alloc
        /// thanks to UnsafeUtility.As for boxing-free type conversion.
        /// </summary>
        public static void InitializeZeroAllocBindings() {
            if (_bindingsRegistered) return;
            _bindingsRegistered = true;

            // ============ String-based convenience bindings ============
            // Use these for setup/prototyping. The string param allocates, but
            // the generic Bind<> itself is now zero-alloc.

            _bindingIds.setFloat = QuickJSNative.Bind<int, string, float>((h, n, v) => {
                SetFloat(h, n, v);
            });

            _bindingIds.setInt = QuickJSNative.Bind<int, string, int>((h, n, v) => {
                SetInt(h, n, v);
            });

            _bindingIds.setBool = QuickJSNative.Bind<int, string, bool>((h, n, v) => {
                SetBool(h, n, v);
            });

            _bindingIds.setVector = QuickJSNative.Bind<int, string, float, float, float, float>(
                (h, n, x, y, z, w) => {
                    SetVector(h, n, x, y, z, w);
                });

            _bindingIds.setTexture = QuickJSNative.Bind<int, int, string, int>(
                (sh, ki, n, th) => {
                    SetTexture(sh, ki, n, th);
                });

            // PropertyToID only called at init time to cache IDs
            _bindingIds.propertyToId = QuickJSNative.Bind<string, int>(PropertyToID);

            // ============ ID-based hot-path bindings (ZERO-ALLOC) ============
            // Use these for per-frame calls. All generic Bind<> methods are now
            // zero-alloc thanks to UnsafeUtility.As in GetArg<T> and SetResult<T>.

            _bindingIds.dispatch = QuickJSNative.Bind<int, int, int, int, int>(
                (sh, ki, gx, gy, gz) => Dispatch(sh, ki, gx, gy, gz));

            _bindingIds.getScreenWidth = QuickJSNative.Bind(GetScreenWidth);
            _bindingIds.getScreenHeight = QuickJSNative.Bind(GetScreenHeight);

            _bindingIds.setFloatById = QuickJSNative.Bind<int, int, float>(
                (h, id, v) => SetFloatById(h, id, v));

            _bindingIds.setIntById = QuickJSNative.Bind<int, int, int>(
                (h, id, v) => SetIntById(h, id, v));

            _bindingIds.setVectorById = QuickJSNative.Bind<int, int, float, float, float, float>(
                (h, id, x, y, z, w) => SetVectorById(h, id, x, y, z, w));

            _bindingIds.setTextureById = QuickJSNative.Bind<int, int, int, int>(
                (sh, ki, id, th) => SetTextureById(sh, ki, id, th));

            Debug.Log($"[GPUBridge] Zero-alloc bindings registered: " +
                $"dispatch={_bindingIds.dispatch}, setFloatById={_bindingIds.setFloatById}, " +
                $"setIntById={_bindingIds.setIntById}, setVectorById={_bindingIds.setVectorById}, " +
                $"setTextureById={_bindingIds.setTextureById}");
        }

        /// <summary>
        /// Get zero-alloc binding IDs for JavaScript.
        /// Returns a struct with binding IDs, or default if not initialized.
        /// </summary>
        public static ZeroAllocBindingIds GetZeroAllocBindingIds() {
            if (!_bindingsRegistered) {
                InitializeZeroAllocBindings();
            }
            return _bindingIds;
        }

        // ============ Helper Methods ============

        static float[] ParseFloatArray(string json) {
            if (string.IsNullOrEmpty(json) || json == "[]") {
                return Array.Empty<float>();
            }

            // Simple JSON array parser for [1.0, 2.0, ...]
            json = json.Trim();
            if (!json.StartsWith("[") || !json.EndsWith("]")) {
                return Array.Empty<float>();
            }

            json = json.Substring(1, json.Length - 2);
            if (string.IsNullOrEmpty(json)) {
                return Array.Empty<float>();
            }

            var parts = json.Split(',');
            var result = new float[parts.Length];
            for (int i = 0; i < parts.Length; i++) {
                if (float.TryParse(parts[i].Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float value)) {
                    result[i] = value;
                }
            }
            return result;
        }

        static string FloatArrayToJson(float[] data) {
            if (data == null || data.Length == 0) {
                return "[]";
            }

            var sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < data.Length; i++) {
                if (i > 0) sb.Append(',');
                sb.Append(data[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            sb.Append(']');
            return sb.ToString();
        }
    }
}
