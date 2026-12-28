using System.Reflection;
using LeXtudio.UI.Text.Core;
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

    [Fact]
    public void ABorrowedContextTypesOnlyIntoTheEditorThatHasIt()
    {
        var window = new Client { HasCaret = true };
        DesktopTextInput input = CreateInput(window);
        var context = new CoreTextEditContext();
        typeof(DesktopTextInput).GetField("_context", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(input, context);
        typeof(DesktopTextInput).GetMethod("Listen", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(input, [context, true]);
        List<string> first = [], second = [];
        object editor1 = new(), editor2 = new();
        void Type(string text) => context.RaiseTextUpdating(new CoreTextTextUpdatingEventArgs(text, default, new(1, 1)));
        CoreTextEditContext? Borrow(object editor, List<string> typed)
        {
            void OnTextUpdating(CoreTextEditContext sender, CoreTextTextUpdatingEventArgs e) => typed.Add(e.NewText);
            CoreTextEditContext? lent = input.Lend(editor, () => context.TextUpdating -= OnTextUpdating);
            context.TextUpdating += OnTextUpdating;
            return lent;
        }

        input.Update();
        Type("a");
        Assert.Same(context, Borrow(editor1, first));
        input.Update();
        Type("b");
        Assert.Same(context, Borrow(editor2, second));
        Type("c");
        input.TakeBack(editor1);
        Type("d");
        input.TakeBack(editor2);
        input.Update();
        Type("e");

        Assert.Equal(["a", "e"], window.Committed);
        Assert.Equal(["b"], first);
        Assert.Equal(["c", "d"], second);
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

        internal bool HasCaret { get; init; }

        public double CaretScale => 1;

        public bool TryGetCaret(out DesktopTextCaret caret)
        {
            caret = new DesktopTextCaret(this, 0, 0, 1, 16);
            return HasCaret;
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
