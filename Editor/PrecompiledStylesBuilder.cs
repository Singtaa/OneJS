using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OneJS.CustomStyleSheets;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace OneJS.Editor {
    /// <summary>
    /// Compiles the style sheets of an app's bundle during a player build, into the
    /// asset the player applies them from (<see cref="PrecompiledStyles"/>).
    ///
    /// The texts come from the app's own build, which lists each sheet it puts in the
    /// bundle (<see cref="PlayerBundle.StylesManifestVariable"/>). They go through the
    /// same UssCompiler the player has, in the same Unity version, so a sheet is the
    /// one the player would have made. The bundle keeps its texts: they are what a
    /// sheet is found by, and what is compiled when it is not found.
    /// </summary>
    internal static class PrecompiledStylesBuilder {
        /// <summary>Beside the shader registry. In the project only while a player builds.</summary>
        internal const string AssetPath = "Assets/OneJS.Generated/Resources/" + PrecompiledStyles.ResourcePath + ".asset";

        /// <summary>The topmost folder Write had to make for the asset, for Remove to take back.</summary>
        const string MadeFolderKey = "OneJS.PrecompiledStyles.MadeFolder";

        [Serializable]
        class Line {
            public string uss;
        }

        /// <summary>The texts an app's build listed, one JSON object a line. Empty when it wrote no file.</summary>
        internal static List<string> ReadManifest(string path) => !File.Exists(path)
            ? new List<string>()
            : File.ReadAllLines(path).Where(l => l.Length > 0).Select(l => JsonUtility.FromJson<Line>(l).uss).ToList();

        static string FullPath => Path.Combine(Path.GetDirectoryName(Application.dataPath), AssetPath);

        static string FolderOf(string path) => Path.GetDirectoryName(path).Replace('\\', '/');

        /// <summary>
        /// Takes the asset out of the project, where it is of use only while a player builds,
        /// and the folders Write made for it. An empty folder the project already had stays.
        /// </summary>
        internal static void Remove() {
            if (!File.Exists(FullPath)) return;
            AssetDatabase.DeleteAsset(AssetPath);
            var made = SessionState.GetString(MadeFolderKey, "");
            SessionState.EraseString(MadeFolderKey);
            if (made == "") return;
            for (var dir = FolderOf(AssetPath);
                 dir.Length >= made.Length && !Directory.EnumerateFileSystemEntries(dir).Any();
                 dir = FolderOf(dir)) {
                AssetDatabase.DeleteAsset(dir);
            }
        }

        /// <summary>
        /// Writes the asset for these texts and returns how many sheets it holds. With
        /// none it removes the last build's, so a player never carries what no app asked for.
        /// </summary>
        internal static int Write(IEnumerable<string> texts) {
            Remove();

            var compiler = new UssCompiler();
            var made = new SortedDictionary<string, StyleSheet>(StringComparer.Ordinal);
            var left = 0;
            foreach (var text in texts.Distinct()) {
                var sheet = Compile(compiler, text);
                if (sheet == null) left++;
                else made[UssCompiler.KeyOf(text)] = sheet;
            }
            if (left > 0) Debug.Log($"[OneJS styles] {left} style sheet(s) are compiled when the app starts: they load a file with url(), or do not compile here.");
            if (made.Count == 0) return 0;

            var top = "";
            for (var dir = FolderOf(AssetPath); !Directory.Exists(dir); dir = FolderOf(dir)) top = dir;
            SessionState.SetString(MadeFolderKey, top);
            Directory.CreateDirectory(Path.GetDirectoryName(FullPath));
            var asset = ScriptableObject.CreateInstance<PrecompiledStyles>();
            AssetDatabase.CreateAsset(asset, AssetPath);
            foreach (var pair in made) {
                pair.Value.name = pair.Key;
                AssetDatabase.AddObjectToAsset(pair.Value, asset);
            }
            asset.SetEntries(made.Select(p => new PrecompiledStyles.Entry { key = p.Key, sheet = p.Value }).ToArray());
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            Debug.Log($"[OneJS styles] {made.Count} style sheet(s) ship precompiled in this player.");
            return made.Count;
        }

        /// <summary>
        /// Null for a text the player has to compile itself: url() reads a file beside the
        /// app while it runs, and a text that throws is the player's to report.
        /// </summary>
        static StyleSheet Compile(UssCompiler compiler, string text) {
            if (text.IndexOf("url(", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            var sheet = ScriptableObject.CreateInstance<StyleSheet>();
            try {
                compiler.Compile(sheet, text);
            } catch (Exception e) {
                // Expected failure: the app's own text. The player compiles it again as it
                // starts, and reports it there with its stack.
                Debug.LogWarning($"[OneJS styles] A style sheet did not compile: {e.GetBaseException().Message}");
                UnityEngine.Object.DestroyImmediate(sheet);
                return null;
            }
            foreach (var d in compiler.Diagnostics) Debug.LogWarning($"[OneJS styles] UI Toolkit will ignore {d}");
            return sheet;
        }
    }
}
