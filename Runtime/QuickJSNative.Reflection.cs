using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace OneJS {
    public static partial class QuickJSNative {
        // Type and Member Caches
        static readonly Dictionary<string, Type> _typeCache = new();
        static readonly ConcurrentDictionary<(Type, string, bool, int), MethodInfo> _methodCache = new();
        static readonly ConcurrentDictionary<(Type, string, bool), PropertyInfo> _propertyCache = new();
        static readonly ConcurrentDictionary<(Type, string, bool), FieldInfo> _fieldCache = new();
        static readonly ConcurrentDictionary<(Type, string, bool), bool> _hasMethodCache = new();
        static readonly ConcurrentDictionary<(Type, string, bool), bool> _takesViewsCache = new();

        // Extension Method Registry
        // targetType → { methodName → List<MethodInfo> }
        static readonly Dictionary<Type, Dictionary<string, List<MethodInfo>>> _extensionMethodRegistry = new();
        // Quick existence check for HasExtensionMethodByName path
        static readonly HashSet<(Type, string)> _extensionMethodNames = new();
        // Prevent duplicate scanning
        static readonly HashSet<Type> _registeredExtensionTypes = new();

        // BindingFlags Helpers
        const BindingFlags PublicNonPublic = BindingFlags.Public | BindingFlags.NonPublic;
        static BindingFlags GetFlags(bool isStatic) =>
            PublicNonPublic | (isStatic ? BindingFlags.Static : BindingFlags.Instance);

        // Type Resolution
        static Type ResolveType(string fullName) {
            if (string.IsNullOrEmpty(fullName)) return null;
            if (_typeCache.TryGetValue(fullName, out var cached)) return cached;

            var type = LookupType(fullName);

            // A nested type's CLR name joins it to its owner with '+', but JS
            // reaches it by the same dotted path it uses for everything else:
            // CS.UnityEngine.UIElements.ScrollView.TouchScrollBehavior. Retry
            // with the last dot as '+', then the last two (a nested type inside
            // a nested type), and so on. Namespaces never nest inside types, so
            // walking from the right covers every real name.
            if (type == null) {
                for (int dot = fullName.LastIndexOf('.'); dot > 0 && type == null; dot = fullName.LastIndexOf('.', dot - 1)) {
                    type = LookupType(fullName.Substring(0, dot) + fullName.Substring(dot).Replace('.', '+'));
                }
            }

            // Core types moved from the global namespace to OneJS in 3.1.0;
            // bundles built against older typings still request the bare name.
            if (type == null && !fullName.Contains(".")) {
                type = ResolveType("OneJS." + fullName);
            }

            if (type != null) _typeCache[fullName] = type;
            return type;
        }

        static HashSet<string> _typePathPrefixes;
        static int _typePathPrefixesAssemblyCount;

        /// <summary>
        /// Whether a dotted name that is no type still leads to one: a namespace,
        /// or a generic type by its name without arity, as JS reaches
        /// Outer+Gen`1 through CS.Outer.Gen(T). The CS path proxy asks before it
        /// reads a missing member of a known type as undefined, since a namespace
        /// can sit under a type of the same name in another assembly. A known
        /// type's own nested generic is answered from that type alone; anything
        /// else from a set built from every loaded type on the first such ask
        /// (about 8 ms on a desktop WebGL page, 60 on a slow one), and again
        /// when an assembly loads, so an app that never misses never builds it.
        /// </summary>
        static bool IsTypePathPrefix(string name) {
            if (IsNestedGenericName(name)) return true;
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            if (_typePathPrefixes == null || _typePathPrefixesAssemblyCount != assemblies.Length) {
                _typePathPrefixes = BuildTypePathPrefixes(assemblies);
                _typePathPrefixesAssemblyCount = assemblies.Length;
            }
            return _typePathPrefixes.Contains(name);
        }

        static readonly System.Text.RegularExpressions.Regex _genericArity = new("`[0-9]+");

        /// <summary>Whether Owner.Name names a generic type nested in the type Owner, as Gen`1 in Outer.</summary>
        static bool IsNestedGenericName(string name) {
            int dot = name.LastIndexOf('.');
            if (dot <= 0) return false;
            var owner = ResolveType(name.Substring(0, dot));
            if (owner == null) return false;
            var member = name.Substring(dot + 1);
            foreach (var nested in owner.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) {
                if (!nested.IsGenericTypeDefinition) continue;
                var tick = nested.Name.IndexOf('`');
                if (tick == member.Length && string.CompareOrdinal(nested.Name, 0, member, 0, tick) == 0) return true;
            }
            return false;
        }

        static HashSet<string> BuildTypePathPrefixes(Assembly[] assemblies) {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asm in assemblies) {
                Type[] types;
                try {
                    types = asm.GetTypes();
                } catch (ReflectionTypeLoadException e) {
                    types = e.Types;
                } catch {
                    continue;
                }
                foreach (var t in types) {
                    if (t == null) continue;
                    // A namespace and each namespace it sits in. A prefix already
                    // present had its own prefixes added with it.
                    var ns = t.Namespace;
                    if (ns != null && names.Add(ns)) {
                        for (int dot = ns.LastIndexOf('.'); dot > 0 && names.Add(ns.Substring(0, dot)); dot = ns.LastIndexOf('.', dot - 1)) { }
                    }
                    if (t.IsGenericTypeDefinition && t.FullName != null) {
                        names.Add(_genericArity.Replace(t.FullName, "").Replace('+', '.'));
                    }
                }
            }
            return names;
        }

        static readonly HashSet<string> _warnedTypeRefs = new();

        /// <summary>
        /// A JS path reached C# as a value but names no type. Said once per
        /// path, because the silent alternative is a zero: an enum member read
        /// through a wrong path (CS.UnityEngine.UIElements.TouchScrollBehavior
        /// for ScrollView.TouchScrollBehavior) set every ScrollView to
        /// Unrestricted with nothing in the console, and took a user to find.
        /// </summary>
        static void WarnUnresolvedTypeRef(string name) {
            if (!_warnedTypeRefs.Add(name)) return;
            UnityEngine.Debug.LogWarning($"[QuickJS] CS.{name} is not a C# type in any loaded assembly; check the namespace and spelling. A nested type is reached by its dotted path, e.g. CS.UnityEngine.UIElements.ScrollView.TouchScrollBehavior.Elastic.");
        }

        /// <summary>The name exactly as given, in any loaded assembly.</summary>
        static Type LookupType(string fullName) {
            var type = Type.GetType(fullName);
            if (type != null) return type;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()) {
                try {
                    type = asm.GetType(fullName);
                    if (type != null) return type;
                } catch { }
            }
            return null;
        }

        // Member Finders
        /// <summary>
        /// Generic member finder that walks the type hierarchy.
        /// </summary>
        static T FindMember<T>(Type type, string name, BindingFlags flags,
            Func<Type, string, BindingFlags, T> getter) where T : class {
            while (type != null) {
                var member = getter(type, name, flags | BindingFlags.DeclaredOnly);
                if (member != null) return member;
                type = type.BaseType;
            }
            return null;
        }

        /// <summary>
        /// Check if an argument matches a parameter type.
        /// </summary>
        static bool IsArgCompatible(Type paramType, object arg) {
            if (arg == null)
                return !paramType.IsValueType || Nullable.GetUnderlyingType(paramType) != null;

            var argType = arg.GetType();
            if (paramType.IsAssignableFrom(argType)) return true;
            if (paramType.IsPrimitive && argType.IsPrimitive) return true;

            // Type reference dict -> System.Type
            if (paramType == typeof(Type) &&
                arg is Dictionary<string, object> dict &&
                dict.ContainsKey("__csTypeRef")) {
                return true;
            }

            // Callback handle dict -> Delegate
            if (typeof(Delegate).IsAssignableFrom(paramType) &&
                arg is Dictionary<string, object> callbackDict &&
                callbackDict.ContainsKey("__csCallbackHandle")) {
                return true;
            }

            // Dictionary -> serializable struct (ConvertToTargetType will handle the conversion)
            // This handles structs like Angle, Length, etc. that are serialized as JSON objects
            if (arg is Dictionary<string, object> &&
                paramType.IsValueType && !paramType.IsPrimitive && !paramType.IsEnum) {
                return true;
            }

            // JSON string with __type marker -> serializable struct
            // When a serialized struct is passed through JS, it may come back as a JSON string
            // (due to try_convert_struct in native code returning STRING type for __type objects)
            if (arg is string jsonStr && jsonStr.StartsWith("{\"__type\":") &&
                paramType.IsValueType && !paramType.IsPrimitive && !paramType.IsEnum) {
                return true;
            }

            // Enum from numeric value
            if (paramType.IsEnum && IsNumericType(argType)) {
                return true;
            }

            // A Float32Array (float[]) -> Vector2/3/4, Color or Quaternion array,
            // packed by ConvertToArray, which refuses a length that does not divide
            if (arg is float[] && paramType.IsArray && VectorWidth(paramType.GetElementType()) > 0) {
                return true;
            }

            // Vector3 -> Vector2 (C# returns Vector2 as Vector3 with z=0 for efficiency)
            if (paramType == typeof(UnityEngine.Vector2) && argType == typeof(UnityEngine.Vector3)) {
                return true;
            }

            return false;
        }

        static MethodInfo FindMethod(Type type, string name, BindingFlags flags, object[] args) {
            // Prefer an exact arity/type match. Fall back to a method that declares
            // additional trailing parameters where every extra has a C# default
            // value: this lets JS callers omit optional trailing arguments, e.g.
            //   audioManager.PlaySfx("UI/Submit")
            // binds to `PlaySfx(string key, float volumeScale = 1, float pitch = 1)`.
            // The invoke site (QuickJSNative.Dispatch) fills the missing slots with
            // the declared default values.
            MethodInfo best = null;
            int bestRank = int.MaxValue;

            while (type != null) {
                foreach (var m in type.GetMethods(flags | BindingFlags.DeclaredOnly)) {
                    if (m.Name != name) continue;
                    // An open generic method cannot be invoked (nothing here
                    // supplies type arguments), and its parameters can look
                    // identical to a non-generic twin's: UQueryExtensions has
                    // Q<T>(e, name, className) beside Q(e, name, className).
                    // Picking the generic one fails at Invoke on Unity 6.5.
                    if (m.IsGenericMethodDefinition) continue;
                    int rank = OverloadRank(m.GetParameters(), 0, args);
                    if (rank == 0) return m;
                    if (rank > 0 && rank < bestRank) {
                        best = m;
                        bestRank = rank;
                    }
                }
                type = type.BaseType;
            }

            return best;
        }

        /// <summary>
        /// How well an overload fits the arguments, lower first, or -1 when it does not: the arity
        /// matched with every argument as it is, then omitted trailing optionals, then each of those
        /// again with a JS array taken as a List&lt;T&gt; (#151), so a method overloaded on T[] and
        /// List&lt;T&gt;, as Mesh.SetVertices is, keeps the array. Four packed floats taken as a
        /// Quaternion (#178) rank with those, so a Vector4 overload keeps them. Parameters before
        /// <paramref name="offset"/> are not the caller's: an extension method's `this`.
        /// </summary>
        static int OverloadRank(ParameterInfo[] parms, int offset, object[] args) {
            int given = args.Length + offset;
            bool exact = parms.Length == given;
            if (!exact && (parms.Length < given || !TrailingParametersHaveDefaults(parms, given))) return -1;
            bool widened = false;
            for (int i = 0; i < args.Length; i++) {
                var paramType = parms[i + offset].ParameterType;
                if (IsArgCompatible(paramType, args[i])) continue;
                if (!IsListFromArray(paramType, args[i]) && !IsPackedQuaternion(paramType, args[i])) return -1;
                widened = true;
            }
            return (widened ? 2 : 0) + (exact ? 0 : 1);
        }

        /// <summary>
        /// Whether this is a {x, y, z, w} for a Quaternion parameter (#178): a Quaternion crosses to
        /// JS as those four floats and comes back as a Vector4, which ConvertToTargetType turns into
        /// the Quaternion again.
        /// </summary>
        static bool IsPackedQuaternion(Type paramType, object arg) =>
            paramType == typeof(UnityEngine.Quaternion) && arg is UnityEngine.Vector4;

        /// <summary>
        /// Whether a JS array, which arrives as a C# array, can become this List&lt;T&gt; parameter
        /// (#151): each element has to fit T as it would fit an array of T.
        /// </summary>
        static bool IsListFromArray(Type paramType, object arg) {
            if (!(arg is Array array) || !paramType.IsGenericType
                || paramType.GetGenericTypeDefinition() != typeof(List<>)) return false;
            var element = paramType.GetGenericArguments()[0];
            var from = array.GetType().GetElementType();
            if (from != typeof(object))
                return element.IsAssignableFrom(from) || (element.IsPrimitive && from.IsPrimitive);
            foreach (var item in array)
                if (!IsArgCompatible(element, item)) return false;
            return true;
        }

        /// <summary>
        /// True when every parameter from <paramref name="first"/> on declares a C# default, so a
        /// call may leave those trailing arguments out. Methods, extension methods and constructors
        /// all bind omitted optionals by this rule, after an exact arity match has had its chance.
        /// </summary>
        static bool TrailingParametersHaveDefaults(ParameterInfo[] parms, int first) {
            for (int i = first; i < parms.Length; i++)
                if (!parms[i].HasDefaultValue) return false;
            return true;
        }

        /// <summary>
        /// Fill the invoke slots from <paramref name="first"/> on with the declared defaults, for a
        /// call bound by <see cref="TrailingParametersHaveDefaults"/> that left them out.
        /// </summary>
        static void FillOmittedDefaults(ParameterInfo[] parms, object[] invokeArgs, int first) {
            for (int i = first; i < parms.Length; i++)
                invokeArgs[i] = parms[i].HasDefaultValue ? parms[i].DefaultValue : Type.Missing;
        }

        static PropertyInfo FindProperty(Type type, string name, BindingFlags flags) {
            var prop = FindMember(type, name, flags, (t, n, f) => t.GetProperty(n, f));
            if (prop != null) return prop;

            // Search interfaces (needed for IStyle, etc.). Two of them can declare
            // the name, both implemented explicitly: the object's own member is then
            // the get-only declaration (a VisualElement's position is
            // IResolvedStyle's, not ITransform's), and between equals the interface
            // named first. GetInterfaces promises no order (it follows the
            // assembly's metadata, which moved when a file was added to it), so the
            // choice is made here rather than taken from it. A member reached
            // through an interface view goes to that interface instead
            // (InterfaceViewOf), and a write that lands on a get-only one fails
            // naming the interface to write it through (ReadOnlyInterfaceMemberMessage).
            PropertyInfo best = null;
            foreach (var iface in type.GetInterfaces()) {
                var candidate = iface.GetProperty(name);
                if (candidate == null) continue;
                if (best == null || Preferred(candidate, best)) best = candidate;
            }
            return best;
        }

        // A get-only declaration before a writable one, then by the interface's full name.
        static bool Preferred(PropertyInfo candidate, PropertyInfo best) {
            if (candidate.CanWrite != best.CanWrite) return !candidate.CanWrite;
            return string.CompareOrdinal(candidate.DeclaringType.FullName, best.DeclaringType.FullName) < 0;
        }

        /// <summary>
        /// Why a write to an interface's get-only member fails, and where it can go
        /// instead: another interface the object implements that declares it with a
        /// setter, reached through a property of the object that returns that
        /// interface, as a VisualElement's `position` is written through
        /// `transform`. A write never goes there by itself: the object's `position`
        /// reads IResolvedStyle's, and a write to ITransform's would make
        /// `el.position = el.position` mean two different members.
        /// </summary>
        static string ReadOnlyInterfaceMemberMessage(Type type, PropertyInfo prop) {
            var message = $"[QuickJS] {prop.Name} is read-only here: on {type.Name} it is {prop.DeclaringType.Name}.{prop.Name}.";
            foreach (var iface in type.GetInterfaces()) {
                var writable = iface.GetProperty(prop.Name);
                if (writable == null || !writable.CanWrite) continue;
                foreach (var accessor in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
                    if (accessor.PropertyType == iface && accessor.GetIndexParameters().Length == 0)
                        return message + $" To write {iface.Name}.{prop.Name}, use .{accessor.Name}.{prop.Name}";
                }
                return message + $" {iface.Name}.{prop.Name} is writable, through a value typed {iface.Name}";
            }
            return message;
        }

        // Interface views

        // Interfaces a value has been handed to JS as a view of, by full name: only
        // these are worth resolving from a proxy's type name, the rest are the
        // object's own type (or a name that resolves to nothing, which is not cached).
        static readonly ConcurrentDictionary<string, Type> _viewTypes = new();
        static readonly ConcurrentDictionary<(Type, Type), bool> _needsViewCache = new();

        /// <summary>
        /// The interface JS should reach <paramref name="value"/> through, when a
        /// member declared to return <paramref name="declared"/> handed it over and
        /// the interface implements some of its members in a way the object's own
        /// lookup does not reach: VisualElement.transform is the element itself,
        /// whose `position` the plain lookup finds as IResolvedStyle's, while
        /// through ITransform it is ITransform's. Null when the plain lookup already
        /// reaches every member as the interface would, which is the usual case
        /// (IStyle on a VisualElement's style, an IList on a List).
        /// </summary>
        static Type InterfaceViewOf(Type runtime, Type declared) {
            if (declared == null || !declared.IsInterface || declared == runtime || !declared.IsAssignableFrom(runtime)) return null;
            if (!_needsViewCache.GetOrAdd((runtime, declared), key => NeedsInterfaceView(key.Item1, key.Item2))) return null;
            _viewTypes.TryAdd(declared.FullName, declared);
            return declared;
        }

        static bool NeedsInterfaceView(Type runtime, Type declared) {
            try {
                var flags = GetFlags(false);
                var all = new List<Type> { declared };
                all.AddRange(declared.GetInterfaces());
                foreach (var iface in all) {
                    foreach (var prop in iface.GetProperties()) {
                        var reached = FindProperty(runtime, prop.Name, flags);
                        if (reached == null) return true;
                        if (!SameImplementation(runtime, prop.GetGetMethod(), reached.GetGetMethod(true))) return true;
                        if (!SameImplementation(runtime, prop.GetSetMethod(), reached.GetSetMethod(true))) return true;
                    }
                    foreach (var method in iface.GetMethods()) {
                        if (method.IsSpecialName) continue;
                        // Implemented explicitly: the class declares no method by this
                        // name, so only the interface reaches it
                        if (!HasMethodByName(runtime, method.Name, false)) return true;
                    }
                }
                return false;
            } catch (ArgumentException) {
                // GetInterfaceMap refuses some shapes (an array's generic interfaces):
                // no view, the plain lookup as before
                return false;
            }
        }

        /// <summary>
        /// Whether two accessors run the same code on <paramref name="runtime"/>,
        /// each resolved through its interface map when an interface declares it.
        /// An interface accessor with no counterpart is a difference.
        /// </summary>
        static bool SameImplementation(Type runtime, MethodInfo declared, MethodInfo reached) {
            if (declared == null) return true;
            if (reached == null) return false;
            var a = Implementation(runtime, declared);
            var b = Implementation(runtime, reached);
            return a != null && b != null && a.MethodHandle == b.MethodHandle;
        }

        static MethodInfo Implementation(Type runtime, MethodInfo method) {
            if (!method.DeclaringType.IsInterface) return method;
            var map = runtime.GetInterfaceMap(method.DeclaringType);
            for (int i = 0; i < map.InterfaceMethods.Length; i++)
                if (map.InterfaceMethods[i].MethodHandle == method.MethodHandle) return map.TargetMethods[i];
            return null;
        }

        /// <summary>
        /// The interface a proxy named by <paramref name="typeName"/> views
        /// <paramref name="runtime"/> through, or null for a proxy of the object's
        /// own type.
        /// </summary>
        static Type ViewTypeOf(string typeName, Type runtime) {
            if (string.IsNullOrEmpty(typeName) || !_viewTypes.TryGetValue(typeName, out var view)) return null;
            return view.IsAssignableFrom(runtime) ? view : null;
        }

        /// <summary>A member as the interface declares it, or one of the interfaces it extends.</summary>
        static PropertyInfo FindViewProperty(Type view, string name) {
            var prop = view.GetProperty(name);
            if (prop != null) return prop;
            foreach (var iface in view.GetInterfaces()) {
                prop = iface.GetProperty(name);
                if (prop != null) return prop;
            }
            return null;
        }

        /// <summary>
        /// Whether the interface (or one it extends) declares a method by this name:
        /// one implemented explicitly is no method of the object's own type.
        /// </summary>
        static bool ViewHasMethod(Type view, string name) {
            if (view.GetMethod(name) != null) return true;
            foreach (var iface in view.GetInterfaces())
                if (iface.GetMethod(name) != null) return true;
            return false;
        }

        static MethodInfo FindViewMethod(Type view, string name, object[] args) {
            var method = FindMethod(view, name, BindingFlags.Public | BindingFlags.Instance, args);
            if (method != null) return method;
            foreach (var iface in view.GetInterfaces()) {
                method = FindMethod(iface, name, BindingFlags.Public | BindingFlags.Instance, args);
                if (method != null) return method;
            }
            return null;
        }

        static FieldInfo FindField(Type type, string name, BindingFlags flags) =>
            FindMember(type, name, flags, (t, n, f) => t.GetField(n, f));

        /// <summary>
        /// Check if any method with the given name exists (ignores parameter count/types).
        /// Used for property-first access pattern to detect method references.
        /// </summary>
        static bool HasMethodByName(Type type, string name, bool isStatic) {
            var key = (type, name, isStatic);
            if (_hasMethodCache.TryGetValue(key, out var cached)) return cached;

            var flags = GetFlags(isStatic);
            var current = type;
            while (current != null) {
                foreach (var m in current.GetMethods(flags | BindingFlags.DeclaredOnly)) {
                    if (m.Name == name) {
                        _hasMethodCache[key] = true;
                        return true;
                    }
                }
                current = current.BaseType;
            }
            _hasMethodCache[key] = false;
            return false;
        }

        // Extension Methods

        /// <summary>
        /// Register all extension methods from a static class.
        /// Scans public static methods with [Extension] attribute and indexes them
        /// by the type of their first parameter (the 'this' target).
        /// Idempotent: skips if already registered.
        /// </summary>
        static void RegisterExtensionType(Type extensionClass) {
            if (!_registeredExtensionTypes.Add(extensionClass)) return;

            foreach (var method in extensionClass.GetMethods(BindingFlags.Public | BindingFlags.Static)) {
                if (!method.IsDefined(typeof(ExtensionAttribute), false)) continue;

                var parms = method.GetParameters();
                if (parms.Length == 0) continue;

                var targetType = parms[0].ParameterType;

                if (!_extensionMethodRegistry.TryGetValue(targetType, out var byName)) {
                    byName = new Dictionary<string, List<MethodInfo>>();
                    _extensionMethodRegistry[targetType] = byName;
                }

                if (!byName.TryGetValue(method.Name, out var overloads)) {
                    overloads = new List<MethodInfo>();
                    byName[method.Name] = overloads;
                }

                overloads.Add(method);
                _extensionMethodNames.Add((targetType, method.Name));
            }
        }

        /// <summary>
        /// Find an extension method for the given instance type and name.
        /// Walks the type hierarchy (type + base types + interfaces).
        /// Extension params are [thisParam, ...rest]; matches rest against args.
        /// </summary>
        static MethodInfo FindExtensionMethod(Type instanceType, string name, object[] args) {
            var current = instanceType;
            while (current != null) {
                var method = FindExtensionMethodForExactType(current, name, args);
                if (method != null) return method;
                current = current.BaseType;
            }

            foreach (var iface in instanceType.GetInterfaces()) {
                var method = FindExtensionMethodForExactType(iface, name, args);
                if (method != null) return method;
            }

            return null;
        }

        static MethodInfo FindExtensionMethodForExactType(Type targetType, string name, object[] args) {
            if (!_extensionMethodRegistry.TryGetValue(targetType, out var byName)) return null;
            if (!byName.TryGetValue(name, out var overloads)) return null;

            // Exact arity first, then fall back to an overload with additional
            // trailing parameters that all carry C# defaults (mirrors FindMethod).
            // This is what lets UQuery's `element.Q(name)` bind to
            // Q(this, string name = null, string className = null). Open generic
            // definitions cannot be invoked without type arguments, so they never
            // match; UQuery pairs each Q/Query with a generic twin.
            MethodInfo best = null;
            int bestRank = int.MaxValue;

            foreach (var method in overloads) {
                if (method.IsGenericMethodDefinition) continue;
                // First param is 'this', rest must match args
                int rank = OverloadRank(method.GetParameters(), 1, args);
                if (rank == 0) return method;
                if (rank > 0 && rank < bestRank) {
                    best = method;
                    bestRank = rank;
                }
            }

            return best;
        }

        /// <summary>
        /// Check if any extension method with the given name exists for the instance type.
        /// Walks the type hierarchy. Used by GetProp path to detect method references.
        /// </summary>
        static bool HasExtensionMethodByName(Type instanceType, string name) {
            var current = instanceType;
            while (current != null) {
                if (_extensionMethodNames.Contains((current, name))) return true;
                current = current.BaseType;
            }

            foreach (var iface in instanceType.GetInterfaces()) {
                if (_extensionMethodNames.Contains((iface, name))) return true;
            }

            return false;
        }

        // Argument Hash
        static int ComputeArgTypeHash(object[] args) {
            if (args == null || args.Length == 0) return 0;
            int hash = args.Length;
            foreach (var arg in args)
                hash = hash * 31 + (arg?.GetType().GetHashCode() ?? 0);
            return hash;
        }

        // Cached Lookups
        static MethodInfo FindMethodCached(Type type, string name, bool isStatic, object[] args) {
            var key = (type, name, isStatic, ComputeArgTypeHash(args));
            if (_methodCache.TryGetValue(key, out var cached) && cached.GetParameters().Length >= args.Length)
                return cached;

            var method = FindMethod(type, name, GetFlags(isStatic), args);
            if (method != null) _methodCache[key] = method;
            return method;
        }

        /// <summary>Whether a method of this name reads typed arrays in place (TypedArrayView).</summary>
        static bool TakesViews(Type type, string name, bool isStatic) {
            var key = (type, name, isStatic);
            if (_takesViewsCache.TryGetValue(key, out var takes)) return takes;
            foreach (var m in type.GetMember(name, MemberTypes.Method, GetFlags(isStatic))) {
                foreach (var p in ((MethodInfo)m).GetParameters()) takes |= p.ParameterType == typeof(TypedArrayView);
            }
            return _takesViewsCache[key] = takes;
        }

        static PropertyInfo FindPropertyCached(Type type, string name, bool isStatic) {
            var key = (type, name, isStatic);
            if (_propertyCache.TryGetValue(key, out var cached)) return cached;

            var prop = FindProperty(type, name, GetFlags(isStatic));
            if (prop != null) _propertyCache[key] = prop;
            return prop;
        }

        static FieldInfo FindFieldCached(Type type, string name, bool isStatic) {
            var key = (type, name, isStatic);
            if (_fieldCache.TryGetValue(key, out var cached)) return cached;

            var field = FindField(type, name, GetFlags(isStatic));
            if (field != null) _fieldCache[key] = field;
            return field;
        }

        // Generic Type Helpers

        /// <summary>
        /// Extracts a string from an InteropValue. Used for type argument names in generic binding.
        /// </summary>
        static string InteropValueToString(InteropValue v) {
            // Use InteropValueToObject to handle all types that can be converted to string
            var obj = InteropValueToObject(v);
            if (obj == null) return null;
            return obj.ToString();
        }

        /// <summary>
        /// Generates a unique type name for a constructed generic type.
        /// Example: List`1[System.Int32] for List&lt;int&gt;
        /// </summary>
        static string GetGenericTypeName(Type constructedType) {
            if (constructedType == null) return null;

            // Use FullName which already has the proper format for generics
            // e.g. "System.Collections.Generic.List`1[[System.Int32, mscorlib, ...]]"
            // But we want a cleaner format for our cache key
            var genericDef = constructedType.GetGenericTypeDefinition();
            var typeArgs = constructedType.GetGenericArguments();

            var sb = new System.Text.StringBuilder();
            sb.Append(genericDef.FullName);
            sb.Append('[');
            for (int i = 0; i < typeArgs.Length; i++) {
                if (i > 0) sb.Append(',');
                sb.Append(typeArgs[i].FullName);
            }
            sb.Append(']');
            return sb.ToString();
        }

        /// <summary>
        /// Caches a type by name for future lookups.
        /// </summary>
        static void CacheType(string typeName, Type type) {
            if (string.IsNullOrEmpty(typeName) || type == null) return;
            _typeCache[typeName] = type;
        }
    }
}