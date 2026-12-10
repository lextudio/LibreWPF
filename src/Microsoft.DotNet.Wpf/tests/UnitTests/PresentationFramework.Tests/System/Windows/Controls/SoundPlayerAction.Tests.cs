// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

namespace System.Windows.Controls;

[Collection("Sequential")]
public sealed class SoundPlayerActionTests
{
    public static bool IsWindows => OperatingSystem.IsWindows();

    [Fact(Skip = "Windows plays the sound with SoundPlayer.", SkipWhen = nameof(IsWindows))]
    public void ASound_IsLoadedAndStartsFromItsBeginning()
    {
        string path = Path.GetTempFileName();
        File.WriteAllBytes(path, [1, 2, 3]);
        try
        {
            OwnDispatcherThread.Run(() =>
            {
                var service = new AudioService();
                using IDisposable registration = PortableWpfServiceRegistry.RegisterAudioPlayback(service);
                using var action = new SoundPlayerAction { Source = new Uri(path) };
                action.Invoke(null); // before the sound is loaded
                Wait(() => service.Plays == 1);
                Assert.Equal([1, 2, 3], service.Data);
                Assert.Equal(1, service.Plays);

                service.Position = TimeSpan.FromSeconds(1);
                action.Invoke(null);
                Assert.Equal(2, service.Plays);
                Assert.Equal(TimeSpan.Zero, service.Position);

                // Neither a sound that cannot be played nor a missing device may disturb the application.
                service.PlayError = new InvalidOperationException();
                action.Invoke(null);
                foreach (Exception error in new Exception[] { new InvalidDataException(), new TimeoutException() })
                {
                    service.OpenError = error;
                    service.Data = null;
                    action.Source = null;
                    action.Source = new Uri(path);
                    Assert.True(service.IsDisposed);
                    Wait(() => service.Data != null);
                    action.Invoke(null);
                    Assert.Equal(2, service.Plays);
                }

                // Nothing is opened for an action that was disposed while its sound was loading.
                service.Data = null;
                var disposed = new SoundPlayerAction { Source = new Uri(path) };
                disposed.Dispose();
                long end = Environment.TickCount64 + 300;
                Wait(() => Environment.TickCount64 > end);
                Assert.Null(service.Data);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Wait(Func<bool> condition)
    {
        long end = Environment.TickCount64 + 5000;
        while (!condition() && Environment.TickCount64 < end)
        {
            System.Threading.Thread.Sleep(5);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        }
    }

    private sealed class AudioService : IPortableAudioPlaybackService, IPortableAudioPlayback
    {
        public byte[]? Data { get; set; }
        public int Plays { get; private set; }
        public bool IsDisposed { get; private set; }
        public Exception? OpenError { get; set; }
        public Exception? PlayError { get; set; }
        public TimeSpan Duration => TimeSpan.FromSeconds(2);
        public TimeSpan Position { get; set; }
        public bool IsPlaying => false;
        public double Volume { set { } }
        public double Balance { set { } }
        public double SpeedRatio { set { } }
        public IPortableAudioPlayback Open(string path) => throw new NotSupportedException();
        public IPortableAudioPlayback Open(ReadOnlySpan<byte> data)
        {
            Data = data.ToArray();
            return OpenError == null ? this : throw OpenError;
        }

        public void Play()
        {
            if (PlayError != null)
            {
                throw PlayError;
            }

            Plays++;
        }

        public void Pause()
        {
        }

        public void Dispose() => IsDisposed = true;
    }
}
