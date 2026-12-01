// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using ISpellChecker = System.Windows.Documents.MsSpellCheckLib.RCW.ISpellChecker;
using ISpellCheckerChangedEventHandler = System.Windows.Documents.MsSpellCheckLib.RCW.ISpellCheckerChangedEventHandler;

//
// Description: An implementation of ISpellCheckerChangedEventHandler
//              that is exposed by MsSpellCheckLib.RCW. 
//
//              An instance of SpellCheckerChangedEventHandler can be used 
//              to register with an ISpellChecker instance for receiving change 
//              callbacks and propagating it to managed listeners. 
//

namespace System.Windows.Documents
{
    namespace MsSpellCheckLib
    {
        internal partial class SpellChecker
        {
            /// <summary>
            /// Implements RCW.ISpellCheckerChangedEventHandler
            /// </summary>
            [GeneratedComClass]
            private partial class SpellCheckerChangedEventHandler : ISpellCheckerChangedEventHandler
            {
                #region Fields 

                private SpellCheckerChangedEventArgs _eventArgs;
                private SpellChecker _spellChecker;

                #endregion // Fields

                internal SpellCheckerChangedEventHandler(SpellChecker spellChecker)
                {
                    _spellChecker = spellChecker;
                    _eventArgs = new SpellCheckerChangedEventArgs(_spellChecker);
                }

                #region ISpellCheckerChangedEventHandler methods

                /// <summary>
                /// The spell-checker COM server will call back this method 
                /// when it detects any changes to the spell-checker. Typically, 
                /// this would indicated that the spell-checking needs to be 
                /// re-done (for e.g., a new dictionary is registered).
                /// </summary>
                /// <param name="sender"></param>
                public void Invoke(ISpellChecker sender)
                {
                    if (IsSameComObject(sender, _spellChecker?._speller?.Value))
                    {
                        _spellChecker?.OnChanged(_eventArgs);
                    }
                }

                #endregion // ISpellCheckerChangedEventHandler methods

                /// <summary>
                /// With source-generated COM, the sender can arrive as a different managed wrapper than the one
                /// held by the SpellChecker, so compare COM identity (the IUnknown pointer) rather than references.
                /// </summary>
                private static bool IsSameComObject(object a, object b)
                {
                    if (ReferenceEquals(a, b))
                    {
                        return true;
                    }

                    if (a == null || b == null
                        || !ComWrappers.TryGetComInstance(a, out IntPtr unknownA))
                    {
                        return false;
                    }

                    try
                    {
                        if (!ComWrappers.TryGetComInstance(b, out IntPtr unknownB))
                        {
                            return false;
                        }

                        try
                        {
                            Guid iidUnknown = new Guid("00000000-0000-0000-C000-000000000046");
                            if (Marshal.QueryInterface(unknownA, in iidUnknown, out IntPtr identityA) != 0)
                            {
                                return false;
                            }

                            try
                            {
                                if (Marshal.QueryInterface(unknownB, in iidUnknown, out IntPtr identityB) != 0)
                                {
                                    return false;
                                }

                                Marshal.Release(identityB);
                                return identityA == identityB;
                            }
                            finally
                            {
                                Marshal.Release(identityA);
                            }
                        }
                        finally
                        {
                            Marshal.Release(unknownB);
                        }
                    }
                    finally
                    {
                        Marshal.Release(unknownA);
                    }
                }
            }
        }
    }
}