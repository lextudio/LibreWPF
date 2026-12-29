// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Media;
using MS.Internal.WindowsRuntime.Windows.UI.ViewManagement;


namespace System.Windows;

internal static class AccentColorHelper
{

    #region Internal Methods

    internal static Color GetAccentColor(UISettingsRCW.UIColorType uiColorType = UISettingsRCW.UIColorType.Accent)
    {
        if (!OperatingSystem.IsWindows())
        {
            return GetPortableAccentColor(uiColorType);
        }

        if (UISettings.TryGetColorValue(uiColorType, out Color color))
        {
            return color;
        }

        return _defaultAccentColor;
    }

    private static Color GetPortableAccentColor(UISettingsRCW.UIColorType uiColorType)
    {
        // The shades Windows 11 gives for its default accent color.
        return uiColorType switch
        {
            UISettingsRCW.UIColorType.AccentLight1 => Color.FromRgb(0x00, 0x91, 0xF8),
            UISettingsRCW.UIColorType.AccentLight2 => Color.FromRgb(0x4C, 0xC2, 0xFF),
            UISettingsRCW.UIColorType.AccentLight3 => Color.FromRgb(0x99, 0xEB, 0xFF),
            UISettingsRCW.UIColorType.AccentDark1 => Color.FromRgb(0x00, 0x67, 0xC0),
            UISettingsRCW.UIColorType.AccentDark2 => Color.FromRgb(0x00, 0x3E, 0x92),
            UISettingsRCW.UIColorType.AccentDark3 => Color.FromRgb(0x00, 0x1A, 0x68),
            _ => _defaultAccentColor
        };
    }

    #endregion

    #region Internal Properties

    internal static Color SystemAccentColor
    {
        get
        {
            return GetAccentColor(UISettingsRCW.UIColorType.Accent);
        }
    }

    private static UISettings UISettings
    {
        get
        {
            if (_uiSettings == null)
            {
                _uiSettings = new UISettings();
            }

            return _uiSettings;
        }
    }

    #endregion

    #region Private Fields

    private static readonly Color _defaultAccentColor = Color.FromArgb(0xff, 0x00, 0x78, 0xd4);

    private static UISettings _uiSettings = null;

    #endregion
}
