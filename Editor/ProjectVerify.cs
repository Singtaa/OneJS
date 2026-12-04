using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace OneJS.Editor {
    public static partial class ProjectSetup {
        /// <summary>
        /// Runs each app in the scene the way edit-mode preview does, with no window, and says what it
        /// shows: a picture, the texts on screen, the element types, and every error logged while it ran.
        /// Parameterless, so <c>-executeMethod</c> can call it:
        /// <code>unity run . -- -executeMethod OneJS.Editor.ProjectSetup.Verify</code>
        /// Batch mode opens no window. Leave out -nographics, which takes away the graphics device and
        /// with it the picture; texts, layout, clicks and errors are still checked without one.
        ///
        /// For a script or an agent with no display, which otherwise cannot tell a working UI from a
        /// blank one. It uses the scene <see cref="Initialize"/> would and never changes it. Options on
        /// the command line: <c>-verifyOut dir</c> (default <c>Logs/OneJS/Verify</c>), <c>-verifySize
        /// 1280x720</c>, <c>-verifyRunner name</c> (only runners whose GameObject name contains it), and
        /// <c>-verifyClick "Play"</c>, which clicks the button reading that text and reports the screen
        /// after it as well.
        ///
        /// Writes <c>{runner}.png</c> (and <c>{runner}-after-click.png</c>) and one <c>verify.json</c>
        /// into the out folder, and logs a summary. Throws, so a batch-mode run exits non-zero, when a
        /// runner cannot start, renders nothing, or logged an error.
        /// </summary>
        public static void Verify() => WithBareInfoLogs(VerifyScene);

        internal const string NoGraphicsNote = "no picture: this editor has no graphics device (-nographics). " +
            "Run without -nographics for one; batch mode still opens no window.";

        /// <summary>What <see cref="Verify"/> found for one runner.</summary>
        internal sealed class VerifyResult {
            public string Runner, Scene, Bundle, Picture, PictureNote, RootSize, Problem;
            public int Elements;
            public List<string> Texts = new List<string>(), Types = new List<string>(), Errors = new List<string>();
            public string ClickLabel, ClickProblem, ClickPicture;
            public List<string> ClickTexts = new List<string>();
            public bool Passed => Problem == null && Errors.Count == 0 && ClickProblem == null;
        }

        static void VerifyScene() {
            var args = Environment.GetCommandLineArgs();
            var scene = OpenSceneForSetup(createIfNone: false);
            if (!scene.IsValid())
                throw new InvalidOperationException("[OneJS] Verify found no scene: the active scene is unsaved and the build list is empty. " +
                    "Run OneJS.Editor.ProjectSetup.Initialize first.");

            var only = ArgAfter(args, "-verifyRunner");
            var runners = scene.GetRootGameObjects()
                .SelectMany(go => go.GetComponentsInChildren<JSRunner>(true))
                .Where(r => only == null || r.gameObject.name.IndexOf(only, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (runners.Count == 0)
                throw new InvalidOperationException(only == null
                    ? $"[OneJS] Verify found no JSRunner in {scene.path}. Run OneJS.Editor.ProjectSetup.Initialize first."
                    : $"[OneJS] Verify found no JSRunner on a GameObject named like \"{only}\" in {scene.path}.");

            var outDir = Path.GetFullPath(ArgAfter(args, "-verifyOut") ?? Path.Combine("Logs", "OneJS", "Verify"));
            Directory.CreateDirectory(outDir);
            var (width, height) = ParseSize(ArgAfter(args, "-verifySize"));
            var click = ArgAfter(args, "-verifyClick");

            var results = runners.Select(r => VerifyRunner(r, scene.path, outDir, width, height, click)).ToList();
            File.WriteAllText(Path.Combine(outDir, "verify.json"), VerifyJson(results));

            foreach (var r in results) Debug.Log(VerifySummary(r));
            var failed = results.Where(r => !r.Passed).Select(r => r.Runner).ToList();
            if (failed.Count > 0)
                throw new InvalidOperationException($"[OneJS] Verify failed for {string.Join(", ", failed)}; the lines above say why. " +
                    $"Details in {Path.Combine(outDir, "verify.json")}");
        }

        internal static VerifyResult VerifyRunner(JSRunner runner, string scenePath, string outDir, int width, int height, string click) {
            var result = new VerifyResult { Runner = runner.gameObject.name, Scene = scenePath, Bundle = runner.EntryFileFullPath };
            // A picture left by an earlier run would read as this run's.
            var picturePath = Path.Combine(outDir, FileName(result.Runner) + ".png");
            var clickPicturePath = Path.Combine(outDir, FileName(result.Runner) + "-after-click.png");
            File.Delete(picturePath);
            File.Delete(clickPicturePath);
            if (!runner.CanRun) {
                result.Problem = runner.IsCart
                    ? $"its cart \"{runner.Cart}\" is not a folder at the project root with that oj.json name"
                    : runner.GetInvalidProjectFolderReason() ?? "it has no Panel Settings";
                return result;
            }
            if (string.IsNullOrEmpty(result.Bundle) || !File.Exists(result.Bundle)) {
                result.Problem = $"no built bundle at {result.Bundle}: run npm run build in {runner.WorkingDirFullPath}";
                return result;
            }

            // Every error from here on is the app's: a JS exception, a failed C# call, a missing style.
            Application.LogCallback collect = (message, stack, type) => {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                    result.Errors.Add(message.Split('\n')[0].Trim());
            };
            Application.logMessageReceived += collect;
            OffscreenPanelRenderer screen = null;
            VirtualClock.Begin();
            try {
                if (!runner.IsEditModePreviewActive) runner.TryStartEditModePreview();
                if (!runner.IsEditModePreviewActive || runner.Bridge == null) {
                    result.Problem = "edit-mode preview did not start" + (result.Errors.Count > 0 ? "" : " (no error was logged)");
                    return result;
                }

                // Batch mode has no Game view, so the panel has no size and UI Toolkit never resolves
                // styles or layout on its own. The offscreen target gives it both, and each frame below
                // is the tick and panel update a real frame would run.
                screen = new OffscreenPanelRenderer(runner.PanelSettingsAsset, width, height);
                Settle(runner, screen, 30);

                var root = runner.Bridge.Root;
                result.RootSize = $"{root.layout.width:0}x{root.layout.height:0}";
                result.Elements = Walk(root, result.Texts, result.Types);
                if (result.Elements == 0) result.Problem = "the app rendered no elements";
                result.Picture = SavePicture(screen, picturePath, result);

                if (!string.IsNullOrEmpty(click)) {
                    result.ClickLabel = click;
                    var target = FindByText(root, click, false) ?? FindByText(root, click, true);
                    if (target == null) {
                        result.ClickProblem = $"nothing on screen reads \"{click}\"";
                    } else {
                        // A label inside a button: the click goes to the button holding it.
                        for (var up = target; up != null; up = up.parent)
                            if (up is Button) { target = up; break; }
                        using (var e = ClickEvent.GetPooled()) {
                            e.target = target;
                            target.SendEvent(e);
                        }
                        Settle(runner, screen, 15);
                        Walk(runner.Bridge.Root, result.ClickTexts, new List<string>());
                        result.ClickPicture = SavePicture(screen, clickPicturePath, result);
                    }
                }
            } catch (Exception ex) {
                result.Problem = ex.InnerException?.Message ?? ex.Message;
            } finally {
                screen?.Dispose();
                VirtualClock.End();
                Application.logMessageReceived -= collect;
            }
            return result;
        }

        static void Settle(JSRunner runner, OffscreenPanelRenderer screen, int frames) {
            for (var i = 0; i < frames; i++) {
                VirtualClock.Advance(1.0 / 30);
                runner.Bridge.Tick();
                screen.Render();
            }
        }

        static int Walk(VisualElement element, List<string> texts, List<string> types) {
            var count = 0;
            foreach (var child in element.Children()) {
                count++;
                var type = child.GetType().Name;
                if (!types.Contains(type)) types.Add(type);
                if (child is TextElement te && !string.IsNullOrWhiteSpace(te.text)) texts.Add(te.text.Trim());
                count += Walk(child, texts, types);
            }
            return count;
        }

        static VisualElement FindByText(VisualElement element, string text, bool contains) {
            foreach (var child in element.Children()) {
                if (child is TextElement te && te.text != null) {
                    var t = te.text.Trim();
                    if (contains ? t.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
                                 : string.Equals(t, text, StringComparison.OrdinalIgnoreCase)) return child;
                }
                var hit = FindByText(child, text, contains);
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>
        /// Writes what the offscreen target holds. Under -nographics the graphics device is the null
        /// device, which draws nothing: a picture would be a blank texture that reads as a broken app,
        /// so none is written and the result says why.
        /// </summary>
        static string SavePicture(OffscreenPanelRenderer screen, string path, VerifyResult result) {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) {
                result.PictureNote = NoGraphicsNote;
                return null;
            }
            var rt = screen.Texture;
            var previous = RenderTexture.active;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            try {
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
                return path;
            } finally {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        internal static string VerifySummary(VerifyResult r) {
            var sb = new StringBuilder();
            sb.Append(r.Passed ? "[OneJS] Verify passed: " : "[OneJS] Verify FAILED: ").Append(r.Runner).Append(" in ").Append(r.Scene);
            if (r.Problem != null) sb.Append("\n  problem: ").Append(r.Problem);
            if (r.Elements > 0) {
                sb.Append($"\n  {r.Elements} elements, panel {r.RootSize}, types: ").Append(string.Join(", ", r.Types));
                sb.Append("\n  texts: ").Append(string.Join(" | ", r.Texts.Take(20)));
            }
            if (r.Picture != null) sb.Append("\n  picture: ").Append(r.Picture);
            else if (r.PictureNote != null) sb.Append("\n  ").Append(r.PictureNote);
            if (r.ClickLabel != null) {
                sb.Append($"\n  click \"{r.ClickLabel}\": ").Append(r.ClickProblem ?? string.Join(" | ", r.ClickTexts.Take(20)));
                if (r.ClickPicture != null) sb.Append("\n  picture after click: ").Append(r.ClickPicture);
            }
            foreach (var e in r.Errors.Take(10)) sb.Append("\n  error: ").Append(e);
            if (r.Errors.Count > 10) sb.Append($"\n  and {r.Errors.Count - 10} more errors");
            return sb.ToString();
        }

        internal static string VerifyJson(List<VerifyResult> results) {
            string S(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "").Replace("\t", "\\t") + "\"";
            string L(List<string> l) => "[" + string.Join(",", l.Select(S)) + "]";
            var items = results.Select(r => "{" + string.Join(",",
                $"\"runner\":{S(r.Runner)}", $"\"scene\":{S(r.Scene)}", $"\"passed\":{(r.Passed ? "true" : "false")}",
                $"\"problem\":{S(r.Problem)}", $"\"bundle\":{S(r.Bundle)}", $"\"elements\":{r.Elements}",
                $"\"rootSize\":{S(r.RootSize)}", $"\"texts\":{L(r.Texts)}", $"\"types\":{L(r.Types)}",
                $"\"errors\":{L(r.Errors)}", $"\"picture\":{S(r.Picture)}", $"\"pictureNote\":{S(r.PictureNote)}",
                $"\"click\":{S(r.ClickLabel)}",
                $"\"clickProblem\":{S(r.ClickProblem)}", $"\"clickTexts\":{L(r.ClickTexts)}",
                $"\"clickPicture\":{S(r.ClickPicture)}") + "}");
            return "{\"runners\":[" + string.Join(",", items) + "]}\n";
        }

        internal static (int, int) ParseSize(string value) {
            if (string.IsNullOrEmpty(value)) return (1280, 720);
            var parts = value.ToLowerInvariant().Split('x');
            if (parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w >= 2 && h >= 2) return (w, h);
            throw new ArgumentException($"[OneJS] -verifySize takes WIDTHxHEIGHT, such as 1280x720, not \"{value}\".");
        }

        static string ArgAfter(string[] args, string name) {
            var at = Array.IndexOf(args, name);
            return at < 0 || at + 1 >= args.Length ? null : args[at + 1];
        }

        static string FileName(string name) =>
            string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    }
}
