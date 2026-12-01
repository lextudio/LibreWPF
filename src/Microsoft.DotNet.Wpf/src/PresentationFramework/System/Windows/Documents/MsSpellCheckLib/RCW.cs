// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

//
// Description: Source-generated COM definitions for ISpellChecker and related COM types.
//

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

/// <summary>
/// COM definitions for spellcheck.idl found in Windows SDK, using source-generated COM
/// ([GeneratedComInterface]) so that they work without the built-in COM marshaller (NativeAOT).
/// Properties of the original RCW are exposed as Get* methods, in the same vtable order.
/// </summary>


namespace System.Windows.Documents
{
    namespace MsSpellCheckLib
    {
        internal partial class RCW
        {
            #region WORDLIST_TYPE

            // Types of user custom wordlists
            // Custom wordlists are language-specific
            internal enum WORDLIST_TYPE : int
            {
                WORDLIST_TYPE_IGNORE = 0, // Ignore wordlist - words that should be considered correctly spelled in a single spell checking session
                WORDLIST_TYPE_ADD = 1, // Added words wordlist - words that should be considered correctly spelled - permanent and applies to all clients
                WORDLIST_TYPE_EXCLUDE = 2, // Excluded words wordlist - words that should be considered misspelled - permanent and applies to all clients
                WORDLIST_TYPE_AUTOCORRECT = 3, // Autocorrect wordlit - pairs of words with a word that should be automatically substituted by the other word in the pair - permanent and applies to all clients
            }

            #endregion // WORDLIST_TYPE

            #region CORRECTIVE_ACTION

            // Action that a client should take on a specific spelling error(obtained from ISpellingError::get_CorrectiveAction)
            internal enum CORRECTIVE_ACTION : int
            {
                CORRECTIVE_ACTION_NONE = 0, // None - there's no error
                CORRECTIVE_ACTION_GET_SUGGESTIONS = 1, // GetSuggestions - the client should show a list of suggestions (obtained through ISpellChecker::Suggest) to the user
                CORRECTIVE_ACTION_REPLACE = 2, // Replace - the client should autocorrect the word to the word obtained from ISpellingError::get_Replacement
                CORRECTIVE_ACTION_DELETE = 3, // Delete - the client should delete this word
            }

            #endregion // CORRECTIVE_ACTION

            #region SpellCheckerFactory CLSID

            // CLSID of the SpellCheckerFactory coclass (create with ComObjects.CreateInstance<ISpellCheckerFactory>).
            internal static readonly Guid SpellCheckerFactoryClsid = new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC");

            #endregion // SpellCheckerFactory CLSID

            #region ISpellingError

            // This interface represents a spelling error - you can get information like the range that comprises the error, or the suggestions for that misspelled word
            // Should be implemented by any spell check provider (someone who provides a spell checking engine), and used by clients of spell checking
            // It is obtained through IEnumSpellingError::Next
            [GeneratedComInterface]
            [Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3")]
            internal partial interface ISpellingError
            {
                uint GetStartIndex();

                uint GetLength();

                CORRECTIVE_ACTION GetCorrectiveAction();

                [return: MarshalAs(UnmanagedType.LPWStr)]
                string GetReplacement();
            }

            #endregion //ISpellingError

            #region IEnumSpellingError

            [GeneratedComInterface]
            [Guid("803E3BD4-2828-4410-8290-418D1D73C762")]
            internal partial interface IEnumSpellingError
            {
                ISpellingError Next();
            }

            #endregion // IEnumSpellingError

            #region IEnumString

            [GeneratedComInterface]
            [Guid("00000101-0000-0000-C000-000000000046")]
            internal partial interface IEnumString
            {
                void RemoteNext(uint celt, [MarshalAs(UnmanagedType.LPWStr)] out string rgelt, out uint pceltFetched);

                void Skip(uint celt);

                void Reset();

                void Clone(out IEnumString ppenum);
            }

            #endregion // IEnumString

            #region IOptionDescription

            [GeneratedComInterface]
            [Guid("432E5F85-35CF-4606-A801-6F70277E1D7A")]
            internal partial interface IOptionDescription
            {
                [return: MarshalAs(UnmanagedType.LPWStr)]
                string GetId();

                [return: MarshalAs(UnmanagedType.LPWStr)]
                string GetHeading();

                [return: MarshalAs(UnmanagedType.LPWStr)]
                string GetDescription();

                IEnumString GetLabels();
            }

            #endregion // IOptionDescription

            #region ISpellCheckerChangedEventHandler

            [GeneratedComInterface]
            [Guid("0B83A5B0-792F-4EAB-9799-ACF52C5ED08A")]
            internal partial interface ISpellCheckerChangedEventHandler
            {
                void Invoke(ISpellChecker sender);
            }

            #endregion // #region ISpellCheckerChangedEventHandler

            #region ISpellChecker

            [GeneratedComInterface]
            [Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B")]
            internal partial interface ISpellChecker
            {
                [return: MarshalAs(UnmanagedType.LPWStr)]
                string GetLanguageTag();

                IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);

                IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);

                void Add([MarshalAs(UnmanagedType.LPWStr)] string word);

                void Ignore([MarshalAs(UnmanagedType.LPWStr)] string word);

                void AutoCorrect([MarshalAs(UnmanagedType.LPWStr)] string from, [MarshalAs(UnmanagedType.LPWStr)] string to);

                byte GetOptionValue([MarshalAs(UnmanagedType.LPWStr)] string optionId);

                IEnumString GetOptionIds();

                [return: MarshalAs(UnmanagedType.LPWStr)]
                string GetId();

                [return: MarshalAs(UnmanagedType.LPWStr)]
                string GetLocalizedName();

                uint add_SpellCheckerChanged(ISpellCheckerChangedEventHandler handler);

                void remove_SpellCheckerChanged(uint eventCookie);

                IOptionDescription GetOptionDescription([MarshalAs(UnmanagedType.LPWStr)] string optionId);

                IEnumSpellingError ComprehensiveCheck([MarshalAs(UnmanagedType.LPWStr)] string text);
            }

            #endregion // ISpellChecker

            #region ISpellCheckerFactory

            [GeneratedComInterface]
            [Guid("8E018A9D-2415-4677-BF08-794EA61F94BB")]
            internal partial interface ISpellCheckerFactory
            {
                IEnumString GetSupportedLanguages();

                int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag);

                ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
            }

            #endregion // ISpellCheckerFactory

            #region IUserDictionariesRegistrar

            [GeneratedComInterface]
            [Guid("AA176B85-0E12-4844-8E1A-EEF1DA77F586")]
            internal partial interface IUserDictionariesRegistrar
            {
                void RegisterUserDictionary([MarshalAs(UnmanagedType.LPWStr)] string dictionaryPath, [MarshalAs(UnmanagedType.LPWStr)] string languageTag);

                void UnregisterUserDictionary([MarshalAs(UnmanagedType.LPWStr)] string dictionaryPath, [MarshalAs(UnmanagedType.LPWStr)] string languageTag);
            }

            #endregion // IUserDictionariesRegistrar
        }
    }
}
