using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.ProGPU.Platform;
using OpenAvalon.Desktop;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

/// <summary>The file dialogs that WPF shares with Windows Forms: the Linux portal and the Windows item dialogs.</summary>
public sealed class SharedFileDialogServiceTests
{
    [Fact]
    public void PortalRequestKeepsNamedFileTypesAndTheSelectedOne()
    {
        DesktopFilePortalRequest request = PortalWpfFileDialogService.CreateRequest(WpfFileDialogKind.OpenFile, new()
        {
            Title = "Open", InitialDirectory = "/tmp", DefaultDirectory = "/other", SuggestedFileName = "a.txt",
            Filter = "Text|*.txt;.md|All files|*.*", FilterIndex = 2, FileTypePatterns = ["*.txt", ".md", "*.*"],
            ParentWindow = "x11:2a",
        }, multiple: true);
        Assert.Equal("x11:2a", request.ParentWindow);
        Assert.Equal("/tmp", request.InitialDirectory);
        Assert.Equal(["a.txt"], request.SelectedPaths);
        Assert.Equal(2, request.Filters.Count);
        Assert.Equal("Text", request.Filters[0].Name);
        Assert.Equal(["*.txt", "*.md"], request.Filters[0].Patterns);
        Assert.Equal(["*"], request.Filters[1].Patterns);
        Assert.Equal(2, request.FilterIndex);
        Assert.True(request.Multiple);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void PortalRequestWithoutFileTypesSelectsNone(int filterIndex)
    {
        DesktopFilePortalRequest request = PortalWpfFileDialogService.CreateRequest(
            WpfFileDialogKind.SaveFile, new() { FileTypePatterns = ["*.txt", "*.*"], FilterIndex = filterIndex }, multiple: false);
        Assert.Empty(request.Filters);
        Assert.Equal(0, request.FilterIndex);
    }

    [Fact]
    public async Task PortalPathsAreDecodedAndCancelMeansNothing()
    {
        var answers = new Queue<DesktopFilePortalResult>(
        [
            new(DesktopFilePortalResult.Success, ["file:///tmp/a%20b.txt", "file:///tmp/%C4%85.txt"], null, null),
            new(DesktopFilePortalResult.Cancelled, [], null, null),
        ]);
        var service = new PortalWpfFileDialogService((_, _) => Task.FromResult(answers.Dequeue()), new Fallback());
        Assert.Equal(["/tmp/a b.txt", "/tmp/\u0105.txt"], await service.OpenFilesAsync(new() { AllowMultipleSelection = true }));
        Assert.Null(await service.SaveFileAsync(new()));
    }

    [Fact]
    public async Task OnlyAMissingPortalUsesTheOtherDialogs()
    {
        var missing = new PortalWpfFileDialogService((_, _) => throw new PlatformNotSupportedException(), new Fallback());
        Assert.Equal("/fallback", await missing.OpenFileAsync(new()));
        Assert.Equal(["/fallback"], await missing.PickFoldersAsync(new()));

        var failed = new PortalWpfFileDialogService((_, _) => Task.FromResult(new DesktopFilePortalResult(2, [], null, null)), new Fallback());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await failed.OpenFileAsync(new()));
        var remote = new PortalWpfFileDialogService((_, _) => Task.FromResult(new DesktopFilePortalResult(0, ["https://example.com/a"], null, null)), new Fallback());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await remote.OpenFileAsync(new()));
    }

    [Fact]
    public void WindowsRequestSplitsTheNameAndAsksBeforeOverwriting()
    {
        string folder = System.IO.Path.GetTempPath();
        WindowsFilePanelRequest request = WindowsWpfFileDialogService.CreateRequest(WpfFileDialogKind.SaveFile, new()
        {
            SuggestedFileName = System.IO.Path.Combine(folder, "a.txt"), Filter = "Text|*.txt", DefaultExtension = ".txt",
        }, multiple: false);
        Assert.Equal("a.txt", request.InitialName);
        Assert.Equal(System.IO.Path.TrimEndingDirectorySeparator(folder), request.InitialDirectory);
        Assert.Equal("txt", request.DefaultExtension);

        uint options = WindowsFilePanel.GetOptions(0x2 | 0x800 | 0x1000, request);
        Assert.Equal(WindowsFilePanel.OverwritePrompt | WindowsFilePanel.ForceFileSystem | WindowsFilePanel.NoChangeDirectory, options);
        options = WindowsFilePanel.GetOptions(0, new(DesktopFileDialogKind.SelectFolder, "", "", "", [], 0, true));
        Assert.Equal(WindowsFilePanel.PickFolders | WindowsFilePanel.AllowMultiSelect | WindowsFilePanel.ForceFileSystem |
            WindowsFilePanel.NoChangeDirectory, options);
    }

    private sealed class Fallback : IWpfFileDialogService
    {
        public ValueTask<string?> OpenFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default) => new("/fallback");

        public ValueTask<string?> SaveFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default) => new("/fallback");

        public ValueTask<string?> PickFolderAsync(CancellationToken cancellationToken = default) => new("/fallback");
    }
}
