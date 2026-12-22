using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime.CompilerServices;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// The composition events that WPF's native engine (wpfgfx) writes and its managed code does not: names, ids, keywords,
/// level and arguments are the ones in wpf-etw.man, so a trace reads the same as one of WPF on wpfgfx.
/// WPF's managed events are published by <c>OpenAvalon-WPF</c>.
/// </summary>
/// <remarks>
/// Stages: ProcessQueue replays changed visuals into the retained scene, Precompute looks for changed visuals, Render
/// compiles and submits the scene, and Present hands the surface back. Acquiring the surface has no event in WPF; on the
/// managed renderer it is the gap before RenderBegin.
/// FrameRefresh and FrameSkipped are OpenAvalon's own. With WPF's WClientScheduleRender they tell a refresh that should have
/// got a frame from one at which the window had nothing to draw.
/// </remarks>
[EventSource(Name = "OpenAvalon-WPF-Composition")]
internal sealed class WpfCompositionEventSource : EventSource
{
    internal static readonly WpfCompositionEventSource Log = new();

    private const EventKeywords CompositionKeywords = Keywords.KeywordPerf | Keywords.KeywordGraphics;

    private WpfCompositionEventSource()
    {
    }

    internal enum Stage
    {
        ProcessQueue,
        Precompute,
        Render,
        Present,
    }

    /// <summary>Writes the stage's begin event, and its end event on dispose. Does nothing while no session listens.</summary>
    internal static StageScope Begin(Stage stage, object target)
    {
        if (!Log.IsEnabled(EventLevel.Informational, CompositionKeywords))
        {
            return default;
        }

        long id = RuntimeHelpers.GetHashCode(target);
        switch (stage)
        {
            case Stage.ProcessQueue: Log.WClientUceProcessQueueBegin(id); break;
            case Stage.Precompute: Log.WClientUcePrecomputeBegin(id); break;
            case Stage.Render: Log.WClientUceRenderBegin(id); break;
            case Stage.Present: Log.WClientUcePresentBegin(id, Stopwatch.GetTimestamp()); break;
        }

        return new StageScope(stage, id);
    }

    internal readonly struct StageScope(Stage stage, long id) : IDisposable
    {
        private readonly bool _started = true;

        public void Dispose()
        {
            if (!_started)
            {
                return;
            }

            switch (stage)
            {
                case Stage.ProcessQueue: Log.WClientUceProcessQueueEnd(id); break;
                case Stage.Precompute: Log.WClientUcePrecomputeEnd(id); break;
                case Stage.Render: Log.WClientUceRenderEnd(id); break;
                case Stage.Present: Log.WClientUcePresentEnd(id, Stopwatch.GetTimestamp()); break;
            }
        }
    }

    /// <summary>After a present: the display, its refresh period in Stopwatch ticks, and the number of the refresh it is for.</summary>
    [NonEvent]
    internal static void WriteFrameRefresh(object target, object display, long period, long refresh) =>
        Log.FrameRefresh(RuntimeHelpers.GetHashCode(target), RuntimeHelpers.GetHashCode(display), period, refresh);

    /// <summary>A pass that found nothing to draw.</summary>
    [NonEvent]
    internal static void WriteFrameSkipped(object target)
    {
        if (IsListening)
        {
            Log.FrameSkipped(RuntimeHelpers.GetHashCode(target));
        }
    }

    internal static bool IsListening => Log.IsEnabled(EventLevel.Informational, CompositionKeywords);

    [Event(20001, Level = EventLevel.Informational, Keywords = CompositionKeywords)]
    private unsafe void FrameRefresh(long Id, long Display, long Period, long Refresh)
    {
        EventData* data = stackalloc EventData[4];
        data[0] = new EventData { DataPointer = (nint)(&Id), Size = sizeof(long) };
        data[1] = new EventData { DataPointer = (nint)(&Display), Size = sizeof(long) };
        data[2] = new EventData { DataPointer = (nint)(&Period), Size = sizeof(long) };
        data[3] = new EventData { DataPointer = (nint)(&Refresh), Size = sizeof(long) };
        WriteEventCore(20001, 4, data);
    }

    [Event(20002, Level = EventLevel.Informational, Keywords = CompositionKeywords)]
    private void FrameSkipped(long Id) => WriteEvent(20002, Id);

    [Event(11027, Task = Tasks.WClientUceProcessQueue, Opcode = EventOpcode.Start, Level = EventLevel.Informational, Keywords = CompositionKeywords, ActivityOptions = EventActivityOptions.Disable)]
    private void WClientUceProcessQueueBegin(long Id) => WriteEvent(11027, Id);

    [Event(11028, Task = Tasks.WClientUceProcessQueue, Opcode = EventOpcode.Stop, Level = EventLevel.Informational, Keywords = CompositionKeywords, ActivityOptions = EventActivityOptions.Disable)]
    private void WClientUceProcessQueueEnd(long Id) => WriteEvent(11028, Id);

    [Event(11030, Task = Tasks.WClientUcePrecompute, Opcode = EventOpcode.Start, Level = EventLevel.Informational, Keywords = CompositionKeywords, ActivityOptions = EventActivityOptions.Disable)]
    private void WClientUcePrecomputeBegin(long Id) => WriteEvent(11030, Id);

    [Event(11031, Task = Tasks.WClientUcePrecompute, Opcode = EventOpcode.Stop, Level = EventLevel.Informational, Keywords = CompositionKeywords, ActivityOptions = EventActivityOptions.Disable)]
    private void WClientUcePrecomputeEnd(long Id) => WriteEvent(11031, Id);

    [Event(11032, Task = Tasks.WClientUceRender, Opcode = EventOpcode.Start, Level = EventLevel.Informational, Keywords = CompositionKeywords, ActivityOptions = EventActivityOptions.Disable)]
    private void WClientUceRenderBegin(long Id) => WriteEvent(11032, Id);

    [Event(11033, Task = Tasks.WClientUceRender, Opcode = EventOpcode.Stop, Level = EventLevel.Informational, Keywords = CompositionKeywords, ActivityOptions = EventActivityOptions.Disable)]
    private void WClientUceRenderEnd(long Id) => WriteEvent(11033, Id);

    [Event(11034, Task = Tasks.WClientUcePresent, Opcode = EventOpcode.Start, Level = EventLevel.Informational, Keywords = CompositionKeywords, ActivityOptions = EventActivityOptions.Disable)]
    private void WClientUcePresentBegin(long Id, long QPCCurrentTime) => WriteEvent(11034, Id, QPCCurrentTime);

    [Event(11035, Task = Tasks.WClientUcePresent, Opcode = EventOpcode.Stop, Level = EventLevel.Informational, Keywords = CompositionKeywords, ActivityOptions = EventActivityOptions.Disable)]
    private void WClientUcePresentEnd(long Id, long QPCCurrentTime) => WriteEvent(11035, Id, QPCCurrentTime);

    public static class Keywords
    {
        public const EventKeywords KeywordPerf = (EventKeywords)0x2;
        public const EventKeywords KeywordGraphics = (EventKeywords)0x1000;
    }

    public static class Tasks
    {
        public const EventTask WClientUceProcessQueue = (EventTask)13;
        public const EventTask WClientUcePrecompute = (EventTask)14;
        public const EventTask WClientUceRender = (EventTask)15;
        public const EventTask WClientUcePresent = (EventTask)16;
    }
}
