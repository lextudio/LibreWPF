// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using MS.Internal;

namespace System.Windows.Media.Imaging
{
    /// <summary>Describes a built-in managed encoder or decoder, where there is no WIC component to ask.</summary>
    internal sealed class PortableBitmapCodecInfo : BitmapCodecInfo
    {
        private static readonly Version s_version = new(1, 0, 0, 0);

        private readonly Guid _containerFormat;
        private readonly string _friendlyName;
        private readonly string _mimeTypes;
        private readonly string _fileExtensions;

        private PortableBitmapCodecInfo(Guid containerFormat, string friendlyName, string mimeTypes, string fileExtensions)
        {
            _containerFormat = containerFormat;
            _friendlyName = friendlyName;
            _mimeTypes = mimeTypes;
            _fileExtensions = fileExtensions;
        }

        /// <param name="role">"Encoder" or "Decoder".</param>
        internal static PortableBitmapCodecInfo Create(Guid containerFormat, string role)
        {
            // The MIME types and file extensions are those of the WIC components: callers look for the first MIME type.
            (string name, string mimeTypes, string fileExtensions) = true switch
            {
                _ when containerFormat == MILGuidData.GUID_ContainerFormatBmp => ("BMP", "image/bmp", ".bmp,.dib,.rle"),
                _ when containerFormat == MILGuidData.GUID_ContainerFormatPng => ("PNG", "image/png", ".png"),
                _ when containerFormat == MILGuidData.GUID_ContainerFormatJpeg => ("JPEG", "image/jpeg,image/jpe,image/jpg", ".jpeg,.jpe,.jpg,.jfif,.exif"),
                _ when containerFormat == MILGuidData.GUID_ContainerFormatGif => ("GIF", "image/gif", ".gif"),
                _ when containerFormat == MILGuidData.GUID_ContainerFormatTiff => ("TIFF", "image/tiff,image/tif", ".tiff,.tif"),
                _ when containerFormat == MILGuidData.GUID_ContainerFormatIco => ("ICO", "image/ico,image/x-icon", ".ico,.icon"),
                _ => throw new PlatformNotSupportedException("Portable imaging has no codec for this container format."),
            };
            return new PortableBitmapCodecInfo(containerFormat, name + " " + role, mimeTypes, fileExtensions);
        }

        public override Guid ContainerFormat => _containerFormat;

        public override string Author => "LibreWPF";

        public override Version Version => s_version;

        public override Version SpecificationVersion => s_version;

        public override string FriendlyName => _friendlyName;

        public override string DeviceManufacturer => string.Empty;

        public override string DeviceModels => string.Empty;

        public override string MimeTypes => _mimeTypes;

        public override string FileExtensions => _fileExtensions;

        public override bool SupportsAnimation => _containerFormat == MILGuidData.GUID_ContainerFormatGif;

        public override bool SupportsLossless => _containerFormat != MILGuidData.GUID_ContainerFormatJpeg;

        public override bool SupportsMultipleFrames => _containerFormat == MILGuidData.GUID_ContainerFormatGif
            || _containerFormat == MILGuidData.GUID_ContainerFormatTiff || _containerFormat == MILGuidData.GUID_ContainerFormatIco;
    }
}
