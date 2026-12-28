using System.Reflection;
using OpenAvalon.Desktop;
using Silk.NET.Core.Contexts;
using Silk.NET.Windowing;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class DesktopTextInputTests
{
    [Fact]
    public void OnWaylandOnlyTheWindowWithTheTextFocusTypesTheCommittedText()
    {
        var client = new Client();
        DesktopTextInput focused = CreateInput(client);
        DesktopTextInput other = CreateInput(client);
        typeof(DesktopTextInput).GetField("_sent", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(focused, new DesktopTextCaret(client, 0, 0, 1, 16));

        // The compositor sends the text to the input object of every window.
        focused.UpdateText(0, 0, "\u660E", 1);
        other.UpdateText(0, 0, "\u660E", 1);

        Assert.Equal(["\u660E"], client.Committed);
    }

    private static DesktopTextInput CreateInput(Client client)
    {
        IWindow window = DispatchProxy.Create<IWindow, WaylandWindowProxy>();
        return (DesktopTextInput)Activator.CreateInstance(typeof(DesktopTextInput),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [window, client, false], null)!;
    }

    private sealed class Client : IDesktopTextInputClient
    {
        internal List<string> Committed { get; } = [];

        public double CaretScale => 1;

        public bool TryGetCaret(out DesktopTextCaret caret)
        {
            caret = default;
            return false;
        }

        public void SetComposition(string text, int caret)
        {
        }

        public void Commit(string text) => Committed.Add(text);
    }

    public class WaylandWindowProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == "get_Native" ? Create<INativeWindow, NativeWindowProxy>() : null;
    }

    public class NativeWindowProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == "get_Wayland" ? ((nint Display, nint Surface)?)(1, 1) : null;
    }
}
