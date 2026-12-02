// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace MS.Internal.Interop
{
    /// <summary>
    /// Shared helpers for source-generated COM ([GeneratedComInterface] / [GeneratedComClass]), which replaces [ComImport] interop in WPF so it
    /// works without the built-in COM marshaller (NativeAOT) and without reflection. One <see cref="StrategyBasedComWrappers"/> serves every
    /// WPF assembly that can see WindowsBase's internals.
    /// </summary>
    internal static class ComObjects
    {
        // CLSCTX_INPROC_SERVER (1) | CLSCTX_INPROC_HANDLER (2) | CLSCTX_LOCAL_SERVER (4) | CLSCTX_REMOTE_SERVER (16) = CLSCTX_ALL
        internal const uint ClsctxAll = 23;

        internal static readonly StrategyBasedComWrappers Wrappers = new();

        // Wrappers created by Wrap (always UniqueInstance, so nothing else shares them). Release only ever finishes these: a wrapper the
        // interop marshaller produced for an interface-typed out/callback parameter is cached per native object and may be handed to other
        // callers (TSF returns the same compartment, context or composition view repeatedly), so releasing it here would break them.
        private static readonly ConditionalWeakTable<object, object> s_ownedWrappers = new();
        private static readonly object s_owned = new();

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr instance);

        /// <summary>Create the COM class <paramref name="clsid"/> and return it as the generated interface <typeparamref name="T"/>.</summary>
        internal static T CreateInstance<T>(Guid clsid, uint context = ClsctxAll) where T : class
        {
            Guid iid = typeof(T).GUID;
            Marshal.ThrowExceptionForHR(CoCreateInstance(in clsid, IntPtr.Zero, context, in iid, out IntPtr unknown));
            return Wrap<T>(unknown);
        }

        /// <summary>
        /// Wrap an interface pointer as a managed object, taking over the caller's reference (it is released here). The object can then be cast to
        /// any other generated COM interface the native object supports (QueryInterface happens in the cast).
        /// </summary>
        internal static T Wrap<T>(IntPtr unknown) where T : class
        {
            try
            {
                object wrapper = Wrappers.GetOrCreateObjectForComInstance(unknown, CreateObjectFlags.UniqueInstance);
                s_ownedWrappers.AddOrUpdate(wrapper, s_owned);
                return (T)wrapper;
            }
            finally
            {
                Marshal.Release(unknown);
            }
        }

        /// <summary>Like <see cref="Wrap{T}"/>, but a null pointer gives null.</summary>
        internal static T? WrapOrNull<T>(IntPtr unknown) where T : class => unknown == IntPtr.Zero ? null : Wrap<T>(unknown);

        /// <summary>
        /// QueryInterface for the generated interface <typeparamref name="T"/> on a generated COM object and return the result as a NEW
        /// wrapper that this class owns (so <see cref="Release"/> finishes it). Unlike a plain cast, which yields a view that holds its own
        /// native reference until the finalizer runs, the reference taken here can be released deterministically.
        /// </summary>
        /// <exception cref="InvalidCastException">The object is not a generated COM wrapper, or does not support the interface.</exception>
        internal static T QueryWrap<T>(object comObject) where T : class
        {
            // TryGetComInstance hands back a pointer that has been AddRef'd for the caller (see the remarks on ShellUtil.GetUnknown).
            if (!ComWrappers.TryGetComInstance(comObject, out IntPtr unknown))
            {
                throw new InvalidCastException();
            }

            try
            {
                Guid iid = typeof(T).GUID;
                if (Marshal.QueryInterface(unknown, in iid, out IntPtr queried) != 0)
                {
                    throw new InvalidCastException();
                }

                return Wrap<T>(queried);
            }
            finally
            {
                Marshal.Release(unknown);
            }
        }

        /// <summary>
        /// The native interface pointer (AddRef'd: release it with Marshal.Release) of a managed object that implements the generated interface
        /// <typeparamref name="T"/> (the class must carry [GeneratedComClass]). The equivalent of Marshal.GetComInterfaceForObject.
        /// </summary>
        internal static unsafe IntPtr GetInterface<T>(T managed) where T : class => (IntPtr)ComInterfaceMarshaller<T>.ConvertToUnmanaged(managed);

        /// <summary>
        /// Release a COM object now rather than at its finalizer, for an object this class created (<see cref="Wrap{T}"/>, <see cref="CreateInstance{T}"/>).
        /// It does nothing for any other wrapper (those the marshaller made for out and callback parameters are shared and are released by the
        /// finalizer), and releasing twice is harmless.
        /// </summary>
        internal static void Release(object? comObject)
        {
            if (comObject is ComObject co && s_ownedWrappers.Remove(co))
            {
                co.FinalRelease();
            }
        }
    }
}
