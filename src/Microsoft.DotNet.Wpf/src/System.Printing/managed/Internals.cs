// The internals of System.Printing that ReachFramework uses (../ref/System.Printing.internals.cs). ReachFramework is
// compiled against them, so every type and member it names must exist here too, or a runtime that loads all of
// ReachFramework's code ahead of time (Mono's full AOT on iOS) fails to compile it. SafeMemoryHandle and
// PrintSystemDispatcherObject are ports of the C++/CLI classes (InteropPrinterHandler.cpp, PrintSystemObject.hpp). The
// XPS print path and the GDI legacy device need the Windows XPS print pipeline, which this assembly does not have: like
// the other unimplemented members (Surface.g.cs), they throw PlatformNotSupportedException.

using System.Runtime.InteropServices;
using System.Windows.Threading;
using System.Windows.Xps.Serialization.RCW;

namespace MS.Internal.PrintWin32Thunk
{
    /// <summary>A stream over the Windows XPS print job; not available without that pipeline.</summary>
    internal class XpsPrintStream : System.IO.Stream
    {
        private XpsPrintStream()
        {
        }

        public static XpsPrintStream CreateXpsPrintStream() => throw new PlatformNotSupportedException();

        public System.Runtime.InteropServices.ComTypes.IStream GetManagedIStream() => throw new PlatformNotSupportedException();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new PlatformNotSupportedException();
        public override long Position { get => throw new PlatformNotSupportedException(); set => throw new PlatformNotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new PlatformNotSupportedException();
        public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new PlatformNotSupportedException();
        public override void SetLength(long value) => throw new PlatformNotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new PlatformNotSupportedException();
    }

    /// <summary>A SafeHandle that wraps native memory (port of the C++/CLI class in InteropPrinterHandler.cpp).</summary>
    internal class SafeMemoryHandle : SafeHandle
    {
        public SafeMemoryHandle(IntPtr Win32Pointer)
            : base(IntPtr.Zero, true)
        {
            SetHandle(Win32Pointer);
        }

        private SafeMemoryHandle(IntPtr Win32Pointer, bool ownsHandle)
            : base(IntPtr.Zero, ownsHandle)
        {
            SetHandle(Win32Pointer);
        }

        /// <summary>Allocates zeroed native memory and takes ownership (frees it in Dispose).</summary>
        public static bool TryCreate(int byteCount, ref SafeMemoryHandle result)
        {
            result = null;
            if (byteCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(byteCount), byteCount, string.Empty);
            }

            if (byteCount > 0)
            {
                IntPtr memory = Marshal.AllocHGlobal(byteCount);
                if (memory != IntPtr.Zero)
                {
                    Marshal.Copy(new byte[byteCount], 0, memory, byteCount);

                    result = new SafeMemoryHandle(memory, true);
                    return true;
                }
            }

            return false;
        }

        /// <summary>Allocates zeroed native memory and takes ownership (frees it in Dispose).</summary>
        public static SafeMemoryHandle Create(int byteCount)
        {
            SafeMemoryHandle result = null;
            if (TryCreate(byteCount, ref result))
            {
                return result;
            }

            throw new OutOfMemoryException();
        }

        /// <summary>Wraps a pointer without taking ownership: Dispose does not free it.</summary>
        public static SafeMemoryHandle Wrap(IntPtr Win32Pointer) => new SafeMemoryHandle(Win32Pointer, false);

        public static SafeMemoryHandle Null => Wrap(IntPtr.Zero);

        public override bool IsInvalid => handle == IntPtr.Zero;

        // As in the C++/CLI class: the size of the handle itself, not of the memory it points to.
        public virtual int Size => IntPtr.Size;

        public void CopyFromArray(byte[] source, int startIndex, int length)
        {
            Exception exception = VerifyBufferArguments(nameof(source), source, startIndex, length);
            if (exception != null)
            {
                throw exception;
            }

            bool shouldRelease = false;
            DangerousAddRef(ref shouldRelease);
            try
            {
                Marshal.Copy(source, startIndex, DangerousGetHandle(), length);
            }
            finally
            {
                if (shouldRelease)
                {
                    DangerousRelease();
                }
            }
        }

        public void CopyToArray(byte[] destination, int startIndex, int length)
        {
            Exception exception = VerifyBufferArguments(nameof(destination), destination, startIndex, length);
            if (exception != null)
            {
                throw exception;
            }

            bool shouldRelease = false;
            DangerousAddRef(ref shouldRelease);
            try
            {
                Marshal.Copy(DangerousGetHandle(), destination, startIndex, length);
            }
            finally
            {
                if (shouldRelease)
                {
                    DangerousRelease();
                }
            }
        }

        protected override bool ReleaseHandle()
        {
            if (handle != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(handle);
                handle = IntPtr.Zero;
            }

            return true;
        }

        private static Exception VerifyBufferArguments(string bufferName, byte[] buffer, int startIndex, int length)
        {
            if (buffer == null)
            {
                return new ArgumentNullException(bufferName);
            }

            if (startIndex < 0 || startIndex >= buffer.Length)
            {
                return new ArgumentOutOfRangeException(nameof(startIndex), startIndex, string.Empty);
            }

            int end = startIndex + length;
            if (end < startIndex || end > buffer.Length)
            {
                return new ArgumentOutOfRangeException(nameof(length), length, string.Empty);
            }

            return null;
        }
    }
}

namespace System.Printing
{
    /// <summary>The GDI device ReachFramework's flattener draws to when it prints through a legacy driver.</summary>
    internal interface ILegacyDevice
    {
        int StartDocument(string printerName, string jobName, string filename, byte[] deviceMode);
        void StartDocumentWithoutCreatingDC(string printerName, string jobName, string filename);
        void EndDocument();
        void CreateDeviceContext(string printerName, string jobName, byte[] deviceMode);
        void DeleteDeviceContext();
        string ExtEscGetName();
        bool ExtEscMXDWPassThru();
        void StartPage(byte[] deviceMode, int rasterizationDPI);
        void EndPage();
        void PopTransform();
        void PopClip();
        void PushClip(System.Windows.Media.Geometry clipGeometry);
        void PushTransform(System.Windows.Media.Matrix transform);
        void DrawGeometry(System.Windows.Media.Brush brush, System.Windows.Media.Pen pen, System.Windows.Media.Brush strokeBrush, System.Windows.Media.Geometry geometry);
        void DrawImage(System.Windows.Media.Imaging.BitmapSource source, byte[] buffer, System.Windows.Rect rect);
        void DrawGlyphRun(System.Windows.Media.Brush brush, System.Windows.Media.GlyphRun glyphRun);
        void Comment(string message);
    }

    /// <summary>Checks that print configuration objects are used on the thread that created them (PrintSystemObject.hpp).</summary>
    internal class PrintSystemDispatcherObject : DispatcherObject
    {
        public void VerifyThreadLocality() => VerifyAccess();
    }

    public partial class PrintQueue
    {
        // Only the Windows XPS print path reads the package writer ReachFramework hands over; there is none here.
        internal IXpsOMPackageWriter XpsOMPackageWriter
        {
            set { }
        }

        internal static uint GetDpiX(ILegacyDevice legacyDevice) => throw new PlatformNotSupportedException();

        internal static uint GetDpiY(ILegacyDevice legacyDevice) => throw new PlatformNotSupportedException();

        internal ILegacyDevice GetLegacyDevice() => throw new PlatformNotSupportedException();
    }
}
