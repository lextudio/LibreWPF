using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU;

/// <summary>Tells the dispatcher of the thread that a poll of the native events runs until this is disposed.</summary>
internal readonly struct NativePoll : IDisposable
{
    private readonly Action<bool>? _tell = PortableWpfServiceRegistry.NativePoll;

    public NativePoll() => _tell?.Invoke(true);

    public void Dispose() => _tell?.Invoke(false);
}
