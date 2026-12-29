using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace LoogaSoft.HotReload
{
    /// <summary>
    /// Lets the methods of a patch use the private members of the loaded assemblies. The Mono runtime has one bit for this in the data of each
    /// method, and sets it for a <see cref="DynamicMethod"/> with skipVisibility. This class finds the bit with two such methods.
    /// </summary>
    internal static class MethodAccess
    {
        // MonoMethod starts with 8 bytes of flags and token, and the pointers to the class, the signature and the name. Then come the bits.
        private static readonly int s_offset = 8 + 3 * IntPtr.Size;
        private static int? s_bit;

        /// <summary>True when the bit of this runtime is known.</summary>
        internal static bool IsSupported => Bit != 0;

        private static int Bit
        {
            get
            {
                s_bit ??= FindBit();
                return s_bit.Value;
            }
        }

        /// <summary>Opens all private members for the methods of an assembly. Call it before the first use of the assembly.</summary>
        internal static void Open(Assembly assembly)
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (Type type in assembly.GetTypes())
            {
                foreach (MethodInfo method in type.GetMethods(all))
                {
                    Open(method.MethodHandle);
                }
                foreach (ConstructorInfo constructor in type.GetConstructors(all))
                {
                    Open(constructor.MethodHandle);
                }
            }
        }

        private static void Open(RuntimeMethodHandle method)
        {
            Marshal.WriteInt32(method.Value, s_offset, Marshal.ReadInt32(method.Value, s_offset) | Bit);
        }

        private static int FindBit()
        {
            if (!TryReadBits(true, out int open) || !TryReadBits(false, out int closed)) return 0;

            // Exactly one bit must be different. In all other cases the layout is unknown.
            int bit = open & ~closed;
            return (open ^ closed) == bit && bit > 0 && (bit & (bit - 1)) == 0 ? bit : 0;
        }

        private static bool TryReadBits(bool skipVisibility, out int bits)
        {
            bits = 0;
            var method = new DynamicMethod("LoogaHotReloadProbe", typeof(void), Type.EmptyTypes, typeof(MethodAccess).Module, skipVisibility);
            method.GetILGenerator().Emit(OpCodes.Ret);
            method.CreateDelegate(typeof(Action));
            FieldInfo field = typeof(DynamicMethod).GetField("mhandle", BindingFlags.NonPublic | BindingFlags.Instance);
            if (field?.GetValue(method) is not RuntimeMethodHandle handle || handle.Value == IntPtr.Zero) return false;

            bits = Marshal.ReadInt32(handle.Value, s_offset);
            GC.KeepAlive(method);
            return true;
        }
    }
}
