using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace OneJS.CustomStyleSheets {
    /// <summary>
    /// The style sheets a player build compiled ahead of time, by the text each was
    /// compiled from (<see cref="UssCompiler.KeyOf"/>).
    ///
    /// An app still hands compileStyleSheet() its text. The bridge asks here first
    /// and compiles only a text that is not found, so a sheet the app writes while
    /// it runs, one the build left out and a build without any all work as before.
    ///
    /// Written by the build (<c>PrecompiledStylesBuilder</c> in the editor assembly)
    /// for the runners with Precompile Styles on, never by hand. The sheets belong
    /// to this asset: whoever puts one on a panel takes it off and never destroys it.
    /// </summary>
    public class PrecompiledStyles : ScriptableObject {
        /// <summary>Where the build writes it, under a Resources folder.</summary>
        public const string ResourcePath = "OneJS/PrecompiledStyles";

        [Serializable]
        public struct Entry {
            public string key;
            public StyleSheet sheet;
        }

        [SerializeField] Entry[] _entries = new Entry[0];

        Dictionary<string, StyleSheet> _byKey;

        static PrecompiledStyles _loaded;
#if !UNITY_EDITOR
        static bool _looked;
#endif

        public IReadOnlyList<Entry> Entries => _entries;

        /// <summary>Replaces the contents. For the build, which sorts them so the asset does not churn.</summary>
        public void SetEntries(Entry[] entries) {
            _entries = entries ?? new Entry[0];
            _byKey = null;
        }

        /// <summary>The sheet compiled from exactly this text, or null when there is none.</summary>
        public StyleSheet Find(string uss) {
            if (_entries.Length == 0) return null;
            if (_byKey == null) {
                _byKey = new Dictionary<string, StyleSheet>(_entries.Length);
                foreach (var e in _entries) {
                    if (!string.IsNullOrEmpty(e.key) && e.sheet != null) _byKey[e.key] = e.sheet;
                }
            }
            return _byKey.TryGetValue(UssCompiler.KeyOf(uss), out var sheet) ? sheet : null;
        }

        /// <summary>
        /// This player's, or null when its build made none. Always null in the editor,
        /// which compiles what is on disk now and not what the last build left, unless
        /// a test set one.
        /// </summary>
        internal static PrecompiledStyles Shipped {
            get {
#if !UNITY_EDITOR
                if (!_looked) {
                    _looked = true;
                    _loaded = Resources.Load<PrecompiledStyles>(ResourcePath);
                }
#endif
                return _loaded;
            }
            set => _loaded = value;
        }
    }
}
