// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace System.Windows;

/// <summary>
/// A docking library's floating window without a native child window: its content is a visual child of the window and a
/// logical child of the docking manager, which the window also names as its parent.
/// </summary>
[Collection("Sequential")]
public sealed class CommandFocusScopeTests
{
    private const int Limit = 50;

    [Fact]
    public void AnUnhandledCommandIsAskedOnceWhenTheParentScopeRemembersTheContent() => OwnDispatcherThread.Run(() =>
    {
        var tree = new Tree();
        FocusManager.SetFocusedElement(tree.Main, tree.Content);

        Assert.Same(tree.Main, FocusManager.GetFocusScope(tree.Content));
        Assert.False(tree.CanExecute(tree.Content, tree.Content, out int asked));
        Assert.Equal(1, asked);
    });

    [Fact]
    public void TheCommandContinuesToTheBindingsOfTheParentScope() => OwnDispatcherThread.Run(() =>
    {
        var tree = new Tree();
        FocusManager.SetFocusedElement(tree.Main, tree.Content);
        int executed = 0;
        tree.Main.CommandBindings.Add(new CommandBinding(tree.Command, (_, _) => executed++, (_, e) => e.CanExecute = true));

        Assert.True(tree.CanExecute(tree.Content, tree.Content, out int asked));
        Assert.Equal(1, asked);
        tree.Command.Execute(null, tree.Content);
        Assert.Equal(1, executed);
    });

    [Fact]
    public void ACommandStillMovesToAFocusedElementOutsideTheWindow() => OwnDispatcherThread.Run(() =>
    {
        var tree = new Tree();
        FocusManager.SetFocusedElement(tree.Main, tree.Editor);
        tree.Editor.CommandBindings.Add(new CommandBinding(tree.Command, (_, _) => { }, (_, e) => e.CanExecute = true));

        Assert.True(tree.CanExecute(tree.Content, tree.Editor, out int asked));
        Assert.Equal(1, asked);
    });

    private sealed class Tree
    {
        internal Tree()
        {
            FocusManager.SetIsFocusScope(Main, true);
            Main.Children.Add(Manager);
            Manager.Children.Add(Editor);
            Manager.AddLogical(Content);
            Window = new FloatingWindow(Content, Manager);
            FocusManager.SetIsFocusScope(Window, true);
        }

        internal RoutedCommand Command { get; } = new("Test", typeof(CommandFocusScopeTests));
        internal Grid Main { get; } = new();
        internal DockingManager Manager { get; } = new();
        internal Border Editor { get; } = new() { Focusable = true };
        internal Border Content { get; } = new() { Focusable = true };
        internal FloatingWindow Window { get; }

        // Counts how often the command asks an element, and ends an endless transfer before the stack does.
        internal bool CanExecute(IInputElement target, UIElement counted, out int asked)
        {
            int count = 0;
            CommandManager.AddPreviewCanExecuteHandler(counted, (_, e) => e.Handled = ++count >= Limit);
            bool result = Command.CanExecute(null, target);
            asked = count;
            return result;
        }
    }

    private sealed class DockingManager : Grid
    {
        internal void AddLogical(object child) => AddLogicalChild(child);
    }

    private sealed class FloatingWindow : FrameworkElement
    {
        private readonly Visual _content;
        private readonly DependencyObject _manager;

        internal FloatingWindow(Visual content, DependencyObject manager)
        {
            _content = content;
            _manager = manager;
            AddVisualChild(content);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _content;
        protected internal override DependencyObject GetUIParentCore() => _manager;
    }
}
