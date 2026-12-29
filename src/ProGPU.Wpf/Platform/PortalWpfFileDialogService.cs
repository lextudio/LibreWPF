using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenAvalon.Desktop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// The file dialogs of the Linux desktop through its XDG portal, as Windows Forms shows them. Where the session has no
/// portal that can do what is asked, another service shows the dialog.
/// </summary>
internal sealed class PortalWpfFileDialogService : IWpfFileDialogService
{
    private readonly Func<DesktopFilePortalRequest, CancellationToken, Task<DesktopFilePortalResult>> _show;
    private readonly IWpfFileDialogService _fallback;

    internal PortalWpfFileDialogService(IWpfFileDialogService fallback)
        : this(new DesktopFilePortal().ShowAsync, fallback)
    {
    }

    internal PortalWpfFileDialogService(
        Func<DesktopFilePortalRequest, CancellationToken, Task<DesktopFilePortalResult>> show, IWpfFileDialogService fallback)
    {
        _show = show;
        _fallback = fallback;
    }

    public async ValueTask<string?> OpenFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default)
    {
        var answer = await TryShowAsync(WpfFileDialogKind.OpenFile, options, multiple: false, cancellationToken).ConfigureAwait(false);
        return answer.IsShown
            ? First(answer.Paths)
            : await _fallback.OpenFileAsync(options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string[]?> OpenFilesAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default)
    {
        var answer = await TryShowAsync(WpfFileDialogKind.OpenFile, options, options.AllowMultipleSelection, cancellationToken).ConfigureAwait(false);
        return answer.IsShown
            ? answer.Paths
            : await _fallback.OpenFilesAsync(options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string?> SaveFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default)
    {
        var answer = await TryShowAsync(WpfFileDialogKind.SaveFile, options, multiple: false, cancellationToken).ConfigureAwait(false);
        return answer.IsShown
            ? First(answer.Paths)
            : await _fallback.SaveFileAsync(options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string?> PickFolderAsync(CancellationToken cancellationToken = default)
    {
        var answer = await TryShowAsync(WpfFileDialogKind.PickFolder, new WpfFileDialogOptions(), multiple: false, cancellationToken).ConfigureAwait(false);
        return answer.IsShown
            ? First(answer.Paths)
            : await _fallback.PickFolderAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string[]?> PickFoldersAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default)
    {
        var answer = await TryShowAsync(WpfFileDialogKind.PickFolder, options, options.AllowMultipleSelection, cancellationToken).ConfigureAwait(false);
        return answer.IsShown
            ? answer.Paths
            : await _fallback.PickFoldersAsync(options, cancellationToken).ConfigureAwait(false);
    }

    internal static DesktopFileDialogKind ToDesktop(WpfFileDialogKind kind) => kind switch
    {
        WpfFileDialogKind.OpenFile => DesktopFileDialogKind.OpenFile,
        WpfFileDialogKind.SaveFile => DesktopFileDialogKind.SaveFile,
        WpfFileDialogKind.PickFolder => DesktopFileDialogKind.SelectFolder,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    internal static DesktopFilePortalRequest CreateRequest(WpfFileDialogKind kind, WpfFileDialogOptions options, bool multiple)
    {
        DesktopFileDialogFilter[] filters = kind == WpfFileDialogKind.PickFolder ? [] : CreateFilters(options);
        string directory = string.IsNullOrEmpty(options.InitialDirectory)
            ? options.DefaultDirectory ?? string.Empty
            : options.InitialDirectory;
        bool hasName = kind != WpfFileDialogKind.PickFolder && !string.IsNullOrEmpty(options.SuggestedFileName);
        return new DesktopFilePortalRequest(
            ToDesktop(kind),
            options.ParentWindow,
            options.Title ?? kind switch
            {
                WpfFileDialogKind.SaveFile => DesktopTexts.Current.SaveFile,
                WpfFileDialogKind.PickFolder => DesktopTexts.Current.SelectFolder,
                _ => DesktopTexts.Current.OpenFile,
            },
            directory,
            hasName ? [options.SuggestedFileName!] : [],
            filters,
            Math.Clamp(options.FilterIndex, Math.Min(1, filters.Length), filters.Length),
            multiple);
    }

    /// <summary>The file types with their names, or all patterns as one type where only those are given.</summary>
    internal static DesktopFileDialogFilter[] CreateFilters(WpfFileDialogOptions options)
    {
        var filters = new List<DesktopFileDialogFilter>();
        string[] parts = string.IsNullOrEmpty(options.Filter) ? [] : options.Filter.Split('|');
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            string[] patterns = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // The place counts, for the index of the selected type.
            filters.Add(new DesktopFileDialogFilter(parts[i], patterns.Length == 0 ? ["*"] : Array.ConvertAll(patterns, Normalize)));
        }

        if (filters.Count == 0 && options.FileTypePatterns.Count > 0)
        {
            var patterns = new List<string>();
            foreach (string value in options.FileTypePatterns)
            {
                string pattern = Normalize(value.Trim());
                if (pattern == "*")
                {
                    return [];
                }

                if (pattern.Length > 0 && !patterns.Contains(pattern))
                {
                    patterns.Add(pattern);
                }
            }

            if (patterns.Count > 0)
            {
                filters.Add(new DesktopFileDialogFilter(string.Join(", ", patterns), patterns));
            }
        }

        return filters.ToArray();

        // *.* means every file, also one without a dot.
        static string Normalize(string pattern) => pattern == "*.*" ? "*" : pattern.StartsWith('.') ? "*" + pattern : pattern;
    }

    /// <returns>IsShown is false when the session has no portal for it; Paths is null when the user cancelled.</returns>
    private async Task<(bool IsShown, string[]? Paths)> TryShowAsync(
        WpfFileDialogKind kind, WpfFileDialogOptions options, bool multiple, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        DesktopFilePortalResult result;
        try
        {
            result = await _show(CreateRequest(kind, options, multiple), cancellationToken).ConfigureAwait(false);
        }
        catch (PlatformNotSupportedException)
        {
            return (false, null);
        }

        if (result.Response == DesktopFilePortalResult.Cancelled)
        {
            return (true, null);
        }

        if (result.Response != DesktopFilePortalResult.Success || result.Uris.Count == 0 || (!multiple && result.Uris.Count != 1))
        {
            throw new InvalidOperationException($"The file dialog portal answered with code {result.Response} and {result.Uris.Count} files.");
        }

        var paths = new string[result.Uris.Count];
        for (int i = 0; i < paths.Length; i++)
        {
            if (!Uri.TryCreate(result.Uris[i], UriKind.Absolute, out Uri? uri) || !uri.IsFile || !uri.IsLoopback)
            {
                throw new InvalidOperationException($"The file dialog portal returned '{result.Uris[i]}', which is no local file.");
            }

            paths[i] = uri.LocalPath;
        }

        return (true, paths);
    }

    private static string? First(string[]? paths) => paths is { Length: > 0 } ? paths[0] : null;
}
