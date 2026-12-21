using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using OneJS.GPU;
using UnityEngine;

namespace OneJS.Models {
    /// <summary>
    /// Sim passes (onejs-play's `scene.simPass`): a game's own particles, simulated by a compute
    /// shader and drawn into the scene's picture, from one WGSL source the page compiles on
    /// Unity's own WebGPU device (`Plugins/WebGL/OneJSSimPass.jslib`, which says what the source
    /// declares). Each pass holds a reader of <see cref="AcquireSceneDepth"/> for its fragment
    /// stage, and is drawn from <see cref="RenderScene"/> once a frame, after the camera has drawn
    /// the scene into <see cref="AcquireSceneTexture"/>'s texture and before the programs that
    /// read it draw, so it draws only while one does. Anywhere but a WebGPU page a pass is made
    /// all the same and says why it cannot run, so a game draws its fallback.
    /// </summary>
    public static partial class ModelBridge {
        /// <summary>The most a pass's pool may hold, and its uniform block: onejs-play's SIM_POOL_BYTES and SIM_UNIFORM_BYTES.</summary>
        public const int SimPoolBytes = 32 * 1024 * 1024;
        public const int SimUniformBytes = 16384;

        sealed class SimPass {
            public int web;
            public string error = "";
            public int uniformBytes;
            public bool holdsDepth;
        }

        static readonly Dictionary<int, SimPass> _simPasses = new();
        static int _nextSimPass;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] static extern string OneJS_SimPass_Check();
        [DllImport("__Internal")] static extern int OneJS_SimPass_Create(string wgsl, int slots, int stride, int uniformBytes);
        [DllImport("__Internal")] static extern string OneJS_SimPass_Status(int id);
        [DllImport("__Internal")] static extern void OneJS_SimPass_Step(int id, float[] uniforms, int count, int groups);
        [DllImport("__Internal")] static extern void OneJS_SimPass_Instances(int id, int count);
        [DllImport("__Internal")] static extern void OneJS_SimPass_Clear(int id, int offset, int bytes);
        [DllImport("__Internal")] static extern int OneJS_SimPass_Draw(int id, int color, int depth, int w, int h, float yDown, float far);
        [DllImport("__Internal")] static extern int OneJS_SimPass_Read(int id, int offset, int bytes);
        [DllImport("__Internal")] static extern string OneJS_SimPass_ReadResult(int ticket);
        [DllImport("__Internal")] static extern void OneJS_SimPass_Release(int id);
#endif

        /// <summary>
        /// "" when this player can run sim passes, else "unavailable: &lt;why&gt;": a WebGPU page,
        /// on URP, whose scene's depth can be drawn.
        /// </summary>
        public static string SimPassSupport() {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.WebGPU) return "unavailable: this page draws with WebGL 2, and a sim pass needs WebGPU";
            var page = OneJS_SimPass_Check();
            if (page != "") return page;
            if (SceneDepthPipeline == null) return "unavailable: a sim pass reads the scene's depth, which is drawn on URP only";
            return "";
#else
            return "unavailable: a sim pass runs in a WebGPU web player, not here";
#endif
        }

        /// <summary>
        /// A pass from `wgsl` with a pool of `slots` particles of `stride` bytes and a uniform block
        /// of `uniformBytes`. Always a handle: one that cannot run says why from <see cref="SimPassReady"/>.
        /// Sizes the page could never make throw.
        /// </summary>
        public static int CreateSimPass(string wgsl, int slots, int stride, int uniformBytes) {
            if (string.IsNullOrWhiteSpace(wgsl)) throw new ArgumentException("a sim pass needs its WGSL source");
            if (stride < 4 || stride > 2048 || stride % 4 != 0) throw new ArgumentException($"a sim pass's stride is a multiple of 4 bytes from 4 to 2048, not {stride}");
            if (slots < 1 || (long)slots * stride > SimPoolBytes) throw new ArgumentException($"a sim pass holds from 1 slot to 32 MiB, not {slots} slots of {stride} bytes");
            if (uniformBytes < 16 || uniformBytes > SimUniformBytes || uniformBytes % 16 != 0) throw new ArgumentException($"a sim pass's uniform block is a multiple of 16 bytes from 16 to {SimUniformBytes}, not {uniformBytes}");
            BeginScene();
            var pass = new SimPass { uniformBytes = uniformBytes, error = SimPassSupport() };
            if (pass.error == "") {
                if (AcquireSceneDepth() == null) pass.error = "unavailable: the scene's depth cannot be drawn here";
                else pass.holdsDepth = true;
            }
#if UNITY_WEBGL && !UNITY_EDITOR
            if (pass.error == "") pass.web = OneJS_SimPass_Create(wgsl, slots, stride, uniformBytes);
#endif
            var id = ++_nextSimPass;
            _simPasses[id] = pass;
            return id;
        }

        /// <summary>"" once the pass has compiled and will draw, or why it never will.</summary>
        public static async Task<string> SimPassReady(int id) {
            while (true) {
                if (!_simPasses.TryGetValue(id, out var pass)) return "this sim pass was destroyed";
                var status = Status(pass);
                if (status != "compiling") return status;
                await Awaitable.NextFrameAsync();
            }
        }

        /// <summary>
        /// Writes the uniform block, `bits` being its words as <see cref="BufferBits"/> spells them,
        /// and runs `simulate` over `groups` workgroups; 0 groups only writes the block.
        /// </summary>
        public static void StepSimPass(int id, string bits, int groups) {
            if (!Runnable(id, out var pass)) return;
            var words = BufferBits.Parse(bits);
            if (words.Length * 4 != pass.uniformBytes) throw new ArgumentException($"a step's uniforms are {pass.uniformBytes} bytes, not {words.Length * 4}");
            if (groups < 0 || groups > 65535) throw new ArgumentException($"a step runs from 0 to 65535 workgroups, not {groups}");
#if UNITY_WEBGL && !UNITY_EDITOR
            OneJS_SimPass_Step(pass.web, words, words.Length, groups);
#endif
        }

        /// <summary>How many instances each frame's draw makes.</summary>
        public static void SetSimPassInstances(int id, int count) {
            if (!Runnable(id, out var pass)) return;
#if UNITY_WEBGL && !UNITY_EDITOR
            OneJS_SimPass_Instances(pass.web, Math.Max(0, count));
#endif
        }

        /// <summary>Zeroes `bytes` of the pool from byte `offset`.</summary>
        public static void ClearSimPass(int id, int offset, int bytes) {
            if (!Runnable(id, out var pass)) return;
            if (offset < 0 || bytes < 0 || offset % 4 != 0 || bytes % 4 != 0) throw new ArgumentException($"a sim pass clears whole words, not {bytes} bytes from {offset}");
#if UNITY_WEBGL && !UNITY_EDITOR
            OneJS_SimPass_Clear(pass.web, offset, bytes);
#endif
        }

        /// <summary>
        /// `bytes` of the pool from byte `offset`, as <see cref="BufferBits"/> spells words, or
        /// "!" and why the read failed. Once, for counters or a check: it waits on the device.
        /// </summary>
        public static async Task<string> ReadSimPass(int id, int offset, int bytes) {
            if (!_simPasses.TryGetValue(id, out var pass)) return "!this sim pass was destroyed";
            if (pass.error != "") return "!" + pass.error;
#if UNITY_WEBGL && !UNITY_EDITOR
            int ticket = OneJS_SimPass_Read(pass.web, offset, bytes);
            while (true) {
                var answer = OneJS_SimPass_ReadResult(ticket);
                if (answer != "?") return answer;
                await Awaitable.NextFrameAsync();
            }
#else
            await Task.CompletedTask;
            return "!" + pass.error;
#endif
        }

        public static void DestroySimPass(int id) {
            if (!_simPasses.Remove(id, out var pass)) return;
            Free(pass);
        }

        internal static int SimPassCount => _simPasses.Count;

        // Drawn from RenderScene, after the camera and before the programs.
        static void DrawSimPasses() {
            if (_simPasses.Count == 0 || _sceneTexture == null || _sceneDepth == null) return;
#if UNITY_WEBGL && !UNITY_EDITOR
            int color = (int)(long)_sceneTexture.GetNativeTexturePtr();
            int depth = (int)(long)_sceneDepth.GetNativeTexturePtr();
            // Unity keeps a RenderTexture's picture bottom row first on every API (it flips its
            // own projection where texture rows start at the top), so a pass's clip y = +1, which
            // WebGPU puts on the first row, is the bottom of the picture: measured on WebGPU.
            const float yDown = 0;
            foreach (var pass in _simPasses.Values) {
                if (pass.error != "" || pass.web == 0) continue;
                if (OneJS_SimPass_Draw(pass.web, color, depth, _sceneTexture.width, _sceneTexture.height, yDown, _camera.farClipPlane) < 0) Status(pass);
            }
#endif
        }

        static void StopSimPasses() {
            foreach (var pass in _simPasses.Values) Free(pass);
            _simPasses.Clear();
        }

        static bool Runnable(int id, out SimPass pass) {
            if (!_simPasses.TryGetValue(id, out pass)) throw new ArgumentException($"no sim pass {id}");
            return pass.error == "" && pass.web != 0;
        }

        // The page's word on the pass, kept once it is a reason it will never run.
        static string Status(SimPass pass) {
            if (pass.error != "") return pass.error;
#if UNITY_WEBGL && !UNITY_EDITOR
            var status = OneJS_SimPass_Status(pass.web);
            if (status != "" && status != "compiling") pass.error = status;
            return status;
#else
            return pass.error;
#endif
        }

        static void Free(SimPass pass) {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (pass.web != 0) OneJS_SimPass_Release(pass.web);
#endif
            pass.web = 0;
            if (pass.holdsDepth) ReleaseSceneDepth();
            pass.holdsDepth = false;
        }
    }
}
