using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenAvalon.Desktop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>The common item dialogs of Windows in this process, as Windows Forms shows them.</summary>
internal sealed class WindowsWpfFileDialogService : IWpfFileDialogService
{
    private readonly Func<WindowsFilePanelRequest, CancellationToken, WindowsFilePanelResult?> _show;

    internal WindowsWpfFileDialogService()
        : this(WindowsFilePanel.Show)
    {
    }

    internal WindowsWpfFileDialogService(Func<WindowsFilePanelRequest, CancellationToken, WindowsFilePanelResult?> show) =>
        _show = show;

    public ValueTask<string?> OpenFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default) =>
        new(First(Show(WpfFileDialogKind.OpenFile, options, multiple: false, cancellationToken)));

    public ValueTask<string[]?> OpenFilesAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default) =>
        new(Show(WpfFileDialogKind.OpenFile, options, options.AllowMultipleSelection, cancellationToken));

    public ValueTask<string?> SaveFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default) =>
        new(First(Show(WpfFileDialogKind.SaveFile, options, multiple: false, cancellationToken)));

    public ValueTask<string?> PickFolderAsync(CancellationToken cancellationToken = default) =>
        new(First(Show(WpfFileDialogKind.PickFolder, new WpfFileDialogOptions(), multiple: false, cancellationToken)));

    public ValueTask<string[]?> PickFoldersAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default) =>
        new(Show(WpfFileDialogKind.PickFolder, options, options.AllowMultipleSelection, cancellationToken));

    internal static WindowsFilePanelRequest CreateRequest(WpfFileDialogKind kind, WpfFileDialogOptions options, bool multiple)
    {
        string directory = options.InitialDirectory ?? string.Empty;
        string name = kind == WpfFileDialogKind.PickFolder ? string.Empty : options.SuggestedFileName ?? string.Empty;
        if (Path.GetDirectoryName(name) is { Length: > 0 } folder)
        {
            directory = directory.Length == 0 ? folder : directory;
            name = Path.GetFileName(name);
        }

        DesktopFileDialogFilter[] filters =
            kind == WpfFileDialogKind.PickFolder ? [] : PortalWpfFileDialogService.CreateFilters(options);
        return new WindowsFilePanelRequest(
            PortalWpfFileDialogService.ToDesktop(kind),
            options.Title ?? string.Empty,
            directory.Length == 0 ? options.DefaultDirectory ?? string.Empty : directory,
            name,
            filters,
            options.FilterIndex,
            multiple)
        {
            DefaultExtension = options.DefaultExtension?.TrimStart('.') ?? string.Empty,
        };
    }

    private string[]? Show(WpfFileDialogKind kind, WpfFileDialogOptions options, bool multiple, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        return _show(CreateRequest(kind, options, multiple), cancellationToken)?.Paths;
    }

    private static string? First(string[]? paths) => paths is { Length: > 0 } ? paths[0] : null;
}
