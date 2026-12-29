using UnityEngine;

namespace OneJS {
    /// <summary>
    /// What a wheel event asks for, in device pixels, and whether it came from a wheel's notch, which glides, or a
    /// trackpad, which does not. Unity reports ticks, and a tick is something else on each platform.
    /// </summary>
    internal sealed class WheelReader {
        /// <summary>What browsers scroll for a notch on Windows and Linux.</summary>
        const float NotchPixels = 100f;
        /// <summary>macOS counts a wheel in lines, which browsers scroll by 40, and Unity makes a line a tick.</summary>
        const float MacLinePixels = 40f;
        /// <summary>Unity divides a precise device's points by this.</summary>
        const float MacPointsPerTick = 20f;

        public static bool OnMac =>
            Application.platform is RuntimePlatform.OSXPlayer or RuntimePlatform.OSXEditor;

        public bool OnWeb { get; private set; }
        public float PageNotch { get; private set; } = 4f;

        Vector2 _owed;
        Vector2 _owedTaken;
        float _pageRatio = 1f;
        bool _pageNotched;
        bool _macWheel = true;

        public void ReportPage(Vector2 owed, float notch, float pixelRatio, bool notched) {
            OnWeb = true;
            _owed = owed;
            PageNotch = notch;
            _pageRatio = pixelRatio > 0f ? pixelRatio : 1f;
            _pageNotched = notched;
        }

        /// <summary>The page's travel beyond whole notches that has not been scrolled yet. Zero off the web.</summary>
        public Vector2 TakeOwed() {
            var pixels = (_owed - _owedTaken) * _pageRatio;
            _owedTaken = _owed;
            return pixels;
        }

        public Vector2 Read(Vector2 ticks, out bool notched) {
            if (OnWeb) {
                notched = _pageNotched;
                return ticks * (PageNotch * _pageRatio) + TakeOwed();
            }
            float points = OnMac ? ReadMac(Main(ticks), out notched) : ReadOther(Main(ticks), out notched);
            return ticks * (points * PixelsPerPoint);
        }

        /// <summary>Device pixels for one of the points the system lays its own windows out in.</summary>
        static float PixelsPerPoint {
            get {
                // A Mac reports the panel's own dpi, about 110 for one pixel a point and 220 for two.
                if (OnMac) return Screen.dpi >= 150f ? 2f : 1f;
                return Mathf.Max(1f, Screen.dpi / (Application.isMobilePlatform ? 160f : 96f));
            }
        }

        /// <summary>Points a tick is worth on a Mac, given the ticks along the event's main axis.</summary>
        public float ReadMac(float ticks, out bool notched) {
            notched = _macWheel = IsMacWheel(ticks, _macWheel);
            return notched ? MacLinePixels : MacPointsPerTick;
        }

        /// <summary>The same elsewhere. A notch is a whole tick; a touchpad or a finer wheel sends parts of one.</summary>
        public static float ReadOther(float ticks, out bool notched) {
            notched = Mathf.Abs(ticks - Mathf.Round(ticks)) < 0.001f;
            return NotchPixels;
        }

        /// <summary>
        /// macOS gives a wheel's lines in 1/65536ths and a trackpad's points whole, which Unity then divides by 20.
        /// Twentieths that are not also quarters fall between 65536ths, which tells the two apart. A quarter, or
        /// more travel than a float can tell that finely, says nothing, so it keeps the last answer.
        /// </summary>
        static bool IsMacWheel(float ticks, bool last) {
            float fixedPoint = Mathf.Abs(ticks) * 65536f;
            float quarters = Mathf.Abs(ticks) * 4f;
            if (Mathf.Abs(ticks) > 10f || Mathf.Abs(quarters - Mathf.Round(quarters)) < 0.00001f) return last;
            return Mathf.Abs(fixedPoint - Mathf.Round(fixedPoint)) < 0.1f;
        }

        static float Main(Vector2 v) => Mathf.Abs(v.x) > Mathf.Abs(v.y) ? v.x : v.y;
    }
}
