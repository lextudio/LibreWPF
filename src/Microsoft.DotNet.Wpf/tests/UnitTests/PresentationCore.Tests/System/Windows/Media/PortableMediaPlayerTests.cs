// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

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

    [Fact(Skip = "The recognizer is a part of Windows.", SkipWhen = nameof(IsWindows))]
    public void GestureRecognizerIsNotAvailableOutsideWindows()
    {
        using var recognizer = new GestureRecognizer();
        Assert.False(recognizer.IsRecognizerAvailable);
        Assert.Throws<InvalidOperationException>(() => recognizer.Recognize(new StrokeCollection()));
    }

    public static bool IsWindows => OperatingSystem.IsWindows();
}
