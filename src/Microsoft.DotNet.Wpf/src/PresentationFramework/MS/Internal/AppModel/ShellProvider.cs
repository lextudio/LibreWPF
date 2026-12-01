// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using MS.Win32;
using MS.Internal.Interop;

// Some COM interfaces and Win32 structures are already declared in the framework.
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

// Interfaces and enums are taken from ShObjIdl.idl
//
// The interfaces are declared with source-generated COM ([GeneratedComInterface]) so that they work without the built-in COM
// marshaller (NativeAOT).  Differences from the former [ComImport] declarations:
//  - Derived interfaces no longer redeclare the members of their base interfaces (the generator lays the vtable out
//    base-first).
//  - Parameters/returns that were 'object' (IUnknown), IBindCtx, StringBuilder, PROPVARIANT classes, SafeHandles or
//    non-blittable structs are expressed with IntPtr, pointers or blittable structs; see ShellUtil for helpers.

namespace MS.Internal.AppModel
{
    // There are THREE definitions of HRESULT. Two in ErrorCodes, and one in wgx_render.cs.
    // wgx_render.cs wins if we don't put this inside of the namespace.
    using Win32Error = MS.Internal.Interop.Win32Error;
    using HRESULT = MS.Internal.Interop.HRESULT;

    #region Structs

    /// <summary>
    /// Managed form of COMDLG_FILTERSPEC.  Use <see cref="ShellUtil.SetFileTypes"/> to hand an array of these to an IFileDialog.
    /// </summary>
    internal readonly struct COMDLG_FILTERSPEC
    {
        public readonly string pszName;
        public readonly string pszSpec;

        public COMDLG_FILTERSPEC(string name, string spec)
        {
            pszName = name;
            pszSpec = spec;
        }
    }

    /// <summary>Blittable (native) form of COMDLG_FILTERSPEC.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeFilterSpec
    {
        public IntPtr pszName;
        public IntPtr pszSpec;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PKEY
    {
        private readonly Guid _fmtid;
        private readonly uint _pid;

        private PKEY(Guid fmtid, uint pid)
        {
            _fmtid = fmtid;
            _pid = pid;
        }

        /// <summary>PKEY_Title</summary>
        public static readonly PKEY Title = new PKEY(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2);

        /// <summary>PKEY_AppUserModel_ID</summary>
        public static readonly PKEY AppUserModel_ID = new PKEY(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

        /// <summary>PKEY_AppUserModel_IsDestListSeparator</summary>
        public static readonly PKEY AppUserModel_IsDestListSeparator = new PKEY(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 6);

        /// <summary>PKEY_AppUserModel_RelaunchCommand</summary>
        public static readonly PKEY AppUserModel_RelaunchCommand = new PKEY(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 2);

        /// <summary>PKEY_AppUserModel_RelaunchDisplayNameResource</summary>
        public static readonly PKEY AppUserModel_RelaunchDisplayNameResource = new PKEY(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 4);

        /// <summary>PKEY_AppUserModel_RelaunchIconResource</summary>
        public static readonly PKEY AppUserModel_RelaunchIconResource = new PKEY(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 3);
    }

    /// <summary>
    /// Blittable PROPVARIANT (16 bytes on x86, 24 bytes on x64) for IPropertyStore/IShellItem2.
    /// Only strings and booleans are supported by the helpers, which is all the shell code here needs.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ShellPropVariant
    {
        private ushort vt;
        private ushort reserved1;
        private ushort reserved2;
        private ushort reserved3;
        private IntPtr data1;
        private IntPtr data2;

        private const ushort VT_BOOL = 11;
        private const ushort VT_LPWSTR = 31;

        public static ShellPropVariant FromString(string value)
        {
            ShellPropVariant pv = default;
            pv.vt = VT_LPWSTR;
            pv.data1 = Marshal.StringToCoTaskMemUni(value);
            return pv;
        }

        public static ShellPropVariant FromBool(bool value)
        {
            ShellPropVariant pv = default;
            pv.vt = VT_BOOL;
            pv.data1 = (IntPtr)(value ? 0xFFFF : 0); // VARIANT_TRUE / VARIANT_FALSE
            return pv;
        }

        // Right now only using this for strings.  If for some reason we get something else return null.
        public string GetString()
        {
            return vt == VT_LPWSTR ? Marshal.PtrToStringUni(data1) : null;
        }

        public void Clear()
        {
            PropVariantClear(ref this);
        }

        [DllImport(ExternDll.Ole32)]
        private static extern int PropVariantClear(ref ShellPropVariant pvar);
    }

    /// <summary>
    /// Blittable THUMBBUTTON.  The tooltip is a fixed buffer; use <see cref="SetTip"/> to set it.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
    internal unsafe struct THUMBBUTTON
    {
        /// <summary>
        /// WPARAM value for a THUMBBUTTON being clicked.
        /// </summary>
        public const int THBN_CLICKED = 0x1800;

        public THB dwMask;
        public uint iId;
        public uint iBitmap;
        public IntPtr hIcon;
        public fixed char szTip[260];
        public THBF dwFlags;

        /// <summary>Copies the tooltip into the fixed buffer (truncated to 259 characters).</summary>
        public void SetTip(string tip)
        {
            fixed (char* p = szTip)
            {
                int length = tip == null ? 0 : Math.Min(tip.Length, 259);
                for (int i = 0; i < length; i++)
                {
                    p[i] = tip[i];
                }
                p[length] = '\0';
            }
        }
    }

    #endregion

    #region Interfaces

    [GeneratedComInterface]
    [Guid(IID.EnumIdList)]
    internal partial interface IEnumIDList
    {
        [PreserveSig()]
        int Next(uint celt, out IntPtr rgelt, out int pceltFetched);

        [PreserveSig()]
        int Skip(uint celt);

        void Reset();

        IEnumIDList Clone();
    }

    /// <summary>Unknown Object Array</summary>
    [GeneratedComInterface]
    [Guid(IID.ObjectArray)]
    internal partial interface IObjectArray
    {
        uint GetCount();

        /// <summary>Returns the interface pointer (a new reference, wrap it with ComObjects.Wrap) of the requested type.</summary>
        IntPtr GetAt(uint uiIndex, ref Guid riid);
    }

    [GeneratedComInterface]
    [Guid(IID.ObjectCollection)]
    internal partial interface IObjectCollection : IObjectArray
    {
        /// <param name="punk">An IUnknown interface pointer (see ShellUtil.GetUnknown).</param>
        void AddObject(IntPtr punk);

        void AddFromArray(IObjectArray poaSource);

        void RemoveObjectAt(uint uiIndex);

        void Clear();
    }

    [GeneratedComInterface]
    [Guid(IID.PropertyStore)]
    internal partial interface IPropertyStore
    {
        uint GetCount();

        PKEY GetAt(uint iProp);

        void GetValue(ref PKEY pkey, out ShellPropVariant pv);

        void SetValue(ref PKEY pkey, in ShellPropVariant pv);

        void Commit();
    }

    [GeneratedComInterface]
    [Guid(IID.ShellFolder)]
    internal partial interface IShellFolder
    {
        /// <param name="pbc">An IBindCtx interface pointer, or zero.</param>
        void ParseDisplayName(
            IntPtr hwnd,
            IntPtr pbc,
            [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
            ref int pchEaten,
            out IntPtr ppidl,
            ref uint pdwAttributes);

        IEnumIDList EnumObjects(
            IntPtr hwnd,
            SHCONTF grfFlags);

        // returns an instance of a sub-folder which is specified by the IDList (pidl).
        // IShellFolder or derived interfaces (returned as an interface pointer).
        IntPtr BindToObject(
            IntPtr pidl,
            IntPtr pbc,
            ref Guid riid);

        // produces the same result as BindToObject()
        IntPtr BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid);

        // compares two IDLists and returns the result. The shell
        // explorer always passes 0 as lParam, which indicates 'sort by name'.
        // It should return 0 (as CODE of the scode), if two id indicates the
        // same object; negative value if pidl1 should be placed before pidl2;
        // positive value if pidl2 should be placed before pidl1.
        // use the macro ResultFromShort() to extract the result comparison
        // it deals with the casting and type conversion issues for you
        [PreserveSig]
        int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);

        // creates a view object of the folder itself. The view
        // object is a difference instance from the shell folder object.
        // returns IShellView derived interface (as an interface pointer)
        IntPtr CreateViewObject(IntPtr hwndOwner, ref Guid riid);

        // returns the attributes of specified objects in that
        // folder. 'cidl' and 'apidl' specifies objects. 'apidl' contains only
        // simple IDLists. The explorer initializes *prgfInOut with a set of
        // flags to be evaluated. The shell folder may optimize the operation
        // by not returning unspecified flags.
        void GetAttributesOf(
            uint cidl,
            IntPtr apidl,
            ref SFGAO rgfInOut);

        // creates a UI object to be used for specified objects (returned as an interface pointer).
        IntPtr GetUIObjectOf(
            IntPtr hwndOwner,
            uint cidl,
            IntPtr apidl,
            ref Guid riid,
            ref uint rgfReserved);

        // returns the display name of the specified object.
        void GetDisplayNameOf(IntPtr pidl, SHGDN uFlags, out IntPtr pName);

        // sets the display name of the specified object.
        void SetNameOf(IntPtr hwnd,
            IntPtr pidl,
            [MarshalAs(UnmanagedType.LPWStr)] string pszName,
            SHGDN uFlags,
            out IntPtr ppidlOut);
    }

    [GeneratedComInterface]
    [Guid(IID.ShellItem)]
    internal partial interface IShellItem
    {
        /// <param name="pbc">An IBindCtx interface pointer, or zero.</param>
        /// <returns>The requested interface pointer.</returns>
        IntPtr BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid);

        IShellItem GetParent();

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetDisplayName(SIGDN sigdnName);

        uint GetAttributes(SFGAO sfgaoMask);

        int Compare(IShellItem psi, SICHINT hint);
    }

    [GeneratedComInterface]
    [Guid(IID.ShellItem2)]
    internal partial interface IShellItem2 : IShellItem
    {
        IntPtr GetPropertyStore(
            GPS flags,
            ref Guid riid);

        IntPtr GetPropertyStoreWithCreateObject(
            GPS flags,
            IntPtr punkCreateObject,   // factory for low-rights creation of type ICreateObject
            ref Guid riid);

        IntPtr GetPropertyStoreForKeys(
            IntPtr rgKeys,
            uint cKeys,
            GPS flags,
            ref Guid riid);

        IntPtr GetPropertyDescriptionList(
            IntPtr keyType,
            ref Guid riid);

        // Ensures any cached information in this item is up to date, or returns __HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND) if the item does not exist.
        void Update(IntPtr pbc);

        void GetProperty(IntPtr key, out ShellPropVariant pv);

        Guid GetCLSID(IntPtr key);

        long GetFileTime(IntPtr key);

        int GetInt32(IntPtr key);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetString(IntPtr key);

        uint GetUInt32(IntPtr key);

        ulong GetUInt64(IntPtr key);

        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetBool(IntPtr key);
    }

    [GeneratedComInterface]
    [Guid(IID.ShellItemArray)]
    internal partial interface IShellItemArray
    {
        IntPtr BindToHandler(IntPtr pbc, ref Guid rbhid, ref Guid riid);

        IntPtr GetPropertyStore(int flags, ref Guid riid);

        IntPtr GetPropertyDescriptionList(ref PKEY keyType, ref Guid riid);

        uint GetAttributes(SIATTRIBFLAGS dwAttribFlags, uint sfgaoMask);

        uint GetCount();

        IShellItem GetItemAt(uint dwIndex);

        IntPtr EnumItems();
    }

    [GeneratedComInterface]
    [Guid(IID.ShellLink)]
    internal unsafe partial interface IShellLinkW
    {
        /// <param name="pszFile">Buffer of cchMaxPath characters.</param>
        /// <param name="pfd">Optional pointer to a WIN32_FIND_DATAW, or zero.</param>
        void GetPath(char* pszFile, int cchMaxPath, IntPtr pfd, SLGP fFlags);

        IntPtr GetIDList();

        void SetIDList(IntPtr pidl);

        void GetDescription(char* pszFile, int cchMaxName);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);

        void GetWorkingDirectory(char* pszDir, int cchMaxPath);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);

        void GetArguments(char* pszArgs, int cchMaxPath);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);

        short GetHotKey();

        void SetHotKey(short wHotKey);

        uint GetShowCmd();

        void SetShowCmd(uint iShowCmd);

        void GetIconLocation(char* pszIconPath, int cchIconPath, out int piIcon);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);

        void Resolve(IntPtr hwnd, uint fFlags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    /// <summary>IOleWindow (only what the file dialogs need to find their HWND).</summary>
    [GeneratedComInterface]
    [Guid("00000114-0000-0000-C000-000000000046")]
    internal partial interface IShellOleWindow
    {
        void GetWindow(out IntPtr phwnd);

        void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    }

    /// <summary>
    /// Implemented by the managed event sink handed to IFileDialog.Advise, so implementers must be [GeneratedComClass].
    /// </summary>
    [GeneratedComInterface]
    [Guid(IID.FileDialogEvents)]
    internal partial interface IFileDialogEvents
    {
        // NOTE: This is NOT a "starts-with" interface...

        [PreserveSig]
        int OnFileOk(IFileDialog pfd);

        [PreserveSig]
        int OnFolderChanging(IFileDialog pfd, IShellItem psiFolder);

        [PreserveSig]
        int OnFolderChange(IFileDialog pfd);

        [PreserveSig]
        int OnSelectionChange(IFileDialog pfd);

        [PreserveSig]
        int OnShareViolation(IFileDialog pfd, IShellItem psi, out FDESVR pResponse);

        [PreserveSig]
        int OnTypeChange(IFileDialog pfd);

        [PreserveSig]
        int OnOverwrite(IFileDialog pfd, IShellItem psi, out FDEOR pResponse);
    }

    [GeneratedComInterface]
    [Guid(IID.ModalWindow)]
    internal partial interface IModalWindow
    {
        [PreserveSig]
        int Show(IntPtr parent);
    }

    [GeneratedComInterface]
    [Guid(IID.FileDialog)]
    internal unsafe partial interface IFileDialog : IModalWindow
    {
        /// <param name="rgFilterSpec">Array of cFileTypes native filter specs (see ShellUtil.SetFileTypes).</param>
        void SetFileTypes(uint cFileTypes, NativeFilterSpec* rgFilterSpec);

        void SetFileTypeIndex(uint iFileType);

        uint GetFileTypeIndex();

        uint Advise(IFileDialogEvents pfde);

        void Unadvise(uint dwCookie);

        void SetOptions(FOS fos);

        FOS GetOptions();

        void SetDefaultFolder(IShellItem psi);

        void SetFolder(IShellItem psi);

        IShellItem GetFolder();

        IShellItem GetCurrentSelection();

        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetFileName();

        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);

        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);

        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);

        IShellItem GetResult();

        void AddPlace(IShellItem psi, FDAP alignment);

        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);

        void Close(int hr);

        void SetClientGuid(ref Guid guid);

        void ClearClientData();

        // Not supported:  IShellItemFilter is not defined, converting to IntPtr.
        void SetFilter(IntPtr pFilter);
    }

    [GeneratedComInterface]
    [Guid(IID.FileDialog2)]
    internal unsafe partial interface IFileDialog2 : IFileDialog
    {
        void SetCancelButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);

        void SetNavigationRoot(IShellItem psi);
    }

    [GeneratedComInterface]
    [Guid(IID.FileOpenDialog)]
    internal unsafe partial interface IFileOpenDialog : IFileDialog
    {
        IShellItemArray GetResults();

        IShellItemArray GetSelectedItems();
    }

    [GeneratedComInterface]
    [Guid(IID.FileSaveDialog)]
    internal unsafe partial interface IFileSaveDialog : IFileDialog
    {
        void SetSaveAsItem(IShellItem psi);

        void SetProperties(IntPtr pStore);

        void SetCollectedProperties(IntPtr pList, int fAppendDefault);

        IntPtr GetProperties();

        void ApplyProperties(IShellItem psi, IntPtr pStore, ref IntPtr hwnd, IntPtr pSink);
    }

    // Used to remove items from the automatic destination lists created when apps or the system call SHAddToRecentDocs to report usage of a document.
    [GeneratedComInterface]
    [Guid(IID.ApplicationDestinations)]
    internal partial interface IApplicationDestinations
    {
        // Set the App User Model ID for the application removing destinations from its list.  If an AppID is not provided
        // via this method, the system will use a heuristically determined ID.  This method must be called before
        // RemoveDestination or RemoveAllDestinations.
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);

        // Remove an IShellItem or an IShellLink from the automatic destination list (an IUnknown pointer, see ShellUtil.GetUnknown).
        void RemoveDestination(IntPtr punk);

        // Clear the frequent and recent destination lists for this application.
        void RemoveAllDestinations();
    }

    [GeneratedComInterface]
    [Guid(IID.ApplicationDocumentLists)]
    internal partial interface IApplicationDocumentLists
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);

        // Returns the requested interface pointer.
        IntPtr GetList(ADLT listtype, uint cItemsDesired, ref Guid riid);
    }

    // Custom Destination List
    [GeneratedComInterface]
    [Guid(IID.CustomDestinationList)]
    internal partial interface ICustomDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);

        // Retrieve IObjectArray of IShellItems or IShellLinks that represent removed destinations (as an interface pointer).
        IntPtr BeginList(out uint pcMaxSlots, ref Guid riid);

        // PreserveSig because this will return custom errors when attempting to add unregistered ShellItems.
        // Can't readily detect that case without just trying to append it.
        [PreserveSig]
        int AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string pszCategory, IObjectArray poa);

        void AppendKnownCategory(KDC category);

        [PreserveSig]
        int AddUserTasks(IObjectArray poa);

        void CommitList();

        // Retrieve IObjectCollection of IShellItems (as an interface pointer)
        IntPtr GetRemovedDestinations(ref Guid riid);

        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);

        void AbortList();
    }

    [GeneratedComInterface]
    [Guid(IID.ObjectWithAppUserModelId)]
    internal partial interface IObjectWithAppUserModelId
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetAppID();
    };

    /// <summary>
    /// Provides access to the ProgID associated with an object
    /// </summary>
    [GeneratedComInterface]
    [Guid(IID.ObjectWithProgId)]
    internal partial interface IObjectWithProgId
    {
        void SetProgID([MarshalAs(UnmanagedType.LPWStr)] string pszProgID);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetProgID();
    };

    [GeneratedComInterface]
    [Guid(IID.TaskbarList)]
    internal partial interface ITaskbarList
    {
        /// <summary>
        /// This function must be called first to validate use of other members.
        /// </summary>
        [PreserveSig]
        int HrInit();

        /// <summary>
        /// This function adds a tab for hwnd to the taskbar.
        /// </summary>
        /// <param name="hwnd">The HWND for which to add the tab.</param>
        void AddTab(IntPtr hwnd);

        /// <summary>
        /// This function deletes a tab for hwnd from the taskbar.
        /// </summary>
        /// <param name="hwnd">The HWND for which the tab is to be deleted.</param>
        void DeleteTab(IntPtr hwnd);

        /// <summary>
        /// This function activates the tab associated with hwnd on the taskbar.
        /// </summary>
        /// <param name="hwnd">The HWND for which the tab is to be activated.</param>
        void ActivateTab(IntPtr hwnd);

        /// <summary>
        /// This function marks hwnd in the taskbar as the active tab.
        /// </summary>
        /// <param name="hwnd">The HWND to activate.</param>
        void SetActiveAlt(IntPtr hwnd);
    }

    [GeneratedComInterface]
    [Guid(IID.TaskbarList2)]
    internal partial interface ITaskbarList2 : ITaskbarList
    {
        /// <summary>
        /// Allows the tab to be displayed full-screen (hiding taskbar).
        /// </summary>
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
    }

    [GeneratedComInterface]
    [Guid(IID.TaskbarList3)]
    internal unsafe partial interface ITaskbarList3 : ITaskbarList2
    {
        [PreserveSig]
        int SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);

        [PreserveSig]
        int SetProgressState(IntPtr hwnd, TBPF tbpFlags);

        [PreserveSig]
        int RegisterTab(IntPtr hwndTab, IntPtr hwndMDI);

        [PreserveSig]
        int UnregisterTab(IntPtr hwndTab);

        [PreserveSig]
        int SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);

        [PreserveSig]
        int SetTabActive(IntPtr hwndTab, IntPtr hwndMDI, uint dwReserved);

        [PreserveSig]
        int ThumbBarAddButtons(IntPtr hwnd, uint cButtons, THUMBBUTTON* pButtons);

        [PreserveSig]
        int ThumbBarUpdateButtons(IntPtr hwnd, uint cButtons, THUMBBUTTON* pButtons);

        // IImageList pointer (unused).
        [PreserveSig]
        int ThumbBarSetImageList(IntPtr hwnd, IntPtr himl);

        // hIcon is an HICON (may be zero to remove the overlay).
        [PreserveSig]
        int SetOverlayIcon(IntPtr hwnd, IntPtr hIcon, [MarshalAs(UnmanagedType.LPWStr)] string pszDescription);

        [PreserveSig]
        int SetThumbnailTooltip(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] string pszTip);

        // prcClip may be null.  Removes clipping from the HWND.
        [PreserveSig]
        int SetThumbnailClip(IntPtr hwnd, NativeMethods.RECT* prcClip);
    }

    [GeneratedComInterface]
    [Guid(IID.TaskbarList4)]
    internal unsafe partial interface ITaskbarList4 : ITaskbarList3
    {
        [PreserveSig]
        int SetTabProperties(IntPtr hwndTab, STPF stpFlags);
    }

    #endregion

    /// <remarks>
    /// Methods in this class will only work on Vista and above.
    /// </remarks>
    internal static unsafe class ShellUtil
    {
        public static string GetPathFromShellItem(IShellItem item)
        {
            return item.GetDisplayName(SIGDN.DESKTOPABSOLUTEPARSING);
        }

        public static string GetPathForKnownFolder(Guid knownFolder)
        {
            if (knownFolder == default(Guid))
            {
                return null;
            }

            var pathBuilder = new StringBuilder(NativeMethods.MAX_PATH);
            HRESULT hr = NativeMethods2.SHGetFolderPathEx(ref knownFolder, 0, IntPtr.Zero, pathBuilder, (uint)pathBuilder.Capacity);
            // If we failed to find a path for the known folder then just ignore it.
            return hr.Succeeded
                ? pathBuilder.ToString()
                : null;
        }

        public static IShellItem2 GetShellItemForPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                // Internal function.  Should have verified this before calling if we cared.
                return null;
            }

            Guid iidShellItem2 = new Guid(IID.ShellItem2);
            IntPtr unk;
            HRESULT hr = NativeMethods2.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iidShellItem2, out unk);

            // Silently absorb errors such as ERROR_FILE_NOT_FOUND, ERROR_PATH_NOT_FOUND.
            // Let others pass through
            if (hr == (HRESULT)Win32Error.ERROR_FILE_NOT_FOUND || hr == (HRESULT)Win32Error.ERROR_PATH_NOT_FOUND)
            {
                hr = HRESULT.S_OK;
                unk = IntPtr.Zero;
            }

            hr.ThrowIfFailed();

            return ComObjects.WrapOrNull<IShellItem2>(unk);
        }

        /// <summary>
        /// Hands an array of filter specs to an IFileDialog (the strings are copied by the dialog during the call).
        /// </summary>
        public static void SetFileTypes(IFileDialog dialog, COMDLG_FILTERSPEC[] filterSpecs)
        {
            NativeFilterSpec[] native = new NativeFilterSpec[filterSpecs.Length];
            try
            {
                for (int i = 0; i < filterSpecs.Length; i++)
                {
                    native[i].pszName = Marshal.StringToCoTaskMemUni(filterSpecs[i].pszName);
                    native[i].pszSpec = Marshal.StringToCoTaskMemUni(filterSpecs[i].pszSpec);
                }

                fixed (NativeFilterSpec* pSpecs = native)
                {
                    dialog.SetFileTypes((uint)native.Length, pSpecs);
                }
            }
            finally
            {
                foreach (NativeFilterSpec spec in native)
                {
                    Marshal.FreeCoTaskMem(spec.pszName);
                    Marshal.FreeCoTaskMem(spec.pszSpec);
                }
            }
        }

        /// <summary>
        /// The IUnknown pointer (a new reference: release it with Marshal.Release) of a generated COM object, whether it wraps a native
        /// object or is a managed [GeneratedComClass].
        /// </summary>
        /// <remarks>
        /// ComWrappers.TryGetComInstance hands back a pointer that has been AddRef'd for the caller (measured on .NET 10: each call
        /// raised the object's reference count by one), which is why every caller releases what it gets here.
        /// </remarks>
        public static IntPtr GetUnknown(object comObject)
        {
            if (ComWrappers.TryGetComInstance(comObject, out IntPtr unknown))
            {
                return unknown;
            }

            return ComObjects.Wrappers.GetOrCreateComInterfaceForObject(comObject, CreateComInterfaceFlags.None);
        }

        /// <summary>
        /// The pointer (a new reference: release it with Marshal.Release) to interface <typeparamref name="T"/> of a generated COM object.
        /// </summary>
        public static IntPtr GetInterfacePointer<T>(T comObject) where T : class
        {
            if (ComWrappers.TryGetComInstance(comObject, out IntPtr unknown))
            {
                try
                {
                    Guid iid = typeof(T).GUID;
                    Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out IntPtr result));
                    return result;
                }
                finally
                {
                    Marshal.Release(unknown);
                }
            }

            return ComObjects.GetInterface<T>(comObject);
        }

        #region IShellLinkW string helpers

        public static string GetPath(IShellLinkW link, SLGP flags)
        {
            char* buffer = stackalloc char[Win32Constant.MAX_PATH];
            buffer[0] = '\0';
            link.GetPath(buffer, Win32Constant.MAX_PATH, IntPtr.Zero, flags);
            return new string(buffer);
        }

        public static string GetArguments(IShellLinkW link)
        {
            char* buffer = stackalloc char[Win32Constant.INFOTIPSIZE];
            buffer[0] = '\0';
            link.GetArguments(buffer, Win32Constant.INFOTIPSIZE);
            return new string(buffer);
        }

        public static string GetDescription(IShellLinkW link)
        {
            char* buffer = stackalloc char[Win32Constant.INFOTIPSIZE];
            buffer[0] = '\0';
            link.GetDescription(buffer, Win32Constant.INFOTIPSIZE);
            return new string(buffer);
        }

        public static string GetIconLocation(IShellLinkW link, out int iconIndex)
        {
            char* buffer = stackalloc char[Win32Constant.MAX_PATH];
            buffer[0] = '\0';
            link.GetIconLocation(buffer, Win32Constant.MAX_PATH, out iconIndex);
            return new string(buffer);
        }

        public static string GetWorkingDirectory(IShellLinkW link)
        {
            char* buffer = stackalloc char[Win32Constant.MAX_PATH];
            buffer[0] = '\0';
            link.GetWorkingDirectory(buffer, Win32Constant.MAX_PATH);
            return new string(buffer);
        }

        /// <summary>The PKEY_Title of a shell link (read through its IPropertyStore), or "" when it has none.</summary>
        public static string GetTitle(IShellLinkW link)
        {
            var propStore = (IPropertyStore)link;
            PKEY pkeyTitle = PKEY.Title;

            propStore.GetValue(ref pkeyTitle, out ShellPropVariant pv);
            try
            {
                // PKEY_Title should be an LPWSTR if it's not empty.
                return pv.GetString() ?? "";
            }
            finally
            {
                pv.Clear();
            }
        }

        #endregion
    }

    internal static class NativeMethods2
    {
        [DllImport(ExternDll.Shell32, EntryPoint = "SHAddToRecentDocs")]
        private static extern void SHAddToRecentDocsString(SHARD uFlags, [MarshalAs(UnmanagedType.LPWStr)] string pv);

        // This overload is required.  There's a cast in the Shell code that causes the wrong vtbl to be used
        // if we let the marshaller convert the parameter to an IUnknown, so the IShellLinkW pointer is passed explicitly.
        [DllImport(ExternDll.Shell32, EntryPoint = "SHAddToRecentDocs")]
        private static extern void SHAddToRecentDocs_ShellLink(SHARD uFlags, IntPtr pv);

        internal static void SHAddToRecentDocs(string path)
        {
            SHAddToRecentDocsString(SHARD.PATHW, path);
        }

        // Win7 only.
        internal static void SHAddToRecentDocs(IShellLinkW shellLink)
        {
            IntPtr pShellLink = ShellUtil.GetInterfacePointer(shellLink);
            try
            {
                SHAddToRecentDocs_ShellLink(SHARD.LINK, pShellLink);
            }
            finally
            {
                Marshal.Release(pShellLink);
            }
        }

        // Vista only
        [DllImport(ExternDll.Shell32)]
        internal static extern HRESULT SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string pszPath, IntPtr pbc, ref Guid riid, out IntPtr ppv);

        // Vista only.  Also inconsistently doced on MSDN.  It was available in some versions of the SDK, and it mentioned on several pages, but isn't specifically doced.
        [DllImport(ExternDll.Shell32)]
        internal static extern HRESULT SHGetFolderPathEx([In] ref Guid rfid, KF_FLAG dwFlags, [In, Optional] IntPtr hToken, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszPath, uint cchPath);

        /// <summary>
        /// Sets the User Model AppID for the current process, enabling Windows to retrieve this ID
        /// </summary>
        /// <param name="AppID"></param>
        [DllImport(ExternDll.Shell32, PreserveSig = false)]
        internal static extern void SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string AppID);

        /// <summary>
        /// Retrieves the User Model AppID that has been explicitly set for the current process via SetCurrentProcessExplicitAppUserModelID
        /// </summary>
        /// <param name="AppID"></param>
        [DllImport(ExternDll.Shell32)]
        internal static extern HRESULT GetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] out string AppID);
    }
}
