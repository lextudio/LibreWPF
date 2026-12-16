# GLFW on macOS: what it owns, what it gets wrong, and why we keep it

Status: December 2026, GLFW 3.4.0 (`Ultz.Native.GLFW` through Silk.NET 2.23). Read this before working
around another GLFW problem on macOS, and before proposing to replace, upgrade or fork it.

## How this came up

A code-completion tooltip in OpenDevelop had no width, but only while the Mac was locked. GLFW leaves
sleeping displays out of its monitor list, so behind the lock screen it reports none, and the popup was
then confined to its owner window. Two questions followed: is it risky to mix GLFW with direct AppKit
calls, and what else does GLFW get wrong?

## Is mixing the problem?

Mostly not. Most of the defects below are GLFW's own and would be there without any AppKit code of ours.
Reading displays from `NSScreen` removed a class of problems.

Mixing does carry one real risk: **window state that both sides own**. When we change an `NSWindow`
behind GLFW's back, GLFW keeps what it remembers or draws the wrong conclusion from what it sees. The
false "maximized" report is exactly that.

Rules that follow:

- One source per fact. Displays come from `NativeDesktopScreen.TryGetScreens` (ProGPU) for both WPF and
  WinForms. Do not enumerate them through GLFW on macOS.
- When a style mask, level or delegate is changed natively, check what GLFW derives from it
  (`cocoa_window.m`: `windowDidResize:`, `_glfwSetWindowResizableCocoa`, `updateWindowMode`).
- Prefer repairing the answer where GLFW asks for it over filtering the result in each framework.

## Who owns what

| Area | Owner | Where the two can disagree |
|---|---|---|
| Display list, work area, scale | AppKit | GLFW keeps its own list and uses it for full screen |
| Main window creation, position, size | GLFW | positions use CoreGraphics' main display height |
| Style mask, level, owner, modality | our AppKit calls | GLFW is not told |
| Maximized, minimized, full screen | GLFW | does not know native full screen |
| Keyboard, mouse, event loop | GLFW | see "Known limits" |
| Text input | TextCore, on GLFW's view | depends on that view's implementation |
| Drag and drop | ours, on GLFW's view | depends on the view's class name |
| Popups, menus, file panels | our AppKit code | none known |

## Repaired

| Defect in GLFW | Effect | Repair |
|---|---|---|
| Sleeping displays are skipped | no displays while locked | `NativeDesktopScreen.TryGetScreens` |
| `isZoomed` is trusted, but AppKit answers YES for any window that cannot be resized | a `ResizeMode=NoResize` window became `WindowState.Maximized` on its first resize; modal owners are exposed too, because disabling them removes the resizable style | `CocoaGlfwRepairs`: such a window is maximized only when it covers the work area |
| Maximize and restore are `zoom:`, which AppKit ignores for a window that cannot be resized | `WindowState` of a `NoResize` or `CanMinimize` window changed, its size did not | `CocoaGlfwRepairs` lends the window the resizable style for GLFW's `zoom:` call, so AppKit remembers the frame to restore; a `zoom:` with a sender is left to AppKit |
| A new style mask keeps the content's size, so a maximized window that loses its title bar no longer covers the work area | `WindowState` fell back to `Normal` when `WindowStyle` became `None`, and the window did not restore | `CocoaGlfwRepairs` keeps the frame of a maximized window across `setStyleMask:` |
| `applicationShouldTerminate:` always cancels | the Dock's Quit, log out and shut down were refused even when every window closed | `NativeApplicationQuit` answers the quit Apple event |
| Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+Esc and Cmd+. never reach `keyDown:` | shortcuts on these keys did nothing | `CocoaGlfwRepairs` claims them as key equivalents, after hosted native views and the menu bar (GLFW 3.5 claims the same ones, before the menu) |
| Full screen without a primary monitor passes null on | crash while locked | `NativeFullscreen.Resolve` falls back to maximized |

`CocoaGlfwRepairs` adds methods to GLFW's classes with `class_addMethod`, which does nothing when the
class already has the method. A later GLFW that implements one keeps its own version.

### The quit request

`quit` Apple event -> `NativeApplicationQuit` -> the framework queues the closing of its windows ->
the event is suspended, so the event loop keeps running while the user answers "save changes?" ->
the reply says cancelled (`userCanceledErr`) or accepted.

- The handler does not return `NSTerminateNow`. AppKit would then call `exit()`, skipping
  `Application.Exit` and everything after `Application.Run`.
- `NSTerminateLater` was rejected because AppKit then spins a modal loop of its own, in which our
  dispatcher does not run.
- WPF: the first activated window registers `MacMenu.OnQuitRequested`, which takes the same path as the
  menu's Quit. Without an `Application` the request is left to GLFW.
- WinForms: `ProGpuDispatcher` registers while `Application.Run` is running, and calls
  `Application.Exit(CancelEventArgs)`. Hosted inside WPF it does not register, so WPF keeps the request.

## Known limits

Read in the source and not repaired:

- GLFW pumps events in `NSDefaultRunLoopMode` only. During a live resize or an open native menu, other
  dispatcher work waits; only resize callbacks repaint.
- Mouse moves are tracked for the key window only, so inactive windows have no hover or tooltips.
- A display change is not passed to WPF.
- Mirrored displays make GLFW's own monitor queries fail. Our display list is not affected.

Reproduced, not repaired, and not GLFW's fault alone:

- Changing `WindowStyle` keeps the top of the client area, not of the frame, because `Window.Top` is the
  client's. A window maximized, stripped of its frame, restored and given its frame back ends up one title
  bar (28 points) higher.

Suspected, not tested: WPF's `WindowState` during native full screen, and GLFW's monitor list after wake.

## Upgrade, fork or replace?

**Upgrading does not help.** GLFW 3.5.1 (July 2026) still skips sleeping displays, trusts `isZoomed` and
cancels termination, and so does its main branch. Only the lost keys are fixed there. Upstream was told
about sleeping displays in 2015 (glfw/glfw#430). `Ultz.Native.GLFW` also stops at 3.4.0, so taking 3.5
means building and shipping the native library ourselves.

| | Keep GLFW, repair on our side | Fork GLFW | Own AppKit backend |
|---|---|---|---|
| Fixes | the concrete defects | also the event loop and hover | everything, with native full screen |
| Two owners of window state | remains | remains | gone |
| Lasting cost | small | native builds for arm64 and x64, merging upstream | the whole window layer, but in C# |

**Decision: keep GLFW and repair it on our side. If that stops being enough, write an AppKit backend;
do not fork.** A fork costs native builds and still leaves two owners of window state. An own backend has
a head start: popups, menus, modality and drag and drop are already our AppKit code, and the Wayland
backend (about 5,300 lines) shows the approach works. Its risk is in what must be verified again:
keyboard layouts, text input, drag and drop, modality and several displays.

Start it when native full screen, hover in inactive windows or a smooth live resize becomes a hard
requirement, or when the "Repaired" table keeps growing.

## Lessons

- **Test with the screen locked.** It is an ordinary state, it found the first defect, and it is easy to
  mistake for a flaky test. It also hides things: no application is active, so key equivalents are
  never offered to a window. The first probe showed the lost keys arriving, and the second seemed to
  prove the repair only because it called the repaired method itself.
- **Read the shipped version's source.** One C file answered in minutes what probing the app could only
  suggest. Then reproduce it, because reading alone could not say what AppKit does with the result.
- **Check the claim before building on it.** "GLFW cannot do this" was wrong twice: live resize and
  hover could be fixed in a fork, and upgrading looked useful until the new source was read.
- **Keep confirmed, read and suspected apart** in the notes. The lists above follow that.
- **Log the native frame, not only WPF's size.** A window with `WindowStyle=None` seemed to lose 28 points
  when restored from maximized. It had lost them when the style changed: the platform keeps the client area,
  WPF believed in the outer size, and the next resize only revealed it. `WpfPortableWindowActivation` now
  keeps the outer size, as Windows does.
- **Compare against the unmodified packages.** Running the same WPF program on both showed that the fixes
  work and which defects were there already.

## Verification

macOS arm64, screen locked: unit tests in `CocoaGlfwRepairsTests`, `ProGpuDispatcherTests` and
`MacMenuMapperTests`, and a WPF program run on the published packages and again with the rebuilt
assemblies, asked to quit by a real Apple event from another process.

The key repair was checked with the documented dispatch order (key window, then menu) put in place of
AppKit's own step, which cannot run while locked: each combination gives one press and one release, and
a hosted native view that has focus keeps its own shortcuts.

Not verified: an actual log out or shut down, the keys typed by hand in an unlocked session, a complete
WinForms application, macOS x64, and displays being plugged in or rearranged.
