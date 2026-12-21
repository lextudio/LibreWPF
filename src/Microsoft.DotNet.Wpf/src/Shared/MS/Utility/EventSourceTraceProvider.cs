// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Text;

namespace MS.Utility
{
    /// <summary>
    /// Publishes WPF's own trace events through an <see cref="EventSource"/>, so that dotnet-trace, an
    /// <see cref="EventListener"/> and other EventPipe clients can read them on every platform.
    /// </summary>
    /// <remarks>
    /// Event names, keywords, levels and opcodes are the ones of the ETW manifest. ETW-only PERF levels are
    /// published as Verbose, because EventSource has no level above it. Until a session enables the source,
    /// <see cref="TraceProvider.IsEnabled"/> is false and call sites do no work.
    /// </remarks>
    internal sealed class EventSourceTraceProvider : TraceProvider
    {
        internal const string SourceName = "OpenAvalon-WPF";

        private static readonly EventTrace.Keyword[] s_keywords = Enum.GetValues<EventTrace.Keyword>();
        private static readonly ConcurrentDictionary<EventTrace.Event, string> s_eventNames = new();

        private WpfEventSource _source;

        internal override void Register(Guid providerGuid)
        {
            _source = new WpfEventSource(this);

            // A session that was waiting for the source enables it inside the constructor, before _source is set.
            UpdateEnabledState();
        }

        internal override uint TraceEvent(EventTrace.Event eventID, EventTrace.Keyword keywords, EventTrace.Level level, object eventData)
        {
            return Write(eventID, keywords, level, eventData is null ? "[]" : FormatArguments(new object[] { eventData }));
        }

        internal override uint TraceEvent(EventTrace.Event eventID, EventTrace.Keyword keywords, EventTrace.Level level, params object[] eventPayload)
        {
            return Write(eventID, keywords, level, FormatArguments(eventPayload));
        }

        // Only the ETW encoding in the base class calls this, and both overloads that use it are overridden.
        internal override unsafe uint EventWrite(EventTrace.Event eventID, EventTrace.Keyword keywords, EventTrace.Level level, int argc, EventData* argv)
        {
            return 0;
        }

        private uint Write(EventTrace.Event eventID, EventTrace.Keyword keywords, EventTrace.Level level, string arguments)
        {
            // EventSource reports a session's end before it changes its own state, so the first event after that
            // is what turns the call sites off again. Reading the state anew keeps a session that has just started.
            if (!_source.IsEnabled())
            {
                UpdateEnabledState();
                return 0;
            }

            _source.WriteWpfEvent(
                s_eventNames.GetOrAdd(eventID, static id => id.ToString()),
                (EventKeywords)(long)keywords,
                ToEventLevel(level),
                (EventOpcode)EventTrace.GetOpcodeForEvent(eventID),
                new WpfEventPayload { Id = (int)eventID, Arguments = arguments });
            return 0;
        }

        private void UpdateEnabledState()
        {
            WpfEventSource source = _source;
            if (source is null)
            {
                return;
            }

            EventTrace.Keyword enabledKeywords = 0;
            EventLevel enabledLevel = EventLevel.LogAlways;
            foreach (EventTrace.Keyword keyword in s_keywords)
            {
                for (EventLevel level = EventLevel.Critical; level <= EventLevel.Verbose; level++)
                {
                    if (source.IsEnabled(level, (EventKeywords)(long)keyword))
                    {
                        enabledKeywords |= keyword;
                        enabledLevel = level > enabledLevel ? level : enabledLevel;
                    }
                }
            }

            _keywords = enabledKeywords;
            _level = enabledLevel == EventLevel.Verbose ? EventTrace.Level.PERF_HIGH : (EventTrace.Level)enabledLevel;
            _enabled = enabledKeywords != 0;
        }

        private static EventLevel ToEventLevel(EventTrace.Level level)
            => level > EventTrace.Level.Verbose ? EventLevel.Verbose : (EventLevel)level;

        /// <summary>
        /// Formats the arguments as a JSON array, because each event has its own argument list and the ETW manifest
        /// that names them is not available here.
        /// </summary>
        internal static string FormatArguments(object[] arguments)
        {
            StringBuilder builder = new StringBuilder("[");
            for (int i = 0; i < arguments.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                AppendArgument(builder, arguments[i]);
            }

            return builder.Append(']').ToString();
        }

        private static void AppendArgument(StringBuilder builder, object argument)
        {
            switch (argument)
            {
                case null:
                    builder.Append("null");
                    break;
                case bool value:
                    builder.Append(value ? "true" : "false");
                    break;
                case double value when double.IsFinite(value):
                    builder.Append(value.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case float value when float.IsFinite(value):
                    builder.Append(value.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case int or long or uint or ulong or short or ushort or byte or sbyte or decimal or nint or nuint:
                    builder.Append(((IFormattable)argument).ToString(null, CultureInfo.InvariantCulture));
                    break;
                default:
                    // Includes enums by name, and NaN and the infinities, which JSON numbers cannot express.
                    AppendString(builder, argument is IFormattable formattable
                        ? formattable.ToString(null, CultureInfo.InvariantCulture)
                        : argument.ToString());
                    break;
            }
        }

        private static void AppendString(StringBuilder builder, string value)
        {
            builder.Append('"');
            foreach (char c in value ?? string.Empty)
            {
                if (c is '"' or '\\')
                {
                    builder.Append('\\').Append(c);
                }
                else if (c < ' ' || char.IsSurrogate(c))
                {
                    builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    builder.Append(c);
                }
            }

            builder.Append('"');
        }

        [EventData]
        private struct WpfEventPayload
        {
            public int Id { get; set; }
            public string Arguments { get; set; }
        }

        private sealed class WpfEventSource : EventSource
        {
            private readonly EventSourceTraceProvider _provider;

            internal WpfEventSource(EventSourceTraceProvider provider)
                : base(SourceName, EventSourceSettings.EtwSelfDescribingEventFormat)
            {
                _provider = provider;
            }

            protected override void OnEventCommand(EventCommandEventArgs command)
            {
                // Null while the base constructor runs; Register catches up afterwards.
                _provider?.UpdateEnabledState();
            }

            [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "WpfEventPayload has only an int and a string property, and both are used here.")]
            [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "WpfEventPayload has only an int and a string property.")]
            internal void WriteWpfEvent(string name, EventKeywords keywords, EventLevel level, EventOpcode opcode, WpfEventPayload payload)
            {
                EventSourceOptions options = new EventSourceOptions
                {
                    Keywords = keywords,
                    Level = level,
                    Opcode = opcode,
                    // Begin/End events nest per element; activity tracking would only add cost.
                    ActivityOptions = EventActivityOptions.Disable,
                };
                Write(name, ref options, ref payload);
            }
        }
    }
}
