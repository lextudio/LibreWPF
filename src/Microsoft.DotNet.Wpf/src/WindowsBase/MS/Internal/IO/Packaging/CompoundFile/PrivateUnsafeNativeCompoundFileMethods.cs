// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// Description:
//  The COM and P/Invoke interop code necessary for the managed compound
//  file layer to call the existing APIs in OLE32.DLL.
//
//  Note that not everything is properly ported, for example the SNB type
//  used in several IStorage methods is just ignored.
//
//  The COM interfaces are source-generated ([GeneratedComInterface]) so they work
//  without the built-in COM marshaller. Arrays are passed as pointers, interface
//  pointers coming back from the OLE32 entry points are IntPtr (wrapped by the
//  caller with MS.Internal.Interop.ComObjects.Wrap), and the STATSTG structure is
//  mirrored by a blittable struct (NativeSTATSTG) that owns the name pointer.

using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

using CultureInfo = System.Globalization.CultureInfo;

namespace MS.Internal.IO.Packaging.CompoundFile
{
    internal static unsafe partial class UnsafeNativeCompoundFileMethods
    {
        /// <summary>A blittable FILETIME (System.Runtime.InteropServices.ComTypes.FILETIME is not accepted by the COM interface generator).</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeFileTime
        {
            internal int dwLowDateTime;
            internal int dwHighDateTime;

            public static implicit operator NativeFileTime(System.Runtime.InteropServices.ComTypes.FILETIME value) =>
                new NativeFileTime { dwLowDateTime = value.dwLowDateTime, dwHighDateTime = value.dwHighDateTime };

            public static implicit operator System.Runtime.InteropServices.ComTypes.FILETIME(NativeFileTime value) =>
                new System.Runtime.InteropServices.ComTypes.FILETIME { dwLowDateTime = value.dwLowDateTime, dwHighDateTime = value.dwHighDateTime };
        }

        /// <summary>
        /// Blittable mirror of System.Runtime.InteropServices.ComTypes.STATSTG
        /// (the managed one has a string field which source-generated COM cannot marshal).
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeSTATSTG
        {
            internal IntPtr pwcsName;
            internal int type;
            internal long cbSize;
            internal NativeFileTime mtime;
            internal NativeFileTime ctime;
            internal NativeFileTime atime;
            internal int grfMode;
            internal int grfLocksSupported;
            internal Guid clsid;
            internal int grfStateBits;
            internal int reserved;

            /// <summary>Convert to the managed structure; the native name string (CoTaskMem) is freed.</summary>
            internal System.Runtime.InteropServices.ComTypes.STATSTG ToManaged()
            {
                var result = new System.Runtime.InteropServices.ComTypes.STATSTG
                {
                    pwcsName = pwcsName == IntPtr.Zero ? null : Marshal.PtrToStringUni(pwcsName),
                    type = type,
                    cbSize = cbSize,
                    mtime = mtime,
                    ctime = ctime,
                    atime = atime,
                    grfMode = grfMode,
                    grfLocksSupported = grfLocksSupported,
                    clsid = clsid,
                    grfStateBits = grfStateBits,
                    reserved = reserved
                };

                if (pwcsName != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pwcsName);
                    pwcsName = IntPtr.Zero;
                }

                return result;
            }
        }

        // The interface pointers are raw: the caller wraps ppstgOpen with ComObjects.Wrap<UnsafeNativeIStorage>
        // and releases its own reference to plkbyt/pStgPriority after the call.
        [DllImport("ole32.dll")]
        internal static extern int StgCreateDocfileOnILockBytes(
            IntPtr plkbyt,
            int grfMode,
            int reserved, // Must be zero
            out IntPtr ppstgOpen
            );

        [DllImport("ole32.dll")]
        internal static extern int StgOpenStorageOnILockBytes(
            IntPtr plkbyt,
            IntPtr pStgPriority, // Most often NULL
            int grfMode,
            IntPtr snbExclude, // Pointer to SNB struct, not marshalled, must be null.
            int reserved, // Must be zero
            out IntPtr ppstgOpen
            );

        [DllImport("ole32.dll")]
        internal static extern int StgCreateStorageEx(
            [In, MarshalAs( UnmanagedType.LPWStr )] string pwcsName,     //Pointer to path of compound file to create
            int grfMode,       // Specifies the access mode for opening the storage object
            int stgfmt,        // Specifies the storage file format, 5 is DocFile
            int grfAttrs,      // Reserved; must be zero
            IntPtr pStgOptions,// Pointer to STGOPTIONS, not marshalled, must use NULL.
            IntPtr reserved2,  // Reserved; must be null
            ref Guid riid,     // Specifies the GUID of the interface pointer
            out IntPtr ppObjectOpen       //Pointer to an interface pointer
            );

        [DllImport("ole32.dll")]
        internal static extern int StgOpenStorageEx(
            [In, MarshalAs( UnmanagedType.LPWStr )] string pwcsName,     //Pointer to path of compound file to create
            int grfMode,       // Specifies the access mode for opening the storage object
            int stgfmt,        // Specifies the storage file format, 5 is DocFile
            int grfAttrs,      // Reserved; must be zero
            IntPtr pStgOptions,// Pointer to STGOPTIONS, not marshalled, must use NULL.
            IntPtr reserved2,  // Reserved; must be null
            ref Guid riid,     // Specifies the GUID of the interface pointer
            out IntPtr ppObjectOpen       //Pointer to an interface pointer
            );

        [DllImport("ole32.dll")]
        internal static extern int PropVariantClear(ref PROPVARIANT pvar);

        [GeneratedComClass]
        internal partial class UnsafeLockBytesOnStream : UnsafeNativeILockBytes, IDisposable
        {
            internal UnsafeLockBytesOnStream( Stream underlyingStream )
            {
                if( !underlyingStream.CanSeek )
                {
                    throw new NotSupportedException(
                        SR.ILockBytesStreamMustSeek);
                }

                _baseStream = underlyingStream;
            }

            public void Dispose()
            {
                Dispose(true);
                GC.SuppressFinalize(this);
            }

            /// <summary>
            /// Dispose(bool)
            /// </summary>
            /// <param name="disposing"></param>
            protected virtual void Dispose(bool disposing)
            {
                if (disposing && (_baseStream != null))
                {
                    // We only set the _baseStream to null without closing it,
                    // because _baseStream is a reference of an outside stream,
                    // and was set when this class was constructed. We didn't open
                    // the stream and should leave the original owner of the stream
                    // to close it.
                    _baseStream = null;
                }
            }

            private void CheckDisposed()
            {
                if (_baseStream==null)
                {
                    throw new ObjectDisposedException(null, SR.StreamObjectDisposed);
                }
            }

            void UnsafeNativeILockBytes.ReadAt (
                UInt64 offset,
                byte* pv,
                int cb,
                out int pcbRead)
            {
                CheckDisposed();
                checked { _baseStream.Seek( (long)offset, SeekOrigin.Begin ); }
                pcbRead = _baseStream.Read( new Span<byte>(pv, cb) );
            }

            void UnsafeNativeILockBytes.WriteAt(
                UInt64 offset,
                byte* pv,
                int cb,
                out int pcbWritten)
            {
                CheckDisposed();
                checked { _baseStream.Seek( (long)offset, SeekOrigin.Begin ); }
                _baseStream.Write( new ReadOnlySpan<byte>(pv, cb) );

                // System.IO.Stream.Write does not return the number of bytes
                //  written.  Presumably this means an exception will be thrown
                //  if fewer than cb bytes are written.
                pcbWritten = cb;
            }


            void UnsafeNativeILockBytes.Flush()
            {
                CheckDisposed();
                _baseStream.Flush();
            }


            void UnsafeNativeILockBytes.SetSize( UInt64 cb )
            {
                CheckDisposed();
                checked { _baseStream.SetLength((long)cb); }
            }

            void UnsafeNativeILockBytes.LockRegion(
                UInt64 libOffset,
                UInt64 cb,
                int dwLockType )
            {
                throw new NotSupportedException();
            }


            void UnsafeNativeILockBytes.UnlockRegion(
                UInt64 libOffset,
                UInt64 cb,
                int dwLockType )
            {
                throw new NotSupportedException();
            }


            void UnsafeNativeILockBytes.Stat(
                out NativeSTATSTG pstatstg,
                int grfStatFlag )
            {
                CheckDisposed();

                if ((grfStatFlag & ~(SafeNativeCompoundFileConstants.STATFLAG_NONAME |
                                     SafeNativeCompoundFileConstants.STATFLAG_NOOPEN  )) != 0)
                {
                    // validate grfStatFlag's value
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "grfStatFlag", grfStatFlag.ToString(CultureInfo.InvariantCulture)));
                }

                NativeSTATSTG returnValue = new NativeSTATSTG
                {
                    grfLocksSupported = 0, // No lock supported

                    cbSize = _baseStream.Length,
                    type = SafeNativeCompoundFileConstants.STGTY_LOCKBYTES
                };

                pstatstg = returnValue;
            }

            private Stream _baseStream;
        }

        /////////////////////////////////////////////////////
        // Security Suppressed Private Interfaces
        /////////////////////////////////////////////////////

        [Guid("0000000a-0000-0000-C000-000000000046")]
        [GeneratedComInterface]
        internal unsafe partial interface UnsafeNativeILockBytes
        {
            void ReadAt (
                UInt64 offset,
                byte* pv,
                int cb,
                out int pcbRead);
            void WriteAt(
                UInt64 offset,
                byte* pv,
                int cb,
                out int pcbWritten);
            void Flush();
            void SetSize( UInt64 cb );
            void LockRegion(
                UInt64 libOffset,
                UInt64 cb,
                int dwLockType );
            void UnlockRegion(
                UInt64 libOffset,
                UInt64 cb,
                int dwLockType );
            void Stat(
                out NativeSTATSTG pstatstg,
                int grfStatFlag );
        }

        // Partial interface definition for existing IStorage
        [Guid("0000000b-0000-0000-C000-000000000046")]
        [GeneratedComInterface]
        internal unsafe partial interface UnsafeNativeIStorage
        {
            [PreserveSig]
            int CreateStream(
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsName,
                int grfMode,
                int reserved1,
                int reserved2,
                out IntPtr ppstm );
            [PreserveSig]
            int OpenStream(
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsName,
                int reserved1,
                int grfMode,
                int reserved2,
                out IntPtr ppstm );
            [PreserveSig]
            int CreateStorage(
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsName,
                int grfMode,
                int reserved1,
                int reserved2,
                out IntPtr ppstg );
            [PreserveSig]
            int OpenStorage(
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsName,
                UnsafeNativeIStorage pstgPriority,
                int grfMode,
                IntPtr snbExclude,// Not properly translated, must be NULL anyway
                int reserved,
                out IntPtr ppstg );
            void CopyTo(
                int ciidExclude,
                Guid* rgiidExclude, // array of ciidExclude GUIDs (may be null when ciidExclude is 0)
                IntPtr snbExclude,// Not properly translated, use NULL to avoid `blow-up
                UnsafeNativeIStorage ppstg );
            void MoveElementTo(
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsName,
                UnsafeNativeIStorage pstgDest,
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsNewName,
                int grfFlags );
            void Commit(
                int grfCommitFlags );
            void Revert();
            void EnumElements(
                int reserved1,
                IntPtr reserved2,
                int reserved3,
                out IntPtr ppEnum );
            void DestroyElement(
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsName );
            void RenameElement(
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsOldName,
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsNewName );
            void SetElementTimes(
                [MarshalAs( UnmanagedType.LPWStr )] string pwcsName,
                NativeFileTime pctime,
                NativeFileTime patime,
                NativeFileTime pmtime );
            void SetClass(
                ref Guid clsid ); // Hopefully "ref" is how I tell it to use a pointer
            void SetStateBits(
                int grfStateBits,
                int grfMask );
            void Stat(
                out NativeSTATSTG pstatstg,
                int grfStatFlag );
        }

        [Guid("0000000c-0000-0000-C000-000000000046")]
        [GeneratedComInterface]
        internal unsafe partial interface UnsafeNativeIStream
        {
            // ISequentialStream portion
            void Read(byte* pv, int cb, out int pcbRead);
            void Write(byte* pv, int cb, out int pcbWritten);

            // IStream portion
            void Seek(long dlibMove, int dwOrigin, out long plibNewPosition);
            void SetSize(long libNewSize);
            void CopyTo(UnsafeNativeIStream pstm, long cb, out long pcbRead, out long pcbWritten);
            void Commit(int grfCommitFlags);
            void Revert();
            void LockRegion(long libOffset, long cb, int dwLockType);
            void UnlockRegion(long libOffset, long cb, int dwLockType);
            void Stat(out NativeSTATSTG pstatstg, int grfStatFlag);
            void Clone(out IntPtr ppstm);
        }

        [Guid("0000013A-0000-0000-C000-000000000046")]
        [GeneratedComInterface]
        internal unsafe partial interface UnsafeNativeIPropertySetStorage
        {
            void Create(
                    ref Guid rfmtid,
                    ref Guid pclsid,
                    UInt32 grfFlags,
                    UInt32 grfMode,
                    out IntPtr ppprstg
                    );

            [PreserveSig]
            int Open(
                    ref Guid rfmtid,
                    UInt32 grfMode,
                    out IntPtr ppprstg
                    );

            void Delete(
                    ref Guid rfmtid
                    );

            void Enum(
                    out IntPtr ppenum
                    );
        }

        [Guid("0000013B-0000-0000-C000-000000000046")]
        [GeneratedComInterface]
        internal unsafe partial interface UnsafeNativeIEnumSTATPROPSETSTG
        {
            //
            // The caller must allocate an array of celt STATPROPSETSTG structures
            // to receive the results.
            //
            // This method is PreserveSig because it can return a non-0 success
            // code; S_FALSE => fewer than celt elements were returned.
            //
            [PreserveSig]
            int
            Next(
                UInt32 celt,
                STATPROPSETSTG* rgelt,
                out UInt32 pceltFetched
                );

            void Skip(UInt32 celt);

            void Reset();

            void Clone(out IntPtr ppenum);
        }

        [Guid("00000138-0000-0000-C000-000000000046")]
        [GeneratedComInterface]
        internal unsafe partial interface UnsafeNativeIPropertyStorage
        {
            //
            // We preserve the HRESULT on this method because we need to distinguish
            // between S_OK (we got the properties we asked for) and S_FALSE (none of
            // the properties exist).
            //
            [PreserveSig]
            int
            ReadMultiple(
                UInt32 cpspec,
                PROPSPEC* rgpspec,
                PROPVARIANT* rgpropvar
                );

            void WriteMultiple(
                UInt32 cpspec,
                PROPSPEC* rgpspec,
                PROPVARIANT* rgpropvar,
                uint propidNameFirst
                );

            void DeleteMultiple(
                UInt32 cpspec,
                PROPSPEC* rgpspec
                );

            // rglpwstrName: array of cpropid CoTaskMem LPWSTR pointers
            void ReadPropertyNames(
                UInt32 cpropid,
                UInt32* rgpropid,
                IntPtr* rglpwstrName
                );

            void WritePropertyNames(
                UInt32 cpropid,
                UInt32* rgpropid,
                IntPtr* rglpwstrName
                );

            void DeletePropertyNames(
                UInt32 cpropid,
                UInt32* rgpropid
                );

            void Commit(
                UInt32 grfCommitFlags
                );

            void Revert();

            void Enum(
                out IntPtr ppenum
                );

            void SetTimes(
                ref NativeFileTime pctime,
                ref NativeFileTime patime,
                ref NativeFileTime pmtime
                );

            void SetClass(
                ref Guid clsid
                );

            void Stat(
                out STATPROPSETSTG pstatpsstg
                );
        }

        [Guid("00000139-0000-0000-C000-000000000046")]
        [GeneratedComInterface]
        internal unsafe partial interface UnsafeNativeIEnumSTATPROPSTG
            {
                //
                // The caller must allocate an array of celt STATPROPSTG structures
                // to receive the results (rgelt is that buffer; STATPROPSTG has a string
                // field so it cannot be marshalled here).
                //
                // This method is PreserveSig because it can return a non-0 success
                // code; S_FALSE => fewer than celt elements were returned.
                //
            [PreserveSig]
                int
            Next(
                    UInt32 celt,
                    IntPtr rgelt,
                    out UInt32 pceltFetched
                    );

            void Skip(UInt32 celt);

            void Reset();

            void Clone(out IntPtr ppenum);
        }


        [Guid("0000000d-0000-0000-C000-000000000046")]
        [GeneratedComInterface]
        internal unsafe partial interface UnsafeNativeIEnumSTATSTG
        {
            void Next(
                UInt32 celt,
                out NativeSTATSTG rgelt, // This should really be array, but we're OK if we stick with one item at a time.
                    // Because marshalling an array of structs that have pointers to strings are troublesome.
                out UInt32 pceltFetched );
            void Skip(
                UInt32 celt );
            void Reset();
            void Clone(
                out IntPtr ppenum );
        }
    }
}
