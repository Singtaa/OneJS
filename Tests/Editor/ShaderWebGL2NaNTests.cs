using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace OneJS.Tests.Editor {
    /// <summary>
    /// No shader OneJS ships holds a NaN bit pattern in a float for WebGL 2. An int FXC keeps in a
    /// typeless register reaches HLSLcc's GLSL as a float holding its bits, and a constant whose bits
    /// are a NaN (a -1 is) can be rewritten by the GPU: the light bake's "no hit" of -1 became a hit on
    /// every ray, and a WebGL 2 bake came out black while WebGPU's was lit. A computed int moved
    /// into a float by its bits is refused too: a loop counter's small values are denormals a GPU may
    /// flush to 0 (LightBake's triangle counter was one until the walk below found it).
    ///
    /// Every pass of every shader in the package, both stages, with no keywords and with each of the
    /// pass's keywords alone, Unity's stereo ones left out. The negative controls are two earlier LightBake.shaders: this scanner
    /// found 112 such constants in 3e2c4bd's, and 5 in 9a4d617's, where `incoming` held a bool as an
    /// all-ones mask. Neither is kept in the package, since it would be a shader this test walks;
    /// <see cref="TheScannerFindsANaNInEitherBitsToFloat"/> holds their lines.
    /// </summary>
    public class ShaderWebGL2NaNTests {
        static readonly Regex Hex = new Regex(@"0x([0-9A-Fa-f]{8})u?");

        static bool IsNaN(uint bits) => (bits & 0x7F800000u) == 0x7F800000u && (bits & 0x007FFFFFu) != 0;

        /// <summary>Each line of GLSL that reinterprets a NaN's bits as a float.</summary>
        static IEnumerable<string> NaNLines(string glsl) {
            foreach (var line in glsl.Split('\n')) {
                if (line.IndexOf("BitsToFloat", StringComparison.Ordinal) < 0) continue;
                if (Hex.Matches(line).Cast<Match>().Any(m => IsNaN(Convert.ToUInt32(m.Groups[1].Value, 16))))
                    yield return line.Trim();
            }
        }

        /// <summary>The package's folder, found from this file: under Assets/ in a checkout, Packages/ once installed.</summary>
        static string PackageRoot() {
            var paths = AssetDatabase.FindAssets($"{nameof(ShaderWebGL2NaNTests)} t:MonoScript")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.EndsWith($"/Tests/Editor/{nameof(ShaderWebGL2NaNTests)}.cs", StringComparison.Ordinal))
                .ToArray();
            Assert.AreEqual(1, paths.Length, "this test's own script: " + string.Join(", ", paths));
            return paths[0].Substring(0, paths[0].Length - $"/Tests/Editor/{nameof(ShaderWebGL2NaNTests)}.cs".Length);
        }

        static readonly Regex BitsToFloat = new Regex(@"\bu?intBitsToFloat\(");
        static readonly Regex Literal = new Regex(@"\b(?:u?int|[iu]vec[234])\b|\b0x[0-9A-Fa-f]+u?\b|\b\d+u?\b|[\s(),]");

        /// <summary>
        /// Each line of GLSL that moves a computed int into a float by its bits. A loop counter, an index
        /// or a stack slot FXC keeps in a typeless register comes out this way; a small one is a denormal
        /// a GPU may flush to 0, and a negative one a NaN it may rewrite. A constant's bits are checked by
        /// <see cref="NaNLines"/>.
        /// </summary>
        static IEnumerable<string> IntBitLines(string glsl) {
            foreach (var line in glsl.Split('\n')) {
                foreach (Match m in BitsToFloat.Matches(line)) {
                    int depth = 1, at = m.Index + m.Length, start = at;
                    while (at < line.Length && depth > 0) {
                        if (line[at] == '(') depth++;
                        else if (line[at] == ')') depth--;
                        at++;
                    }
                    if (Literal.Replace(line.Substring(start, Math.Max(0, at - 1 - start)), "") == "") continue;
                    yield return line.Trim();
                    break;
                }
            }
        }

        [Test]
        public void TheScannerFindsAComputedIntInAFloatsBits() {
            // Lines as HLSLcc wrote them for LightBake.shader at 3ee7502: testTriangles' int counter.
            var glsl = string.Join("\n",
                "    u_xlat10.x = intBitsToFloat(int(u_xlat31.w));",
                "    u_xlat11.x = intBitsToFloat(floatBitsToInt(u_xlat11.x) + 1);",
                "    u_xlat2 = uintBitsToFloat(uvec4(u_xlatu1.x, 0u, 1u, 2u));",
                // Not computed: constants, and an int that stays an int.
                "    u_xlat4 = intBitsToFloat(int(0x3F800000u));",
                "    u_xlat0 = uintBitsToFloat(uvec4(0x3F800000u, 0x7FC00000u, 0u, 0u));",
                "    u_xlati10.x = u_xlati10.x + int(0xFFFFFFFFu);");
            Assert.AreEqual(new[] {
                "u_xlat10.x = intBitsToFloat(int(u_xlat31.w));",
                "u_xlat11.x = intBitsToFloat(floatBitsToInt(u_xlat11.x) + 1);",
                "u_xlat2 = uintBitsToFloat(uvec4(u_xlatu1.x, 0u, 1u, 2u));",
            }, IntBitLines(glsl).ToArray());
        }

        [Test]
        public void TheScannerFindsANaNInEitherBitsToFloat() {
            // Lines as HLSLcc wrote them for LightBake.shader: its int -1 before 9a4d617, and a bool it held as
            // an all-ones mask until the walk below found it.
            var glsl = string.Join("\n",
                "    u_xlat3.x = intBitsToFloat(int(0xFFFFFFFFu));",
                "    u_xlat31.x = uintBitsToFloat(uint(uint(floatBitsToUint(u_xlat27.x)) | (uint(u_xlatb43) * 0xffffffffu)));",
                "    u_xlatb1 = u_xlat3.x!=intBitsToFloat(int(0xFFFFFFFFu));",
                "    u_xlat0 = uintBitsToFloat(uvec4(0x3F800000u, 0x7FC00000u, 0u, 0u));",
                // Not NaNs: a one, an infinity, a NaN's bits kept in an int.
                "    u_xlat4 = intBitsToFloat(int(0x3F800000u));",
                "    u_xlat5 = uintBitsToFloat(0x7F800000u);",
                "    u_xlati6 = int(0xFFFFFFFFu);");
            Assert.AreEqual(new[] {
                "u_xlat3.x = intBitsToFloat(int(0xFFFFFFFFu));",
                "u_xlat31.x = uintBitsToFloat(uint(uint(floatBitsToUint(u_xlat27.x)) | (uint(u_xlatb43) * 0xffffffffu)));",
                "u_xlatb1 = u_xlat3.x!=intBitsToFloat(int(0xFFFFFFFFu));",
                "u_xlat0 = uintBitsToFloat(uvec4(0x3F800000u, 0x7FC00000u, 0u, 0u));",
            }, NaNLines(glsl).ToArray());
        }

        static readonly Regex Block = new Regex(@"\b(SubShader|PackageRequirements)\s*\{|[{}]");
        static readonly Regex Requirement = new Regex(@"""([^""]+)""\s*(:)?");

        /// <summary>
        /// The packages each SubShader of a shader's source names in its PackageRequirements, in order. Unity
        /// drops a SubShader whose package the project lacks, and a shader that loses every one keeps a
        /// placeholder pass with no program to compile. Only package names at SubShader level are read: a
        /// version range, or a block inside a Pass, is refused rather than guessed at.
        /// </summary>
        static List<string[]> SubshaderRequirements(string source) {
            var code = Regex.Replace(source, @"/\*.*?\*/|//[^\n]*", "", RegexOptions.Singleline);
            var subshaders = new List<string[]>();
            var depth = 0;
            for (var m = Block.Match(code); m.Success; m = Block.Match(code, m.Index + m.Length)) {
                if (m.Value == "}") { depth--; continue; }
                if (m.Groups[1].Value == "PackageRequirements") {
                    if (depth != 2 || subshaders.Count == 0)
                        throw new NotSupportedException("a PackageRequirements block outside a SubShader's top level");
                    var start = m.Index + m.Length;
                    var end = code.IndexOf('}', start);
                    var names = Requirement.Matches(code.Substring(start, end - start)).Cast<Match>().ToArray();
                    if (names.Any(n => n.Groups[2].Success))
                        throw new NotSupportedException("a versioned PackageRequirement: " + string.Join(", ", names.Select(n => n.Groups[1].Value)));
                    subshaders[subshaders.Count - 1] = names.Select(n => n.Groups[1].Value).ToArray();
                    m = Block.Match(code, end); // the block's own "}", which closes nothing counted
                    continue;
                }
                if (m.Groups[1].Value == "SubShader" && depth == 1) subshaders.Add(new string[0]);
                depth++;
            }
            return subshaders;
        }

        static bool Installed(string package) => UnityEditor.PackageManager.PackageInfo.FindForPackageName(package) != null;

        [Test]
        public void TheRequirementsReaderNamesEachSubshadersPackages() {
            var source = string.Join("\n",
                "Shader \"Test/Gated\" {",
                "    Properties { _MainTex (\"Tex\", 2D) = \"white\" {} }",
                "    // SubShader { PackageRequirements { \"com.commented.out\" } }",
                "    SubShader {",
                "        PackageRequirements {",
                "            \"com.example.absent\"",
                "            \"com.unity.test-framework\"",
                "        }",
                "        Pass { HLSLPROGRAM",
                "        float4 frag() : SV_Target { if (true) { return 1; } return 0; }",
                "        ENDHLSL }",
                "    }",
                "    SubShader { Pass { } }",
                "}");
            var got = SubshaderRequirements(source);
            Assert.AreEqual(2, got.Count);
            Assert.AreEqual(new[] { "com.example.absent", "com.unity.test-framework" }, got[0]);
            Assert.IsEmpty(got[1]);
            Assert.IsFalse(Installed("com.example.absent"));
            Assert.IsTrue(Installed("com.unity.test-framework"));
            Assert.Throws<NotSupportedException>(() => SubshaderRequirements(
                "Shader \"T\" { SubShader { PackageRequirements { \"com.unity.test-framework\": \"1.0\" } Pass { } } }"));
            Assert.Throws<NotSupportedException>(() => SubshaderRequirements(
                "Shader \"T\" { SubShader { Pass { PackageRequirements { \"com.unity.test-framework\" } } } }"));
        }

        /// <summary>
        /// Unity adds its four stereo keywords to every pass that includes UnityCG, for headsets, and strips them
        /// from a player without XR, which every WebGL player is. They were half of this walk's compiles.
        /// </summary>
        static bool IsStereo(string keyword) => keyword.StartsWith("STEREO_", StringComparison.Ordinal) || keyword == "UNITY_SINGLE_PASS_STEREO";

        [Test]
        public void OnlyUnitysStereoKeywordsAreLeftOut() {
            var all = new[] { "STEREO_INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "STEREO_CUBEMAP_RENDER_ON", "INSTANCING_ON", "_SCATTER" };
            Assert.AreEqual(new[] { "INSTANCING_ON", "_SCATTER" }, all.Where(k => !IsStereo(k)).ToArray());
        }

        [Test]
        [Timeout(900000)] // compiles every shader for WebGL 2: about a minute on a busy Mac, longer on a PC, and the default limit is 180
        public void NoShaderInThePackageHoldsANaNOrAComputedIntInAFloatForWebGL2() {
            var root = PackageRoot();
            var shaders = AssetDatabase.FindAssets("t:Shader", new[] { root })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.EndsWith(".shader", StringComparison.Ordinal))
                .ToArray();
            // An empty walk passes anything, so the bake's shader has to be one it reached.
            Assert.That(shaders, Has.Some.EndsWith("/LightBake.shader"), $"the shaders under {root}");

            var found = new List<string>();
            var intBits = new List<string>();
            var unmet = new List<string>();
            var variants = 0;
            foreach (var path in shaders) {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                var data = ShaderUtil.GetShaderData(shader);
                // ModelLit and Sky need glTFast, and ModelLit's URP SubShader URP too. A project without them, such as
                // the CI host built from package.json alone, drops those SubShaders, and a shader that loses all of
                // them has no program for WebGL 2 or any platform: CompileVariant answers "Snippet not found". It
                // ships nothing there either, so there is nothing to scan. Where the packages are, it is walked.
                var requirements = SubshaderRequirements(File.ReadAllText(Path.GetFullPath(path)));
                Assert.That(requirements, Is.Not.Empty, $"{path}: no SubShader found in its source");
                var kept = requirements.Count(r => r.All(Installed));
                if (kept == 0) {
                    unmet.Add($"{path} needs {string.Join(" or ", requirements.Select(r => string.Join(" + ", r.Where(p => !Installed(p)))).Distinct())}");
                    continue;
                }
                Assert.AreEqual(kept, data.SubshaderCount, $"{path}: the SubShaders its PackageRequirements leave in this project");
                for (var si = 0; si < data.SubshaderCount; si++) {
                    var sub = data.GetSubshader(si);
                    for (var pi = 0; pi < sub.PassCount; pi++) {
                        var pass = sub.GetPass(pi);
                        var id = new PassIdentifier((uint)si, (uint)pi);
                        foreach (var stage in new[] { ShaderType.Vertex, ShaderType.Fragment }) {
                            var sets = new List<string[]> { new string[0] };
                            sets.AddRange(ShaderUtil.GetPassKeywords(shader, id, stage).Select(k => k.name).Distinct().Where(k => !IsStereo(k)).Select(k => new[] { k }));
                            foreach (var set in sets) {
                                var where = $"{path} subshader {si} pass {pi} {stage} [{string.Join(" ", set)}]";
                                // For an external tool: the GLSL as text, where a build's is packed.
                                var info = pass.CompileVariant(stage, set, ShaderCompilerPlatform.GLES3x, BuildTarget.WebGL, true);
                                var errors = info.Messages.Where(m => m.severity == ShaderCompilerMessageSeverity.Error).Select(m => m.message);
                                Assert.IsTrue(info.Success, $"{where}: {string.Join("; ", errors)}");
                                var glsl = Encoding.UTF8.GetString(info.ShaderData);
                                Assert.That(glsl, Does.Contain("void main"), $"{where} compiled to GLSL text");
                                variants++;
                                found.AddRange(NaNLines(glsl).Select(line => $"{where}: {line}"));
                                intBits.AddRange(IntBitLines(glsl).Select(line => $"{where}: {line}"));
                            }
                        }
                    }
                }
            }
            foreach (var line in intBits) TestContext.Out.WriteLine("int bits: " + line);
            foreach (var line in unmet) TestContext.Out.WriteLine("not compiled, every SubShader needs a package this project lacks: " + line);
            Assert.IsEmpty(found, $"{found.Count} NaN patterns in {variants} variants of {shaders.Length} shaders:\n" + string.Join("\n", found.Take(20)));
            Assert.IsEmpty(intBits, $"{intBits.Count} computed ints in a float's bits in {variants} variants of {shaders.Length} shaders:\n" + string.Join("\n", intBits.Take(20)));
            TestContext.Out.WriteLine($"{variants} variants of {shaders.Length} shaders under {root}, no NaN pattern and no computed int in a float");
        }
    }
}
