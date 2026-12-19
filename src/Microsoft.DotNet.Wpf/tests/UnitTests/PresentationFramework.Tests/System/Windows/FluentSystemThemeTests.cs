// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using ProGPU.Wpf.Interop;

namespace System.Windows;

/// <summary>
/// Fluent as the system theme (AppContext switch LibreWPF.Themes.FluentAsSystemTheme): it sits where Aero2 does, below every
/// application, window and element dictionary, instead of being merged into Application.Resources (ThemeMode). Each test runs in a process
/// of its own, since the system theme is process-wide.
/// </summary>
public class FluentSystemThemeTests
{
    [Fact]
    public void AnImplicitStyleWithoutBasedOn_KeepsFluentsTemplate()
    {
        // With ThemeMode, Fluent's Button style is an implicit style in Application.Resources, so an implicit style nearer the button
        // replaces it and the button falls back to Aero2's template (dotnet/wpf#9889). A theme style is applied under any implicit style.
        Run(() => OnUiThread(() =>
        {
            ControlTemplate fluentTemplate = FluentTemplate(typeof(Button));
            var panel = new StackPanel();
            panel.Resources[typeof(Button)] = new Style(typeof(Button)) { Setters = { new Setter(Control.FontSizeProperty, 20.0) } };
            var button = new Button { Content = "x" };
            panel.Children.Add(button);
            panel.Measure(new Size(200, 200));

            button.FontSize.Should().Be(20);
            button.Template.Should().BeSameAs(fluentTemplate);
        }));
    }

    [Fact]
    public void AStyleBasedOnTheButtonType_KeepsFluentsTemplate()
    {
        Run(() => OnUiThread(() =>
        {
            ControlTemplate fluentTemplate = FluentTemplate(typeof(Button));
            var panel = new StackPanel();
            var basedOn = (Style)panel.FindResource(typeof(Button));
            panel.Resources[typeof(Button)] = new Style(typeof(Button), basedOn) { Setters = { new Setter(Control.FontSizeProperty, 20.0) } };
            var button = new Button { Content = "x" };
            panel.Children.Add(button);
            panel.Measure(new Size(200, 200));

            button.FontSize.Should().Be(20);
            button.Template.Should().BeSameAs(fluentTemplate);
        }));
    }

    [Fact]
    public void TheDictionary_FollowsThePlatformFromDarkToLight()
    {
        Run(() => OnUiThread(() =>
        {
            var source = new ThemeSource(PortableSystemTheme.Dark);
            using IDisposable registration = PortableWpfServiceRegistry.RegisterSystemThemeSource(source);

            // A string key is looked for in the system theme once it is known to be Fluent, which the first type lookup settles (an
            // application always makes one before it needs a brush).
            FluentTemplate(typeof(Button));
            SystemResources.FindResourceInternal("TextFillColorPrimary").Should().Be(Color.FromRgb(0xFF, 0xFF, 0xFF));

            source.Change(PortableSystemTheme.Light);

            SystemResources.FindResourceInternal("TextFillColorPrimary").Should().Be(Color.FromArgb(0xE4, 0, 0, 0));
        }));
    }

    [Fact]
    public void ASecondUIThread_UsesTheSameThemeDictionary()
    {
        // Fluent's dictionaries were written for one UI thread: some brushes take their color with DynamicResource and cannot be frozen,
        // and what cannot be frozen belongs to the thread that loaded it.
        Run(() => OnUiThread(() =>
        {
            UseControls();
            Exception? failure = null;
            var second = new Thread(() =>
            {
                try { UseControls(); }
                catch (Exception exception) { failure = exception; }
            });
            if (OperatingSystem.IsWindows()) second.SetApartmentState(ApartmentState.STA);
            second.Start();
            second.Join();
            failure.Should().BeNull();
        }));
    }

    private static void UseControls()
    {
        // Without a measure pass, which needs ProGPU's geometry services: styles and templates are applied, and the brushes read.
        var accent = new Button { Content = "accent", Style = (Style)SystemResources.FindResourceInternal("AccentButtonStyle") };
        Control[] controls = [accent, new ProgressBar { IsIndeterminate = true }, new CheckBox { IsChecked = null }, new DataGrid(), new Button()];
        foreach (Control control in controls)
        {
            control.BeginInit();
            control.EndInit();
            control.ApplyTemplate().Should().BeTrue(control.GetType().Name);
            ReadBrush(control.Background);
            ReadBrush(control.BorderBrush);
            ReadBrush(control.Foreground);
        }

        // These take their color with DynamicResource in Fluent's dictionaries.
        foreach (string key in new[] { "AccentButtonBorderBrushPressed", "ProgressBarIndeterminateBackground" })
        {
            ((SolidColorBrush)SystemResources.FindResourceInternal(key)).Color.A.Should().Be(0, key);
        }

        // And this one an accent color of the platform, through Fluent's DynamicResource alias of a SystemColors key.
        var accentBrush = (SolidColorBrush)SystemResources.FindResourceInternal("AccentButtonBackground");
        accentBrush.IsFrozen.Should().BeTrue();
        accentBrush.Color.Should().Be(SystemColors.AccentColorDark1);
    }

    // Reading a property of a Freezable that is not frozen checks that it is on its own thread.
    private static void ReadBrush(Brush? brush) => _ = brush?.Opacity;

    private static ControlTemplate FluentTemplate(Type type)
    {
        var style = (Style)SystemResources.FindResourceInternal(type);
        SystemResources.IsFluentSystemTheme.Should().BeTrue();
        for (Style? s = style; s != null; s = s.BasedOn)
        {
            if (s.Setters.OfType<Setter>().FirstOrDefault(setter => setter.Property == Control.TemplateProperty)?.Value is ControlTemplate template)
            {
                return template;
            }
        }

        throw new InvalidOperationException($"Fluent's {type.Name} style sets no template.");
    }

    // The test body runs in a process of its own (RemoteExecutor runs a non-capturing delegate), on a UI thread with the switch set.
    private static void Run(Action test) => Microsoft.DotNet.RemoteExecutor.RemoteExecutor.Invoke(test).Dispose();

    private static void OnUiThread(Action body)
    {
        AppContext.SetSwitch("LibreWPF.Themes.FluentAsSystemTheme", true);
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception exception) { failure = exception; }
        });
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure.Should().BeNull();
    }

    private sealed class ThemeSource(PortableSystemTheme theme) : IPortableSystemThemeSource
    {
        private PortableSystemTheme _theme = theme;

        public PortableWpfServiceKey ServiceKey => PortableWpfServiceKey.PresentationFramework;

        public event EventHandler? SystemThemeChanged;

        public bool TryGetSystemTheme(out PortableSystemTheme theme)
        {
            theme = _theme;
            return true;
        }

        public void Change(PortableSystemTheme theme)
        {
            _theme = theme;
            SystemThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
