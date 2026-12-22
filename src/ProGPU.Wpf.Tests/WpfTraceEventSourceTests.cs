using System.Diagnostics.Tracing;
using System.Text.Json;
using System.Windows.Media.ProGPU;
using MS.Utility;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed class WpfTraceEventSourceTests
{
    private const EventTrace.Keyword Layout = EventTrace.Keyword.KeywordLayout;

    [Fact]
    public void ProviderIsOffUntilASessionEnablesItAndTurnsOffAgainAfterwards()
    {
        var provider = Provider;
        Assert.False(provider.IsEnabled(Layout, EventTrace.Level.Info));

        using (var listener = new RecordingListener())
        {
            listener.Enable(EventSourceTraceProvider.SourceName, EventLevel.Informational, (EventKeywords)(long)Layout);
            Assert.True(provider.IsEnabled(Layout, EventTrace.Level.Info));
            Assert.False(provider.IsEnabled(Layout, EventTrace.Level.Verbose));
            Assert.False(provider.IsEnabled(EventTrace.Keyword.KeywordInput, EventTrace.Level.Info));
        }

        // The first event after the session ends is what notices it.
        provider.TraceEvent(EventTrace.Event.WClientLayoutEnd, Layout, EventTrace.Level.Info);
        Assert.False(provider.IsEnabled(Layout, EventTrace.Level.Info));
    }

    [Fact]
    public void ProviderKeepsTheEventNameIdOpcodeAndTypedArguments()
    {
        var provider = Provider;
        using var listener = new RecordingListener();
        listener.Enable(EventSourceTraceProvider.SourceName, EventLevel.Verbose, EventKeywords.All);
        Assert.True(provider.IsEnabled(Layout, EventTrace.Level.PERF_HIGH));

        provider.TraceEvent(EventTrace.Event.WClientMeasureElementBegin, Layout, EventTrace.Level.Verbose,
            42L, double.PositiveInfinity, 26.5);
        provider.TraceEvent(EventTrace.Event.WClientLayoutBegin, Layout, EventTrace.Level.Info,
            7, EventTrace.LayoutSource.LayoutManager);
        provider.TraceEvent(EventTrace.Event.WClientLayoutEnd, Layout, EventTrace.Level.Info);
        provider.TraceEvent(EventTrace.Event.WClientStringBegin, Layout, EventTrace.Level.PERF_LOW, "a \"b\"\\\n\u4e2d");

        Recorded[] events = listener.Take();
        Assert.Equal(
            ["WClientMeasureElementBegin", "WClientLayoutBegin", "WClientLayoutEnd", "WClientStringBegin"],
            events.Select(e => e.Name));
        Assert.Equal([7008, 7001, 7002, 5], events.Select(e => (int)e.Payload[0]!));
        Assert.Equal(EventOpcode.Start, events[1].Opcode);
        Assert.Equal(EventOpcode.Stop, events[2].Opcode);
        Assert.Equal(EventLevel.Verbose, events[3].Level);

        Assert.Equal("[42,\"Infinity\",26.5]", events[0].Payload[1]);
        Assert.Equal("[7,\"LayoutManager\"]", events[1].Payload[1]);
        Assert.Equal("[]", events[2].Payload[1]);
        Assert.Equal("a \"b\"\\\n\u4e2d",
            JsonSerializer.Deserialize<string[]>((string)events[3].Payload[1]!)![0]);
    }

    [Fact]
    public void WindowsProviderWritesEachEventToTheSidesThatListen()
    {
        var etw = new FakeProvider();
        var eventSource = new FakeProvider();
        var provider = new EtwAndEventSourceTraceProvider(etw, eventSource);
        Assert.False(provider.IsEnabled(Layout, EventTrace.Level.Info));

        eventSource.Enable(Layout, EventTrace.Level.Info);
        Assert.True(provider.IsEnabled(Layout, EventTrace.Level.Info));
        Assert.False(provider.IsEnabled(Layout, EventTrace.Level.Verbose));
        provider.TraceEvent(EventTrace.Event.WClientLayoutBegin, Layout, EventTrace.Level.Info, 7, 8);

        etw.Enable(Layout, EventTrace.Level.Verbose);
        provider.TraceEvent(EventTrace.Event.WClientLayoutEnd, Layout, EventTrace.Level.Info);
        provider.TraceEvent(EventTrace.Event.WClientMeasureElementEnd, Layout, EventTrace.Level.Verbose, 1.5, 2.5);

        Assert.Equal([EventTrace.Event.WClientLayoutBegin, EventTrace.Event.WClientLayoutEnd], eventSource.Written);
        Assert.Equal([EventTrace.Event.WClientLayoutEnd, EventTrace.Event.WClientMeasureElementEnd], etw.Written);
    }

    [Fact]
    public void CompositionStagesWriteMatchedPairsOnlyWhileASessionListens()
    {
        object target = new();
        using (WpfCompositionEventSource.Begin(WpfCompositionEventSource.Stage.Render, target)) { }

        using var listener = new RecordingListener();
        listener.Enable("OpenAvalon-WPF-Composition", EventLevel.Informational, (EventKeywords)0x1000);
        foreach (WpfCompositionEventSource.Stage stage in Enum.GetValues<WpfCompositionEventSource.Stage>())
        {
            using (WpfCompositionEventSource.Begin(stage, target)) { }
        }

        Recorded[] events = listener.Take();
        Assert.Equal([11027, 11028, 11030, 11031, 11032, 11033, 11034, 11035], events.Select(e => e.Id));
        Assert.All(events, e => Assert.Equal(events[0].Payload[0], e.Payload[0]));
        Assert.True((long)events[7].Payload[1]! >= (long)events[6].Payload[1]!);
    }

    [Fact]
    public void APresentedFrameNamesTheRefreshItIsForAndASkippedOneItsWindow()
    {
        object target = new(), display = new();
        WpfCompositionEventSource.WriteFrameSkipped(target);

        using var listener = new RecordingListener();
        listener.Enable("OpenAvalon-WPF-Composition", EventLevel.Informational, (EventKeywords)0x1000);
        using (WpfCompositionEventSource.Begin(WpfCompositionEventSource.Stage.Present, target)) { }
        WpfCompositionEventSource.WriteFrameRefresh(target, display, 8_333_333, 42);
        WpfCompositionEventSource.WriteFrameSkipped(target);

        Recorded[] events = listener.Take();
        Assert.Equal([11034, 11035, 20001, 20002], events.Select(e => e.Id));
        Assert.All(events, e => Assert.Equal(events[0].Payload[0], e.Payload[0]));
        Assert.NotEqual(events[2].Payload[0], events[2].Payload[1]);
        Assert.Equal(new object?[] { 8_333_333L, 42L }, events[2].Payload[2..]);
    }

    [Fact]
    public void CompositionEventSourceManifestIsValid()
    {
        Assert.NotNull(EventSource.GenerateManifest(
            typeof(WpfCompositionEventSource), "ProGPU.Wpf", EventManifestOptions.Strict));
    }

    // EventTrace owns the process's single instance of the source, as WindowsBase does in an application.
    private static TraceProvider Provider => EventTrace.EventProvider;

    private sealed class FakeProvider : TraceProvider
    {
        public List<EventTrace.Event> Written { get; } = [];

        public void Enable(EventTrace.Keyword keywords, EventTrace.Level level) =>
            (_enabled, _keywords, _level) = (true, keywords, level);

        internal override void Register(Guid providerGuid) { }

        internal override unsafe uint EventWrite(
            EventTrace.Event eventID, EventTrace.Keyword keywords, EventTrace.Level level, int argc, EventData* argv)
        {
            Written.Add(eventID);
            return 0;
        }
    }

    private sealed record Recorded(int Id, string Name, EventLevel Level, EventOpcode Opcode, object?[] Payload);

    private sealed class RecordingListener : EventListener
    {
        private readonly List<Recorded> _events = [];
        private readonly int _thread = Environment.CurrentManagedThreadId;

        public void Enable(string source, EventLevel level, EventKeywords keywords) =>
            EnableEvents(EventSource.GetSources().Single(s => s.Name == source), level, keywords);

        public Recorded[] Take() => [.. _events];

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (Environment.CurrentManagedThreadId == _thread)
            {
                _events.Add(new(e.EventId, e.EventName!, e.Level, e.Opcode, [.. e.Payload!]));
            }
        }
    }
}
