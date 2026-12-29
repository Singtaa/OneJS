using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.UIElements;

namespace OneJS {
    /// <summary>
    /// Scrolls a ScrollView by wheel and trackpad the way a browser does: a trackpad moves the content exactly as
    /// far as the fingers ask, at any panel scale, and a wheel notch glides 100 pixels in a few frames. ListView and
    /// TreeView scroll through a ScrollView of their own, so this covers them, and views made in C#, too.
    ///
    /// Unity's own handler jumps <c>delta * mouseWheelScrollSize</c> panel units at once: 54 a notch by default,
    /// 2.7 a point of trackpad travel on a Mac and 0.54 a pixel on the web, so no one size is right everywhere.
    ///
    /// It takes over only while a view's <c>mouseWheelScrollSize</c> is untouched. A view given any other size
    /// scrolls as Unity does, and <see cref="Enabled"/> set to false gives every view back to Unity.
    ///
    /// QuickJSUIBridge hands every wheel event at its root to <see cref="Receive"/>, which reads it and sees that
    /// the ScrollViews above the target are listening. The scrolling is done by a callback on each view, just before
    /// the view's own, so an element inside it still sees the event first and can stop it, and nested views hand
    /// over at their ends as Unity's do.
    /// </summary>
    public sealed class WheelScroll {
        /// <summary>Browser scrolling for every ScrollView that keeps the default size. On by default.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>UI Toolkit's default, and what onejs-elements sets on the web for each pixel of notch.</summary>
        const float DefaultSize = 18f;
        const float WebSizePerNotchPixel = 0.18f;

        /// <summary>The glide's time constant: 90% of a notch lands in 80 ms.</summary>
        const float GlideSeconds = 0.035f;
        /// <summary>A pause this long ends a web gesture, and with it the travel owed between events.</summary>
        const double GestureSeconds = 0.15;

        // Which views are listening. The value is no reference to the view, so the table keeps none alive.
        static readonly ConditionalWeakTable<ScrollView, object> s_Listening = new();
        static readonly object s_Mark = new();

        // The wheel event being dispatched: its travel in device pixels, and whether to glide it.
        internal static WheelReader Reader = new(); // tests start with a fresh one
        static ulong s_LastEvent;
        static Vector2 s_Pixels;
        static bool s_Notched;

        // The view the gesture scrolls, which also gets the travel a web page reports between events.
        static WheelScroll s_Current;

        readonly ScrollView _view;
        readonly VisualElement _inner;
        readonly Axis _x;
        readonly Axis _y;
        readonly IVisualElementScheduledItem _frames;
        double _lastFrame;
        double _lastWheel;
        float? _silenced;

        WheelScroll(ScrollView view) {
            _view = view;
            _x = new Axis(view.horizontalScroller);
            _y = new Axis(view.verticalScroller);
            _frames = view.schedule.Execute(OnFrame).Every(0).Until(() => !Busy);
            _frames.Pause(); // until a wheel event needs it
            // The child that holds the viewport and the vertical scrollbar: the last stop before the view itself.
            _inner = view.hierarchy[0];
            Listen(_inner, OnWheel, TrickleDown.NoTrickleDown);
            Listen(view, OnWheelOutsideInner, TrickleDown.TrickleDown);
            Listen(view, Unsilence, TrickleDown.NoTrickleDown);
        }

        // A ScrollView scrolls while disabled. Hearing the wheel then is public from Unity 6.5 on; before it, a
        // disabled view keeps Unity's own scrolling.
        static void Listen(VisualElement element, EventCallback<WheelEvent> callback, TrickleDown trickle) {
#if UNITY_6000_5_OR_NEWER
            element.RegisterCallback(callback, CallbackOptions.IncludeDisabled |
                (trickle == TrickleDown.TrickleDown ? CallbackOptions.TrickleDown : CallbackOptions.Default));
#else
            element.RegisterCallback(callback, trickle);
#endif
        }

        /// <summary>
        /// Reads a wheel event at a bridge's root, before anything handles it. False when a ScrollView above the
        /// target was not listening yet: an event's path is fixed when it starts, so this one is stopped and sent
        /// again, once, and the caller should leave it alone.
        /// </summary>
        internal static bool Receive(WheelEvent e, VisualElement root, ulong eventId) {
            if (!Enabled) return true;
            if (ListenAbove(e.target as VisualElement)) {
                e.StopImmediatePropagation();
                var copy = new Event {
                    type = EventType.ScrollWheel, delta = e.delta, mousePosition = e.mousePosition, modifiers = e.modifiers
                };
                using var again = WheelEvent.GetPooled(copy);
                again.target = e.target;
                root.SendEvent(again);
                return false;
            }
            if (eventId == s_LastEvent) return true; // another bridge's root has read it
            s_LastEvent = eventId;
            s_Current = null;
            s_Pixels = Reader.Read(e.delta / WheelEvent.scrollDeltaPerTick, out s_Notched);
            return true;
        }

        static bool ListenAbove(VisualElement element) {
            bool added = false;
            for (; element != null; element = element.hierarchy.parent) {
                if (element is not ScrollView view || s_Listening.TryGetValue(view, out _)) continue;
                s_Listening.Add(view, s_Mark);
                _ = new WheelScroll(view); // held by the callbacks it registers
                added = true;
            }
            return added;
        }

        /// <summary>
        /// Called by the page's wheel listener (QuickJSBootstrap.js), which sends Unity whole notches: what the page
        /// has scrolled beyond the notches it sent (less than none, where they are ahead), in CSS pixels, so none of
        /// it is lost or rounded.
        /// </summary>
        public static void ReportPage(float owedX, float owedY, float notch, float pixelRatio, bool notched) =>
            Reader.ReportPage(new Vector2(owedX, owedY), notch, pixelRatio, notched);

        bool Managed {
            get {
                if (!Enabled || _view.panel == null || _view.panel.contextType != ContextType.Player) return false;
                float size = _view.mouseWheelScrollSize;
                return Mathf.Approximately(size, DefaultSize)
                    || Reader.OnWeb && Mathf.Approximately(size, WebSizePerNotchPixel * Reader.PageNotch);
            }
        }

        void OnWheel(WheelEvent e) {
            // As Unity: Cmd on a Mac and Ctrl elsewhere mean zoom.
            if (!Managed || (WheelReader.OnMac ? e.commandKey : e.ctrlKey)) return;
            if (Scroll(s_Pixels, s_Notched, e.shiftKey)) {
                e.StopPropagation();
                s_Current = this;
                _lastWheel = VirtualClock.RealtimeSeconds;
                if (!Busy || _frames.isActive) return;
                _lastFrame = _lastWheel - 1.0 / 60; // as if it began a frame ago, so this frame already moves
                _frames.Resume();
            } else {
                // Not this view's to take, so it goes on to the parent, and Unity's handler must not jump on the way.
                _silenced = _view.mouseWheelScrollSize;
                _view.mouseWheelScrollSize = 0f;
            }
        }

        // The view itself, and its horizontal scrollbar, are not inside the inner child.
        void OnWheelOutsideInner(WheelEvent e) {
            if (e.target is VisualElement target && target != _inner && !_inner.Contains(target)) OnWheel(e);
        }

        void Unsilence(WheelEvent e) {
            if (_silenced is not { } size) return;
            _silenced = null;
            _view.mouseWheelScrollSize = size;
        }

        bool Busy => _x.Gliding || _y.Gliding || Reader.OnWeb && s_Current == this;

        /// <summary>Moves the glides on, and the view by what the page owes it.</summary>
        void OnFrame() {
            double now = VirtualClock.RealtimeSeconds;
            float dt = Mathf.Max(0f, (float)(now - _lastFrame));
            _lastFrame = now;
            if (s_Current == this) {
                if (now - _lastWheel > GestureSeconds) s_Current = null;
                else if (Reader.TakeOwed() is var owed && owed != Vector2.zero) {
                    Scroll(owed, s_Notched, false);
                    _lastWheel = now;
                }
            }
            if (!_x.Gliding && !_y.Gliding) return;
            var offset = _view.scrollOffset;
            float pixel = 1f / Mathf.Max(_view.scaledPixelsPerPoint, 0.01f);
            Write(new Vector2(_x.Glide(offset.x, dt, pixel), _y.Glide(offset.y, dt, pixel)));
        }

        // Both axes at once: a scrollbar set alone answers by writing the view's old offset to the other one.
        void Write(Vector2 offset) {
            _x.Written = offset.x; // before, since the scrollbars say so as they are set
            _y.Written = offset.y;
            _view.scrollOffset = offset;
        }

        /// <summary>
        /// Scrolls by device pixels. False when the view cannot move along the way the gesture mainly goes, because
        /// it is at its end or does not scroll that way at all.
        /// </summary>
        bool Scroll(Vector2 pixels, bool notched, bool shift) {
            float scale = _view.scaledPixelsPerPoint;
            var travel = scale > 0f ? pixels / scale : pixels;
            bool canX = _view.mode != ScrollViewMode.Vertical && _x.HasRange;
            bool canY = _view.mode != ScrollViewMode.Horizontal && _y.HasRange;
            bool mainlyX = Mathf.Abs(travel.x) > Mathf.Abs(travel.y);

            // An upright wheel moves a view sideways with Shift held, or when nothing else would take it.
            if (canX && !mainlyX && (shift || !canY && TakesUprightWheel)) {
                travel = new Vector2(travel.y, 0f);
                mainlyX = true;
            }
            if (mainlyX ? !canX : !canY) return false;
            var offset = _view.scrollOffset;
            bool moved = canX && _x.Move(ref offset.x, travel.x, notched);
            if (canY) moved |= _y.Move(ref offset.y, travel.y, notched);
            if (moved && !notched) Write(offset);
            return moved;
        }

        bool TakesUprightWheel {
            get {
                if (_view.nestedInteractionKind == ScrollView.NestedInteractionKind.StopScrolling) return true;
                for (var p = _view.hierarchy.parent; p != null; p = p.hierarchy.parent)
                    if (p is ScrollView v && v.mode != ScrollViewMode.Horizontal
                        && v.verticalScroller.highValue > v.verticalScroller.lowValue) return false;
                return true;
            }
        }

        /// <summary>One way a view scrolls, and the glide it may be on.</summary>
        sealed class Axis {
            readonly Scroller _scroller;
            float _target;

            public Axis(Scroller scroller) {
                _scroller = scroller;
                // A value this did not write is scrollTo, a drag or a finger, and that wins.
                scroller.valueChanged += v => { if (!Mathf.Approximately(v, Written)) Gliding = false; };
            }

            public bool Gliding { get; private set; }

            /// <summary>The offset this last left the view at.</summary>
            public float Written { get; set; }

            public bool HasRange => _scroller.highValue > _scroller.lowValue;

            float Clamp(float v) => Mathf.Clamp(v, _scroller.lowValue, _scroller.highValue);

            /// <summary>Moves <paramref name="value"/>, or starts it gliding. False at the end of the range.</summary>
            public bool Move(ref float value, float travel, bool glide) {
                float from = Gliding ? _target : value;
                float to = Clamp(from + travel);
                if (Mathf.Approximately(from, to)) return Gliding && travel != 0f; // still on its way to the end
                if (glide && !Gliding) Written = value;
                if (!glide) value = to;
                _target = to;
                Gliding = glide;
                return true;
            }

            public float Glide(float value, float dt, float pixel) {
                if (!Gliding) return value;
                // A list that measures its rows as they appear moves the offset without an event. Its rows keep
                // their place on screen, so the glide's end moves with them.
                _target = Clamp(_target + value - Written);
                float next = Mathf.Lerp(value, _target, 1f - Mathf.Exp(-dt / GlideSeconds));
                if (Mathf.Abs(_target - next) >= 0.5f * pixel) return next;
                Gliding = false;
                return _target;
            }
        }
    }
}
