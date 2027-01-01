// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Windows.Threading;

namespace System.Windows.Input
{
    internal sealed class PortableMouseDevice : MouseDevice
    {
        private readonly Dictionary<MouseButton, (PresentationSource Origin, PresentationSource Routed)> _pressedButtons = new();
        private WeakReference<PortablePresentationSource> _nativePointerOrigin;
        private readonly SynchronizeThrottle _synchronizeThrottle = new SynchronizeThrottle(SynchronizeThrottle.MinimumIntervalMilliseconds);
        private DispatcherTimer _deferredSynchronize;
        internal ulong NativePointerRevision { get; private set; }

        // The source that an event without a native packet came through. Capture may have sent it on to another one.
        private readonly WeakReference<PortablePresentationSource> _pointerOrigin = new(null);

        internal void SetPointerOrigin(PortablePresentationSource source) => _pointerOrigin.SetTarget(source);

        internal bool IsPointerOrigin(PortablePresentationSource source) =>
            _pointerOrigin.TryGetTarget(out var origin) && ReferenceEquals(origin, source);

        internal bool IsNativePointerOrigin(PortablePresentationSource source) =>
            _nativePointerOrigin != null && _nativePointerOrigin.TryGetTarget(out var origin) && ReferenceEquals(origin, source);

        internal void RecordPointerPosition(RawMouseInputReport report)
        {
            // Synchronization reuses a position; it is not physical re-entry.
            unchecked { ++NativePointerRevision; }
            if (report._isSynchronize && report.NativePointer == null) return;
            NativePointerOutside = false;
            if (report is PortableMouseInputReport native && native.NativePointer != null)
            {
                if (_nativePointerOrigin == null) _nativePointerOrigin = new(native.OriginSource);
                else _nativePointerOrigin.SetTarget(native.OriginSource);
                _pointerOrigin.SetTarget(null);
            }
            else _nativePointerOrigin?.SetTarget(null);
        }

        /// <summary>
        /// Runs a layout-driven re-hit-test, coalesced. On the portable backend each one is a blocking
        /// GPU readback (about 50 ms measured while the GPU is busy), and an app that updates its
        /// visuals every frame invalidates hit testing every frame, which held the UI thread more
        /// than half busy. It runs at most once per interval, the interval grows with the measured
        /// cost so the duty cycle stays bounded, and one trailing run is always left so a stationary
        /// pointer still learns what ended up under it. Real pointer events are not throttled.
        /// </summary>
        internal void SynchronizeCoalesced()
        {
            if (_synchronizeThrottle.ShouldRunNow(Environment.TickCount64, out int delayMilliseconds))
            {
                // This run is the one the pending trailing run was waiting to stand in for.
                _deferredSynchronize?.Stop();
                _deferredSynchronize = null;
                SynchronizeTimed();
                return;
            }

            if (_deferredSynchronize == null)
            {
                _deferredSynchronize = new DispatcherTimer(
                    TimeSpan.FromMilliseconds(Math.Max(1, delayMilliseconds)),
                    DispatcherPriority.Input,
                    (sender, args) =>
                    {
                        _deferredSynchronize.Stop();
                        _deferredSynchronize = null;
                        SynchronizeTimed();
                    },
                    Dispatcher);
            }
        }

        private void SynchronizeTimed()
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                Synchronize();
            }
            finally
            {
                _synchronizeThrottle.MarkRan(
                    Environment.TickCount64,
                    (long)System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }

        internal void RecordPointerLeave()
        {
            unchecked { ++NativePointerRevision; }
            NativePointerOutside = true;
        }

        internal PortableMouseDevice(InputManager inputManager)
            : base(inputManager)
        {
        }

        internal void SetButtonState(MouseButton button, MouseButtonState buttonState,
            PresentationSource origin, PresentationSource routed)
        {
            VerifyAccess();
            ArgumentNullException.ThrowIfNull(origin);
            ArgumentNullException.ThrowIfNull(routed);
            origin.VerifyAccess();
            routed.VerifyAccess();
            if (button < MouseButton.Left || button > MouseButton.XButton2)
                throw new ArgumentOutOfRangeException(nameof(button));
            if (buttonState != MouseButtonState.Pressed && buttonState != MouseButtonState.Released)
                throw new ArgumentOutOfRangeException(nameof(buttonState));
            ObjectDisposedException.ThrowIf(origin.IsDisposed, origin);
            ObjectDisposedException.ThrowIf(routed.IsDisposed, routed);

            if (buttonState == MouseButtonState.Released)
            {
                // A real up may arrive through another surface after crossing
                // into a popup. It remains authoritative even without a local down.
                _pressedButtons.Remove(button);
            }
            else
            {
                _pressedButtons[button] = (origin, routed);
            }
        }

        internal void ReleaseSourceButtons(PresentationSource source)
        {
            VerifyAccess();
            ArgumentNullException.ThrowIfNull(source);
            source.VerifyAccess();
            // No synthetic mouse-up/click, and no clearing another source's
            // later press. Keep original and capture-routed ownership distinct.
            for (MouseButton button = MouseButton.Left; button <= MouseButton.XButton2; button++)
            {
                if (_pressedButtons.TryGetValue(button, out var owner) &&
                    (ReferenceEquals(owner.Origin, source) || ReferenceEquals(owner.Routed, source)))
                    _pressedButtons.Remove(button);
            }
        }

        internal override MouseButtonState GetButtonStateFromSystem(MouseButton mouseButton)
        {
            return _pressedButtons.ContainsKey(mouseButton)
                ? MouseButtonState.Pressed
                : MouseButtonState.Released;
        }

        /// <summary>Pure decision logic for rate-limiting synthesized hit-test synchronization.</summary>
        internal sealed class SynchronizeThrottle
        {
            internal const int MinimumIntervalMilliseconds = 100;

            // A run may use at most one fifth of the time: the next one waits four times its cost.
            private const int CostMultiplier = 4;

            private readonly int _minimumIntervalMilliseconds;
            private int _intervalMilliseconds;
            private long _lastRunMilliseconds = long.MinValue;

            internal SynchronizeThrottle(int minimumIntervalMilliseconds)
            {
                _minimumIntervalMilliseconds = minimumIntervalMilliseconds;
                _intervalMilliseconds = minimumIntervalMilliseconds;
            }

            internal int IntervalMilliseconds => _intervalMilliseconds;

            /// <summary>True when a run is allowed now; otherwise the delay until one is.</summary>
            internal bool ShouldRunNow(long nowMilliseconds, out int delayMilliseconds)
            {
                long elapsed = nowMilliseconds - _lastRunMilliseconds;
                if (_lastRunMilliseconds == long.MinValue || elapsed >= _intervalMilliseconds)
                {
                    _lastRunMilliseconds = nowMilliseconds;
                    delayMilliseconds = 0;
                    return true;
                }

                delayMilliseconds = (int)(_intervalMilliseconds - elapsed);
                return false;
            }

            /// <summary>Records when a run finished and what it cost, which sets the next interval.</summary>
            internal void MarkRan(long nowMilliseconds, long costMilliseconds)
            {
                _lastRunMilliseconds = nowMilliseconds;
                _intervalMilliseconds = (int)Math.Clamp(costMilliseconds * CostMultiplier, _minimumIntervalMilliseconds, 2000);
            }
        }
    }
}
