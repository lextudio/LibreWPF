using System;
using System.Windows.Media.ProGPU;

namespace ProGPU.Wpf.Tests;

/// <summary>
/// Forces <see cref="ProGpuWpfIncrementalScenePages"/> on the calling thread for one test, for tests of
/// behaviour that exists in only one scene mode (the GPU hit-test overrides exist only when it is off).
/// </summary>
internal sealed class IncrementalScenePagesTestScope : IDisposable
{
    private readonly bool? _saved = ProGpuWpfIncrementalScenePages.TestOverride;

    public IncrementalScenePagesTestScope(bool enabled) => ProGpuWpfIncrementalScenePages.TestOverride = enabled;

    public void Dispose() => ProGpuWpfIncrementalScenePages.TestOverride = _saved;
}
