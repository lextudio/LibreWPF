// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Controls;

namespace System.Windows.Tests;

public sealed class WindowTemplateOrFlowDirectionChangedTests
{
    [Fact]
    public void RaisedAfterTemplateAndFlowDirectionChangeOnly()
    {
        RunInUiApartment(() =>
        {
            var window = new Window();
            var template = new ControlTemplate(typeof(Window));
            var senders = new List<object?>();
            var observedTemplates = new List<ControlTemplate>();
            var observedDirections = new List<FlowDirection>();
            EventHandler handler = (sender, _) =>
            {
                senders.Add(sender);
                observedTemplates.Add(window.Template);
                observedDirections.Add(window.FlowDirection);
            };

            window.TemplateOrFlowDirectionChanged += handler;

            window.Template = template;
            Assert.Single(senders);
            Assert.Same(window, senders[0]);
            Assert.Same(template, observedTemplates[0]);

            window.FlowDirection = FlowDirection.RightToLeft;
            Assert.Equal(2, senders.Count);
            Assert.Equal(FlowDirection.RightToLeft, observedDirections[1]);

            window.Title = "unrelated";
            window.Width = 123;
            Assert.Equal(2, senders.Count);

            window.TemplateOrFlowDirectionChanged -= handler;
            window.FlowDirection = FlowDirection.LeftToRight;
            Assert.Equal(2, senders.Count);
        });
    }

    [Fact]
    public void RaisedForSubclassThatOverridesOnPropertyChangedAndCallsBase()
    {
        RunInUiApartment(() =>
        {
            var window = new OverridingWindow();
            int raised = 0;
            window.TemplateOrFlowDirectionChanged += (_, _) => raised++;

            window.FlowDirection = FlowDirection.RightToLeft;

            Assert.Equal(1, raised);
            Assert.True(window.OverrideCalls > 0);
        });
    }

    private sealed class OverridingWindow : Window
    {
        public int OverrideCalls { get; private set; }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            OverrideCalls++;
            base.OnPropertyChanged(e);
        }
    }

    private static void RunInUiApartment(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30))) throw new TimeoutException("Window property event fixture timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
