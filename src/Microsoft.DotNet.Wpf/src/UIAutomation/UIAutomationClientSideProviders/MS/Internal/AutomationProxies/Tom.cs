// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// Description: Manual definition of needed RichEdit (riched20.dll) interfaces

/***************************************************************************************************************

        BE CAREFUL WHEN MODIFYING THIS FILE. ORDER OF METHODS SHOULD MATCH EXACTLY TO V-TABLE LAYOUT !!!!!

        The Text Object Model interfaces are dual (IDispatch based) interfaces that are only ever called
        through the v-table. They are declared here as source-generated COM interfaces ([GeneratedComInterface],
        which works without the built-in COM marshaller) deriving from IDispatchSlots, which only reserves the
        four IDispatch v-table slots. Source-generated COM interfaces cannot have properties, so each property
        accessor is a method (GetXxx / SetXxx) in v-table order. The *Native interfaces below are the raw COM view;
        the property-based ITextDocument / ITextRange / ... interfaces the rest of the proxies use are implemented
        by thin wrapper classes (TomTextRange etc.) that forward to them.

        Methods that will not be used (at least at this time) are replaced with the void Placeholder()
        If method returning the interface that will not be used, in order to prevent the baloon  effect
        simply return IntPtr.

        [PreserveSig] Can be used when needed in order to get back HRESULT. If not used && FAILED(hr)
                      Exception will be thrown

*****************************************************************************************************************/

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;


// Right now we really define only methods and enums that are getting used in the code
// For everything else we put a stub, which can be easily converted to real thing when needed

namespace MS.Internal.AutomationProxies
{
    //------------------------------------------------------
    //
    //  IDispatch (v-table slots only)
    //
    //------------------------------------------------------

    #region IDispatchSlots

    [GeneratedComInterface, Guid("00020400-0000-0000-C000-000000000046")]
    internal partial interface IDispatchSlots
    {
        void Placeholder_GetTypeInfoCount();
        void Placeholder_GetTypeInfo();
        void Placeholder_GetIDsOfNames();
        void Placeholder_Invoke();
    }

    #endregion IDispatchSlots

    //------------------------------------------------------
    //
    //  Native (COM) interfaces
    //
    //------------------------------------------------------

    #region ITextDocumentNative
    [GeneratedComInterface, Guid("8CC497C0-A1DF-11ce-8098-00AA0047BE5D")]
    internal partial interface ITextDocumentNative : IDispatchSlots
    {
        void Placeholder_Name();
        ITextSelectionNative GetSelection();
        void Placeholder_StoryCount();
        void Placeholder_StoryRanges();
        void Placeholder_get_Saved();
        void Placeholder_set_Saved();
        void Placeholder_get_DefaultTabStop();
        void Placeholder_set_DefaultTabStop();
        void Placeholder_New();
        void Placeholder_Open();
        void Placeholder_Save();
        void Placeholder_Freeze();
        void Placeholder_Unfreeze();
        void Placeholder_BeginEditCollection();
        void Placeholder_EndEditCollection();
        void Placeholder_Undo();
        void Placeholder_Redo();
        ITextRangeNative Range(int cp1, int cp2);
        ITextRangeNative RangeFromPoint(int x, int y);
    }
    #endregion ITextDocumentNative

    #region ITextRangeNative
    [GeneratedComInterface, Guid("8CC497C2-A1DF-11ce-8098-00AA0047BE5D")]
    internal partial interface ITextRangeNative : IDispatchSlots
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        string GetText();
        void Placeholder_set_Text();
        void Placeholder_get_Char();
        void Placeholder_set_Char();
        ITextRangeNative GetDuplicate();
        void Placeholder_get_FormattedText();
        void Placeholder_set_FormattedText();
        int GetStart();
        void SetStart(int value);
        int GetEnd();
        void SetEnd(int value);
        ITextFontNative GetFont();
        void SetFont(ITextFontNative value);
        ITextParaNative GetPara();
        void SetPara(ITextParaNative value);
        int GetStoryLength();
        TomStory GetStoryType();
        void Collapse(TomStartEnd bStart);
        int Expand(TomUnit unit);
        void Placeholder_GetIndex();
        void Placeholder_SetIndex();
        void SetRange(int cp1, int cp2);
        TomBool InRange(ITextRangeNative range);
        void Placeholder_InStory();
        TomBool IsEqual(ITextRangeNative range);
        void Select();
        int StartOf(int type, int extend);
        int EndOf(TomUnit unit, TomExtend extend);
        int Move(TomUnit unit, int count);
        int MoveStart(TomUnit unit, int count);
        int MoveEnd(TomUnit unit, int count);
        void Placeholder_MoveWhile();
        void Placeholder_MoveStartWhile();
        void Placeholder_MoveEndWhile();
        void Placeholder_MoveUntil();
        void Placeholder_MoveStartUntil();
        void Placeholder_MoveEndUntil();
        int FindText([MarshalAs(UnmanagedType.BStr)] string bstr, int count, TomMatch flags);
        int FindTextStart([MarshalAs(UnmanagedType.BStr)] string bstr, int count, TomMatch flags);
        int FindTextEnd([MarshalAs(UnmanagedType.BStr)] string bstr, int count, TomMatch flags);
        void Placeholder_Delete();
        void Placeholder_Cut();
        void Placeholder_Copy();
        void Placeholder_Paste();
        void Placeholder_CanPaste();
        void Placeholder_CanEdit();
        void Placeholder_ChangeCase();
        [PreserveSig]int GetPoint(TomGetPoint type, out int px, out int py);
        void Placeholder_SetPoint();
        void ScrollIntoView(TomStartEnd scrollvalue);
        // ppObj is an IUnknown* (the caller owns the reference)
        [PreserveSig]int GetEmbeddedObject(out IntPtr ppObj);
    }
    #endregion ITextRangeNative

    #region ITextSelectionNative
    [GeneratedComInterface, Guid("8CC497C1-A1DF-11ce-8098-00AA0047BE5D")]
    internal partial interface ITextSelectionNative : ITextRangeNative
    {
        // (the ITextRange methods are inherited)
        TomSelectionFlags GetFlags();
        void SetFlags(TomSelectionFlags value);
        void Placeholder_Type();
        void Placeholder_MoveLeft();
        void Placeholder_MoveRight();
        void Placeholder_MoveUp();
        void Placeholder_MoveDown();
        void Placeholder_HomeKey();
        void Placeholder_EndKey();
        void Placeholder_TypeText();
    }
    #endregion ITextSelectionNative

    #region ITextFontNative
    [GeneratedComInterface, Guid("8CC497C3-A1DF-11ce-8098-00AA0047BE5D")]
    internal partial interface ITextFontNative : IDispatchSlots
    {
        void Placeholder_GetDuplicate();
        void Placeholder_SetDuplicate();
        void Placeholder_CanChange();
        void Placeholder_IsEqual();
        void Placeholder_Reset();
        void Placeholder_GetStyle();
        void Placeholder_SetStyle();
        TomBool GetAllCaps();
        void SetAllCaps(TomBool value);
        TomAnimation GetAnimation();
        void SetAnimation(TomAnimation value);
        // if high byte is zero then value is COLORREF.
        // if high byte is one then PALETTEINDEX.
        int GetBackColor();
        void SetBackColor(int value);
        void Placeholder_GetBold();
        void Placeholder_SetBold();
        TomBool GetEmboss();
        void SetEmboss(TomBool value);
        int GetForeColor();
        void SetForeColor(int value);
        TomBool GetHidden();
        void SetHidden(TomBool value);
        TomBool GetEngrave();
        void SetEngrave(TomBool value);
        TomBool GetItalic();
        void SetItalic(TomBool value);
        void Placeholder_GetKerning();
        void Placeholder_SetKerning();
        void Placeholder_GetLanguageID();
        void Placeholder_SetLanguageID();
        [return: MarshalAs(UnmanagedType.BStr)]
        string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string value);
        TomBool GetOutline();
        void SetOutline(TomBool value);
        void Placeholder_GetPosition();
        void Placeholder_SetPosition();
        TomBool GetProtected();
        void SetProtected(TomBool value);
        TomBool GetShadow();
        void SetShadow(TomBool value);
        float GetSize();
        void SetSize(float value);
        TomBool GetSmallCaps();
        void SetSmallCaps(TomBool value);
        void Placeholder_GetSpacing();
        void Placeholder_SetSpacing();
        TomBool GetStrikeThrough();
        void SetStrikeThrough(TomBool value);
        TomBool GetSubscript();
        void SetSubscript(TomBool value);
        TomBool GetSuperscript();
        void SetSuperscript(TomBool value);
        TomUnderline GetUnderline();
        void SetUnderline(TomUnderline value);
        int GetWeight();
        void SetWeight(int value);
    }
    #endregion ITextFontNative

    #region ITextParaNative
    [GeneratedComInterface, Guid("8CC497C4-A1DF-11CE-8098-00AA0047BE5D")]
    internal partial interface ITextParaNative : IDispatchSlots
    {
        void Placeholder_GetDuplicate();
        void Placeholder_SetDuplicate();
        void Placeholder_CanChange();
        void Placeholder_IsEqual();
        void Placeholder_Reset();
        void Placeholder_GetStyle();
        void Placeholder_SetStyle();
        TomAlignment GetAlignment();
        void SetAlignment(TomAlignment value);
        void Placeholder_GetHyphenation();
        void Placeholder_SetHyphenation();
        float GetFirstLineIndent();
        void Placeholder_GetKeepTogether();
        void Placeholder_SetKeepTogether();
        void Placeholder_GetKeepWithNext();
        void Placeholder_SetKeepWithNext();
        float GetLeftIndent();
        void Placeholder_GetLineSpacing();
        void Placeholder_GetLineSpacingRule();
        void Placeholder_GetListAlignment();
        void Placeholder_SetListAlignment();
        void Placeholder_GetListLevelIndex();
        void Placeholder_SetListLevelIndex();
        void Placeholder_GetListStart();
        void Placeholder_SetListStart();
        void Placeholder_GetListTab();
        void Placeholder_SetListTab();
        TomListType GetListType();
        void SetListType(TomListType value);
        void Placeholder_GetNoLineNumber();
        void Placeholder_SetNoLineNumber();
        void Placeholder_GetPageBreakBefore();
        void Placeholder_SetPageBreakBefore();
        float GetRightIndent();
        void SetRightIndent(float value);
        void Placeholder_SetIndents();
        void Placeholder_SetLineSpacing();
        void Placeholder_GetSpaceAfter();
        void Placeholder_SetSpaceAfter();
        void Placeholder_GetSpaceBefore();
        void Placeholder_SetSpaceBefore();
        void Placeholder_GetWidowControl();
        void Placeholder_SetWidowControl();
        int GetTabCount();
        void Placeholder_AddTab();
        void Placeholder_ClearAllTabs();
        void Placeholder_DeleteTab();
        //GetTab([in]long iTab,[out]float *ptbPos,[out]long *ptbAlign,[out]long *ptbLeader)
        void GetTab(int iTab, out float tbPos, out TomAlignment tbAlign, out TomLeader tbLeader);
    }
    #endregion ITextParaNative

    //------------------------------------------------------
    //
    //  Property based interfaces used by the proxies
    //
    //------------------------------------------------------

    #region ITextDocument
    internal interface ITextDocument
    {
        ITextSelection Selection { get; }
        ITextRange Range(int cp1, int cp2);
        ITextRange RangeFromPoint(int x, int y);
    }
    #endregion ITextDocument

    #region ITextRange
    internal interface ITextRange
    {
        string Text { get; }
        ITextRange GetDuplicate();
        int Start { get; set; }
        int End { get; set; }
        ITextFont Font { get; set; }
        ITextPara Para { get; set; }
        int StoryLength { get; }
        TomStory StoryType { get; }
        void Collapse(TomStartEnd bStart);
        int Expand(TomUnit unit);
        void SetRange(int cp1, int cp2);
        TomBool InRange(ITextRange range);
        TomBool IsEqual(ITextRange range);
        void Select();
        int StartOf(int type, int extend);
        int EndOf(TomUnit unit, TomExtend extend);
        int Move(TomUnit unit, int count);
        int MoveStart(TomUnit unit, int count);
        int MoveEnd(TomUnit unit, int count);
        int FindText(string bstr, int count, TomMatch flags);
        int FindTextStart(string bstr, int count, TomMatch flags);
        int FindTextEnd(string bstr, int count, TomMatch flags);
        int GetPoint(TomGetPoint type, out int px, out int py);
        void ScrollIntoView(TomStartEnd scrollvalue);
        int GetEmbeddedObject(out object ppObj);
    }
    #endregion ITextRange

    #region ITextSelection
    internal interface ITextSelection : ITextRange
    {
        TomSelectionFlags Flags { get; set; }
    }
    #endregion ITextSelection

    #region ITextFont
    internal interface ITextFont
    {
        TomBool AllCaps { get; set; }
        TomAnimation Animation { get; set; }
        int BackColor { get; set; }
        TomBool Emboss { get; set; }
        int ForeColor { get; set; }
        TomBool Hidden { get; set; }
        TomBool Engrave { get; set; }
        TomBool Italic { get; set; }
        string Name { get; set; }
        TomBool Outline { get; set; }
        TomBool Protected { get; set; }
        TomBool Shadow { get; set; }
        float Size { get; set; }
        TomBool SmallCaps { get; set; }
        TomBool StrikeThrough { get; set; }
        TomBool Subscript { get; set; }
        TomBool Superscript { get; set; }
        TomUnderline Underline { get; set; }
        int Weight { get; set; }
    }
    #endregion ITextFont

    #region ITextPara
    internal interface ITextPara
    {
        TomAlignment Alignment { get; set; }
        float FirstLineIndent { get; }
        float LeftIndent { get; }
        TomListType ListType { get; set; }
        float RightIndent { get; set; }
        int TabCount { get; }
        void GetTab(int iTab, out float tbPos, out TomAlignment tbAlign, out TomLeader tbLeader);
    }
    #endregion ITextPara

    //------------------------------------------------------
    //
    //  Wrappers: the property based interfaces over the native COM interfaces
    //
    //------------------------------------------------------

    #region Wrappers

    internal sealed class TomTextDocument : ITextDocument
    {
        internal TomTextDocument(ITextDocumentNative native)
        {
            _native = native;
        }

        // Wraps the IDispatch pointer richedit handed out (taking over the reference to it) as an ITextDocument,
        // or returns null if the object does not implement ITextDocument.
        internal static ITextDocument FromUnknown(IntPtr unknown)
        {
            object obj = TomInterop.WrapUnknown(unknown);
            ITextDocumentNative native = obj as ITextDocumentNative;
            return native == null ? null : new TomTextDocument(native);
        }

        public ITextSelection Selection
        {
            get
            {
                ITextSelectionNative selection = _native.GetSelection();
                return selection == null ? null : new TomTextSelection(selection);
            }
        }

        public ITextRange Range(int cp1, int cp2)
        {
            return TomTextRange.Wrap(_native.Range(cp1, cp2));
        }

        public ITextRange RangeFromPoint(int x, int y)
        {
            return TomTextRange.Wrap(_native.RangeFromPoint(x, y));
        }

        private readonly ITextDocumentNative _native;
    }

    internal class TomTextRange : ITextRange
    {
        internal TomTextRange(ITextRangeNative native)
        {
            Native = native;
        }

        internal static ITextRange Wrap(ITextRangeNative native)
        {
            return native == null ? null : new TomTextRange(native);
        }

        private static ITextRangeNative Unwrap(ITextRange range)
        {
            return range == null ? null : ((TomTextRange)range).Native;
        }

        internal ITextRangeNative Native { get; }

        public string Text => Native.GetText();
        public ITextRange GetDuplicate() => Wrap(Native.GetDuplicate());
        public int Start { get => Native.GetStart(); set => Native.SetStart(value); }
        public int End { get => Native.GetEnd(); set => Native.SetEnd(value); }

        public ITextFont Font
        {
            get
            {
                ITextFontNative font = Native.GetFont();
                return font == null ? null : new TomTextFont(font);
            }
            set => Native.SetFont(((TomTextFont)value)?.Native);
        }

        public ITextPara Para
        {
            get
            {
                ITextParaNative para = Native.GetPara();
                return para == null ? null : new TomTextPara(para);
            }
            set => Native.SetPara(((TomTextPara)value)?.Native);
        }

        public int StoryLength => Native.GetStoryLength();
        public TomStory StoryType => Native.GetStoryType();
        public void Collapse(TomStartEnd bStart) => Native.Collapse(bStart);
        public int Expand(TomUnit unit) => Native.Expand(unit);
        public void SetRange(int cp1, int cp2) => Native.SetRange(cp1, cp2);
        public TomBool InRange(ITextRange range) => Native.InRange(Unwrap(range));
        public TomBool IsEqual(ITextRange range) => Native.IsEqual(Unwrap(range));
        public void Select() => Native.Select();
        public int StartOf(int type, int extend) => Native.StartOf(type, extend);
        public int EndOf(TomUnit unit, TomExtend extend) => Native.EndOf(unit, extend);
        public int Move(TomUnit unit, int count) => Native.Move(unit, count);
        public int MoveStart(TomUnit unit, int count) => Native.MoveStart(unit, count);
        public int MoveEnd(TomUnit unit, int count) => Native.MoveEnd(unit, count);
        public int FindText(string bstr, int count, TomMatch flags) => Native.FindText(bstr, count, flags);
        public int FindTextStart(string bstr, int count, TomMatch flags) => Native.FindTextStart(bstr, count, flags);
        public int FindTextEnd(string bstr, int count, TomMatch flags) => Native.FindTextEnd(bstr, count, flags);
        public int GetPoint(TomGetPoint type, out int px, out int py) => Native.GetPoint(type, out px, out py);
        public void ScrollIntoView(TomStartEnd scrollvalue) => Native.ScrollIntoView(scrollvalue);

        public int GetEmbeddedObject(out object ppObj)
        {
            int hr = Native.GetEmbeddedObject(out IntPtr unknown);
            ppObj = unknown == IntPtr.Zero ? null : TomInterop.WrapUnknown(unknown);
            return hr;
        }
    }

    internal sealed class TomTextSelection : TomTextRange, ITextSelection
    {
        internal TomTextSelection(ITextSelectionNative native) : base(native)
        {
            _selection = native;
        }

        public TomSelectionFlags Flags { get => _selection.GetFlags(); set => _selection.SetFlags(value); }

        private readonly ITextSelectionNative _selection;
    }

    internal sealed class TomTextFont : ITextFont
    {
        internal TomTextFont(ITextFontNative native)
        {
            Native = native;
        }

        internal ITextFontNative Native { get; }

        public TomBool AllCaps { get => Native.GetAllCaps(); set => Native.SetAllCaps(value); }
        public TomAnimation Animation { get => Native.GetAnimation(); set => Native.SetAnimation(value); }
        public int BackColor { get => Native.GetBackColor(); set => Native.SetBackColor(value); }
        public TomBool Emboss { get => Native.GetEmboss(); set => Native.SetEmboss(value); }
        public int ForeColor { get => Native.GetForeColor(); set => Native.SetForeColor(value); }
        public TomBool Hidden { get => Native.GetHidden(); set => Native.SetHidden(value); }
        public TomBool Engrave { get => Native.GetEngrave(); set => Native.SetEngrave(value); }
        public TomBool Italic { get => Native.GetItalic(); set => Native.SetItalic(value); }
        public string Name { get => Native.GetName(); set => Native.SetName(value); }
        public TomBool Outline { get => Native.GetOutline(); set => Native.SetOutline(value); }
        public TomBool Protected { get => Native.GetProtected(); set => Native.SetProtected(value); }
        public TomBool Shadow { get => Native.GetShadow(); set => Native.SetShadow(value); }
        public float Size { get => Native.GetSize(); set => Native.SetSize(value); }
        public TomBool SmallCaps { get => Native.GetSmallCaps(); set => Native.SetSmallCaps(value); }
        public TomBool StrikeThrough { get => Native.GetStrikeThrough(); set => Native.SetStrikeThrough(value); }
        public TomBool Subscript { get => Native.GetSubscript(); set => Native.SetSubscript(value); }
        public TomBool Superscript { get => Native.GetSuperscript(); set => Native.SetSuperscript(value); }
        public TomUnderline Underline { get => Native.GetUnderline(); set => Native.SetUnderline(value); }
        public int Weight { get => Native.GetWeight(); set => Native.SetWeight(value); }
    }

    internal sealed class TomTextPara : ITextPara
    {
        internal TomTextPara(ITextParaNative native)
        {
            Native = native;
        }

        internal ITextParaNative Native { get; }

        public TomAlignment Alignment { get => Native.GetAlignment(); set => Native.SetAlignment(value); }
        public float FirstLineIndent => Native.GetFirstLineIndent();
        public float LeftIndent => Native.GetLeftIndent();
        public TomListType ListType { get => Native.GetListType(); set => Native.SetListType(value); }
        public float RightIndent { get => Native.GetRightIndent(); set => Native.SetRightIndent(value); }
        public int TabCount => Native.GetTabCount();
        public void GetTab(int iTab, out float tbPos, out TomAlignment tbAlign, out TomLeader tbLeader) => Native.GetTab(iTab, out tbPos, out tbAlign, out tbLeader);
    }

    // Wraps raw interface pointers as source-generated COM objects (this assembly has no access to WindowsBase's
    // MS.Internal.Interop.ComObjects, so it uses its own copy of the wrapper).
    internal static class TomInterop
    {
        private static readonly StrategyBasedComWrappers s_wrappers = new();

        // Takes over the caller's reference to the interface pointer. The result can be cast to any generated COM
        // interface the native object supports (the cast does the QueryInterface).
        internal static object WrapUnknown(IntPtr unknown)
        {
            try
            {
                return s_wrappers.GetOrCreateObjectForComInstance(unknown, CreateObjectFlags.UniqueInstance);
            }
            finally
            {
                Marshal.Release(unknown);
            }
        }
    }

    #endregion Wrappers

    //------------------------------------------------------
    //
    //  Tom constants
    //
    //------------------------------------------------------

    #region TomConstants

    internal enum TomAlignment : int
    {
        tomUndefined = -9999999,
        tomAlignLeft = 0,
        tomAlignCenter = 1,
        tomAlignRight = 2,
        tomAlignJustify = 3,
        tomAlignDecimal = 3,
        tomAlignBar = 4,
    }

    internal enum TomAnimation : int
    {
        tomUndefined = -9999999,
        tomNoAnimation = 0, 
        tomLasVegasLights = 1, 
        tomBlinkingBackground = 2, 
        tomSparkleText = 3, 
        tomMarchingBlackAnts = 4, 
        tomMarchingRedAnts = 5, 
        tomShimmer = 6, 
    }

    internal enum TomBool : int
    {
        tomUndefined = -9999999,
        tomTrue = -1,
        tomFalse = 0,
    }

    // miscellaneous integer constants
    internal enum TomConst : int
    {
        tomUndefined = -9999999,
        tomAutocolor = -9999997,
    }

    internal enum TomExtend : int
    {
        tomMove = 0,
        tomExtend = 1,
    }

    [Flags]
    internal enum TomGetPoint : int
    {
        //TA_LEFT = 0
        //TA_TOP = 0
        TA_RIGHT = 2,
        TA_CENTER = 6,
        TA_BOTTOM = 8,
        TA_BASELINE = 24,
        tomStart = 32,
    }

    internal enum TomLeader : int
    {
        tomDots = 1,
        tomDashes = 2,
        tomLines = 3,
    }

    // See ITextPara::GetListType documentation
    [Flags]
    internal enum TomListType : int
    {
        tomUndefined = -9999999,

        tomListNone = 0,
        tomListBullet = 1,
        tomListNumberAsArabic = 2,
        tomListNumberAsLCLetter = 3,
        tomListNumberAsUCLetter = 4,
        tomListNumberAsLCRoman = 5,
        tomListNumberAsUCRoman = 6,
        tomListNumberAsSequence = 7,
        tomListTypeMask = 0xf,

        tomListParentheses = 0x10000,
        tomListPeriod = 0x20000,
        tomListPlain = 0x30000,
        tomListFormatMask = 0xf0000,
    }

    [Flags]
    internal enum TomMatch : int
    {
        tomMatchWord = 2,
        tomMatchCase = 4,
        tomMatchPattern = 8,
    }

    // ITextSelection Flags values
    [Flags]
    internal enum TomSelectionFlags : int
    {
        tomSelStartActive = 1,
        tomSelAtEOL = 2,
        tomSelOvertype = 4,
        tomSelActive = 8,
        tomSelReplace = 16,
    }

    internal enum TomStartEnd : int
    {
        tomStart = 32,
        tomEnd = 0,
    }

    internal enum TomStory : int
    {
        tomUnknownStory = 0,
        tomMainTextStory = 1,
        tomFootnotesStory = 2,
        tomEndnotesStory = 3,
        tomCommentsStory = 4,
        tomTextFrameStory = 5,
        tomEvenPagesHeaderStory = 6,
        tomPrimaryHeaderStory = 7,
        tomEvenPagesFooterStory = 8,
        tomPrimaryFooterStory = 9,
        tomFirstPageHeaderStory = 10,
        tomFirstPageFooterStory = 11,
    }

    internal enum TomUnderline : int
    {
        tomUndefined = -9999999,
        tomTrue = -1,
        tomNone = 0,
        tomSingle = 1,
        tomWords = 2,
        tomDouble = 3,
        tomDotted = 4,
        tomDash = 5,
        tomDashDot = 6,
        tomDashDotDot = 7,
        tomWave = 8,
        tomThick = 9,
        tomHair = 10,
    }

    internal enum TomUnit : int
    {
        tomCharacter = 1,
        tomWord = 2,
        tomSentence = 3,
        tomParagraph = 4,
        tomLine = 5,
        tomStory = 6,
        tomScreen = 7,
        tomSection = 8,
        tomColumn = 9,
        tomRow = 10,
        tomWindow = 11,
        tomCell = 12,
        tomCharFormat = 13,
        tomParaFormat = 14,
        tomTable = 15,
        tomObject = 16,
    }

    #endregion TomConstants
}
