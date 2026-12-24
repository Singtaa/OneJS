using UnityEditor;
using UnityEngine;

namespace OneJS.Editor {
    /// <summary>
    /// Opens the page of finished onejs-ui themes. They are a download, never part of this
    /// package, so the menu item is how someone in the editor learns that they exist.
    /// </summary>
    static class ThemesMenu {
        const string Url = "https://onejs.com/themes";

        [MenuItem("Tools/OneJS/Get Themes")]
        static void Open() {
            Application.OpenURL(Url);
        }
    }
}
