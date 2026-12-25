using System;

namespace System.Windows.Media.ProGPU;

/// <summary>Reads a choice made by an environment variable, an AppContext switch or neither.</summary>
internal static class ProGpuWpfFeatureSwitch
{
    /// <summary>The environment value when it is 0, 1, false or true, then the switch, then the default.</summary>
    internal static bool Read(string? environmentValue, bool? appContextSwitch, bool defaultValue) =>
        environmentValue?.Trim() switch
        {
            "1" => true,
            "0" => false,
            { } value when value.Equals("true", StringComparison.OrdinalIgnoreCase) => true,
            { } value when value.Equals("false", StringComparison.OrdinalIgnoreCase) => false,
            _ => appContextSwitch ?? defaultValue
        };
}
