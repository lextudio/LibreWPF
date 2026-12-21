// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;

namespace System.Windows.Media
{
    internal static class PortableMediaContextRenderService
    {
        private static readonly object s_lock = new object();
        private static readonly List<Action<object, TimeSpan>> s_renderRequests = new List<Action<object, TimeSpan>>();

        private static readonly List<Func<(TimeSpan Period, TimeSpan Delay)?>> s_stepSources = new List<Func<(TimeSpan Period, TimeSpan Delay)?>>();

        internal static bool IsEnabled
        {
            get
            {
                lock (s_lock)
                {
                    return s_renderRequests.Count != 0;
                }
            }
        }

        internal static IDisposable Register(Action requestRender)
        {
            ArgumentNullException.ThrowIfNull(requestRender);
            return Register((_, _) => requestRender());
        }

        internal static IDisposable Register(Action<TimeSpan> requestRender)
        {
            ArgumentNullException.ThrowIfNull(requestRender);
            return Register((_, delay) => requestRender(delay));
        }

        internal static IDisposable Register(Action<object, TimeSpan> requestRender)
        {
            ArgumentNullException.ThrowIfNull(requestRender);

            lock (s_lock)
            {
                s_renderRequests.Add(requestRender);
            }

            return new Registration(requestRender);
        }

        internal static IDisposable RegisterStepSource(Func<(TimeSpan Period, TimeSpan Delay)?> nextStep)
        {
            ArgumentNullException.ThrowIfNull(nextStep);
            lock (s_lock)
            {
                s_stepSources.Add(nextStep);
            }

            return new StepRegistration(nextStep);
        }

        /// <summary>
        /// The time until animations should advance again, or null when no window knows. One clock drives the animations of
        /// every window, so it follows the fastest display that is drawn on; each window limits its own frames.
        /// </summary>
        internal static TimeSpan? GetNextStepDelay()
        {
            Func<(TimeSpan Period, TimeSpan Delay)?>[] sources;
            lock (s_lock)
            {
                if (s_stepSources.Count == 0)
                {
                    return null;
                }

                sources = s_stepSources.ToArray();
            }

            (TimeSpan Period, TimeSpan Delay)? fastest = null;
            foreach (Func<(TimeSpan Period, TimeSpan Delay)?> source in sources)
            {
                if (source() is { } step && (fastest == null || step.Period < fastest.Value.Period))
                {
                    fastest = step;
                }
            }

            return fastest?.Delay;
        }

        internal static void RequestRender()
        {
            RequestRender(null, TimeSpan.Zero);
        }

        internal static void RequestRender(TimeSpan delay)
        {
            RequestRender(null, delay);
        }

        internal static void RequestRender(object invalidatedSource)
        {
            RequestRender(invalidatedSource, TimeSpan.Zero);
        }

        internal static void RequestRender(object invalidatedSource, TimeSpan delay)
        {
            if (delay < TimeSpan.Zero)
            {
                delay = TimeSpan.Zero;
            }

            Action<object, TimeSpan>[] renderRequests;
            lock (s_lock)
            {
                if (s_renderRequests.Count == 0)
                {
                    return;
                }

                renderRequests = s_renderRequests.ToArray();
            }

            for (int i = 0; i < renderRequests.Length; i++)
            {
                renderRequests[i](invalidatedSource, delay);
            }
        }

        private sealed class StepRegistration : IDisposable
        {
            private readonly Func<(TimeSpan Period, TimeSpan Delay)?> _nextStep;

            public StepRegistration(Func<(TimeSpan Period, TimeSpan Delay)?> nextStep) => _nextStep = nextStep;

            public void Dispose()
            {
                lock (s_lock)
                {
                    s_stepSources.Remove(_nextStep);
                }
            }
        }

        private sealed class Registration : IDisposable
        {
            private Action<object, TimeSpan> _requestRender;

            public Registration(Action<object, TimeSpan> requestRender)
            {
                _requestRender = requestRender;
            }

            public void Dispose()
            {
                Action<object, TimeSpan> requestRender = _requestRender;
                if (requestRender == null)
                {
                    return;
                }

                _requestRender = null;
                lock (s_lock)
                {
                    s_renderRequests.Remove(requestRender);
                }
            }
        }
    }
}
