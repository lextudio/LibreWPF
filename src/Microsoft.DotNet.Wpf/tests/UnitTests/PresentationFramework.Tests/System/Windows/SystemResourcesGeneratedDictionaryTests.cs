// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Markup;

// The theme information WPF reads for an assembly's generic dictionary: "themes/generic.xaml" in the assembly itself.
[assembly: ThemeInfo(ResourceDictionaryLocation.None, ResourceDictionaryLocation.SourceAssembly)]

namespace System.Windows;

/// <summary>
/// The seam between WPF's theme lookup (SystemResources) and the registry of dictionaries compiled by the XAML source generator. It drives
/// the real ResourceDictionaries class, the one WPF uses per assembly, so the two phases below are what an application sees: with nothing
/// registered the lookup takes the unchanged BAML path, and with a generated generic dictionary registered under the assembly's name it
/// is found (without BAML).
/// </summary>
public class SystemResourcesGeneratedDictionaryTests
{
    private sealed class Probe { }

    [Fact]
    public void TheGenericDictionary_FallsBackToBamlWhenNothingIsRegistered_ThenUsesTheRegisteredOne()
    {
        var assembly = typeof(Probe).Assembly;

        // Phase 1, every ordinary application: nothing registered. The lookup must not throw and must find no dictionary (this
        // assembly has no BAML either), i.e. take the old path unchanged.
        new SystemResources.ResourceDictionaries(assembly).LoadGenericDictionary(isTraceEnabled: false)
            .Should().BeNull();

        // Phase 2, an XSG-compiled library: its module initializer registers the generic dictionary under the assembly's name.
        // A new ResourceDictionaries instance (WPF keeps one per assembly and caches the result of the first lookup).
        XamlSourceGeneratedResources.RegisterDictionary(assembly, "themes/generic.xaml", () => new ResourceDictionary { [typeof(Probe)] = "generated" });

        var dictionary = new SystemResources.ResourceDictionaries(assembly).LoadGenericDictionary(isTraceEnabled: false);

        dictionary.Should().NotBeNull();
        dictionary[typeof(Probe)].Should().Be("generated");
    }

    [Fact]
    public void PresentationFramework_WithoutThePlatformTheme_UsesFluentOnAPhone()
    {
        // In a process of its own: the system theme is process-wide.
        Microsoft.DotNet.RemoteExecutor.RemoteExecutor.Invoke(() =>
        {
            AppContext.SetSwitch("LibreWPF.Themes.FluentAsSystemTheme", true);
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { CheckFluentAsTheSystemTheme(); }
                catch (Exception exception) { failure = exception; }
            });
            if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            failure.Should().BeNull();
        }).Dispose();
    }

    private static void CheckFluentAsTheSystemTheme()
    {
        // This test host has PresentationFramework.Fluent next to it and no other theme, like a phone application.
        File.Exists(Path.Combine(AppContext.BaseDirectory, "PresentationFramework.Aero2.dll")).Should().BeFalse();

        // A derived type finds its template only through the system theme, and Fluent's styles set OverridesDefaultStyle.
        var control = new DerivedUserControl { Content = "x" };
        control.ApplyTemplate().Should().BeTrue();
        control.Template.Should().NotBeNull();

        SystemResources.IsFluentSystemTheme.Should().BeTrue();
        SystemResources.FindResourceInternal("ControlFillColorDefaultBrush").Should().BeAssignableTo<System.Windows.Media.Brush>();
        // This one takes its color dynamically and cannot be frozen.
        SystemResources.FindResourceInternal("AccentButtonBorderBrushPressed").Should().BeAssignableTo<System.Windows.Media.Brush>();
        SystemResources.FindResourceInternal(System.Windows.Controls.DataGridComboBoxColumn.TextBlockComboBoxStyleKey).Should().BeOfType<Style>();
        SystemResources.FindResourceInternal(System.Windows.Controls.DataGrid.FocusBorderBrushKey).Should().BeAssignableTo<System.Windows.Media.Brush>();
        foreach (var part in new[]
        {
            typeof(System.Windows.Controls.DataGridCell), typeof(System.Windows.Controls.DataGridRow),
            typeof(System.Windows.Controls.Primitives.DataGridRowHeader), typeof(System.Windows.Controls.Primitives.DataGridCellsPresenter),
            typeof(System.Windows.Controls.Primitives.CalendarItem), typeof(System.Windows.Controls.Primitives.CalendarButton),
            typeof(System.Windows.Controls.Primitives.CalendarDayButton)
        })
        {
            SystemResources.FindResourceInternal(part).Should().BeOfType<Style>(part.Name).Which.TargetType.Should().Be(part);
            var element = (System.Windows.Controls.Control)Activator.CreateInstance(part)!;
            element.BeginInit();
            element.EndInit();
            element.ApplyTemplate().Should().BeTrue(part.Name);
        }
    }

    private sealed class DerivedUserControl : System.Windows.Controls.UserControl { }

    private static (ResourceDictionary? Dictionary, object?[] Args) LoadByName(string assemblyName, string resourceName)
    {
        // The assembly could not be loaded (NativeAOT: a theme assembly has no metadata), so only its name is known: assembly == null.
        var method = typeof(SystemResources.ResourceDictionaries).GetMethod("LoadDictionaryOrGenerated",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var instance = new SystemResources.ResourceDictionaries(typeof(Probe).Assembly);
        var args = new object?[] { null, assemblyName, resourceName, false, null };
        var result = (ResourceDictionary?)method.Invoke(instance, args);
        return (result, args);
    }

    private static int s_themeInitializerRuns;

    /// <summary>Called by the module initializer of the theme assembly emitted below.</summary>
    public static void OnThemeInitialized() => s_themeInitializerRuns++;

    [Fact]
    public void AnExternalThemeAssembly_WithoutKnownTypeHelper_HasItsModuleInitializerRun()
    {
        // A theme a trimmer has been over: its dictionaries register from the module initializer, and the KnownTypeHelper type WPF
        // looks up by name is gone, so nothing else uses the assembly's code.
        const string name = "PresentationFramework.Tests.generic";
        var builder = new System.Reflection.Emit.PersistedAssemblyBuilder(new System.Reflection.AssemblyName(name), typeof(object).Assembly);
        var module = builder.DefineDynamicModule(name);
        var il = module.DefineGlobalMethod(".cctor",
            System.Reflection.MethodAttributes.Static | System.Reflection.MethodAttributes.SpecialName | System.Reflection.MethodAttributes.RTSpecialName,
            typeof(void), Type.EmptyTypes).GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Call, typeof(SystemResourcesGeneratedDictionaryTests).GetMethod(nameof(OnThemeInitialized))!);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        module.CreateGlobalFunctions();
        var image = new System.IO.MemoryStream();
        builder.Save(image);
        image.Position = 0;

        System.Reflection.Assembly? Resolve(System.Runtime.Loader.AssemblyLoadContext context, System.Reflection.AssemblyName requested) =>
            requested.Name == name ? context.LoadFromStream(image) : null;

        var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(SystemResources).Assembly)!;
        context.Resolving += Resolve;
        try
        {
            var method = typeof(SystemResources.ResourceDictionaries).GetMethod("LoadExternalAssembly",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var args = new object?[] { false, true, null, null };
            method.Invoke(new SystemResources.ResourceDictionaries(typeof(Probe).Assembly), args);

            args[2].Should().NotBeNull();
            s_themeInitializerRuns.Should().Be(1);
        }
        finally
        {
            context.Resolving -= Resolve;
        }
    }

    [Fact]
    public void ByName_WhenTheAssemblyCannotBeLoaded_TheRegisteredDictionaryIsFound()
    {
        const string name = "Test.NativeAot.Theme";
        XamlSourceGeneratedResources.RegisterDictionary(name, "themes/byname.xaml", () => new ResourceDictionary { ["k"] = "by name" });

        var (dictionary, args) = LoadByName(name, "themes/byname");

        dictionary.Should().NotBeNull();
        dictionary!["k"].Should().Be("by name");
        args[4].Should().BeNull("a generated dictionary has no BAML source URI");
    }

    [Fact]
    public void ByName_WhenNothingIsRegistered_AndNoAssembly_TheAnswerIsNoDictionary_WithoutThrowing()
    {
        var (dictionary, _) = LoadByName("Test.NativeAot.Unregistered", "themes/none");

        dictionary.Should().BeNull();
    }
}
