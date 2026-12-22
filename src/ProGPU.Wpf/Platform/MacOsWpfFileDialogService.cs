using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenAvalon.Desktop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Runs AppKit file panels in the calling application on its main thread.</summary>
public sealed class MacOsWpfFileDialogService : IWpfFileDialogService
{
    private readonly Func<MacOsWpfFileDialogRequest, CancellationToken, string[]?> _show;

    public MacOsWpfFileDialogService() : this(MacOsWpfFilePanel.Show) { }

    internal MacOsWpfFileDialogService(
        Func<MacOsWpfFileDialogRequest, CancellationToken, string[]?> show)
        => _show = show ?? throw new ArgumentNullException(nameof(show));

    public ValueTask<string?> OpenFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default)
        => new(First(Show(WpfFileDialogKind.OpenFile, options, cancellationToken)));

    public ValueTask<string[]?> OpenFilesAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default)
        => new(Show(WpfFileDialogKind.OpenFile, options, cancellationToken));

    public ValueTask<string?> SaveFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default)
        => new(First(Show(WpfFileDialogKind.SaveFile, options, cancellationToken)));

    public ValueTask<string?> PickFolderAsync(CancellationToken cancellationToken = default)
        => new(First(Show(WpfFileDialogKind.PickFolder, new WpfFileDialogOptions(), cancellationToken)));

    public ValueTask<string[]?> PickFoldersAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default)
        => new(Show(WpfFileDialogKind.PickFolder, options, cancellationToken));

    private static string? First(string[]? paths) => paths is { Length: > 0 } ? paths[0] : null;

    private string[]? Show(WpfFileDialogKind kind, WpfFileDialogOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MacOsWpfFileDialogRequest request = CreateRequest(kind, options);
        string[]? result = _show(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result == null)
            return null;
        if (result.Length == 0 || (!request.AllowMultipleSelection && result.Length != 1))
            throw new InvalidOperationException("AppKit returned an invalid number of selected paths.");
        foreach (string path in result)
        {
            if (string.IsNullOrEmpty(path) || path.IndexOf('\0') >= 0 || path[0] != '/')
                throw new InvalidOperationException("AppKit returned an invalid selected path.");
        }
        return (string[])result.Clone();
    }

    internal static MacOsWpfFileDialogRequest CreateRequest(WpfFileDialogKind kind, WpfFileDialogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string title = ValidateString(options.Title);
        string initialDirectory = ValidateString(options.InitialDirectory);
        string defaultDirectory = ValidateString(options.DefaultDirectory);
        string fileName = ValidateString(options.SuggestedFileName);
        if (initialDirectory.Length == 0)
            initialDirectory = defaultDirectory;
        if (fileName.StartsWith("/", StringComparison.Ordinal))
        {
            int separator = fileName.LastIndexOf('/');
            if (initialDirectory.Length == 0)
                initialDirectory = separator == 0 ? "/" : fileName[..separator];
            fileName = fileName[(separator + 1)..];
        }
        var extensions = new List<string>();
        bool unrestricted = false;
        ArgumentNullException.ThrowIfNull(options.FileTypePatterns);
        foreach (string patternValue in options.FileTypePatterns)
        {
            string pattern = ValidateString(patternValue).Trim();
            if (pattern is "*" or "*.*")
            {
                unrestricted = true;
                continue;
            }
            if (pattern.StartsWith("*.", StringComparison.Ordinal))
                pattern = pattern[2..];
            else if (pattern.StartsWith(".", StringComparison.Ordinal))
                pattern = pattern[1..];
            if (pattern.Length == 0 || pattern.IndexOfAny(['*', '?', '/', '\\', ';']) >= 0)
                throw new NotSupportedException("AppKit file filters require filename extensions or an all-files pattern.");
            if (!extensions.Exists(value => string.Equals(value, pattern, StringComparison.OrdinalIgnoreCase)))
                extensions.Add(pattern);
        }
        return new(kind, title, initialDirectory, fileName,
            unrestricted ? [] : extensions.ToArray(),
            kind != WpfFileDialogKind.SaveFile && options.AllowMultipleSelection);
    }

    private static string ValidateString(string? value)
    {
        value ??= string.Empty;
        if (value.IndexOf('\0') >= 0)
            throw new ArgumentException("File-panel values cannot contain a null character.");
        return value;
    }
}

internal sealed record MacOsWpfFileDialogRequest(
    WpfFileDialogKind Kind, string Title, string InitialDirectory,
    string FileName, string[] Extensions, bool AllowMultipleSelection);

// The panel is the one of Windows Forms. It runs application-modally, as WPF's ShowDialog does.
internal static class MacOsWpfFilePanel
{
    internal static string[]? Show(MacOsWpfFileDialogRequest request, CancellationToken cancellationToken) =>
        MacOsFilePanel.Show(
            new MacOsFilePanelRequest(PortalWpfFileDialogService.ToDesktop(request.Kind), request.Title,
                request.InitialDirectory, request.FileName, request.Extensions, request.AllowMultipleSelection),
            cancellationToken);

    internal static void VerifyRuntimeBindings() => MacOsFilePanel.VerifyRuntimeBindings();
}
