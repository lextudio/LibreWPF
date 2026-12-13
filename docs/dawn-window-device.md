# Dawn device provider for WPF windows

`ProGpuWpfWindowOptions.DeviceProvider` selects the native WebGPU implementation
that owns a window's device. `WgpuNative` stays the default. `Dawn` creates each
window's device through `DawnGpuContext.CreateNativePresentation` and attaches
the window's own presentation surface with `AttachNativePresentation`, the same
path the ProGPU desktop sample and the Avalonia integration use.

Applications built with the SDK select it with the `ProGpuWpfDeviceProvider`
MSBuild property (`WgpuNative` or `Dawn`), which becomes the
`LibreWPF.RequestedDeviceProvider` runtime option and the default of
`DeviceProvider`. Any other value fails the build, and an unknown runtime value
throws when the first options object is created.

## Why

ProGPU registers an `IProGpuExternalTextureImporter` only on Dawn contexts. A
portable `D3DImage` whose source hands the native MIL compositor an IOSurface,
DXGI shared handle, AHardwareBuffer or DMA-BUF can therefore only be imported
when the window's device comes from Dawn. On a wgpu-native device
`TryImportExternalTexture` returns false and the compositor rejects the frame.

## Behavior

- A Dawn context owns one device and one surface, so every Dawn window, popups
  included, creates its own device. The process-wide render device and the
  popup's owner device are not used; `UsesSharedRenderDevice` is false.
- `NativeBackendOptions` configures wgpu-native and is rejected together with
  `Dawn`.
- Native MIL creates its compositor with `NativeDawnAdapter.CreateCompositor`
  and compiles for `NativeMilBackend.Dawn`.
- Surface acquisition and presentation call the context's backend-neutral
  `Api` instead of the wgpu-native `Wgpu` object, which a Dawn context does not
  have.
- Every native MIL frame now starts with `CleanupPendingResources`, as the
  managed compositor's frames already do. This applies to both providers.
  Without it, the platform owners of imported external textures were never
  released in native MIL, so a producer waiting for its images to be returned
  stalled after its image set was exhausted.

## Known limits

- `CleanupPendingResources` waits for the queue to go idle whenever an external
  texture owner is pending. With a frame imported every composition frame,
  this blocks the UI thread for the GPU's whole frame. In a TinyFFR scene on an
  M1 Pro, it measured 50-78 ms per frame, about 13 composition frames per second.
  Retiring external owners against submission completion instead of
  `WaitIdle` is a ProGPU change that is not part of this one.
- Only macOS (Cocoa) was run. Win32, X11 and Wayland windows map to the matching
  `DawnNativeWindowSource` factories but have not been exercised.
