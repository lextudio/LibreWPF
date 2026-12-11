using System;
using System.Runtime.InteropServices;
using NWayland.Protocols.Wayland;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>Pictures drawn by the processor, handed to the compositor in shared memory.</summary>
internal static unsafe class WaylandSharedMemory
{
    private const uint CloseOnExec = 1;
    private const int ReadWrite = 3;
    private const int Shared = 1;

    /// <summary>A buffer with the picture in it. It frees itself when the compositor has finished with it.</summary>
    internal static WlBuffer CreateBuffer(WlShm shm, WaylandPicture picture) => CreateBuffer(shm, picture, new BufferListener());

    /// <summary>A buffer with the picture in it that lives until its owner destroys it.</summary>
    internal static WlBuffer CreateKeptBuffer(WlShm shm, WaylandPicture picture) => CreateBuffer(shm, picture, new KeptBufferListener());

    private static WlBuffer CreateBuffer(WlShm shm, WaylandPicture picture, WlBuffer.Listener listener)
    {
        int size = checked(picture.Pixels.Length * sizeof(uint));
        int fd = memfd_create("librewpf-frame", CloseOnExec);
        if (fd < 0)
        {
            throw new OutOfMemoryException("No shared memory for a window's frame.");
        }

        try
        {
            void* memory = ftruncate(fd, size) == 0 ? mmap(null, (nuint)size, ReadWrite, Shared, fd, 0) : (void*)-1;
            if (memory == (void*)-1)
            {
                throw new OutOfMemoryException("No shared memory for a window's frame.");
            }

            picture.Pixels.CopyTo(new Span<uint>(memory, picture.Pixels.Length));
            munmap(memory, (nuint)size);
            WlShmPool pool = shm.CreatePool(fd, size);
            WlBuffer buffer = pool.CreateBuffer(
                0, picture.Width, picture.Height, picture.Width * sizeof(uint), WlShm.FormatEnum.Argb8888, listener);
            // The buffer keeps the memory; neither the pool nor the descriptor is needed for it.
            pool.Destroy();
            return buffer;
        }
        finally
        {
            close(fd);
        }
    }

    private sealed class BufferListener : WlBuffer.Listener
    {
        protected override void Release(WlBuffer eventSender) => eventSender.Destroy();
    }

    private sealed class KeptBufferListener : WlBuffer.Listener
    {
        protected override void Release(WlBuffer eventSender)
        {
        }
    }

    [DllImport("libc", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int memfd_create(string name, uint flags);

    [DllImport("libc")]
    private static extern int ftruncate(int fd, nint length);

    [DllImport("libc")]
    private static extern void* mmap(void* address, nuint length, int protection, int flags, int fd, nint offset);

    [DllImport("libc")]
    private static extern int munmap(void* address, nuint length);

    [DllImport("libc")]
    private static extern int close(int fd);
}
