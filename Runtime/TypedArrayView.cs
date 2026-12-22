using System;
using System.Runtime.InteropServices;

namespace OneJS {
    /// <summary>
    /// A JavaScript typed array read where it is, with no managed copy of it. A public method that takes
    /// one gets a typed array this way, where a `float[]` parameter gets a new array: garbage of the
    /// array's size, which in a browser waits for the frame to end and grows a heap that never shrinks.
    ///
    /// It is readable until the method returns and throws after, so copy what is to be kept. All of a
    /// name's overloads get views once one of them takes any. C# callers can pass an array.
    /// </summary>
    public sealed class TypedArrayView {
        readonly Array _array;
        readonly int _bytes;
        IntPtr _data;
        bool _over;

        /// <summary>The type of a number in it: float for a Float32Array, uint for a Uint32Array.</summary>
        public Type ElementType { get; }

        /// <summary>How many numbers it holds.</summary>
        public int Length { get; }

        internal TypedArrayView(IntPtr data, int bytes, int elementSize, Type elementType) {
            _data = data;
            _bytes = bytes;
            Length = bytes / elementSize;
            ElementType = elementType;
        }

        TypedArrayView(Array array) {
            _array = array;
            Length = array.Length;
            ElementType = array.GetType().GetElementType();
        }

        public static implicit operator TypedArrayView(byte[] array) => array == null ? null : new TypedArrayView(array);
        public static implicit operator TypedArrayView(float[] array) => array == null ? null : new TypedArrayView(array);
        public static implicit operator TypedArrayView(uint[] array) => array == null ? null : new TypedArrayView(array);
        public static implicit operator TypedArrayView(int[] array) => array == null ? null : new TypedArrayView(array);
        public static implicit operator TypedArrayView(ushort[] array) => array == null ? null : new TypedArrayView(array);

        /// <summary>
        /// Its bytes read as `T`s, a Float32Array's as Vector3s for one. Bytes past the last whole `T`
        /// are left off.
        /// </summary>
        public unsafe ReadOnlySpan<T> As<T>() where T : unmanaged {
            if (_over) throw new InvalidOperationException("a TypedArrayView is readable until the method it was given to returns: copy what is to be kept");
            if (_array == null) return new ReadOnlySpan<T>((void*)_data, _bytes / sizeof(T));
            if (ElementType == typeof(byte)) return MemoryMarshal.Cast<byte, T>((byte[])_array);
            if (ElementType == typeof(float)) return MemoryMarshal.Cast<float, T>((float[])_array);
            if (ElementType == typeof(uint)) return MemoryMarshal.Cast<uint, T>((uint[])_array);
            if (ElementType == typeof(int)) return MemoryMarshal.Cast<int, T>((int[])_array);
            return MemoryMarshal.Cast<ushort, T>((ushort[])_array);
        }

        /// <summary>The call is over: what this points at is about to go.</summary>
        internal void End() {
            _over = true;
            _data = IntPtr.Zero;
        }
    }
}
