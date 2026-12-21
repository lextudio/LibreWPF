// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace MS.Utility
{
    /// <summary>
    /// Windows: writes WPF's trace events to ETW as always, and to the <see cref="EventSourceTraceProvider"/> while a
    /// session listens to that one. ETW events cannot be read inside the process that writes them, and an in-process
    /// tool such as the DevFlow rendering inspector needs the same events on every platform.
    /// </summary>
    internal sealed class EtwAndEventSourceTraceProvider : TraceProvider
    {
        private readonly TraceProvider _etw;
        private readonly TraceProvider _eventSource;

        internal EtwAndEventSourceTraceProvider(TraceProvider etw, TraceProvider eventSource)
        {
            _etw = etw;
            _eventSource = eventSource;
        }

        internal override void Register(Guid providerGuid)
        {
            _etw.Register(providerGuid);
            _eventSource.Register(providerGuid);
        }

        internal override bool IsEnabled(EventTrace.Keyword keyword, EventTrace.Level level)
            => _etw.IsEnabled(keyword, level) || _eventSource.IsEnabled(keyword, level);

        internal override uint TraceEvent(EventTrace.Event eventID, EventTrace.Keyword keywords, EventTrace.Level level, object eventData)
        {
            // The ETW encoder may replace its argument, and callers pass boxed values: write the EventSource first.
            if (_eventSource.IsEnabled(keywords, level))
            {
                _eventSource.TraceEvent(eventID, keywords, level, eventData);
            }

            return _etw.IsEnabled(keywords, level) ? _etw.TraceEvent(eventID, keywords, level, eventData) : 0;
        }

        internal override uint TraceEvent(EventTrace.Event eventID, EventTrace.Keyword keywords, EventTrace.Level level, params object[] eventPayload)
        {
            // As above: the ETW encoder writes into the array.
            if (_eventSource.IsEnabled(keywords, level))
            {
                _eventSource.TraceEvent(eventID, keywords, level, eventPayload);
            }

            return _etw.IsEnabled(keywords, level) ? _etw.TraceEvent(eventID, keywords, level, eventPayload) : 0;
        }

        // Only the ETW encoding in the base class calls this, and both overloads that use it are overridden.
        internal override unsafe uint EventWrite(EventTrace.Event eventID, EventTrace.Keyword keywords, EventTrace.Level level, int argc, EventData* argv)
            => _etw.EventWrite(eventID, keywords, level, argc, argv);
    }
}
