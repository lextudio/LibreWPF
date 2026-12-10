// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media
{
    /// <summary>
    /// Takes the place of the native media player for <see cref="MediaPlayerState"/>, with the same rules: a speed of 0 means paused, the speed stays when
    /// another source is opened, media that has ended stays at its end until its position is set, and while a video is paused a new position shows its
    /// picture only with <see cref="ScrubbingEnabled"/>.
    /// </summary>
    internal sealed class PortableMediaPlayback
    {
        private readonly MediaEventsHelper _events;
        private readonly DispatcherTimer _timer;
        private IPortableAudioPlayback _playback;
        private double _speedRatio;
        private bool _hasEnded;
        private bool _scrubbingEnabled;
        private long _scrubbingEnd;

        internal PortableMediaPlayback(MediaEventsHelper events, Dispatcher dispatcher)
        {
            _events = events;
            _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(30) };
            _timer.Tick += (_, _) => OnTick();
        }

        /// <summary>The video has another picture, or none any more.</summary>
        internal event EventHandler FrameChanged;

        internal bool IsOpen => _playback != null;

        internal bool HasAudio => Video?.HasAudio ?? IsOpen;

        /// <summary>The opened media if it has pictures.</summary>
        internal IPortableVideoPlayback Video => _playback as IPortableVideoPlayback;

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

        internal bool ScrubbingEnabled
        {
            set
            {
                _scrubbingEnabled = value;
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
                _timer.Interval = TimeSpan.FromMilliseconds(Video == null ? 30 : 15); // also the pace of the pictures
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
            _scrubbingEnabled = false;
        }

        private void Release()
        {
            _timer.Stop();
            _hasEnded = false;
            IPortableAudioPlayback playback = _playback;
            _playback = null;
            playback?.Dispose();
            if (playback is IPortableVideoPlayback)
            {
                FrameChanged?.Invoke(this, EventArgs.Empty);
            }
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
                _playback.Pause();
                Scrub();
            }
        }

        private void OnTick()
        {
            if (Video?.UpdateFrame() == true)
            {
                FrameChanged?.Invoke(this, EventArgs.Empty);
            }

            if (_hasEnded || _speedRatio <= 0)
            {
                if (Environment.TickCount64 > _scrubbingEnd)
                {
                    _timer.Stop();
                }
            }
            else if (_playback == null || !_playback.IsPlaying)
            {
                End();
            }
        }

        // The picture of the new position is decoded in the background. It is there within this time.
        private void Scrub()
        {
            _timer.Stop();
            if (_scrubbingEnabled && Video != null)
            {
                _scrubbingEnd = Environment.TickCount64 + 2000;
                _timer.Start();
            }
        }

        private void End()
        {
            _timer.Stop();
            if (_playback != null)
            {
                _playback.Pause();
                _hasEnded = true;
                Scrub();
                if (_speedRatio > 0)
                {
                    _events.RaiseMediaEnded();
                }
            }
        }
    }
}
