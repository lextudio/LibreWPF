namespace System.Windows.Media.ProGPU.Platform;

/// <summary>A mouse that knows when the button event it is raising took place.</summary>
internal interface ITimedMouse
{
    /// <summary>The time in the range of <see cref="Environment.TickCount"/>, or null for a release made up here.</summary>
    int? ButtonTime { get; }
}
