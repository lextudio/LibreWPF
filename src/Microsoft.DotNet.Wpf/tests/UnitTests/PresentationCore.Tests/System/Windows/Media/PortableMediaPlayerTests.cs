// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Threading;
using System.Windows.Ink;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media;

// Without milcore there is neither a media player nor a gesture recognizer. Applications that use them have to keep running.
public class PortableMediaPlayerTests
{
    public static bool IsPortable => PortableWpfRuntime.ConfiguredMediaBackend == PortableWpfMediaBackend.Portable;

    [Fact(Skip = "Requires portable media selected before WPF construction.", SkipUnless = nameof(IsPortable))]
    public void PlayerKeepsItsStateAndReportsThatTheSourceFailed()
    {
        var player = new MediaPlayer();
        Exception? error = null;
        player.MediaFailed += (_, e) => error = e.ErrorException;
        player.Open(null);
        player.Volume = 0.25;
        player.IsMuted = true;
        player.IsMuted = false;
        player.Balance = -2;
        player.SpeedRatio = 2;
        player.ScrubbingEnabled = true;
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Assert.Null(error);

        var source = new Uri("file:///missing.mp4");
        player.Open(source);
        player.Play();
        player.Position = TimeSpan.FromSeconds(3);
        player.Pause();
        player.Stop();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

        Assert.IsType<NotSupportedException>(error);
        Assert.Equal(source, player.Source);
        Assert.Equal(0.25, player.Volume);
        Assert.Equal(-1, player.Balance);
        Assert.Equal(2, player.SpeedRatio);
        Assert.True(player.ScrubbingEnabled);
        Assert.False(player.HasAudio);
        Assert.False(player.HasVideo);
        Assert.False(player.CanPause);
        Assert.Equal(0, player.NaturalVideoWidth);
        Assert.False(player.NaturalDuration.HasTimeSpan);
        player.Close();
        Assert.Null(player.Source);
    }

    [Fact(Skip = "Requires portable media selected before WPF construction.", SkipUnless = nameof(IsPortable))]
    public void PlayerDrivesTheAudioPlayback()
    {
        var service = new AudioService();
        using IDisposable registration = PortableWpfServiceRegistry.RegisterAudioPlayback(service);
        var events = new List<string>();
        var player = new MediaPlayer { Volume = 0.75 };
        player.MediaOpened += (_, _) => events.Add("opened");
        player.MediaEnded += (_, _) => events.Add("ended");
        player.MediaFailed += (_, e) => events.Add(e.ErrorException.Message);
        player.Open(new Uri("file:///a%20sound.wav"));
        Pump();
        Assert.Equal("/a sound.wav", service.Path);
        Assert.Equal(["opened"], events);
        Assert.False(service.IsPlaying);
        Assert.True(player.HasAudio);
        Assert.False(player.HasVideo);
        Assert.True(player.CanPause);
        Assert.Equal(1, player.DownloadProgress);
        Assert.Equal(TimeSpan.FromSeconds(10), player.NaturalDuration.TimeSpan);
        Assert.Equal(0.75, service.Volume);

        player.Play();
        Assert.True(service.IsPlaying);
        player.SpeedRatio = 2;
        Assert.Equal(2, service.SpeedRatio);
        player.IsMuted = true;
        Assert.Equal(0, service.Volume);
        player.IsMuted = false;
        Assert.Equal(0.75, service.Volume);
        player.Balance = -0.5;
        Assert.Equal(-0.5, service.Balance);
        player.Pause();
        Assert.False(service.IsPlaying);
        player.Position = TimeSpan.FromSeconds(4);
        Assert.Equal(TimeSpan.FromSeconds(4), service.Position);
        Assert.False(service.IsPlaying);

        // At its end the sound stays there. Moving it away from the end goes on playing.
        player.Play();
        service.Finish();
        Wait(() => events.Count > 1);
        Assert.Equal(["opened", "ended"], events);
        Assert.Equal(TimeSpan.FromSeconds(10), player.Position);
        player.Play();
        Assert.False(service.IsPlaying);
        player.Position = TimeSpan.Zero;
        Assert.True(service.IsPlaying);

        player.Stop();
        Assert.False(service.IsPlaying);
        player.Close();
        Assert.True(service.IsDisposed);
        Assert.False(player.HasAudio);

        service.Error = new FileNotFoundException("missing");
        player.Open(new Uri("file:///b.wav"));
        player.Open(new Uri("http://localhost/b.wav"));
        Pump();
        Assert.Equal(["opened", "ended", "missing", "The portable media backend plays local files only."], events);
    }

    [Fact(Skip = "Requires portable media selected before WPF construction.", SkipUnless = nameof(IsPortable))]
    public void ClockDrivesTheAudioPlayback()
    {
        var service = new AudioService();
        using IDisposable registration = PortableWpfServiceRegistry.RegisterAudioPlayback(service);
        bool hasEnded = false;
        var player = new MediaPlayer();
        player.MediaEnded += (_, _) => hasEnded = true;
        MediaClock clock = new MediaTimeline(new Uri("file:///a.wav")).CreateClock();
        player.Clock = clock;
        clock.Controller.Begin();
        Wait(() => service.IsPlaying);
        Assert.True(service.IsPlaying);
        clock.Controller.Pause();
        Wait(() => !service.IsPlaying);
        Assert.False(service.IsPlaying);
        clock.Controller.Resume();
        Wait(() => service.IsPlaying);
        service.Finish();
        Wait(() => hasEnded);
        Assert.True(hasEnded);
        player.Clock = null;
        Assert.True(service.IsDisposed);
    }

    [Fact(Skip = "Requires portable media selected before WPF construction.", SkipUnless = nameof(IsPortable))]
    public void PlayerShowsThePicturesOfAVideo()
    {
        var service = new VideoService();
        using IDisposable registration = PortableWpfServiceRegistry.RegisterAudioPlayback(service);
        var player = new MediaPlayer();
        var source = (IPortableMediaPlayerSource)player;
        int changes = 0;
        Assert.True(((IPortableInvalidationSource)player).TrySubscribeInvalidated((sender, _) =>
        {
            Assert.Same(player, sender);
            changes++;
        }, out IDisposable subscription));
        player.Open(new Uri("file:///a.mp4"));
        Pump();
        Assert.True(player.HasVideo);
        Assert.False(player.HasAudio);
        Assert.Equal((320, 240), (player.NaturalVideoWidth, player.NaturalVideoHeight));
        Assert.False(source.TryGetPortableMediaPlayerFrame(out _));

        // While it is paused, a new position is shown only with scrubbing.
        service.HasNewFrame = true;
        player.Pause();
        player.Position = TimeSpan.FromSeconds(1);
        Wait(() => changes != 0, 100);
        Assert.Equal(0, changes);
        player.ScrubbingEnabled = true;
        Wait(() => changes != 0);
        Assert.Equal(1, changes);
        Assert.True(source.TryGetPortableMediaPlayerFrame(out PortableMediaPlayerFrame frame));
        Assert.Same(service, frame.NativeImage);

        player.Play();
        service.HasNewFrame = true;
        Wait(() => changes == 2);
        Assert.Equal(2, changes);

        // Closing takes the picture away.
        player.Close();
        Assert.Equal(3, changes);
        Assert.False(player.HasVideo);
        Assert.Equal(0, player.NaturalVideoWidth);
        Assert.False(source.TryGetPortableMediaPlayerFrame(out _));

        subscription.Dispose();
        player.Open(new Uri("file:///b.mp4"));
        player.Close();
        Assert.Equal(3, changes);
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static void Wait(Func<bool> condition, int milliseconds = 5000)
    {
        long end = Environment.TickCount64 + milliseconds;
        while (!condition() && Environment.TickCount64 < end)
        {
            Thread.Sleep(5);
            MediaContext.From(Dispatcher.CurrentDispatcher).TimeManager.Tick(); // no window renders here
            Pump();
        }
    }

    private sealed class VideoService : IPortableAudioPlaybackService, IPortableVideoPlayback
    {
        private bool _hasFrame;

        public bool HasNewFrame { get; set; }
        public bool HasAudio => false;
        public int NaturalWidth => 320;
        public int NaturalHeight => 240;
        public TimeSpan Duration => TimeSpan.FromSeconds(10);
        public TimeSpan Position { get; set; }
        public bool IsPlaying { get; private set; }
        public double Volume { set { } }
        public double Balance { set { } }
        public double SpeedRatio { set { } }
        public bool UpdateFrame()
        {
            bool isNew = HasNewFrame;
            HasNewFrame = false;
            _hasFrame |= isNew;
            return isNew;
        }

        public bool TryGetPortableMediaPlayerFrame(out PortableMediaPlayerFrame frame)
        {
            frame = new PortableMediaPlayerFrame(320, 240, 1, this);
            return _hasFrame;
        }

        public IPortableAudioPlayback Open(string path) => this;
        public IPortableAudioPlayback Open(ReadOnlySpan<byte> data) => this;
        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Dispose() => _hasFrame = false;
    }

    private sealed class AudioService : IPortableAudioPlaybackService, IPortableAudioPlayback
    {
        public string? Path { get; private set; }
        public Exception? Error { get; set; }
        public bool IsDisposed { get; private set; }
        public TimeSpan Duration => TimeSpan.FromSeconds(10);
        public TimeSpan Position { get; set; }
        public bool IsPlaying { get; private set; }
        public double Volume { get; set; }
        public double Balance { get; set; }
        public double SpeedRatio { get; set; }
        public IPortableAudioPlayback Open(string path)
        {
            Path = path;
            return Error == null ? this : throw Error;
        }

        public IPortableAudioPlayback Open(ReadOnlySpan<byte> data) => this;
        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Dispose() => IsDisposed = true;
        public void Finish()
        {
            IsPlaying = false;
            Position = TimeSpan.Zero;
        }
    }

    [Fact(Skip = "The recognizer is a part of Windows.", SkipWhen = nameof(IsWindows))]
    public void GestureRecognizerIsNotAvailableOutsideWindows()
    {
        using var recognizer = new GestureRecognizer();
        Assert.False(recognizer.IsRecognizerAvailable);
        Assert.Throws<InvalidOperationException>(() => recognizer.Recognize(new StrokeCollection()));
    }

    public static bool IsWindows => OperatingSystem.IsWindows();
}
