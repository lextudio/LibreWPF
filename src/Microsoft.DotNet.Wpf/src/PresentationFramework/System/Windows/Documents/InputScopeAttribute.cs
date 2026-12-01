// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// 
//
// Description: InputScopeAttribute is an image object that links IOleDataObject.
//

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Windows.Input;
using MS.Win32;


namespace System.Windows.Documents
{
    //
    // InputScopeAttribute is Image object that links IOleDataObject, which 
    // is insterted by ITextStoreACP::InsertEmbedded().
    //
    [GeneratedComClass]
    internal partial class InputScopeAttribute : UnsafeNativeMethods.ITfInputScope
    {
        //------------------------------------------------------
        //
        //  Constructors
        //
        //------------------------------------------------------

        #region Constructors

        // Creates a new InputScopeAttribute instance.
        internal InputScopeAttribute(InputScope inputscope)
        {
            _inputScope= inputscope;
        }

        #endregion Constructors

        //------------------------------------------------------
        //
        //  Internal Methods
        //
        //------------------------------------------------------

        #region Internal Methods

        // A method of ITfInputScope.
        // This returns InputScopes in the array that is allocated by CoTaskMemAlloc.
        public void GetInputScopes(out IntPtr ppinputscopes, out int count)
        {
            if (_inputScope != null)
            {
                int offset = 0;
                count = _inputScope.Names.Count;
                try 
                {
                    ppinputscopes = Marshal.AllocCoTaskMem(sizeof(Int32) * count);
                }
                catch (OutOfMemoryException)
                {
                    throw new COMException(SR.InputScopeAttribute_E_OUTOFMEMORY, NativeMethods.E_OUTOFMEMORY);
                }

                for (int i = 0; i < count; i++)
                {
                    Marshal.WriteInt32(ppinputscopes, offset, (Int32)((InputScopeName)_inputScope.Names[i]).NameValue);
                    offset += sizeof(Int32);
                }
            }
            else
            {
                ppinputscopes = Marshal.AllocCoTaskMem(sizeof(Int32) * 1);
                Marshal.WriteInt32(ppinputscopes, (Int32)InputScopeNameValue.Default);
                count = 1;
            }
        }

        // A method of ITfInputScope.
        // This returns BSTRs in the array that is allocated by CoTaskMemAlloc.
        // The four ITfInputScope methods below are [PreserveSig]: generated COM lets an exception escape into native TSF, so each one
        // catches and returns the exception's HRESULT (a COMException keeps its own HRESULT, e.g. E_OUTOFMEMORY).
        public int GetPhrase(out IntPtr ppbstrPhrases, out int count)
        {
            try
            {
                return GetPhraseCore(out ppbstrPhrases, out count);
            }
            catch (Exception e)
            {
                ppbstrPhrases = IntPtr.Zero;
                count = 0;
                return Marshal.GetHRForException(e);
            }
        }

        private int GetPhraseCore(out IntPtr ppbstrPhrases, out int count)
        {
            count = _inputScope == null ? 0 : _inputScope.PhraseList.Count;
            try
            {
                ppbstrPhrases = Marshal.AllocCoTaskMem(IntPtr.Size * count);
            }
            catch (OutOfMemoryException)
            {
                throw new COMException(SR.InputScopeAttribute_E_OUTOFMEMORY, NativeMethods.E_OUTOFMEMORY);
            }

            int offset = 0;
            for(int i=0; i <count; i++)
            {
                IntPtr pbstr;
                try
                {
                    pbstr = Marshal.StringToBSTR(((InputScopePhrase)_inputScope.PhraseList[i]).Name);
                }
                catch (OutOfMemoryException)
                {
                    offset = 0;
                    for (int j=0; j < i; j++)
                    {
                        Marshal.FreeBSTR(Marshal.ReadIntPtr(ppbstrPhrases,  offset));
                        offset += IntPtr.Size;
                    }
                    throw new COMException(SR.InputScopeAttribute_E_OUTOFMEMORY, NativeMethods.E_OUTOFMEMORY);
                }

                Marshal.WriteIntPtr(ppbstrPhrases , offset, pbstr);
                offset += IntPtr.Size;
            }
             
            return  count > 0 ? NativeMethods.S_OK : NativeMethods.S_FALSE;
        }

        // A method of ITfInputScope.
        public int GetRegularExpression(out string desc)
        {
            desc = null;

            try
            {
                if (_inputScope != null)
                {
                    desc = _inputScope.RegularExpression;
                }
                return desc != null ? NativeMethods.S_OK : NativeMethods.S_FALSE;
            }
            catch (Exception e)
            {
                desc = null;
                return Marshal.GetHRForException(e);
            }
        }

        // A method of ITfInputScope.
        public int GetSRGC(out string desc)
        {
            desc = null;

            try
            {
                if (_inputScope != null)
                {
                    desc = _inputScope.SrgsMarkup;
                }
                return desc != null ? NativeMethods.S_OK : NativeMethods.S_FALSE;
            }
            catch (Exception e)
            {
                desc = null;
                return Marshal.GetHRForException(e);
            }
        }

        // A method of ITfInputScope.
        public int GetXML(out string desc)
        {
            desc = null;
            return NativeMethods.S_FALSE;
        }

        #endregion Internal Methods

        //------------------------------------------------------
        //
        //  Internal Properties
        //
        //------------------------------------------------------

        #region Internal Properties
        #endregion Internal Properties

        //------------------------------------------------------
        //
        //  Private Fields
        //
        //------------------------------------------------------

        #region Private Fields

        // InputScope value for this instance for ITfInputScope.
        private InputScope _inputScope;

        #endregion Private Fields
    }
}

