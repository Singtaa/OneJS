using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace OneJS.Tests.Models {
    /// <summary>
    /// ModelLit and GroundLit compile, plain and instanced, for every graphics API a cart's models draw on. The
    /// play-mode tests draw it on this machine's API alone, and the Play container is WebGL 2 and
    /// WebGPU, where a pass that fails would surface only in a browser, as models that never draw.
    /// The per-actor values (dissolve, shadows, the baked light's rectangle) live in the instancing
    /// buffer, which is the variant those tests reach least.
    /// </summary>
    public class ModelLitCompileTests {
        static readonly (ShaderCompilerPlatform platform, BuildTarget target)[] Targets = {
            (ShaderCompilerPlatform.GLES3x, BuildTarget.WebGL),
            (ShaderCompilerPlatform.WebGPU, BuildTarget.WebGL),
            (ShaderCompilerPlatform.Vulkan, BuildTarget.Android),
            (ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64),
            (ShaderCompilerPlatform.Metal, BuildTarget.iOS),
        };

        // GroundLit is ModelLit's pass code with MODEL_SPLAT defined, so both are compiled.
        [TestCase("OneJS/ModelLit")]
        [TestCase("OneJS/GroundLit")]
        public void EveryPassCompilesPlainAndInstancedForWebGLWebGPUVulkanD3DAndMetal(string name) {
            var shader = Resources.Load<Shader>(name);
            Assert.IsNotNull(shader, name);
            var data = ShaderUtil.GetShaderData(shader);
            var compiled = 0;
            for (var s = 0; s < data.SubshaderCount; s++) {
                var sub = data.GetSubshader(s);
                for (var p = 0; p < sub.PassCount; p++) {
                    var pass = sub.GetPass(p);
                    foreach (var (platform, target) in Targets) {
                        foreach (var keywords in new[] { new string[0], new[] { "INSTANCING_ON" } }) {
                            foreach (var stage in new[] { ShaderType.Vertex, ShaderType.Fragment }) {
                                var info = pass.CompileVariant(stage, keywords, platform, target);
                                var errors = info.Messages.Where(m => m.severity == ShaderCompilerMessageSeverity.Error).Select(m => $"line {m.line}: {m.message}");
                                Assert.IsTrue(info.Success, $"subshader {s} pass {p} ({pass.Name}) {stage} {string.Join(" ", keywords)} for {platform}: {string.Join("; ", errors)}");
                                compiled++;
                            }
                        }
                    }
                }
            }
            Assert.Greater(compiled, 0, "no pass was compiled: the subshaders' package requirements left nothing");
        }

        // WebGL 2 promises a fragment program 16 textures, and Chrome on many machines gives no more: past
        // them the program does not link, which a compile here cannot say and a browser says as a model
        // that never draws. Counted with everything a pipeline can turn on at once.
        [TestCase("OneJS/ModelLit")]
        [TestCase("OneJS/GroundLit")]
        public void TheLitPassReadsNoMoreTexturesThanWebGL2Has(string name) {
            var data = ShaderUtil.GetShaderData(Resources.Load<Shader>(name));
            var counted = 0;
            for (var s = 0; s < data.SubshaderCount; s++) {
                var pass = Enumerable.Range(0, data.GetSubshader(s).PassCount).Select(data.GetSubshader(s).GetPass).FirstOrDefault(p => p.Name == "ForwardLit");
                if (pass == null) continue;
                foreach (var loop in new[] { "_CLUSTER_LIGHT_LOOP", "" }) {
                    var keywords = new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "_ADDITIONAL_LIGHT_SHADOWS", "_SHADOWS_SOFT", "_SCREEN_SPACE_OCCLUSION", "INSTANCING_ON", loop }.Where(k => k != "").ToArray();
                    var info = pass.CompileVariant(ShaderType.Fragment, keywords, ShaderCompilerPlatform.GLES3x, BuildTarget.WebGL, true);
                    Assert.IsTrue(info.Success);
                    // For an external tool: the GLSL as text, where a build's is packed. Its TextureBindings are left empty.
                    var glsl = Encoding.UTF8.GetString(info.ShaderData);
                    Assert.That(glsl, Does.Contain("void main"), "compiled to GLSL text");
                    var names = Regex.Matches(glsl, @"uniform\s+(?:\w+\s+)?\w*sampler\w+\s+(\w+)").Select(m => m.Groups[1].Value).Distinct()
                        // A shadow map is declared twice and read through one of the two: what is never read takes no unit.
                        .Where(n => Regex.Matches(glsl, $@"\b{n}\b").Count > 1).OrderBy(n => n).ToArray();
                    TestContext.WriteLine($"{name} {loop}: {names.Length}: {string.Join(" ", names)}");
                    Assert.That(names.Length, Is.InRange(4, 16), string.Join(" ", names));
                    counted++;
                }
            }
            Assert.Greater(counted, 0, "no lit pass was counted");
        }
    }
}
