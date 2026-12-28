// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Automation;

namespace System.Windows.Controls.Primitives
{
    /// <summary>
    /// The Fluent theme names a few buttons in English for screen readers, and a theme cannot reach the localized
    /// resources. Any other name that a template gives stays.
    /// </summary>
    internal static class TemplateButtonName
    {
        internal static void Localize(DependencyObject button, string english, string localized)
        {
            if (button != null && localized != english && AutomationProperties.GetName(button) == english)
            {
                button.SetCurrentValue(AutomationProperties.NameProperty, localized);
            }
        }
    }
}
