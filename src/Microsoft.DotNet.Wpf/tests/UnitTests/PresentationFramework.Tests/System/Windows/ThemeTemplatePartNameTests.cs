// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;

namespace System.Windows;

/// <summary>
/// The themes are compiled by the XAML source generator. The parts of their templates carry their x:Name as the element's
/// Name, as the XAML reader leaves them: applications look for a part by it, and UI Automation uses it as the AutomationId.
/// </summary>
public class ThemeTemplatePartNameTests
{
    [WpfFact]
    public void APartHasItsName_InEveryInstanceOfTheTemplate_AndFindNameReturnsIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // The theme needs a geometry provider elsewhere, which these tests do not register.
        }

        CheckBox first = new() { Content = "first" };
        CheckBox second = new() { Content = "second" };
        StackPanel panel = new() { Children = { first, second } };
        panel.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/PresentationFramework.Fluent;component/Themes/Fluent.Light.xaml", UriKind.Relative)
        });
        panel.Measure(new Size(200, 200));
        panel.Arrange(new Rect(0, 0, 200, 200));

        List<FrameworkElement> firstParts = NamedParts(first);
        List<FrameworkElement> secondParts = NamedParts(second);

        Assert.NotEmpty(firstParts);
        Assert.Equal(firstParts.Select(part => part.Name), secondParts.Select(part => part.Name));
        Assert.All(firstParts, part => Assert.Same(part, first.Template.FindName(part.Name, first)));
        Assert.All(secondParts, part => Assert.Same(part, second.Template.FindName(part.Name, second)));
    }

    private static List<FrameworkElement> NamedParts(CheckBox owner)
    {
        List<FrameworkElement> parts = new();
        void Walk(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is FrameworkElement { Name.Length: > 0 } part && ReferenceEquals(part.TemplatedParent, owner))
                {
                    parts.Add(part);
                }
                Walk(child);
            }
        }
        Walk(owner);
        return parts;
    }
}
