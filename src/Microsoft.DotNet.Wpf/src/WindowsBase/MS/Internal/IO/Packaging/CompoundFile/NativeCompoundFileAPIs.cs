// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// Description:
//  The COM and P/Invoke interop code necessary for the managed compound
//  file layer to call the existing APIs in OLE32.DLL.
//
//  Note that not everything is properly ported, for example the SNB type
//  used in several IStorage methods is just ignored.

using System.IO;
using System.Runtime.InteropServices;

using CultureInfo = System.Globalization.CultureInfo;

namespace MS.Internal.IO.Packaging.CompoundFile
{
    internal static unsafe class SafeNativeCompoundFileMethods
    {
        /// <summary>
        /// Utility function to update a grfMode value based on FileAccess.
        /// 6/12/2002: Fixes bug #4938, 4960, 5096, 4858
        /// </summary>
        /// <param name="access">FileAccess we're translating</param>
        /// <param name="grfMode">Mode flag parameter to modify</param>
        internal static void UpdateModeFlagFromFileAccess( FileAccess access, ref int grfMode )
        {
            // Supporting write-only scenarios container-wide gets tricky and it 
            //  is rarely used.  Don't support it for now because of poor 
            //  cost/benefit ratio.
            if( FileAccess.Write == access )
                throw new NotSupportedException(
                    SR.WriteOnlyUnsupported);
            
            // Generate STGM from FileAccess
            // STGM_READ is 0x00, so it's "by default"
            if( (  FileAccess.ReadWrite                == (access &  FileAccess.ReadWrite) )  ||
                ( (FileAccess.Read | FileAccess.Write) == (access & (FileAccess.Read | FileAccess.Write))) )
            {
                grfMode |= SafeNativeCompoundFileConstants.STGM_READWRITE;
            }
            else if( FileAccess.Write == (access & FileAccess.Write) )
            {
                grfMode |= SafeNativeCompoundFileConstants.STGM_WRITE;
            }
            else if( FileAccess.Read != (access & FileAccess.Read))
            {
                throw new ArgumentException(
                    SR.FileAccessInvalid);
            }
        }

        internal static int SafeStgCreateDocfileOnStream(
            Stream s,
            int grfMode,
            out IStorage ppstgOpen
            )
        {

            Invariant.Assert(s != null, "s cannot be null");

            UnsafeNativeCompoundFileMethods.UnsafeLockBytesOnStream lockByteStream = new UnsafeNativeCompoundFileMethods.UnsafeLockBytesOnStream(s);
            int result;
            IntPtr storagePtr;

            // The storage takes its own reference to the lock bytes; ours is released after the call.
            IntPtr lockBytesPtr = MS.Internal.Interop.ComObjects.GetInterface<UnsafeNativeCompoundFileMethods.UnsafeNativeILockBytes>(lockByteStream);
            try
            {
                result = UnsafeNativeCompoundFileMethods.StgCreateDocfileOnILockBytes(
                    lockBytesPtr,
                    grfMode,
                    0, // Must be zero
                    out storagePtr);
            }
            finally
            {
                Marshal.Release(lockBytesPtr);
            }

            if (result == SafeNativeCompoundFileConstants.S_OK)
                ppstgOpen = new SafeIStorageImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage>(storagePtr), lockByteStream);
            else
            {
                ppstgOpen = null;
                lockByteStream.Dispose();
            }

            return result;
        }
        
        internal static int SafeStgOpenStorageOnStream(
            Stream s,
            int grfMode,
            out IStorage ppstgOpen
            )
        {

            Invariant.Assert(s != null, "s cannot be null");

            UnsafeNativeCompoundFileMethods.UnsafeLockBytesOnStream lockByteStream = new UnsafeNativeCompoundFileMethods.UnsafeLockBytesOnStream(s);
            int result;
            IntPtr storagePtr;

            // The storage takes its own reference to the lock bytes; ours is released after the call.
            IntPtr lockBytesPtr = MS.Internal.Interop.ComObjects.GetInterface<UnsafeNativeCompoundFileMethods.UnsafeNativeILockBytes>(lockByteStream);
            try
            {
                result = UnsafeNativeCompoundFileMethods.StgOpenStorageOnILockBytes(
                    lockBytesPtr,
                    IntPtr.Zero,
                    grfMode,
                    new IntPtr(0), // Pointer to SNB struct, not marshalled, must be null.
                    0,
                    out storagePtr);
            }
            finally
            {
                Marshal.Release(lockBytesPtr);
            }

            if (result == SafeNativeCompoundFileConstants.S_OK)
                ppstgOpen = new SafeIStorageImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage>(storagePtr));
            else
            {
                ppstgOpen = null;
                lockByteStream.Dispose();
            }

            return result;
}

        internal static int SafeStgCreateStorageEx(
            string pwcsName,     //Pointer to path of compound file to create
            int grfMode,       // Specifies the access mode for opening the storage object
            int stgfmt,        // Specifies the storage file format, 5 is DocFile
            int grfAttrs,      // Reserved; must be zero
            IntPtr pStgOptions,// Pointer to STGOPTIONS, not marshalled, must use NULL.
            IntPtr reserved2,  // Reserved; must be null
            ref Guid riid,     // Specifies the GUID of the interface pointer
            out IStorage ppObjectOpen       //Pointer to an interface pointer
            )
        {

            IntPtr storage;
            int result;

            result = UnsafeNativeCompoundFileMethods.StgCreateStorageEx(
                pwcsName,
                grfMode,
                stgfmt,
                grfAttrs,
                pStgOptions,
                reserved2,
                ref riid,
                out storage);

            if (result == SafeNativeCompoundFileConstants.S_OK)
                ppObjectOpen = new SafeIStorageImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage>(storage));
            else
                ppObjectOpen = null;

            return result;
        }

        internal static int SafeStgOpenStorageEx(
            string pwcsName,     //Pointer to path of compound file to create
            int grfMode,       // Specifies the access mode for opening the storage object
            int stgfmt,        // Specifies the storage file format, 5 is DocFile
            int grfAttrs,      // Reserved; must be zero
            IntPtr pStgOptions,// Pointer to STGOPTIONS, not marshalled, must use NULL.
            IntPtr reserved2,  // Reserved; must be null
            ref Guid riid,     // Specifies the GUID of the interface pointer
            out IStorage ppObjectOpen       //Pointer to an interface pointer
            )    
        {

            IntPtr storage;
            int result;

            result = UnsafeNativeCompoundFileMethods.StgOpenStorageEx(
                pwcsName,
                grfMode,
                stgfmt,
                grfAttrs,
                pStgOptions,
                reserved2,
                ref riid,
                out storage);

            if (result == SafeNativeCompoundFileConstants.S_OK)
                ppObjectOpen = new SafeIStorageImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage>(storage));
            else
                ppObjectOpen = null;

            return result;
}

        internal static int SafePropVariantClear(ref PROPVARIANT pvar)
        {

            return UnsafeNativeCompoundFileMethods.PropVariantClear(ref pvar);
        }

        private class SafeIStorageImplementation : IStorage, IPropertySetStorage, IDisposable
        {
            internal SafeIStorageImplementation(UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage storage)
                    : this(storage, null)
            {
            }

            internal SafeIStorageImplementation(UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage storage,
                                                        UnsafeNativeCompoundFileMethods.UnsafeLockBytesOnStream lockBytesStream)
            {

                ArgumentNullException.ThrowIfNull(storage);

                _unsafeStorage = storage;
                // A NEW owned wrapper for the IPropertySetStorage view (a plain cast would keep its own native reference until the finalizer ran,
                // so the docfile could stay open after Dispose), released together with the storage in Dispose.
                _unsafePropertySetStorage = MS.Internal.Interop.ComObjects.QueryWrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIPropertySetStorage>(_unsafeStorage);
                _unsafeLockByteStream = lockBytesStream;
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

                try
                {
                    if (disposing && (_unsafeStorage != null))
                    {
                        // The IPropertySetStorage view is a separate wrapper with its own native reference (see the constructor), so
                        //  both are released now; the docfile stays open while any of them is still alive.
                        MS.Internal.Interop.ComObjects.Release(_unsafePropertySetStorage);
                        MS.Internal.Interop.ComObjects.Release(_unsafeStorage);

                        // If the storage was originally opened on lockbyte implementation
                        //  we need to dispose it as well
                        _unsafeLockByteStream?.Dispose();
                    }
                }
                finally
                {
                    _unsafeStorage = null;
                    _unsafePropertySetStorage = null;
                    _unsafeLockByteStream = null;
                }
            }

            //
            // IStorage Implementation
            //

            int IStorage.CreateStream(
                string pwcsName,
                int grfMode, 
                int reserved1, 
                int reserved2,
                out IStream ppstm )
            {

                IntPtr streamPointer;
                int result;

                result = _unsafeStorage.CreateStream( 
                    pwcsName,
                    grfMode, 
                    reserved1, 
                    reserved2,
                    out streamPointer);

                if (result == SafeNativeCompoundFileConstants.S_OK)
                {
                    ppstm = new SafeIStreamImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStream>(streamPointer));
                }
                else
                {
                    ppstm = null;
                }

                return result;
            }

            int IStorage.OpenStream(
                string pwcsName,
                int reserved1,
                int grfMode,
                int reserved2,
                out IStream ppstm )
            {

                IntPtr streamPointer;
                int result;

                result = _unsafeStorage.OpenStream(
                    pwcsName,
                    reserved1,
                    grfMode,
                    reserved2,
                    out streamPointer);

                if (result == SafeNativeCompoundFileConstants.S_OK)
                {
                    ppstm = new SafeIStreamImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStream>(streamPointer));
                }
                else
                {
                    ppstm = null;
                }

                return result;
            }

            int IStorage.CreateStorage(
                string pwcsName,
                int grfMode,
                int reserved1,
                int reserved2,
                out IStorage ppstg )
            {

                IntPtr storagePointer;
                int result;

                result = _unsafeStorage.CreateStorage(
                    pwcsName,
                    grfMode,
                    reserved1,
                    reserved2,
                    out storagePointer);

                if (result == SafeNativeCompoundFileConstants.S_OK)
                {
                    ppstg = new SafeIStorageImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage>(storagePointer));
                }
                else
                {
                    ppstg = null;
                }

                return result;
            }

            int IStorage.OpenStorage(
                string pwcsName,
                IStorage pstgPriority,
                int grfMode,
                IntPtr snbExclude,  // Not properly translated, but must be NULL anyway
                int reserved,
                out IStorage ppstg )
            {

                IntPtr storagePointer;
                int result;

                result = _unsafeStorage.OpenStorage(
                    pwcsName,
                    pstgPriority == null ? null : ((SafeIStorageImplementation) pstgPriority)._unsafeStorage,
                    grfMode,
                    snbExclude,
                    reserved,
                    out storagePointer);

                if (result == SafeNativeCompoundFileConstants.S_OK)
                {
                    ppstg = new SafeIStorageImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage>(storagePointer));
                }
                else
                {
                    ppstg = null;
                }

                return result;
            }

            void IStorage.CopyTo(
                int ciidExclude,
                Guid[] rgiidExclude,
                IntPtr snbExclude,  // Not properly translated, use NULL to avoid `blow-up
                IStorage ppstg )
            {

                Invariant.Assert(ppstg != null, "ppstg cannot be null");

                fixed (Guid* pIidExclude = rgiidExclude)
                {
                    _unsafeStorage.CopyTo(
                        ciidExclude,
                        pIidExclude,
                        snbExclude,
                        ((SafeIStorageImplementation) ppstg)._unsafeStorage);
                }
            }

            void IStorage.MoveElementTo(
                string pwcsName,
                IStorage pstgDest,
                string pwcsNewName,
                int grfFlags )
            {

                Invariant.Assert(pstgDest != null, "pstgDest cannot be null");

                _unsafeStorage.MoveElementTo(
                    pwcsName,
                    ((SafeIStorageImplementation) pstgDest)._unsafeStorage,
                    pwcsNewName,
                    grfFlags);
            }

            void IStorage.Commit(
                int grfCommitFlags )
            {

                _unsafeStorage.Commit(
                    grfCommitFlags);
            }

            void IStorage.Revert()
            {

                _unsafeStorage.Revert();
            }

            void IStorage.EnumElements(
                int reserved1,
                IntPtr reserved2,
                int reserved3,
                out IEnumSTATSTG ppEnum )
            {

                IntPtr enumSTATSTGPointer;

                _unsafeStorage.EnumElements(
                    reserved1,
                    reserved2,
                    reserved3,
                    out enumSTATSTGPointer);

                if (enumSTATSTGPointer != IntPtr.Zero)
                    ppEnum = new SafeIEnumSTATSTGImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATSTG>(enumSTATSTGPointer));
                else
                    ppEnum = null;
            }

            void IStorage.DestroyElement(
                string pwcsName )
            {

                _unsafeStorage.DestroyElement(
                    pwcsName);
            }

            void IStorage.RenameElement(
                string pwcsOldName,
                string pwcsNewName )
            {

                _unsafeStorage.RenameElement(
                    pwcsOldName,
                    pwcsNewName);
            }

            void IStorage.SetElementTimes(
                string pwcsName,
                System.Runtime.InteropServices.ComTypes.FILETIME pctime,
                System.Runtime.InteropServices.ComTypes.FILETIME patime,
                System.Runtime.InteropServices.ComTypes.FILETIME pmtime )
            {

                _unsafeStorage.SetElementTimes(
                    pwcsName,
                    pctime,
                    patime,
                    pmtime);
            }

            void IStorage.SetClass(
                ref Guid clsid ) // Hopefully "ref" is how I tell it to use a pointer 
            {

                _unsafeStorage.SetClass(
                    ref clsid );
            }

            void IStorage.SetStateBits(
                int grfStateBits,
                int grfMask )
            {

                _unsafeStorage.SetStateBits(
                    grfStateBits,
                    grfMask);
            }

            void IStorage.Stat(
                out System.Runtime.InteropServices.ComTypes.STATSTG pstatstg,
                int grfStatFlag )
            {

                _unsafeStorage.Stat(
                    out UnsafeNativeCompoundFileMethods.NativeSTATSTG nativeStatstg,
                    grfStatFlag);

                pstatstg = nativeStatstg.ToManaged();
            }

            void IPropertySetStorage.Create(
                    ref Guid rfmtid,
                    ref Guid pclsid,
                    UInt32 grfFlags,
                    UInt32 grfMode,
                    out IPropertyStorage ppprstg
                    )
            {

                IntPtr propertyStoragePointer;

                _unsafePropertySetStorage.Create(
                    ref rfmtid,
                    ref pclsid,
                    grfFlags,
                    grfMode,
                    out propertyStoragePointer
                    );

                if (propertyStoragePointer != IntPtr.Zero)
                    ppprstg = new SafeIPropertyStorageImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIPropertyStorage>(propertyStoragePointer));
                else
                    ppprstg = null;
            }

            int IPropertySetStorage.Open(
                    ref Guid rfmtid,
                    UInt32 grfMode,
                    out IPropertyStorage ppprstg
                    )
            {
                
                IntPtr propertyStoragePointer;

                int hr = _unsafePropertySetStorage.Open(
                    ref rfmtid,
                    grfMode,
                    out propertyStoragePointer
                    );

                if (propertyStoragePointer != IntPtr.Zero)
                    ppprstg = new SafeIPropertyStorageImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIPropertyStorage>(propertyStoragePointer));
                else
                    ppprstg = null;

                return hr;
            }

            void IPropertySetStorage.Delete(
                    ref Guid rfmtid
                    )
            {
                
                _unsafePropertySetStorage.Delete(
                    ref rfmtid
                    );
            }

            void IPropertySetStorage.Enum(
                    out IEnumSTATPROPSETSTG ppenum
                    )
            {

                IntPtr enumSTATPROPSETSTGPointer;
                
                _unsafePropertySetStorage.Enum(
                    out enumSTATPROPSETSTGPointer
                    );

                if (enumSTATPROPSETSTGPointer != IntPtr.Zero)
                    ppenum = new SafeIEnumSTATPROPSETSTGImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATPROPSETSTG>(enumSTATPROPSETSTGPointer));
                else
                    ppenum = null;
            }

            private UnsafeNativeCompoundFileMethods.UnsafeNativeIPropertySetStorage _unsafePropertySetStorage;
            private UnsafeNativeCompoundFileMethods.UnsafeNativeIStorage _unsafeStorage;
            private UnsafeNativeCompoundFileMethods.UnsafeLockBytesOnStream _unsafeLockByteStream;
        }

        private class SafeIStreamImplementation : IStream, IDisposable
        {
            internal SafeIStreamImplementation(UnsafeNativeCompoundFileMethods.UnsafeNativeIStream stream)
            {
                _unsafeStream = stream;
            }

            public void Dispose()
            {              

                Dispose(true);
                GC.SuppressFinalize(this);
            }

            protected virtual void Dispose(bool disposing)
            {

                try
                {
                    if (disposing && (_unsafeStream != null))
                    {
                        MS.Internal.Interop.ComObjects.Release(_unsafeStream);
                    }
                }
                finally
                {
                    _unsafeStream = null;
                }
            }

            //
            // IStream Implementation
            //
            void IStream.Read(Byte[] pv, int cb, out int pcbRead)
            {

                if (cb < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "cb", cb.ToString(CultureInfo.InvariantCulture)));
                }

                fixed (byte* pBuffer = pv)
                {
                    _unsafeStream.Read(pBuffer, cb, out pcbRead);
                }
            }

            void IStream.Write(Byte[] pv, int cb, out int pcbWritten)
            {

                if (cb < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "cb", cb.ToString(CultureInfo.InvariantCulture)));
                }

                fixed (byte* pBuffer = pv)
                {
                    _unsafeStream.Write(pBuffer, cb, out pcbWritten);
                }
            }


            // IStream portion
            void IStream.Seek(long dlibMove, int dwOrigin, out long plibNewPosition)
            {

                if (dwOrigin < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "dwOrigin", dwOrigin.ToString(CultureInfo.InvariantCulture)));
                }

                if (dlibMove < 0 && dwOrigin == SafeNativeCompoundFileConstants.STREAM_SEEK_SET)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "dlibMove", dlibMove.ToString(CultureInfo.InvariantCulture)));
                }

                _unsafeStream.Seek(dlibMove, dwOrigin, out plibNewPosition);
            }

            void IStream.SetSize(long libNewSize)
            {

                if (libNewSize < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "libNewSize", libNewSize.ToString(CultureInfo.InvariantCulture)));
                }

                _unsafeStream.SetSize(libNewSize);
            }

            void IStream.CopyTo(IStream pstm, long cb, out long pcbRead, out long pcbWritten)
            {

                Invariant.Assert(pstm != null, "pstm cannot be null");

                if (cb < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "cb", cb.ToString(CultureInfo.InvariantCulture)));
                }

                _unsafeStream.CopyTo(((SafeIStreamImplementation) pstm)._unsafeStream, cb, out pcbRead, out pcbWritten);
            }

            void IStream.Commit(int grfCommitFlags)
            {

                _unsafeStream.Commit(grfCommitFlags);
            }

            void IStream.Revert()
            {

                _unsafeStream.Revert();
            }

            void IStream.LockRegion(long libOffset, long cb, int dwLockType)
            {

                if (libOffset < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "libOffset", libOffset.ToString(CultureInfo.InvariantCulture)));
                }
                if (cb < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "cb", cb.ToString(CultureInfo.InvariantCulture)));
                }

                _unsafeStream.LockRegion(libOffset, cb, dwLockType);
            }

            void IStream.UnlockRegion(long libOffset, long cb, int dwLockType)
            {

                if (libOffset < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "libOffset", libOffset.ToString(CultureInfo.InvariantCulture)));
                }
                if (cb < 0)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "cb", cb.ToString(CultureInfo.InvariantCulture)));
                }

                _unsafeStream.UnlockRegion(libOffset, cb, dwLockType);
            }

            void IStream.Stat(out System.Runtime.InteropServices.ComTypes.STATSTG pstatstg, int grfStatFlag)
            {

                _unsafeStream.Stat(out UnsafeNativeCompoundFileMethods.NativeSTATSTG nativeStatstg, grfStatFlag);

                pstatstg = nativeStatstg.ToManaged();
            }

            void IStream.Clone(out IStream ppstm)
            {

                IntPtr streamPointer;

                _unsafeStream.Clone(out streamPointer);

                if (streamPointer != IntPtr.Zero)
                {
                    ppstm = new SafeIStreamImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIStream>(streamPointer));
                }
                else
                {
                    ppstm = null;
                }
            }

            private UnsafeNativeCompoundFileMethods.UnsafeNativeIStream _unsafeStream;
        }

        private class SafeIEnumSTATPROPSETSTGImplementation : IEnumSTATPROPSETSTG, IDisposable
        {
            internal SafeIEnumSTATPROPSETSTGImplementation(UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATPROPSETSTG enumSTATPROPSETSTG)
            {
                _unsafeEnumSTATPROPSETSTG = enumSTATPROPSETSTG;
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

                try
                {
                    if (disposing && (_unsafeEnumSTATPROPSETSTG != null))
                    {
                        MS.Internal.Interop.ComObjects.Release(_unsafeEnumSTATPROPSETSTG);
                    }
                }
                finally
                {
                    _unsafeEnumSTATPROPSETSTG = null;
                }
            }

            //
            // The caller must allocate an array of celt STATPROPSETSTG structures
            // to receive the results.
            //
            // This method is PreserveSig because it can return a non-0 success
            // code; S_FALSE => fewer than celt elements were returned.
            //
            int
            IEnumSTATPROPSETSTG.Next(
                UInt32 celt,
                STATPROPSETSTG rgelt,
                out UInt32 pceltFetched
                )
            {

                // rgelt is passed by value by the managed interface (the original marshalling could not
                // return it either), so the native call fills a local copy.
                return _unsafeEnumSTATPROPSETSTG.Next(
                    celt,
                    &rgelt,
                    out pceltFetched
                    );
            }

            void IEnumSTATPROPSETSTG.Skip(UInt32 celt)
            {

                _unsafeEnumSTATPROPSETSTG.Skip(celt);
            }

            void IEnumSTATPROPSETSTG.Reset()
            {

                _unsafeEnumSTATPROPSETSTG.Reset();
            }

            void IEnumSTATPROPSETSTG.Clone(out IEnumSTATPROPSETSTG ppenum)
            {

                IntPtr enumSTATPROPSETSTGPointer;

                _unsafeEnumSTATPROPSETSTG.Clone(out enumSTATPROPSETSTGPointer);

                if (enumSTATPROPSETSTGPointer != IntPtr.Zero)
                    ppenum = new SafeIEnumSTATPROPSETSTGImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATPROPSETSTG>(enumSTATPROPSETSTGPointer));
                else
                    ppenum = null;
            }

            private UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATPROPSETSTG _unsafeEnumSTATPROPSETSTG;
        }

        private class SafeIPropertyStorageImplementation : IPropertyStorage, IDisposable
        {
            internal SafeIPropertyStorageImplementation(UnsafeNativeCompoundFileMethods.UnsafeNativeIPropertyStorage propertyStorage)
            {
                _unsafePropertyStorage = propertyStorage;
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

                try
                {
                    if (disposing && (_unsafePropertyStorage != null))
                    {
                        MS.Internal.Interop.ComObjects.Release(_unsafePropertyStorage);
                    }
                }
                finally
                {
                    _unsafePropertyStorage = null;
                }
            }

            //
            // We preserve the HRESULT on this method because we need to distinguish
            // between S_OK (we got the properties we asked for) and S_FALSE (none of
            // the properties exist).
            //
            int IPropertyStorage.ReadMultiple(
                UInt32 cpspec,
                PROPSPEC[] rgpspec,
                PROPVARIANT[] rgpropvar
                )
            {

                fixed (PROPSPEC* pSpecs = rgpspec)
                fixed (PROPVARIANT* pVariants = rgpropvar)
                {
                    return _unsafePropertyStorage.ReadMultiple(
                        cpspec,
                        pSpecs,
                        pVariants
                        );
                }
            }

            void IPropertyStorage.WriteMultiple(
                UInt32 cpspec,
                PROPSPEC[] rgpspec,
                PROPVARIANT[] rgpropvar,
                uint propidNameFirst
                )
            {

                fixed (PROPSPEC* pSpecs = rgpspec)
                fixed (PROPVARIANT* pVariants = rgpropvar)
                {
                    _unsafePropertyStorage.WriteMultiple(
                        cpspec,
                        pSpecs,
                        pVariants,
                        propidNameFirst
                        );
                }
            }

            void IPropertyStorage.DeleteMultiple(
                UInt32 cpspec,
                PROPSPEC[] rgpspec
                )
            {

                fixed (PROPSPEC* pSpecs = rgpspec)
                {
                    _unsafePropertyStorage.DeleteMultiple(
                        cpspec,
                        pSpecs
                        );
                }
            }

            void IPropertyStorage.ReadPropertyNames(
                UInt32 cpropid,
                UInt32[] rgpropid,
                string[] rglpwstrName
                )
            {

                // The callee allocates each returned name with CoTaskMemAlloc.
                IntPtr[] names = new IntPtr[cpropid];
                try
                {
                    fixed (UInt32* pPropIds = rgpropid)
                    fixed (IntPtr* pNames = names)
                    {
                        _unsafePropertyStorage.ReadPropertyNames(
                            cpropid,
                            pPropIds,
                            pNames
                            );
                    }

                    for (int i = 0; i < names.Length && i < rglpwstrName.Length; i++)
                    {
                        rglpwstrName[i] = names[i] == IntPtr.Zero ? null : Marshal.PtrToStringUni(names[i]);
                    }
                }
                finally
                {
                    foreach (IntPtr name in names)
                    {
                        if (name != IntPtr.Zero)
                        {
                            Marshal.FreeCoTaskMem(name);
                        }
                    }
                }
            }

            void IPropertyStorage.WritePropertyNames(
                UInt32 cpropid,
                UInt32[] rgpropid,
                string[] rglpwstrName
                )
            {

                IntPtr[] names = new IntPtr[cpropid];
                try
                {
                    for (int i = 0; i < names.Length; i++)
                    {
                        names[i] = Marshal.StringToCoTaskMemUni(rglpwstrName[i]);
                    }

                    fixed (UInt32* pPropIds = rgpropid)
                    fixed (IntPtr* pNames = names)
                    {
                        _unsafePropertyStorage.WritePropertyNames(
                            cpropid,
                            pPropIds,
                            pNames
                            );
                    }
                }
                finally
                {
                    foreach (IntPtr name in names)
                    {
                        if (name != IntPtr.Zero)
                        {
                            Marshal.FreeCoTaskMem(name);
                        }
                    }
                }
            }

            void IPropertyStorage.DeletePropertyNames(
                UInt32 cpropid,
                UInt32[] rgpropid
                )
            {

                fixed (UInt32* pPropIds = rgpropid)
                {
                    _unsafePropertyStorage.DeletePropertyNames(
                        cpropid,
                        pPropIds
                        );
                }
            }

            void IPropertyStorage.Commit(
                UInt32 grfCommitFlags
                )
            {

                _unsafePropertyStorage.Commit(
                    grfCommitFlags
                    );
            }

            void IPropertyStorage.Revert()
            {

                _unsafePropertyStorage.Revert();
            }

            void IPropertyStorage.Enum(
                out IEnumSTATPROPSTG ppenum
                )
            {

#if Using_SafeIPropertyStorageImplementation_Enum                

                IntPtr unsafeEnumSTATPROPSTGPointer;

                _unsafePropertyStorage.Enum(
                    out unsafeEnumSTATPROPSTGPointer
                    );

                if (unsafeEnumSTATPROPSTGPointer != IntPtr.Zero)
                    ppenum = new SafeIEnumSTATPROPSTGImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATPROPSTG>(unsafeEnumSTATPROPSTGPointer));
                else
#endif                    
                    ppenum = null;
            }

            void IPropertyStorage.SetTimes(
                ref System.Runtime.InteropServices.ComTypes.FILETIME pctime,
                ref System.Runtime.InteropServices.ComTypes.FILETIME patime,
                ref System.Runtime.InteropServices.ComTypes.FILETIME pmtime
                )
            {

                UnsafeNativeCompoundFileMethods.NativeFileTime creation = pctime, access = patime, modification = pmtime;
                _unsafePropertyStorage.SetTimes(
                    ref creation,
                    ref access,
                    ref modification
                    );
            }

            void IPropertyStorage.SetClass(
                ref Guid clsid
                )
            {

                _unsafePropertyStorage.SetClass(
                    ref clsid
                    );
            }

            void IPropertyStorage.Stat(
                out STATPROPSETSTG pstatpsstg
                )
            {

                _unsafePropertyStorage.Stat(
                    out pstatpsstg
                    );
            }

            private UnsafeNativeCompoundFileMethods.UnsafeNativeIPropertyStorage _unsafePropertyStorage;
        }

#if Using_SafeIPropertyStorageImplementation_Enum                
        private class SafeIEnumSTATPROPSTGImplementation : IEnumSTATPROPSTG
        {
            internal SafeIEnumSTATPROPSTGImplementation(UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATPROPSTG enumSTATPROPSTG)
            {
                _unsafeEnumSTATPROPSTG= enumSTATPROPSTG;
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

                try
                {
                    if (disposing && (_unsafeEnumSTATPROPSTG != null))
                    {
                        MS.Internal.Interop.ComObjects.Release(_unsafeEnumSTATPROPSTG);
                    }
                }
                finally
                {
                    _unsafeEnumSTATPROPSTG = null;
                }
            }

            //
            // The caller must allocate an array of celt STATPROPSTG structures
            // to receive the results.
            //
            // This method is PreserveSig because it can return a non-0 success
            // code; S_FALSE => fewer than celt elements were returned.
            //
            int
            IEnumSTATPROPSTG.Next(
                UInt32 celt,
                STATPROPSTG rgelt,
                out UInt32 pceltFetched
                )
            {

                return _unsafeEnumSTATPROPSTG.Next(
                    celt,
                    rgelt,
                    out pceltFetched
                    );
            }

            void IEnumSTATPROPSTG.Skip(UInt32 celt)
            {

                _unsafeEnumSTATPROPSTG.Skip(celt);
            }

            void IEnumSTATPROPSTG.Reset()
            {

                _unsafeEnumSTATPROPSTG.Reset();
            }

            void IEnumSTATPROPSTG.Clone(out IEnumSTATPROPSTG ppenum)
            {

                IntPtr enumSTATPROPSTGPointer;

                _unsafeEnumSTATPROPSTG.Clone(out enumSTATPROPSTGPointer);

                if (enumSTATPROPSTG != null)
                    ppenum = new SafeIEnumSTATPROPSTGImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATPROPSTG>(enumSTATPROPSTGPointer));
                else
                    ppenum = null;
            }

            private UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATPROPSTG _unsafeEnumSTATPROPSTG;
        }
#endif 

        private class SafeIEnumSTATSTGImplementation : IEnumSTATSTG, IDisposable
        {
            internal SafeIEnumSTATSTGImplementation(UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATSTG enumSTATSTG)
            {
                _unsafeEnumSTATSTG = enumSTATSTG;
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

                try
                {
                    if (disposing && (_unsafeEnumSTATSTG != null))
                    {
                        MS.Internal.Interop.ComObjects.Release(_unsafeEnumSTATSTG);
                    }
                }
                finally
                {
                    _unsafeEnumSTATSTG = null;
                }
            }

            void IEnumSTATSTG.Next(
                UInt32 celt,
                out System.Runtime.InteropServices.ComTypes.STATSTG rgelt, // This should really be array, but we're OK if we stick with one item at a time.
                    // Because marshalling an array of structs that have pointers to strings are troublesome.
                out UInt32 pceltFetched )
            {

                if (celt != 1)
                {
                    throw new ArgumentException(SR.Format(SR.InvalidArgumentValue, "celt", celt.ToString(CultureInfo.InvariantCulture)));
                }
                
                _unsafeEnumSTATSTG.Next(
                    celt,
                    out UnsafeNativeCompoundFileMethods.NativeSTATSTG nativeStatstg,
                    out pceltFetched );

                rgelt = nativeStatstg.ToManaged();
            }

            void IEnumSTATSTG.Skip(
                UInt32 celt )
            {

                _unsafeEnumSTATSTG.Skip(
                    celt );
            }

            void IEnumSTATSTG.Reset()
            {

                _unsafeEnumSTATSTG.Reset();
            }

            void IEnumSTATSTG.Clone(
                out IEnumSTATSTG ppenum )
            {

                IntPtr enumSTATSTGPointer;

                _unsafeEnumSTATSTG.Clone(
                    out enumSTATSTGPointer );

                if (enumSTATSTGPointer != IntPtr.Zero)
                    ppenum = new SafeIEnumSTATSTGImplementation(MS.Internal.Interop.ComObjects.Wrap<UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATSTG>(enumSTATSTGPointer));
                else
                    ppenum = null;
            }

            private UnsafeNativeCompoundFileMethods.UnsafeNativeIEnumSTATSTG _unsafeEnumSTATSTG;
        }
}
}

