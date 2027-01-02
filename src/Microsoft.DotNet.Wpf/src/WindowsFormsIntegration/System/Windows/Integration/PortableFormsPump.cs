// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;
using LibreWinForms.Platform;

using SWF = System.Windows.Forms;

namespace System.Windows.Forms.Integration
{
    /// <summary>
    /// Gives the portable Windows Forms its turns while WPF runs the loop of the thread.
    /// </summary>
    /// <remarks>
    /// Microsoft's Windows Forms posts its work (BeginInvoke, Form.Shown, its timers) to the Win32 thread queue that WPF's
    /// dispatcher pumps. The portable Windows Forms, which this assembly uses on every system including Windows, keeps that work
    /// and its windows' painting in its own dispatcher, which only Application.Run or DoEvents pumps. It announces here when it
    /// has something to do; a timer covers its own timers and, while it has a window of its own, the events of that window.
    /// The turns run at input priority, so Windows Forms stays responsive and below rendering.
    /// </remarks>
    internal sealed class PortableFormsPump
    {
        // For a platform that announces nothing.
        private const int PollIntervalMilliseconds = 16;

        private readonly Dispatcher _wpf = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer _timer;
        private int _isRequested;
        private bool _followsModality;

        private PortableFormsPump()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Input, _wpf);
            _timer.Tick += (_, _) => Turn();
        }

        private static ILibreHostedDispatcherProvider Forms =>
            LibrePlatform.IsRegistered ? LibrePlatform.Current.ThreadDispatchers as ILibreHostedDispatcherProvider : null;

        /// <summary>Starts the turns on the calling thread. They end with its WPF dispatcher.</summary>
        internal static void Start()
        {
            PortableFormsPump pump = new();
            if (Forms is { } forms)
            {
                pump.FollowModality();
                forms.SetHost(pump.Request);
                pump._wpf.ShutdownFinished += (_, _) => forms.SetHost(null);
            }

            pump.Arm();
        }

        // Any thread.
        private void Request()
        {
            if (Interlocked.Exchange(ref _isRequested, 1) == 0)
            {
                _wpf.BeginInvoke(DispatcherPriority.Input, new Action(Turn));
            }
        }

        private void Turn()
        {
            // Before the turn: what it posts asks for another one.
            Interlocked.Exchange(ref _isRequested, 0);
            try
            {
                if (Forms?.NeedsHostTurn() != false)
                {
                    // A Forms callback can open a nested WPF loop (ShowDialog, MessageBox), which must keep pumping Forms.
                    // A nested turn does what DoEvents inside a Forms handler does.
                    Arm();
                    FollowModality();
                    SWF.Application.DoEvents();
                }
            }
            catch (Exception error)
            {
                // Report it as WPF reports its own (DispatcherUnhandledException) without stopping the pump.
                ExceptionDispatchInfo captured = ExceptionDispatchInfo.Capture(error);
                _wpf.BeginInvoke(DispatcherPriority.Send, new Action(captured.Throw));
            }
            finally
            {
                Arm();
            }
        }

        // Needs the platform, which a program can register after the first host.
        private void FollowModality()
        {
            if (!_followsModality)
            {
                _followsModality = true;
                PortableFormsModality.Follow();
            }
        }

        private void Arm()
        {
            _timer.Stop();
            int wait = Forms?.HostWaitTime ?? PollIntervalMilliseconds;
            if (wait != Timeout.Infinite)
            {
                _timer.Interval = TimeSpan.FromMilliseconds(wait);
                _timer.Start();
            }
        }
    }
}
