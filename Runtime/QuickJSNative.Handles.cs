using System;
using System.Collections.Generic;
using UnityEngine;

namespace OneJS {
    public static partial class QuickJSNative {
        // Domain Reload Support
        /// <summary>
        /// Reset all static state when entering play mode.
        /// Critical for "Enter Play Mode Settings" with domain reload disabled:
        /// without this, stale handles/caches from the previous session persist and
        /// cause MissingReferenceExceptions or return destroyed object data.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStaticState() {
            // Handle table
            lock (_handleLock) {
                _handleTable.Clear();
                _reverseHandleTable.Clear();
                _handleRefCount.Clear();
                _nextHandle = 1;
                _warningLogged = false;
                _criticalWarningLogged = false;
                _peakHandleCount = 0;
            }

            // Delegate cache (wraps JS callbacks: stale after context destruction)
            ClearDelegateCache();

            // Pending async tasks (stale after context destruction)
            ClearPendingTasks();

            // Task-queue counters and latches belong to the session that is ending. The
            // context ownership registries deliberately survive: with domain reload disabled
            // the managed QuickJSContext objects survive this reset too, and forgetting a
            // live context would have its completions discarded as orphans.
            _foreignCompletionCount = 0;
            _unownedTaskWarningLogged = false;

            // FastPath registry (re-registered by component Awake methods)
            FastPath.Clear();

            // Zero-alloc bindings (re-registered during FastPath init)
            _bindings.Clear();
            _nextBindingId = 1;
            _zeroAllocInitialized = false;

            // Struct serialization (re-registered lazily via EnsureStructsInitialized)
            _structsInitialized = false;

            // Context pointer (set per-dispatch, but clear for safety)
            _currentContextPtr = IntPtr.Zero;

            // JS error tally (belongs to the destroyed context, not the next one)
            JsLog.ResetErrorCount();

            // Reflection caches are safe to keep: types don't change across play mode.
        }

        // Handle Table
        static int _nextHandle = 1;
        internal static readonly Dictionary<int, object> _handleTable = new Dictionary<int, object>();
        static readonly Dictionary<object, int> _reverseHandleTable = new Dictionary<object, int>();
        static readonly Dictionary<int, int> _handleRefCount = new Dictionary<int, int>();
        internal static readonly object _handleLock = new object();

        // Handle monitoring thresholds
        const int HandleWarningThreshold = 10000;      // Warn when handles exceed this
        const int HandleCriticalThreshold = 100000;    // Critical warning at this level
        static bool _warningLogged;
        static bool _criticalWarningLogged;
        static int _peakHandleCount;

        /// <summary>
        /// True when JS should receive null for <paramref name="obj"/>: a C# null,
        /// or a UnityEngine.Object that Unity's overloaded == calls null, which is
        /// a destroyed object or the editor's placeholder for an unassigned
        /// serialized field. A plain <c>obj == null</c> on an <c>object</c> never
        /// runs Unity's operator, so those reached JS as proxies whose first read
        /// threw. Every writer of a value into JS asks this, so <c>x === null</c>
        /// in JS means what <c>x == null</c> means in C#.
        /// </summary>
        internal static bool IsNullForJs(object obj) => obj == null || (obj is UnityEngine.Object u && u == null);

        public static int RegisterObject(object obj) {
            if (obj == null) return 0;

            var objType = obj.GetType();
            // Boxed structs with instance methods are allowed through the handle table so JS can
            // dispatch method calls. Skip reverse lookup for them since boxing creates new heap
            // objects each time (reverse lookup would never match).
            bool isBoxedStruct = objType.IsValueType && !objType.IsPrimitive && !objType.IsEnum;

            lock (_handleLock) {
                if (!isBoxedStruct && _reverseHandleTable.TryGetValue(obj, out int existingHandle)) {
                    _handleRefCount[existingHandle]++;
                    return existingHandle;
                }

                // Find next available handle, wrapping safely
                int startHandle = _nextHandle;
                while (_handleTable.ContainsKey(_nextHandle)) {
                    _nextHandle++;
                    if (_nextHandle <= 0) _nextHandle = 1; // wrap around, skip 0
                    if (_nextHandle == startHandle) {
                        throw new InvalidOperationException("Handle table exhausted");
                    }
                }

                int handle = _nextHandle++;
                if (_nextHandle <= 0) _nextHandle = 1;

                _handleTable[handle] = obj;
                if (!isBoxedStruct) _reverseHandleTable[obj] = handle;
                _handleRefCount[handle] = 1;

                // Track peak and check thresholds
                int count = _handleTable.Count;
                if (count > _peakHandleCount) _peakHandleCount = count;

                // Log warnings at thresholds (only once per threshold to avoid spam)
                if (count >= HandleCriticalThreshold && !_criticalWarningLogged) {
                    _criticalWarningLogged = true;
                    Debug.LogError(
                        $"[QuickJSNative] CRITICAL: Handle count ({count}) exceeded {HandleCriticalThreshold}. " +
                        "This indicates a severe memory leak. Check for missing Dispose() calls or " +
                        "unreleased C# object references from JavaScript.");
                } else if (count >= HandleWarningThreshold && !_warningLogged) {
                    _warningLogged = true;
                    Debug.LogWarning(
                        $"[QuickJSNative] Handle count ({count}) exceeded {HandleWarningThreshold}. " +
                        "This may indicate a memory leak. Consider calling RunGC() more frequently " +
                        "or checking for unreleased object references.");
                }

                return handle;
            }
        }

        static bool UnregisterObject(int handle) {
            if (handle == 0) return false;

            lock (_handleLock) {
                if (_handleRefCount.TryGetValue(handle, out int count)) {
                    if (count > 1) {
                        _handleRefCount[handle] = count - 1;
                        return true;
                    }
                    _handleRefCount.Remove(handle);
                }
                if (_handleTable.TryGetValue(handle, out var obj)) {
                    _handleTable.Remove(handle);
                    _reverseHandleTable.Remove(obj);
                    return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Test-only wrapper for UnregisterObject. Simulates a JS proxy GC releasing a handle.
        /// </summary>
        public static bool UnregisterObjectForTest(int handle) => UnregisterObject(handle);

        /// <summary>
        /// Test-only: returns the current refcount for a handle.
        /// Returns 0 if the handle doesn't exist.
        /// </summary>
        public static int GetRefCountForTest(int handle) {
            lock (_handleLock) {
                return _handleRefCount.TryGetValue(handle, out int count) ? count : 0;
            }
        }

        public static object GetObjectByHandle(int handle) {
            if (handle == 0) return null;
            lock (_handleLock) {
                return _handleTable.TryGetValue(handle, out var obj) ? obj : null;
            }
        }

        public static int GetHandleForObject(object obj) {
            if (obj == null) return 0;
            lock (_handleLock) {
                return _reverseHandleTable.TryGetValue(obj, out int handle) ? handle : 0;
            }
        }

        /// <summary>
        /// Resolve a VisualElement (or its nearest registered ancestor) to a handle,
        /// walking the parent chain under a SINGLE lock acquisition instead of one
        /// lock per hop. Used by event dispatch, where the event target may be an
        /// unregistered internal child of a composite control (e.g. a ScrollView's
        /// content viewport), so the registered ancestor must be found.
        /// </summary>
        public static int GetHandleForElementOrAncestor(UnityEngine.UIElements.VisualElement el) {
            if (el == null) return 0;
            lock (_handleLock) {
                while (el != null) {
                    if (_reverseHandleTable.TryGetValue(el, out int handle)) return handle;
                    el = el.parent;
                }
            }
            return 0;
        }

        /// <summary>
        /// Returns the number of currently registered object handles.
        /// Useful for debugging memory leaks.
        /// </summary>
        public static int GetHandleCount() {
            lock (_handleLock) {
                return _handleTable.Count;
            }
        }

        /// <summary>
        /// Adds how many handles hold each C# type to `types`, and answers how many there are and
        /// how many hold a Unity object that has been destroyed. LiveObjects tells it to scripts.
        /// </summary>
        internal static int CountHandles(Dictionary<Type, int> types, out int destroyed) {
            destroyed = 0;
            lock (_handleLock) {
                foreach (var held in _handleTable.Values) {
                    if (held == null) continue;
                    if (held is UnityEngine.Object o && o == null) destroyed++;
                    types.TryGetValue(held.GetType(), out int n);
                    types[held.GetType()] = n + 1;
                }
                return _handleTable.Count;
            }
        }

        /// <summary>
        /// Clears all registered object handles.
        /// Call this when disposing all contexts to prevent memory leaks.
        /// </summary>
        public static void ClearAllHandles() {
            lock (_handleLock) {
                _handleTable.Clear();
                _reverseHandleTable.Clear();
                _handleRefCount.Clear();
                _nextHandle = 1;
                // Reset warning flags so they can trigger again if handles grow again
                _warningLogged = false;
                _criticalWarningLogged = false;
            }
            // The next context is a new run of the code; a path that still
            // names nothing should say so again.
            _warnedTypeRefs.Clear();
        }

        /// <summary>
        /// Returns the peak handle count since last reset.
        /// Useful for debugging memory usage patterns.
        /// </summary>
        public static int GetPeakHandleCount() {
            lock (_handleLock) {
                return _peakHandleCount;
            }
        }

        /// <summary>
        /// Resets handle monitoring statistics.
        /// Call this after fixing a memory leak to re-enable warnings.
        /// </summary>
        public static void ResetHandleMonitoring() {
            lock (_handleLock) {
                _peakHandleCount = _handleTable.Count;
                _warningLogged = false;
                _criticalWarningLogged = false;
            }
        }
    }
}