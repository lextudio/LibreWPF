// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media
{
    /// <summary>
    /// Takes the place of the native media player for <see cref="MediaPlayerState"/>, with the same rules: a speed of 0 means paused, the speed stays when
    /// another source is opened, and media that has ended stays at its end until its position is set. It plays sound only.
    /// </summary>
    internal sealed class PortableMediaPlayback
    {
        private readonly MediaEventsHelper _events;
        private readonly DispatcherTimer _timer;
        private IPortableAudioPlayback _playback;
        private double _speedRatio;
        private bool _hasEnded;

        internal PortableMediaPlayback(MediaEventsHelper events, Dispatcher dispatcher)
        {
            _events = events;
            _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(30) };
            _timer.Tick += (_, _) => OnTick();
        }

        internal bool IsOpen => _playback != null;

        internal TimeSpan Duration => _playback?.Duration ?? TimeSpan.Zero;

        internal TimeSpan Position
        {
            get => _playback == null ? TimeSpan.Zero : _hasEnded ? _playback.Duration : _playback.Position;
            set
            {
                if (_playback != null)
                {
                    // At the end nothing is left to play, but the end is reported again.
                    _playback.Position = value;
                    _hasEnded = false;
                    if (value >= _playback.Duration)
                    {
                        End();
                    }
                    else
                    {
                        Update();
                    }
                }
            }
        }

        internal double SpeedRatio
        {
            set
            {
                _speedRatio = value;
                Update();
            }
        }

        internal double Volume
        {
            set => _playback?.Volume = value;
        }

        internal double Balance
        {
            set => _playback?.Balance = value;
        }

        /// <summary>Closes the current media and opens <paramref name="path"/>, unless it is null. Reports the result with an event.</summary>
        internal void Open(string path, double volume, double balance)
        {
            Release();
            if (path == null)
            {
                return;
            }

            try
            {
                if (!PortableWpfServiceRegistry.TryGetAudioPlayback(out IPortableAudioPlaybackService service))
                {
                    throw new NotSupportedException("Media playback is not available with the portable media backend on this system.");
                }

                _playback = service.Open(path);
                _playback.Volume = volume;
                _playback.Balance = balance;
                _events.RaiseMediaOpened();
                Update();
            }
            catch (InvalidDataException exception)
            {
                Fail(new FileFormatException(null, exception.Message, exception)); // the type that WPF reports
            }
            catch (Exception exception) when (!MS.Internal.CriticalExceptions.IsCriticalException(exception))
            {
                Fail(exception);
            }
        }

        internal void Close()
        {
            Release();
            _speedRatio = 0;
        }

        private void Release()
        {
            _timer.Stop();
            _hasEnded = false;
            IPortableAudioPlayback playback = _playback;
            _playback = null;
            playback?.Dispose();
        }

        internal void Fail(Exception exception)
        {
            Close();
            _events.RaiseMediaFailed(exception);
        }

        private void Update()
        {
            if (_playback == null || _hasEnded)
            {
                return;
            }

            if (_speedRatio > 0)
            {
                _playback.SpeedRatio = _speedRatio;
                if (!_playback.IsPlaying)
                {
                    try
                    {
                        _playback.Play();
                    }
                    catch (InvalidOperationException exception)
                    {
                        Fail(exception); // for example, there is no sound device
                        return;
                    }
                }

                _timer.Start();
            }
            else
            {
                _timer.Stop();
                _playback.Pause();
            }
        }

        private void OnTick()
        {
            if (_playback == null || !_playback.IsPlaying)
            {
                End();
            }
        }

        private void End()
        {
            _timer.Stop();
            if (_playback != null)
            {
                _playback.Pause();
                _hasEnded = true;
                if (_speedRatio > 0)
                {
                    _events.RaiseMediaEnded();
                }
            }
        }
    }
}
