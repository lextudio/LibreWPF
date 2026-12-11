// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using ProGPU.Wpf.Interop;

namespace Microsoft.Win32;

// File dialogs outside Windows: the system's dialog gives the paths, and WPF processes them.
[Collection("Sequential")]
public class PortableFileDialogTests
{
    private static bool? Show(CommonItemDialog dialog, params string[] paths)
    {
        Assert.True(PortableWpfServiceRegistry.TryGetFileDialogService(PortableWpfServiceKey.PresentationFramework, out var service));
        using (service.RegisterResult(_ => new PortableFileDialogResult(paths)))
        {
            return dialog.ShowDialog();
        }
    }

    [Fact]
    public void SaveOverAnExistingFileDoesNotAskAgain()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.GetTempFileName();
        try
        {
            var dialog = new SaveFileDialog();
            Assert.True(dialog.OverwritePrompt);
            Assert.True(Show(dialog, path));
            Assert.Equal(path, dialog.FileName);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SaveAddsTheExtension()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName().Replace(".", ""));
        var dialog = new SaveFileDialog { Filter = "Text|*.txt|All|*.*" };
        Assert.True(Show(dialog, path));
        Assert.Equal(path + ".txt", dialog.FileName);
    }
}
