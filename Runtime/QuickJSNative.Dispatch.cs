using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AOT;
using UnityEngine;

namespace OneJS {
    public static partial class QuickJSNative {
        // Current Context (for delegate wrapper creation during dispatch)
        [ThreadStatic]
        static IntPtr _currentContextPtr;

        /// <summary>
        /// The native context pointer for the currently executing dispatch.
        /// Only valid during a dispatch call. Used by delegate wrappers.
        /// </summary>
        internal static IntPtr CurrentContextPtr => _currentContextPtr;

        // Callback Delegates
        static readonly CsLogCallback _logCallback = HandleLogFromJs;
        static readonly unsafe CsInvokeCallback _invokeCallback = DispatchFromJs;
        static readonly CsReleaseHandleCallback _releaseHandleCallback = HandleReleaseFromJs;
        static readonly CsFreeCallback _freeCallback = HandleFreeFromNative;

        // Callback GC Roots
        static GCHandle _logCallbackHandle;
        static GCHandle _invokeCallbackHandle;
        static GCHandle _releaseCallbackHandle;
        static GCHandle _freeCallbackHandle;

        /// <summary>
        /// The loaded native library's ABI version, or 1 for a pre-handshake
        /// binary that lacks qjs_abi_version. QuickJSContext refuses to start on
        /// a mismatch with ExpectedAbiVersion (typically: the editor still has an
        /// older dylib loaded after a package update; restart the editor).
        /// </summary>
        internal static int NativeAbiVersion { get; private set; }

        static QuickJSNative() {
            _logCallbackHandle = GCHandle.Alloc(_logCallback);
            _invokeCallbackHandle = GCHandle.Alloc(_invokeCallback);
            _releaseCallbackHandle = GCHandle.Alloc(_releaseHandleCallback);
            _freeCallbackHandle = GCHandle.Alloc(_freeCallback);

            qjs_set_cs_log_callback(_logCallback);
            qjs_set_cs_invoke_callback(_invokeCallback);
            qjs_set_cs_release_handle_callback(_releaseHandleCallback);

            // Probe before touching entry points that only newer binaries export,
            // so an out-of-date library degrades to a clear error at context
            // creation instead of a TypeInitializationException here.
            try {
                NativeAbiVersion = qjs_abi_version();
            } catch (EntryPointNotFoundException) {
                NativeAbiVersion = 1;
            }
            if (NativeAbiVersion >= 2) {
                qjs_set_cs_free_callback(_freeCallback);
            }
#if UNITY_WEBGL && !UNITY_EDITOR
            qjs_set_shared_type_hint(ColorHint);
#endif
        }

        /*
         * The typeHint that marks a Vector4-packed value as a Color, so the
         * reader builds {r, g, b, a} rather than {x, y, z, w}. Both readers
         * (interop_value_to_js in quickjs_unity.c, unmarshalValue in
         * OneJSWebGL.jslib) looked for it from the start; no writer set it, so
         * every Color that reached JS answered undefined for r, g, b and a while
         * the round trip back into C# still worked, which is how it went unseen.
         *
         * One buffer for the whole process: a Color crosses on paths that
         * promise no allocation. A result's hint is freed by the reader, through
         * HandleFreeFromNative on native and through the jslib on WebGL, and
         * both leave this one alone. A callback argument's hint is never freed,
         * so the shared buffer is right there too.
         */
        internal static readonly IntPtr ColorHint = StringToUtf8("color");

        [MonoPInvokeCallback(typeof(CsFreeCallback))]
        static void HandleFreeFromNative(IntPtr ptr) {
            if (ptr != IntPtr.Zero && ptr != ColorHint) Marshal.FreeCoTaskMem(ptr);
        }

        [MonoPInvokeCallback(typeof(CsReleaseHandleCallback))]
        static void HandleReleaseFromJs(int handle) {
            if (handle == 0) return;
            UnregisterObject(handle);
        }

        [MonoPInvokeCallback(typeof(CsLogCallback))]
        static void HandleLogFromJs(IntPtr msgPtr) {
            if (msgPtr == IntPtr.Zero) return;
            string msg = Marshal.PtrToStringUTF8(msgPtr);
            if (msg == null) return;
            JsLog.Route(msg);
        }

        // Dispatch errors
        // The message travels to JS through errorMsg, which the native library
        // turns into the thrown error's text and the WebGL jslib throws
        // directly. Neither side frees it, so it lives in one static buffer
        // that is overwritten per failure: dispatch is synchronous and the
        // reader copies the text before the next call can run.
        const int ErrorMsgBufferSize = 1024;
        static IntPtr _errorMsgBuffer;

        // The C# exception the last failed dispatch threw into JS, with the text
        // JS received for it, so a report of that JS error can carry the C#
        // stack (TakeDispatchCause). One slot: dispatch is synchronous, and an
        // error JS caught is simply overwritten by the next failure.
        [ThreadStatic] static string _lastFailureText;
        [ThreadStatic] static Exception _lastFailureCause;

        // Not logged here: JS may catch the error, and a script that guards a
        // read should not put a red line in front of whoever pressed Play.
        // Uncaught, it is reported where it surfaces: as an Eval's JSException,
        // as a callback's failure, or through the bootstrap's handler guards,
        // which console.error it. Each of those reads it through
        // JSException.FromText, which attaches the C# exception.
        static unsafe void Fail(InteropInvokeResult* resPtr, string message, Exception cause = null) {
            resPtr->errorCode = 1;

            if (_errorMsgBuffer == IntPtr.Zero) _errorMsgBuffer = Marshal.AllocHGlobal(ErrorMsgBufferSize);
            var bytes = System.Text.Encoding.UTF8.GetBytes(message ?? "C# invoke error");
            int n = bytes.Length;
            if (n > ErrorMsgBufferSize - 1) {
                n = ErrorMsgBufferSize - 1;
                // Never split a multi-byte sequence at the truncation point.
                while (n > 0 && (bytes[n] & 0xC0) == 0x80) n--;
            }
            Marshal.Copy(bytes, 0, _errorMsgBuffer, n);
            Marshal.WriteByte(_errorMsgBuffer, n, 0);
            resPtr->errorMsg = _errorMsgBuffer;

            _lastFailureText = System.Text.Encoding.UTF8.GetString(bytes, 0, n);
            _lastFailureCause = cause;
        }

        /// <summary>
        /// The C# exception behind a JS error, given the error's text: the one the
        /// last failed dispatch threw into JS, when that text contains what JS
        /// received for it. Null otherwise. Taking it clears it, so one exception
        /// is attached to one report.
        /// </summary>
        internal static Exception TakeDispatchCause(string jsErrorText) {
            var cause = _lastFailureCause;
            if (cause == null || string.IsNullOrEmpty(jsErrorText) || !jsErrorText.Contains(_lastFailureText)) return null;
            _lastFailureCause = null;
            _lastFailureText = null;
            return cause;
        }

        // Dispatch
        static long _interopCallCount;

        /// <summary>
        /// Calls from JS into C# since the domain loaded: one per property read,
        /// property write or method call that crossed. A profiling number; read
        /// it before and after a piece of JS to count what that piece cost.
        /// </summary>
        public static long InteropCallCount => _interopCallCount;

        [MonoPInvokeCallback(typeof(CsInvokeCallback))]
        static unsafe void DispatchFromJs(IntPtr ctxPtr, InteropInvokeRequest* reqPtr,
            InteropInvokeResult* resPtr) {
            _interopCallCount++;
            resPtr->errorCode = 0;
            resPtr->errorMsg = IntPtr.Zero;
            resPtr->returnValue = default;
            resPtr->returnValue.type = InteropType.Null;

            // Store context pointer for delegate wrapper creation
            var prevContext = _currentContextPtr;
            _currentContextPtr = ctxPtr;
            // The typed arrays this call reads in place, over when it returns.
            TypedArrayView[] views = null;

            try {
                bool isStatic = reqPtr->isStatic != 0;
                int argCount = reqPtr->argCount;
                var argsPtr = (InteropValue*)reqPtr->args;

                // Get target/type from handle (no string allocation needed)
                object target = null;
                Type type = null;

                if (!isStatic && reqPtr->targetHandle != 0) {
                    target = GetObjectByHandle(reqPtr->targetHandle);
                    if (target != null) type = target.GetType();
                }

                // ============================================================
                // ZERO-ALLOC FAST PATH: checked BEFORE any string allocation
                // ============================================================
                if (TryFastPathZeroAlloc(
                        type,
                        reqPtr->typeName,
                        reqPtr->memberName,
                        reqPtr->callKind,
                        isStatic,
                        target,
                        argsPtr,
                        argCount,
                        &resPtr->returnValue)) {
                    return; // Handled without any managed allocation!
                }

                // ============================================================
                // SLOW PATH: now we allocate strings for reflection
                // ============================================================
                string typeName = PtrToNameUtf8(reqPtr->typeName);
                string memberName = PtrToNameUtf8(reqPtr->memberName);

                // Asked only of a name TypeExists has said is no type, so it is not
                // resolved again: a name that resolves to nothing is not cached, and
                // looking it up walks every loaded assembly (about 1.4 ms on WebGL).
                if (reqPtr->callKind == InteropInvokeCallKind.LeadsToType) {
                    resPtr->returnValue.type = InteropType.Bool;
                    resPtr->returnValue.b = IsTypePathPrefix(typeName) ? 1 : 0;
                    return;
                }

                // Resolve type if not already resolved from handle
                if (type == null) type = ResolveType(typeName);

                // A proxy JS holds as an interface view (InterfaceViewOf) is named
                // for the interface: its members come first, as C# reaches them
                // through it. Null for a proxy of the object's own type.
                Type view = target != null ? ViewTypeOf(typeName, type) : null;

                // Type queries
                if (reqPtr->callKind == InteropInvokeCallKind.TypeExists) {
                    resPtr->returnValue.type = InteropType.Bool;
                    resPtr->returnValue.b = type != null ? 1 : 0;
                    return;
                }

                if (reqPtr->callKind == InteropInvokeCallKind.IsEnumType) {
                    resPtr->returnValue.type = InteropType.Bool;
                    resPtr->returnValue.b = type != null && type.IsEnum ? 1 : 0;
                    return;
                }

                // RegisterExtensionType: scan and cache extension methods from a static class
                if (reqPtr->callKind == InteropInvokeCallKind.RegisterExtensionType) {
                    if (type == null) {
                        Fail(resPtr, "[QuickJS] Extension type not found: " + typeName);
                        return;
                    }
                    RegisterExtensionType(type);
                    return;
                }

                // MakeGenericType: List`1 + [Int32] => List<Int32>
                if (reqPtr->callKind == InteropInvokeCallKind.MakeGenericType) {
                    if (type == null) {
                        Fail(resPtr, "[QuickJS] Generic type definition not found: " + typeName);
                        return;
                    }

                    if (!type.IsGenericTypeDefinition) {
                        Fail(resPtr, "[QuickJS] Type is not a generic definition: " + typeName);
                        return;
                    }

                    // Parse type arguments from args
                    var typeArgs = new Type[argCount];
                    for (int i = 0; i < argCount; i++) {
                        string typeArgName = InteropValueToString(argsPtr[i]);
                        if (string.IsNullOrEmpty(typeArgName)) {
                            Fail(resPtr, $"[QuickJS] Invalid type argument at index {i}");
                            return;
                        }

                        Type typeArg = ResolveType(typeArgName);
                        if (typeArg == null) {
                            Fail(resPtr, "[QuickJS] Type argument not found: " + typeArgName);
                            return;
                        }
                        typeArgs[i] = typeArg;
                    }

                    try {
                        Type constructedType = type.MakeGenericType(typeArgs);

                        // Cache the constructed type for future lookups
                        string constructedTypeName = GetGenericTypeName(constructedType);
                        CacheType(constructedTypeName, constructedType);

                        // Return the type name as a string
                        resPtr->returnValue.type = InteropType.String;
                        resPtr->returnValue.str = StringToUtf8(constructedTypeName);
                        return;
                    } catch (Exception ex) {
                        Fail(resPtr, $"[QuickJS] Failed to make generic type: {ex.Message}");
                        return;
                    }
                }

                // Convert args to object[] (allocates)
                object[] args = argCount > 0 ? new object[argCount] : Array.Empty<object>();

                if (argCount > 0 && argsPtr != null) {
                    for (int i = 0; i < argCount; i++) {
                        if (argsPtr[i].type == InteropType.TypedArray && type != null && reqPtr->callKind == InteropInvokeCallKind.Method && TakesViews(type, memberName, isStatic)) {
                            views ??= new TypedArrayView[argCount];
                            args[i] = views[i] = ViewTypedArray(argsPtr[i]);
                        } else {
                            args[i] = InteropValueToObject(argsPtr[i]);
                        }
                    }
                }

                // Debug.Log shortcut
                if (typeName == "UnityEngine.Debug" &&
                    memberName == "Log" &&
                    reqPtr->callKind == InteropInvokeCallKind.Method) {
                    Debug.Log(args.Length > 0 ? args[0]?.ToString() : "(null)");
                    resPtr->returnValue.type = InteropType.Null;
                    return;
                }

                // Constructor
                if (reqPtr->callKind == InteropInvokeCallKind.Ctor) {
                    if (type == null) {
                        Fail(resPtr, "[QuickJS] Type not found for ctor: " + typeName);
                        return;
                    }

                    // The ranks FindMethod follows (OverloadRank): an exact arity match wins, else
                    // the first constructor whose omitted trailing parameters all declare defaults
                    // (#146), and one reached by taking a JS array as a List<T> only after each (#151).
                    ConstructorInfo fallbackCtor = null;
                    object[] fallbackArgs = null;
                    int fallbackRank = int.MaxValue;
                    foreach (var (ctor, parms) in ConstructorsOf(type)) {
                        bool exact = parms.Length == args.Length;
                        if (!exact && (parms.Length < args.Length ||
                                       !TrailingParametersHaveDefaults(parms, args.Length))) continue;

                        bool match = true, widened = false;
                        object[] convertedArgs = new object[parms.Length];
                        for (int i = 0; i < args.Length; i++) {
                            var pType = parms[i].ParameterType;
                            widened |= IsListFromArray(pType, args[i]);
                            var converted = ConvertToTargetType(args[i], pType);

                            if (converted == null) {
                                if (pType.IsValueType && Nullable.GetUnderlyingType(pType) == null) {
                                    match = false;
                                    break;
                                }
                            } else if (!pType.IsAssignableFrom(converted.GetType())) {
                                match = false;
                                break;
                            }

                            convertedArgs[i] = converted;
                        }

                        if (!match) continue;
                        int rank = (widened ? 2 : 0) + (exact ? 0 : 1);
                        if (rank == 0) {
                            SetReturnValue(resPtr, ctor.Invoke(convertedArgs));
                            return;
                        }
                        if (rank >= fallbackRank) continue;
                        FillOmittedDefaults(parms, convertedArgs, args.Length);
                        fallbackCtor = ctor;
                        fallbackArgs = convertedArgs;
                        fallbackRank = rank;
                    }

                    if (fallbackCtor != null) {
                        SetReturnValue(resPtr, fallbackCtor.Invoke(fallbackArgs));
                        return;
                    }

                    Fail(resPtr, $"[QuickJS] No matching ctor for {typeName} with {args.Length} args");
                    return;
                }

                if (type == null) {
                    Fail(resPtr, "[QuickJS] Type not found: " + typeName);
                    return;
                }

                switch (reqPtr->callKind) {
                    case InteropInvokeCallKind.Method: {
                        MethodInfo method = (view != null ? FindViewMethod(view, memberName, args) : null)
                            ?? FindMethodCached(type, memberName, isStatic, args);
                        if (method == null && !isStatic) {
                            // Fallback: try extension methods before property fallback
                            var extMethod = FindExtensionMethod(type, memberName, args);
                            if (extMethod != null) {
                                var extParms = extMethod.GetParameters();
                                // Sized to the signature, not the call: the matcher may
                                // pick an overload with omitted trailing optionals, whose
                                // slots get the declared defaults (same as FindMethod's path)
                                var extArgs = new object[extParms.Length];
                                extArgs[0] = ConvertToTargetType(target, extParms[0].ParameterType);
                                for (int i = 0; i < args.Length; i++)
                                    extArgs[i + 1] = ConvertToTargetType(args[i], extParms[i + 1].ParameterType);
                                FillOmittedDefaults(extParms, extArgs, args.Length + 1);
                                object extResult = extMethod.Invoke(null, extArgs);
                                SetReturnValue(resPtr, extResult, extMethod.ReturnType);
                                return;
                            }
                        }
                        if (method == null) {
                            // Fallback: try as property getter if no method found
                            // This allows JS to access C# properties with PascalCase names naturally
                            PropertyInfo prop = (view != null ? FindViewProperty(view, memberName) : null)
                                ?? FindPropertyCached(type, memberName, isStatic);
                            if (prop != null && prop.CanRead) {
                                object propResult = prop.GetValue(isStatic ? null : target);
                                SetReturnValue(resPtr, propResult, prop.PropertyType);
                                return;
                            }

                            // Fallback: C# arrays don't expose get_Item/set_Item via reflection.
                            // Array indexing compiles to ldelem/stelem IL, not method calls.
                            // Handle them directly via System.Array.GetValue/SetValue.
                            if (type.IsArray && target is System.Array arr) {
                                if (memberName == "get_Item" && args.Length == 1) {
                                    int index = Convert.ToInt32(args[0]);
                                    SetReturnValue(resPtr, arr.GetValue(index));
                                    return;
                                }
                                if (memberName == "set_Item" && args.Length == 2) {
                                    int index = Convert.ToInt32(args[0]);
                                    object value = ConvertToTargetType(args[1], type.GetElementType());
                                    arr.SetValue(value, index);
                                    return;
                                }
                            }

                            Fail(resPtr, "[QuickJS] Method not found: " + type.FullName + "." + memberName);
                            return;
                        }

                        var parms = method.GetParameters();
                        object[] invokeArgs;
                        if (parms.Length == args.Length) {
                            for (int i = 0; i < parms.Length; i++) {
                                args[i] = ConvertToTargetType(args[i], parms[i].ParameterType);
                            }
                            invokeArgs = args;
                        } else {
                            // FindMethod matched an optional-parameter overload where
                            // the caller omitted trailing args. Fill the missing
                            // slots with the declared default values.
                            invokeArgs = new object[parms.Length];
                            for (int i = 0; i < args.Length; i++) {
                                invokeArgs[i] = ConvertToTargetType(args[i], parms[i].ParameterType);
                            }
                            FillOmittedDefaults(parms, invokeArgs, args.Length);
                        }

                        object result = method.Invoke(isStatic ? null : target, invokeArgs);
                        SetReturnValue(resPtr, result, method.ReturnType);
                        return;
                    }

                    case InteropInvokeCallKind.GetProp: {
                        PropertyInfo prop = (view != null ? FindViewProperty(view, memberName) : null)
                            ?? FindPropertyCached(type, memberName, isStatic);
                        if (prop == null) {
                            // Fallback: try field access (JS proxy doesn't distinguish fields from properties)
                            FieldInfo fallbackField = FindFieldCached(type, memberName, isStatic);
                            if (fallbackField != null) {
                                object fieldResult = fallbackField.GetValue(isStatic ? null : target);
                                SetReturnValue(resPtr, fieldResult, fallbackField.FieldType);
                                return;
                            }

                            // Fallback: check if there's a method with this name (any signature)
                            // Return magic string so JS can create a function wrapper
                            if (HasMethodByName(type, memberName, isStatic) || (view != null && ViewHasMethod(view, memberName))) {
                                SetReturnValue(resPtr, "__oneJS_methodRef__");
                                return;
                            }

                            // Fallback: check extension methods
                            if (!isStatic && HasExtensionMethodByName(type, memberName)) {
                                SetReturnValue(resPtr, "__oneJS_methodRef__");
                                return;
                            }

                            Fail(resPtr, "[QuickJS] Property not found: " + type.FullName + "." + memberName);
                            return;
                        }

                        object result = prop.GetValue(isStatic ? null : target);
                        SetReturnValue(resPtr, result, prop.PropertyType);
                        return;
                    }

                    case InteropInvokeCallKind.SetProp: {
                        PropertyInfo prop = (view != null ? FindViewProperty(view, memberName) : null)
                            ?? FindPropertyCached(type, memberName, isStatic);
                        if (prop == null) {
                            // Fallback: try field access (JS proxy doesn't distinguish fields from properties)
                            FieldInfo fallbackField = FindFieldCached(type, memberName, isStatic);
                            if (fallbackField != null) {
                                object fieldVal = args.Length > 0 ? args[0] : null;
                                fieldVal = ConvertToTargetType(fieldVal, fallbackField.FieldType);
                                fallbackField.SetValue(isStatic ? null : target, fieldVal);
                                resPtr->returnValue.type = InteropType.Null;
                                return;
                            }

                            Fail(resPtr, "[QuickJS] Property or field not found (set): " + type.FullName +
                                           "." + memberName);
                            return;
                        }

                        if (!prop.CanWrite && prop.DeclaringType.IsInterface) {
                            Fail(resPtr, ReadOnlyInterfaceMemberMessage(type, prop));
                            return;
                        }

                        object value = args.Length > 0 ? args[0] : null;
                        value = ConvertToTargetType(value, prop.PropertyType);
                        prop.SetValue(isStatic ? null : target, value);
                        resPtr->returnValue.type = InteropType.Null;
                        return;
                    }

                    case InteropInvokeCallKind.GetField: {
                        FieldInfo field = FindFieldCached(type, memberName, isStatic);
                        if (field == null) {
                            Fail(resPtr, "[QuickJS] Field not found: " + type.FullName + "." + memberName);
                            return;
                        }

                        object result = field.GetValue(isStatic ? null : target);
                        SetReturnValue(resPtr, result, field.FieldType);
                        return;
                    }

                    case InteropInvokeCallKind.SetField: {
                        FieldInfo field = FindFieldCached(type, memberName, isStatic);
                        if (field == null) {
                            Fail(resPtr, "[QuickJS] Field not found (set): " + type.FullName + "." +
                                           memberName);
                            return;
                        }

                        object value = args.Length > 0 ? args[0] : null;
                        value = ConvertToTargetType(value, field.FieldType);
                        field.SetValue(isStatic ? null : target, value);
                        resPtr->returnValue.type = InteropType.Null;
                        return;
                    }

                    case InteropInvokeCallKind.TryGetProp: {
                        // Silent variant of GetProp: returns "__oneJS_notFound__" instead of logging on failure.
                        // Used by the CS path proxy for speculative static property resolution.
                        PropertyInfo prop = (view != null ? FindViewProperty(view, memberName) : null)
                            ?? FindPropertyCached(type, memberName, isStatic);
                        if (prop != null) {
                            object result = prop.GetValue(isStatic ? null : target);
                            SetReturnValue(resPtr, result, prop.PropertyType);
                            return;
                        }
                        FieldInfo fallbackField = FindFieldCached(type, memberName, isStatic);
                        if (fallbackField != null) {
                            object fieldResult = fallbackField.GetValue(isStatic ? null : target);
                            SetReturnValue(resPtr, fieldResult, fallbackField.FieldType);
                            return;
                        }
                        if (HasMethodByName(type, memberName, isStatic) || (view != null && ViewHasMethod(view, memberName))) {
                            SetReturnValue(resPtr, "__oneJS_methodRef__");
                            return;
                        }
                        if (!isStatic && HasExtensionMethodByName(type, memberName)) {
                            SetReturnValue(resPtr, "__oneJS_methodRef__");
                            return;
                        }
                        // Not found: a sentinel, silently (no error log), so the
                        // caller can tell a missing member from one holding null
                        SetReturnValue(resPtr, "__oneJS_notFound__");
                        return;
                    }

                    default:
                        Fail(resPtr, "[QuickJS] Unsupported call kind: " + reqPtr->callKind);
                        return;
                }
            } catch (TargetInvocationException tie) {
                // Unwrap reflection exceptions to get the actual error
                // TargetInvocationException wraps the real exception from reflected method calls
                var innerEx = tie.InnerException ?? tie;
                FailWithException(resPtr, reqPtr, innerEx);
            } catch (Exception ex) {
                FailWithException(resPtr, reqPtr, ex);
            } finally {
                // Restore previous context pointer
                _currentContextPtr = prevContext;
                if (views != null) foreach (var v in views) v?.End();
            }
        }

        // A type's public constructors with their parameters, read once: both
        // GetConstructors and GetParameters build a new array on every call, and a
        // constructor called from JS each frame would pay for both each time.
        static readonly ConcurrentDictionary<Type, (ConstructorInfo ctor, ParameterInfo[] parms)[]> _ctorCache = new();

        static (ConstructorInfo ctor, ParameterInfo[] parms)[] ConstructorsOf(Type type) =>
            _ctorCache.GetOrAdd(type, t => Array.ConvertAll(t.GetConstructors(), c => (c, c.GetParameters())));

        // The thrown JS error carries the one-line summary; the exception itself,
        // stack and all, rides along to whichever report the error reaches.
        static unsafe void FailWithException(InteropInvokeResult* resPtr, InteropInvokeRequest* reqPtr, Exception ex) {
            string typeName = PtrToStringUtf8(reqPtr->typeName) ?? "<unknown>";
            string memberName = PtrToStringUtf8(reqPtr->memberName) ?? "<unknown>";
            string summary = $"[QuickJS Invoke Error] {reqPtr->callKind} on {typeName}.{memberName} failed: " +
                $"{ex.GetType().Name}: {ex.Message}";
            Fail(resPtr, summary, ex);
        }

        // Return Value
        /// <param name="declared">
        /// The type the member handing the value over declares, when there is one:
        /// an interface the value is better reached through becomes a view of it
        /// in JS (<see cref="InterfaceViewOf"/>).
        /// </param>
        static unsafe void SetReturnValue(InteropInvokeResult* resPtr, object value, Type declared = null) {
            resPtr->returnValue = default;

            if (IsNullForJs(value)) {
                resPtr->returnValue.type = InteropType.Null;
                return;
            }

            var t = value.GetType();

            // Unity structs (zero-alloc path)
            if (TrySetReturnValueForUnityStruct(resPtr, value, t)) return;

            // Primitives
            if (TrySetReturnValueForPrimitive(resPtr, value, t)) return;

            // Serializable structs: only JSON-serialize data-only structs.
            // Structs with instance methods (e.g. Scene.GetRootGameObjects()) fall through
            // to RegisterObject so JS gets a proxy that can dispatch method calls.
            if (IsSerializableStruct(t)) {
                if (!StructHasInstanceMethods(t)) {
                    var json = SerializeStruct(value);
                    if (json != null) {
                        resPtr->returnValue.type = InteropType.String;
                        resPtr->returnValue.str = StringToUtf8(json);
                        return;
                    }
                }
            }

            // Tasks (async)
            if (value is Task task) {
                SetReturnValueForTask(resPtr, task);
                return;
            }

            // Reference type: register as handle. An interface view travels in the
            // type hint as "Runtime.Type|Interface.Type", which the bootstrap splits.
            int handle = RegisterObject(value);
            resPtr->returnValue.type = InteropType.ObjectHandle;
            resPtr->returnValue.handle = handle;
            var view = InterfaceViewOf(t, declared);
            resPtr->returnValue.typeHint = StringToUtf8(view == null ? t.FullName : t.FullName + "|" + view.FullName);
        }

        /// <summary>
        /// Handle Unity vector/color structs. Returns true if handled.
        /// </summary>
        static unsafe bool TrySetReturnValueForUnityStruct(InteropInvokeResult* resPtr, object value, Type t) {
            if (t == typeof(Vector2)) {
                var v = (Vector2)value;
                resPtr->returnValue.type = InteropType.Vector3;
                resPtr->returnValue.vecX = v.x;
                resPtr->returnValue.vecY = v.y;
                resPtr->returnValue.vecZ = 0;
                return true;
            }

            if (t == typeof(Vector3)) {
                var v = (Vector3)value;
                resPtr->returnValue.type = InteropType.Vector3;
                resPtr->returnValue.vecX = v.x;
                resPtr->returnValue.vecY = v.y;
                resPtr->returnValue.vecZ = v.z;
                return true;
            }

            if (t == typeof(Vector4)) {
                var v = (Vector4)value;
                resPtr->returnValue.type = InteropType.Vector4;
                resPtr->returnValue.vecX = v.x;
                resPtr->returnValue.vecY = v.y;
                resPtr->returnValue.vecZ = v.z;
                resPtr->returnValue.vecW = v.w;
                return true;
            }

            if (t == typeof(Quaternion)) {
                var q = (Quaternion)value;
                resPtr->returnValue.type = InteropType.Vector4;
                resPtr->returnValue.vecX = q.x;
                resPtr->returnValue.vecY = q.y;
                resPtr->returnValue.vecZ = q.z;
                resPtr->returnValue.vecW = q.w;
                return true;
            }

            if (t == typeof(Color)) {
                var c = (Color)value;
                resPtr->returnValue.type = InteropType.Vector4;
                resPtr->returnValue.vecX = c.r;
                resPtr->returnValue.vecY = c.g;
                resPtr->returnValue.vecZ = c.b;
                resPtr->returnValue.vecW = c.a;
                resPtr->returnValue.typeHint = ColorHint;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Handle primitive types. Returns true if handled.
        /// </summary>
        static unsafe bool TrySetReturnValueForPrimitive(InteropInvokeResult* resPtr, object value, Type t) {
            switch (Type.GetTypeCode(t)) {
                case TypeCode.Boolean:
                    resPtr->returnValue.type = InteropType.Bool;
                    resPtr->returnValue.b = (bool)value ? 1 : 0;
                    return true;

                case TypeCode.SByte:
                case TypeCode.Byte:
                case TypeCode.Int16:
                case TypeCode.UInt16:
                case TypeCode.Int32:
                    resPtr->returnValue.type = InteropType.Int32;
                    resPtr->returnValue.i32 = Convert.ToInt32(value);
                    return true;

                case TypeCode.UInt32:
                case TypeCode.Int64:
                    resPtr->returnValue.type = InteropType.Int64;
                    resPtr->returnValue.i64 = Convert.ToInt64(value);
                    return true;

                case TypeCode.UInt64:
                    resPtr->returnValue.type = InteropType.Double;
                    resPtr->returnValue.f64 = Convert.ToDouble(value);
                    return true;

                case TypeCode.Single:
                    resPtr->returnValue.type = InteropType.Float32;
                    resPtr->returnValue.f32 = (float)value;
                    return true;

                case TypeCode.Double:
                    resPtr->returnValue.type = InteropType.Double;
                    resPtr->returnValue.f64 = (double)value;
                    return true;

                case TypeCode.String:
                    resPtr->returnValue.type = InteropType.String;
                    resPtr->returnValue.str = StringToUtf8(value.ToString());
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Handle Task/Task&lt;T&gt; for async completion.
        /// </summary>
        static unsafe void SetReturnValueForTask(InteropInvokeResult* resPtr, Task task) {
            // A faulted or canceled Task, finished or not, goes through the registration
            // below so JS gets a Promise that rejects (via __rejectTask) with the same
            // message a pending one would. Returning a value for it instead handed await a
            // success and catch never ran. The continuation runs synchronously, so an
            // already-finished Task is queued before this returns.
            if (task.IsCompleted && !task.IsFaulted && !task.IsCanceled) {
                // Task succeeded: return the result
                object result = GetTaskResultDirect(task);
                if (result == null) {
                    resPtr->returnValue.type = InteropType.Null;
                    return;
                }

                // Recursively set the return value with the actual result
                SetReturnValue(resPtr, result);
                return;
            }

            // Task is still pending, or failed: register for async completion, owned by the context
            // that is mid-dispatch. Ownership is what keeps the completion from being
            // resolved into a different JSRunner's context, where the id means nothing and
            // the resolve is dropped in silence (issue #120).
            int ownerContextId = CurrentContextId;
            if (ownerContextId == 0 && !_unownedTaskWarningLogged) {
                _unownedTaskWarningLogged = true;
                Debug.LogWarning(
                    "[QuickJSNative] A Task was returned to JS while no context was recorded as dispatching, so its " +
                    "completion cannot be routed back to the context that asked for it and will be retired by " +
                    "whichever context ticks first. With more than one JSRunner live this can drop the resolve and " +
                    "leave the Promise pending (issue #120).");
            }
            int taskId = RegisterTaskForContext(ownerContextId, task);
            resPtr->returnValue.type = InteropType.String;
            resPtr->returnValue.str = StringToUtf8($"{{\"__csTaskId\":{taskId}}}");
        }

        // Task Result Extraction
        /// <summary>
        /// Extract result from a completed Task for direct return (not async).
        /// Returns null for void tasks or non-generic tasks.
        /// </summary>
        static object GetTaskResultDirect(Task task) {
            var taskType = task.GetType();
            if (!taskType.IsGenericType) return null;

            var typeArgs = taskType.GetGenericArguments();
            if (typeArgs.Length == 0) return null;

            var resultType = typeArgs[0];
            // VoidTaskResult indicates a void async method
            if (resultType.Name == "VoidTaskResult") return null;

            var resultProp = taskType.GetProperty("Result");
            if (resultProp == null) return null;

            try {
                return resultProp.GetValue(task);
            } catch {
                return null;
            }
        }

        static string EscapeJsString(string s) {
            if (string.IsNullOrEmpty(s)) return s;
            return s
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\n", "\\n")
                .Replace("\r", "\\r")
                .Replace("\t", "\\t");
        }

        // Value Conversion
        internal static object InteropValueToObject(InteropValue v) {
            switch (v.type) {
                case InteropType.Null:
                    return null;
                case InteropType.Bool:
                    return v.b != 0;
                case InteropType.Int32:
                    return v.i32;
                case InteropType.Int64:
                    return v.i64;
                case InteropType.Float32:
                    return v.f32;
                case InteropType.Double:
                    return v.f64;
                case InteropType.String:
                    return PtrToStringUtf8(v.str);
                case InteropType.ObjectHandle:
                    return GetObjectByHandle(v.handle);
                case InteropType.Vector3:
                    return new Vector3(v.vecX, v.vecY, v.vecZ);
                case InteropType.Vector4:
                    var hint = PtrToNameUtf8(v.typeHint);
                    if (hint == "color") {
                        return new Color(v.vecX, v.vecY, v.vecZ, v.vecW);
                    }
                    return new Vector4(v.vecX, v.vecY, v.vecZ, v.vecW);
                case InteropType.JsonObject:
                    var json = PtrToStringUtf8(v.str);
                    if (!string.IsNullOrEmpty(json)) {
                        var dict = ParseSimpleJson(json);
                        if (dict != null) {
                            // Check for array marker from JS
                            if (dict.TryGetValue("__csArray", out var arrayData)) {
                                string arrayType = null;
                                if (dict.TryGetValue("__csArrayType", out var at) && at is string ats) {
                                    arrayType = ats;
                                }
                                return ConvertJsArrayToCs(arrayData, arrayType);
                            }
                            if (dict.TryGetValue("__csTypeRef", out var typeRefName) &&
                                typeRefName is string tn) {
                                var resolved = ResolveType(tn);
                                if (resolved == null) WarnUnresolvedTypeRef(tn);
                                return resolved;
                            }
                            return dict;
                        }
                    }
                    return null;
                case InteropType.TypedArray:
                    return TypedArrayToObject(v);
                case InteropType.Array:
                    // Arrays normally cross as {"__csArray": [...]} marker JSON
                    // (see try_convert_array); this legacy length-only form only
                    // appears when serialization failed (e.g. a cyclic array).
                    Debug.LogWarning("[QuickJS] JS array could not be serialized; marshaling as null");
                    return null;
                default:
                    return null;
            }
        }

        internal static unsafe InteropValue ObjectToInteropValue(object obj, ref IntPtr stringPtr) {
            InteropValue v = default;
            v.type = InteropType.Null;

            if (IsNullForJs(obj)) return v;

            switch (obj) {
                case bool b:
                    v.type = InteropType.Bool;
                    v.b = b ? 1 : 0;
                    break;
                case int i:
                    v.type = InteropType.Int32;
                    v.i32 = i;
                    break;
                case long l:
                    v.type = InteropType.Int64;
                    v.i64 = l;
                    break;
                case ulong ul:
                    v.type = InteropType.Double;
                    v.f64 = ul;
                    break;
                case float f:
                    v.type = InteropType.Float32;
                    v.f32 = f;
                    break;
                case double d:
                    v.type = InteropType.Double;
                    v.f64 = d;
                    break;
                case string s:
                    v.type = InteropType.String;
                    stringPtr = Marshal.StringToCoTaskMemUTF8(s);
                    v.str = stringPtr;
                    break;
                case Vector3 vec:
                    v.type = InteropType.Vector3;
                    v.vecX = vec.x;
                    v.vecY = vec.y;
                    v.vecZ = vec.z;
                    break;
                case Quaternion q:
                    v.type = InteropType.Vector4;
                    v.vecX = q.x;
                    v.vecY = q.y;
                    v.vecZ = q.z;
                    v.vecW = q.w;
                    break;
                case Color c:
                    v.type = InteropType.Vector4;
                    v.vecX = c.r;
                    v.vecY = c.g;
                    v.vecZ = c.b;
                    v.vecW = c.a;
                    v.typeHint = ColorHint;
                    break;
                default:
                    int handle = RegisterObject(obj);
                    v.type = InteropType.ObjectHandle;
                    v.handle = handle;
                    break;
            }

            return v;
        }

        // Array Conversion

        /// <summary>
        /// A JS typed array as the managed array of its element type: float[]
        /// from a Float32Array, byte[] from a Uint8Array or Uint8ClampedArray,
        /// long[] from a BigInt64Array, and so on (a Float16Array widens to
        /// float[]). The bytes are copied once, so the native or WebGL buffer
        /// they arrived in can go as soon as this returns. Null, with an error
        /// naming what was wrong, for a value no typed array could have made.
        /// </summary>
        internal static unsafe Array TypedArrayToObject(in InteropValue v) {
            int bytes = v.taByteLength;
            int size = TypedArrayElementSize(v.taKind);
            if (size == 0 || bytes < 0 || bytes % size != 0 || (bytes > 0 && v.taData == IntPtr.Zero)) {
                Debug.LogError($"[QuickJS] Malformed typed array from JS (kind {(int)v.taKind}, {bytes} bytes); marshaling as null");
                return null;
            }
            switch (v.taKind) {
                case TypedArrayKind.Uint8Clamped:
                case TypedArrayKind.Uint8: return CopyTypedArray<byte>(v.taData, bytes);
                case TypedArrayKind.Int8: return CopyTypedArray<sbyte>(v.taData, bytes);
                case TypedArrayKind.Int16: return CopyTypedArray<short>(v.taData, bytes);
                case TypedArrayKind.Uint16: return CopyTypedArray<ushort>(v.taData, bytes);
                case TypedArrayKind.Int32: return CopyTypedArray<int>(v.taData, bytes);
                case TypedArrayKind.Uint32: return CopyTypedArray<uint>(v.taData, bytes);
                case TypedArrayKind.BigInt64: return CopyTypedArray<long>(v.taData, bytes);
                case TypedArrayKind.BigUint64: return CopyTypedArray<ulong>(v.taData, bytes);
                case TypedArrayKind.Float32: return CopyTypedArray<float>(v.taData, bytes);
                case TypedArrayKind.Float64: return CopyTypedArray<double>(v.taData, bytes);
                default: {
                    var halves = (ushort*)v.taData;
                    var floats = new float[bytes / 2];
                    for (int i = 0; i < floats.Length; i++) floats[i] = Mathf.HalfToFloat(halves[i]);
                    return floats;
                }
            }
        }

        /// <summary>
        /// A JS typed array as a view of the bytes it arrived in, for a method that takes one. A kind
        /// C# has no type for (a Float16Array), or a malformed one, comes as TypedArrayToObject has it.
        /// </summary>
        static TypedArrayView ViewTypedArray(in InteropValue v) {
            var type = v.taKind switch {
                TypedArrayKind.Uint8Clamped or TypedArrayKind.Uint8 => typeof(byte),
                TypedArrayKind.Int8 => typeof(sbyte),
                TypedArrayKind.Int16 => typeof(short),
                TypedArrayKind.Uint16 => typeof(ushort),
                TypedArrayKind.Int32 => typeof(int),
                TypedArrayKind.Uint32 => typeof(uint),
                TypedArrayKind.BigInt64 => typeof(long),
                TypedArrayKind.BigUint64 => typeof(ulong),
                TypedArrayKind.Float32 => typeof(float),
                TypedArrayKind.Float64 => typeof(double),
                _ => null,
            };
            int size = TypedArrayElementSize(v.taKind);
            if (type == null || v.taByteLength < 0 || v.taByteLength % size != 0 || (v.taByteLength > 0 && v.taData == IntPtr.Zero)) return TypedArrayToObject(v) as float[];
            return new TypedArrayView(v.taData, v.taByteLength, size, type);
        }

        static int TypedArrayElementSize(TypedArrayKind kind) {
            switch (kind) {
                case TypedArrayKind.Uint8Clamped:
                case TypedArrayKind.Int8:
                case TypedArrayKind.Uint8: return 1;
                case TypedArrayKind.Int16:
                case TypedArrayKind.Uint16:
                case TypedArrayKind.Float16: return 2;
                case TypedArrayKind.Int32:
                case TypedArrayKind.Uint32:
                case TypedArrayKind.Float32: return 4;
                case TypedArrayKind.BigInt64:
                case TypedArrayKind.BigUint64:
                case TypedArrayKind.Float64: return 8;
                default: return 0;
            }
        }

        static unsafe T[] CopyTypedArray<T>(IntPtr data, int byteLength) where T : unmanaged {
            if (byteLength == 0) return Array.Empty<T>();
            var array = new T[byteLength / sizeof(T)];
            fixed (T* dst = array) {
                Buffer.MemoryCopy((void*)data, dst, byteLength, byteLength);
            }
            return array;
        }

        /// <summary>
        /// Convert JS array data to C# array based on type hint.
        /// </summary>
        static object ConvertJsArrayToCs(object arrayData, string typeHint) {
            if (arrayData == null) return null;

            // arrayData should be a List<object> from JSON parsing
            var list = arrayData as List<object>;
            if (list == null) {
                // Try to get it as a dictionary array (shouldn't happen, but defensive)
                if (arrayData is System.Collections.IEnumerable enumerable) {
                    list = new List<object>();
                    foreach (var item in enumerable) {
                        list.Add(item);
                    }
                } else {
                    return null;
                }
            }

            int count = list.Count;
            if (count == 0) {
                // Return empty array of appropriate type
                return typeHint switch {
                    "float" => Array.Empty<float>(),
                    "double" => Array.Empty<double>(),
                    "int" => Array.Empty<int>(),
                    "short" => Array.Empty<short>(),
                    "byte" => Array.Empty<byte>(),
                    "sbyte" => Array.Empty<sbyte>(),
                    "uint" => Array.Empty<uint>(),
                    "ushort" => Array.Empty<ushort>(),
                    "long" => Array.Empty<long>(),
                    "ulong" => Array.Empty<ulong>(),
                    "bool" => Array.Empty<bool>(),
                    "string" => Array.Empty<string>(),
                    "Vector2" => Array.Empty<Vector2>(),
                    "Vector3" => Array.Empty<Vector3>(),
                    "Vector4" => Array.Empty<Vector4>(),
                    "Color" => Array.Empty<Color>(),
                    _ => Array.Empty<object>()
                };
            }

            // Convert based on type hint
            switch (typeHint) {
                case "float":
                    var floatArr = new float[count];
                    for (int i = 0; i < count; i++) {
                        floatArr[i] = Convert.ToSingle(list[i]);
                    }
                    return floatArr;

                case "double":
                    var doubleArr = new double[count];
                    for (int i = 0; i < count; i++) {
                        doubleArr[i] = Convert.ToDouble(list[i]);
                    }
                    return doubleArr;

                case "int":
                    var intArr = new int[count];
                    for (int i = 0; i < count; i++) {
                        intArr[i] = Convert.ToInt32(list[i]);
                    }
                    return intArr;

                case "short":
                    var shortArr = new short[count];
                    for (int i = 0; i < count; i++) {
                        shortArr[i] = Convert.ToInt16(list[i]);
                    }
                    return shortArr;

                case "byte":
                    var byteArr = new byte[count];
                    for (int i = 0; i < count; i++) {
                        byteArr[i] = Convert.ToByte(list[i]);
                    }
                    return byteArr;

                case "sbyte":
                    var sbyteArr = new sbyte[count];
                    for (int i = 0; i < count; i++) {
                        sbyteArr[i] = Convert.ToSByte(list[i]);
                    }
                    return sbyteArr;

                case "uint":
                    var uintArr = new uint[count];
                    for (int i = 0; i < count; i++) {
                        uintArr[i] = Convert.ToUInt32(list[i]);
                    }
                    return uintArr;

                case "ushort":
                    var ushortArr = new ushort[count];
                    for (int i = 0; i < count; i++) {
                        ushortArr[i] = Convert.ToUInt16(list[i]);
                    }
                    return ushortArr;

                case "long":
                    var longArr = new long[count];
                    for (int i = 0; i < count; i++) {
                        longArr[i] = Convert.ToInt64(list[i]);
                    }
                    return longArr;

                case "ulong":
                    var ulongArr = new ulong[count];
                    for (int i = 0; i < count; i++) {
                        ulongArr[i] = Convert.ToUInt64(list[i]);
                    }
                    return ulongArr;

                case "bool":
                    var boolArr = new bool[count];
                    for (int i = 0; i < count; i++) {
                        boolArr[i] = Convert.ToBoolean(list[i]);
                    }
                    return boolArr;

                case "string":
                    var strArr = new string[count];
                    for (int i = 0; i < count; i++) {
                        strArr[i] = list[i]?.ToString();
                    }
                    return strArr;

                case "Vector2":
                    var vec2Arr = new Vector2[count];
                    for (int i = 0; i < count; i++) {
                        vec2Arr[i] = ConvertToVector2(list[i]);
                    }
                    return vec2Arr;

                case "Vector3":
                    var vec3Arr = new Vector3[count];
                    for (int i = 0; i < count; i++) {
                        vec3Arr[i] = ConvertToVector3(list[i]);
                    }
                    return vec3Arr;

                case "Vector4":
                    var vec4Arr = new Vector4[count];
                    for (int i = 0; i < count; i++) {
                        vec4Arr[i] = ConvertToVector4(list[i]);
                    }
                    return vec4Arr;

                case "Color":
                    var colorArr = new Color[count];
                    for (int i = 0; i < count; i++) {
                        colorArr[i] = ConvertToColor(list[i]);
                    }
                    return colorArr;

                default:
                    // Return as object array
                    return list.ToArray();
            }
        }

        static Vector2 ConvertToVector2(object obj) {
            if (obj is Dictionary<string, object> dict) {
                float x = dict.TryGetValue("x", out var xv) ? Convert.ToSingle(xv) : 0f;
                float y = dict.TryGetValue("y", out var yv) ? Convert.ToSingle(yv) : 0f;
                return new Vector2(x, y);
            }
            if (obj is List<object> list && list.Count >= 2) {
                return new Vector2(Convert.ToSingle(list[0]), Convert.ToSingle(list[1]));
            }
            if (obj is Vector2 v2) return v2;
            return Vector2.zero;
        }

        static Vector3 ConvertToVector3(object obj) {
            if (obj is Dictionary<string, object> dict) {
                float x = dict.TryGetValue("x", out var xv) ? Convert.ToSingle(xv) : 0f;
                float y = dict.TryGetValue("y", out var yv) ? Convert.ToSingle(yv) : 0f;
                float z = dict.TryGetValue("z", out var zv) ? Convert.ToSingle(zv) : 0f;
                return new Vector3(x, y, z);
            }
            if (obj is List<object> list && list.Count >= 3) {
                return new Vector3(Convert.ToSingle(list[0]), Convert.ToSingle(list[1]), Convert.ToSingle(list[2]));
            }
            if (obj is Vector3 v3) return v3;
            return Vector3.zero;
        }

        static Vector4 ConvertToVector4(object obj) {
            if (obj is Dictionary<string, object> dict) {
                float x = dict.TryGetValue("x", out var xv) ? Convert.ToSingle(xv) : 0f;
                float y = dict.TryGetValue("y", out var yv) ? Convert.ToSingle(yv) : 0f;
                float z = dict.TryGetValue("z", out var zv) ? Convert.ToSingle(zv) : 0f;
                float w = dict.TryGetValue("w", out var wv) ? Convert.ToSingle(wv) : 0f;
                return new Vector4(x, y, z, w);
            }
            if (obj is List<object> list && list.Count >= 4) {
                return new Vector4(Convert.ToSingle(list[0]), Convert.ToSingle(list[1]),
                    Convert.ToSingle(list[2]), Convert.ToSingle(list[3]));
            }
            if (obj is Vector4 v4) return v4;
            return Vector4.zero;
        }

        static Color ConvertToColor(object obj) {
            if (obj is Dictionary<string, object> dict) {
                float r = dict.TryGetValue("r", out var rv) ? Convert.ToSingle(rv) : 0f;
                float g = dict.TryGetValue("g", out var gv) ? Convert.ToSingle(gv) : 0f;
                float b = dict.TryGetValue("b", out var bv) ? Convert.ToSingle(bv) : 0f;
                float a = dict.TryGetValue("a", out var av) ? Convert.ToSingle(av) : 1f;
                return new Color(r, g, b, a);
            }
            if (obj is List<object> list && list.Count >= 3) {
                float r = Convert.ToSingle(list[0]);
                float g = Convert.ToSingle(list[1]);
                float b = Convert.ToSingle(list[2]);
                float a = list.Count >= 4 ? Convert.ToSingle(list[3]) : 1f;
                return new Color(r, g, b, a);
            }
            if (obj is Color c) return c;
            return Color.white;
        }
    }
}