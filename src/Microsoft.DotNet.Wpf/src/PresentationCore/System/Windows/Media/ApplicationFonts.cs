// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using MS.Internal.Text.TextInterface;

namespace System.Windows.Media
{
    /// <summary>
    /// Attaches application-provided font files to the default font lookup, so they behave like
    /// installed fonts: <see cref="Fonts.SystemFontFamilies"/> lists them and a family name
    /// resolves without a base URI.
    /// </summary>
    /// <remarks>
    /// Call this during startup, before the first font enumeration. The default collection is a
    /// snapshot: once it has been built, adding more fonts cannot change it, and a later call
    /// throws <see cref="InvalidOperationException"/> instead of silently doing nothing.
    /// </remarks>
    public static class ApplicationFonts
    {
        private static readonly object s_lock = new object();
        private static readonly HashSet<string> s_directoryPaths = new HashSet<string>(PathComparer);
        private static readonly List<string> s_directories = new List<string>();
        private static readonly HashSet<string> s_files = new HashSet<string>(PathComparer);
        private static bool s_lookupBuilt;

        private static StringComparer PathComparer =>
            OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

        /// <summary>
        /// The application font directories added so far, in the order they were first added.
        /// </summary>
        public static IReadOnlyList<string> Directories
        {
            get
            {
                lock (s_lock)
                {
                    return s_directories.ToArray();
                }
            }
        }

        /// <summary>
        /// Adds every supported font file under <paramref name="path"/> to the default lookup.
        /// </summary>
        /// <param name="path">An absolute or relative directory that contains font files.</param>
        /// <returns>The number of font files that were not already present.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="path"/> is empty or white space.</exception>
        /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
        /// <exception cref="InvalidOperationException">The default lookup has already been built.</exception>
        public static int AddDirectory(string path)
        {
            if (path == null)
                throw new ArgumentNullException(nameof(path));
            if (path.Trim().Length == 0)
                throw new ArgumentException("The value cannot be an empty string or composed entirely of whitespace.", nameof(path));

            string fullPath = Path.GetFullPath(path);
            if (!Directory.Exists(fullPath))
                throw new DirectoryNotFoundException("The font directory '" + fullPath + "' does not exist.");

            // Enumerate before touching the registry: an unreadable subdirectory must not leave the
            // registry half-updated. Best effort like GetSystemFontUris: keep what was reachable.
            var fontFiles = new List<string>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(fullPath, "*", SearchOption.AllDirectories))
                {
                    if (PortableFontData.IsSupportedFontPath(file))
                        fontFiles.Add(Path.GetFullPath(file));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }

            lock (s_lock)
            {
                ThrowIfLookupBuilt();

                if (s_directoryPaths.Add(fullPath))
                    s_directories.Add(fullPath);

                int added = 0;
                foreach (string file in fontFiles)
                {
                    if (s_files.Add(file))
                        added++;
                }

                return added;
            }
        }

        /// <summary>
        /// Adds one supported font file to the default lookup.
        /// </summary>
        /// <param name="path">An absolute or relative path to a font file.</param>
        /// <returns>1 when the file was added, 0 when it was already present.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="path"/> is empty, white space, or not a supported font file.</exception>
        /// <exception cref="FileNotFoundException">The file does not exist.</exception>
        /// <exception cref="InvalidOperationException">The default lookup has already been built.</exception>
        public static int AddFile(string path)
        {
            if (path == null)
                throw new ArgumentNullException(nameof(path));
            if (path.Trim().Length == 0)
                throw new ArgumentException("The value cannot be an empty string or composed entirely of whitespace.", nameof(path));

            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("The font file '" + fullPath + "' does not exist.", fullPath);
            if (!PortableFontData.IsSupportedFontPath(fullPath))
                throw new ArgumentException("'" + Path.GetExtension(fullPath) + "' is not a supported font file extension.", nameof(path));

            lock (s_lock)
            {
                ThrowIfLookupBuilt();
                return s_files.Add(fullPath) ? 1 : 0;
            }
        }

        /// <summary>
        /// Called once when the default font collection is about to be built.
        /// </summary>
        internal static Uri[] GetFontUris()
        {
            lock (s_lock)
            {
                s_lookupBuilt = true;
                Uri[] uris = s_files.Select(ToFileUri).ToArray();
                Array.Sort(uris, (left, right) => StringComparer.Ordinal.Compare(left.AbsoluteUri, right.AbsoluteUri));
                return uris;
            }
        }

        // Tests reset the registry between cases; production never calls this.
        internal static void ResetForTests()
        {
            lock (s_lock)
            {
                s_directoryPaths.Clear();
                s_directories.Clear();
                s_files.Clear();
                s_lookupBuilt = false;
            }
        }

        private static Uri ToFileUri(string path)
        {
            // new Uri(path, UriKind.Absolute) treats #, % and ? as URI syntax; a legal file name
            // with those characters would be counted but never load. UriBuilder escapes the path
            // and LocalPath round-trips to the original file name.
            var builder = new UriBuilder
            {
                Scheme = Uri.UriSchemeFile,
                Host = "",
                Path = path,
            };
            return builder.Uri;
        }

        private static void ThrowIfLookupBuilt()
        {
            if (s_lookupBuilt)
                throw new InvalidOperationException(
                    "The default font lookup has already been built. Add application fonts during startup, before the first font enumeration.");
        }
    }
}
