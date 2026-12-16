using System.Collections;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using LibreWPF.Xaml.SourceGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace LibreWPF.Xaml.SourceGenerator.Tests;

/// <summary>
/// Compiled bindings (<c>LibreWpfCompiledBindings</c>) and loose ResourceDictionaries (themes) on the XSG path.
///
/// A compiled binding is a stock <c>Binding</c> whose <c>PropertyPath</c> carries one generated PropertyDescriptor per step, the
/// early-bound accessor WPF's PropertyPathWorker already accepts: it reads, writes and listens through the descriptor, so the
/// engine never reflects over the source type. The runtime tests compile the generated code against small WPF stand-ins (the real
/// PropertyDescriptor from the BCL) and drive the descriptors the way the binding engine does.
/// </summary>
public class CompiledBindingsTests
{
    private const string ViewModels = """
        namespace Sample.Vm
        {
            public class Person : System.ComponentModel.INotifyPropertyChanged
            {
                private string _name = "Ada";
                public string Name { get => _name; set { _name = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Name))); } }
                public int Age { get; } = 36;
                public void Remove() { }
                public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            }
            public class MainVm
            {
                public Person Person { get; set; } = new Person();
                public System.Collections.Generic.List<Person> People { get; } = new();
            }
            public static class StaticCulture { public static System.Globalization.CultureInfo Invariant => System.Globalization.CultureInfo.InvariantCulture; }
        }
        """;

    private const string Window = """
        <Window x:Class="Sample.MainWindow"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:vm="clr-namespace:Sample.Vm"
                x:DataType="vm:MainVm">
          <Grid>
            <TextBox Text="{Binding Person.Name, Mode=TwoWay}" />
            <TextBlock Text="{Binding Path=Person.Age}" />
          </Grid>
        </Window>
        """;

    // ---- generated code -------------------------------------------------------------------------------------------------------

    [Fact]
    public void UnderXDataType_APropertyPathIsCompiledToTypedDescriptors()
    {
        var (code, diagnostics) = Generate(Window);
        Assert.Empty(diagnostics);
        Assert.Contains("new global::System.Windows.PropertyPath(\"(0).(1)\", new __XsgCompiledProperty<global::Sample.Vm.MainVm, global::Sample.Vm.Person>(\"Person\"", code);
        Assert.Contains("new __XsgCompiledProperty<global::Sample.Vm.Person, string>(\"Name\", static o => o.Name!, static (o, v) => o.Name = v)", code);
        Assert.Contains("Mode = global::System.Windows.Data.BindingMode.TwoWay", code);
        Assert.Contains("private sealed class __XsgCompiledProperty<TOwner, TValue>", code);
        Assert.DoesNotContain("Binding(\"Person.Name\")", code);
        Assert.DoesNotContain(".DataType =", code); // a directive, never a property
    }

    [Fact]
    public void AReadOnlyProperty_HasNoSetter()
    {
        var (code, _) = Generate(Window);
        Assert.Contains("new __XsgCompiledProperty<global::Sample.Vm.Person, int>(\"Age\", static o => o.Age!, null)", code);
    }

    [Fact]
    public void WithCompiledBindingsOff_EveryBindingIsTheReflectiveOne()
    {
        var (code, diagnostics) = Generate(Window, ("LibreWpfCompiledBindings", "false"));
        Assert.Empty(diagnostics);
        Assert.Contains("new global::System.Windows.Data.Binding(\"Person.Name\")", code);
        Assert.DoesNotContain("__XsgCompiledProperty", code);
    }

    [Fact]
    public void WithoutXDataType_NothingIsCompiledAndNothingIsReported()
    {
        var (code, diagnostics) = Generate(Window.Replace("x:DataType=\"vm:MainVm\"", ""));
        Assert.Empty(diagnostics);
        Assert.DoesNotContain("__XsgCompiledProperty", code);
    }

    [Fact]
    public void AWrongPath_IsABuildErrorAtTheBinding()
    {
        var (_, diagnostics) = Generate(Window.Replace("Person.Name", "Person.Nmae"));
        var error = Assert.Single(diagnostics);
        Assert.Equal("LWXSG0006", error.Id);
        Assert.Contains("MainWindow.xaml(7,", error.GetMessage());
        Assert.Contains("'Nmae'", error.GetMessage());
    }

    [Fact]
    public void AnUnknownDataType_IsABuildError()
    {
        var (_, diagnostics) = Generate(Window.Replace("vm:MainVm", "vm:Missing"));
        Assert.Contains(diagnostics, d => d.Id == "LWXSG0005");
    }

    [Fact]
    public void APathThatCannotBeCompiled_FallsBackWithAWarning()
    {
        var (code, diagnostics) = Generate(Window.Replace("Person.Name, Mode=TwoWay", "People[0].Name"));
        Assert.Equal("LWXSG0007", Assert.Single(diagnostics).Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostics[0].Severity);
        Assert.Contains("Binding(\"People[0].Name\")", code);
    }

    [Fact]
    public void CompileBindingsFalse_TurnsCompilationOffBelowIt()
    {
        var (code, diagnostics) = Generate(Window.Replace("<TextBox ", "<TextBox x:CompileBindings=\"False\" "));
        Assert.Empty(diagnostics);
        Assert.Contains("Binding(\"Person.Name\")", code);
        Assert.Contains("__XsgCompiledProperty<global::Sample.Vm.Person, int>", code); // the sibling still compiles
        Assert.DoesNotContain(".CompileBindings", code);
    }

    [Fact]
    public void ADataTemplate_ScopesItsChildrenToItsDataType_AndATemplateWithoutOneEndsTheScope()
    {
        const string xaml = """
            <Window x:Class="Sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:vm="clr-namespace:Sample.Vm"
                    x:DataType="vm:MainVm">
              <Window.Resources>
                <DataTemplate x:Key="typed" DataType="{x:Type vm:Person}"><TextBlock Text="{Binding Name}" /></DataTemplate>
                <DataTemplate x:Key="untyped"><TextBlock Text="{Binding Whatever}" /></DataTemplate>
              </Window.Resources>
            </Window>
            """;
        var (code, diagnostics) = Generate(xaml);
        Assert.Empty(diagnostics);
        Assert.Contains("__XsgCompiledProperty<global::Sample.Vm.Person, string>(\"Name\"", code);
        Assert.Contains("Binding(\"Whatever\")", code);
    }

    [Fact]
    public void AnElementThatSetsItsOwnDataContext_EndsTheScope_ButItsDataContextBindingIsCompiled()
    {
        const string xaml = """
            <Window x:Class="Sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:vm="clr-namespace:Sample.Vm"
                    x:DataType="vm:MainVm">
              <Grid>
                <TextBlock DataContext="{Binding Person}" Text="{Binding Name}" />
                <TextBlock DataContext="{Binding Person}" x:DataType="vm:Person" Text="{Binding Name}" />
              </Grid>
            </Window>
            """;
        var (code, diagnostics) = Generate(xaml);
        Assert.Empty(diagnostics);
        Assert.Contains("Binding(\"Name\")", code);                                               // first TextBlock: scope ended
        Assert.Contains("__XsgCompiledProperty<global::Sample.Vm.Person, string>(\"Name\"", code);  // second: own x:DataType
        Assert.Contains("__XsgCompiledProperty<global::Sample.Vm.MainVm, global::Sample.Vm.Person>(\"Person\"", code);
    }

    // ---- run time -------------------------------------------------------------------------------------------------------------

    private const string WpfStandIns = """
        namespace System.Windows.Markup
        {
            public abstract class MarkupExtension { public abstract object ProvideValue(System.IServiceProvider serviceProvider); }
            public interface IProvideValueTarget { object TargetObject { get; } object TargetProperty { get; } }
            public static class XamlSourceGeneratedResources
            {
                public static void RegisterComponent(string assemblyName, string resourcePath, System.Func<object> factory) { }
            }
        }
        namespace System.Windows.Navigation
        {
            public static class BaseUriHelper
            {
                public static readonly System.Windows.DependencyProperty BaseUriProperty = new();
                // As the real one: its static constructor is what registers the pack scheme. Another test may be registering it too.
                static BaseUriHelper()
                {
                    try { if (!System.UriParser.IsKnownScheme("pack")) System.UriParser.Register(new System.GenericUriParser(System.GenericUriParserOptions.GenericAuthority), "pack", -1); }
                    catch (System.InvalidOperationException) { }
                }
            }
        }
        namespace System.Windows
        {
            public class DependencyProperty { public static readonly object UnsetValue = new object(); }
            public class DependencyObject { public void SetValue(DependencyProperty dp, object value) { } }
            public class FrameworkElement : DependencyObject
            {
                public static System.Collections.Generic.List<System.Windows.Data.BindingBase> Bindings = new();
                public static System.Collections.Generic.List<DependencyObject> BoundObjects = new();
                public void SetBinding(DependencyProperty dp, System.Windows.Data.BindingBase binding) => Bindings.Add(binding);
                public object FindResource(object key) => null;
            }
            public class Window : FrameworkElement { public object Content { get; set; } }
            public sealed class PropertyPath
            {
                public PropertyPath(string path, params object[] parameters) { Path = path; PathParameters = parameters; }
                public string Path { get; }
                public object[] PathParameters { get; }
            }
        }
        namespace System.Windows.Data
        {
            public interface IValueConverter { }
            public enum BindingMode { TwoWay, OneWay, OneTime, OneWayToSource, Default }
            public abstract class BindingBase { }
            public class Binding : BindingBase
            {
                public Binding() { }
                public Binding(string path) { Path = new System.Windows.PropertyPath(path); }
                public System.Windows.PropertyPath Path { get; set; }
                public BindingMode Mode { get; set; }
                public object Source { get; set; }
                public IValueConverter Converter { get; set; }
                public System.Collections.Generic.List<object> ValidationRules { get; } = new();
            }
            public static class BindingOperations
            {
                public static void SetBinding(System.Windows.DependencyObject target, System.Windows.DependencyProperty dp, BindingBase binding)
                {
                    System.Windows.FrameworkElement.Bindings.Add(binding);
                    System.Windows.FrameworkElement.BoundObjects.Add(target);
                }
            }
        }
        namespace System.Windows.Controls
        {
            public class Panel : FrameworkElement { public System.Collections.Generic.List<object> Children { get; } = new(); }
            public class Grid : Panel { }
            public class Image : FrameworkElement { public System.Windows.Media.ImageSource Source { get; set; } }
            public class TextBlock : FrameworkElement { public static readonly DependencyProperty TextProperty = new(); }
            public class TextBox : FrameworkElement { public static readonly DependencyProperty TextProperty = new(); public string Text { get; set; } }
        }
        namespace System.Windows.Media { public class ImageSource { } }
        namespace System.Windows.Media.Imaging { public class BitmapImage : System.Windows.Media.ImageSource { public BitmapImage(System.Uri uri) { } } }
        namespace Sample
        {
            public class Rule { }
            // Like CollectionViewSource: a DependencyObject that is not an element, so it has no SetBinding of its own.
            public class Holder : System.Windows.DependencyObject
            {
                public static readonly System.Windows.DependencyProperty SourceProperty = new();
                public object Source { get; set; }
            }
        }
        namespace Sample
        {
            public partial class MainWindow : System.Windows.Window { public MainWindow() => InitializeComponent(); }
        }
        """;

    [Fact]
    public void TheDescriptors_ReadWriteAndNotifyWithoutReflection()
    {
        var context = new AssemblyLoadContext("xsg-compiled-bindings", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(Compile(Window)));
            Activator.CreateInstance(assembly.GetType("Sample.MainWindow", throwOnError: true)!);
            var bindings = (IList)assembly.GetType("System.Windows.FrameworkElement")!.GetField("Bindings")!.GetValue(null)!;
            Assert.Equal(2, bindings.Count);

            PropertyDescriptor[] StepsOf(object binding)
            {
                var path = binding.GetType().GetProperty("Path")!.GetValue(binding)!;
                return ((object[])path.GetType().GetProperty("PathParameters")!.GetValue(path)!).Cast<PropertyDescriptor>().ToArray();
            }

            var nameSteps = StepsOf(bindings[0]!);
            var ageSteps = StepsOf(bindings[1]!);
            var vmType = assembly.GetType("Sample.Vm.MainVm", throwOnError: true)!;
            var vm = Activator.CreateInstance(vmType)!;

            // What PropertyPathWorker does per level: GetValue on the item, listen by the descriptor's Name.
            Assert.Equal(["Person", "Name"], nameSteps.Select(s => s.Name));
            Assert.Equal(vmType, nameSteps[0].ComponentType);
            Assert.Equal(typeof(string), nameSteps[1].PropertyType);
            var person = nameSteps[0].GetValue(vm)!;
            Assert.Equal("Ada", nameSteps[1].GetValue(person));

            // TwoWay write-back: the setter runs, the source raises its own PropertyChanged, ValueChanged subscribers hear it.
            var heard = new List<string>();
            ((INotifyPropertyChanged)person).PropertyChanged += (_, e) => heard.Add("inpc:" + e.PropertyName);
            nameSteps[1].AddValueChanged(person, (_, _) => heard.Add("descriptor"));
            Assert.False(nameSteps[1].IsReadOnly);
            nameSteps[1].SetValue(person, "Grace");
            Assert.Equal("Grace", nameSteps[1].GetValue(person));
            Assert.Equal(["inpc:Name", "descriptor"], heard);

            // A get-only property is read-only, so a TwoWay binding fails the way the reflective path does.
            Assert.True(ageSteps[1].IsReadOnly);
            Assert.Equal(36, ageSteps[1].GetValue(person));
            Assert.Throws<InvalidOperationException>(() => ageSteps[1].SetValue(person, 1));

            // An item of the wrong type is not an exception: it is "no value", as a missing property is for the engine.
            Assert.Same(assembly.GetType("System.Windows.DependencyProperty")!.GetField("UnsetValue")!.GetValue(null), nameSteps[1].GetValue(vm));
        }
        finally
        {
            context.Unload();
        }
    }

    // ---- loose ResourceDictionary (themes) ------------------------------------------------------------------------------------

    private const string Generic = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <SolidColorBrush x:Key="Accent" Color="Red" />
        </ResourceDictionary>
        """;

    private const string DictionaryStandIns = """
        namespace System.Windows
        {
            public class ResourceDictionary : System.Collections.Generic.Dictionary<object, object>
            {
                public System.Collections.Generic.List<ResourceDictionary> MergedDictionaries { get; } = new();
                public bool Contains(object key) => ContainsKey(key);
                public new object this[object key]
                {
                    get
                    {
                        var v = base[key]; var canCache = false;
                        if (v is System.Windows.Markup.XamlSourceGeneratedResources.LazyEntry lazy) { v = lazy.Create(); canCache = lazy.Shared; }
                        else OnGettingValue(key, ref v, out canCache);
                        if (canCache) base[key] = v; return v;
                    }
                    set => base[key] = value;
                }
                protected virtual void OnGettingValue(object key, ref object value, out bool canCache) { canCache = false; }
            }
            public class Application { public static Application Current => null; public object TryFindResource(object key) => null; }
            public class ResourceReferenceKeyNotFoundException : System.Exception { public ResourceReferenceKeyNotFoundException(string m, object k) : base(m) { } }
        }
        namespace System.Windows.Media
        {
            public struct Color { }
            public static class Colors { public static Color Red => default; }
            public class SolidColorBrush { public Color Color { get; set; } }
        }
        namespace System.Windows.Markup
        {
            public static class XamlSourceGeneratedResources
            {
                public static readonly System.Collections.Generic.Dictionary<string, System.Func<System.Windows.ResourceDictionary>> Registered = new();
                public static void RegisterDictionary(System.Reflection.Assembly assembly, string path, System.Func<System.Windows.ResourceDictionary> factory) => Registered[path] = factory;
                public static object DynamicResourceEntry(object resourceKey) => resourceKey;
                public static object ResolveEntry(object entry, System.Windows.ResourceDictionary scope) => entry;
                public sealed class LazyEntry
                {
                    private readonly System.Func<object> _create;
                    public LazyEntry(System.Func<object> create, bool shared) { _create = create; Shared = shared; }
                    public bool Shared { get; }
                    public bool IsCreating { get; private set; }
                    public object Create() { IsCreating = true; try { return _create(); } finally { IsCreating = false; } }
                }
                public static bool IsEntryBeingCreated(System.Windows.ResourceDictionary dictionary, object key) =>
                    ((System.Collections.Generic.Dictionary<object, object>)dictionary).TryGetValue(key, out var v) && v is LazyEntry { IsCreating: true };
            }
        }
        """;

    private const string LazyXaml = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <SolidColorBrush x:Key="Accent" Color="Red" />
          <Button x:Key="Uses" Content="{StaticResource Accent}" />
          <Button x:Key="Later" Content="{StaticResource Accent}" />
          <Button x:Key="LoopA" Content="{StaticResource LoopB}" />
          <Button x:Key="LoopB" Content="{StaticResource LoopA}" />
        </ResourceDictionary>
        """;

    private const string ButtonStandIn = """
        namespace System.Windows.Controls { public class Button { public object Content { get; set; } } }
        """;

    [Fact]
    public void ALazyEntry_ResolvesStaticResources_AndACycleEndsAsAnUnresolvedReference()
    {
        var context = new AssemblyLoadContext("xsg-lazy", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(Compile(LazyXaml, DictionaryStandIns + ButtonStandIn, "/src/Lib/Themes/Generic.xaml", ("MSBuildProjectDirectory", "/src/Lib"))));
            RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
            var registered = (IDictionary)assembly.GetType("System.Windows.Markup.XamlSourceGeneratedResources")!.GetField("Registered")!.GetValue(null)!;
            var dictionary = ((Delegate)registered["themes/generic.xaml"]!).DynamicInvoke()!;
            var indexer = dictionary.GetType().GetProperty("Item", [typeof(object)])!;

            var accent = indexer.GetValue(dictionary, ["Accent"])!;
            var uses = indexer.GetValue(dictionary, ["Uses"])!;
            Assert.Same(accent, uses.GetType().GetProperty("Content")!.GetValue(uses));
            // A cached entry is the same instance the next time.
            Assert.Same(uses, indexer.GetValue(dictionary, ["Uses"]));

            // A cycle ends as an unresolved reference, as when the entries were built in order (the key being created is not found in this dictionary).
            var loop = Assert.Throws<TargetInvocationException>(() => indexer.GetValue(dictionary, ["LoopA"]));
            Assert.Equal("ResourceReferenceKeyNotFoundException", loop.InnerException!.GetType().Name);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void ARootResourceDictionaryWithAClass_IsLazyToo_AndHasItsOwnFindResource()
    {
        const string xaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                x:Class="Sample.Res">
              <SolidColorBrush x:Key="Accent" Color="Red" />
              <SolidColorBrush x:Key="Once" x:Shared="False" Color="Red" />
            </ResourceDictionary>
            """;
        var (code, diagnostics) = Generate(xaml, path: "/src/Res.xaml", properties: [("MSBuildProjectDirectory", "/src")]);
        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0010");   // x:Shared=False of a lazy entry is honoured
        Assert.Contains("private object FindResource(object key)", code);
        Assert.Contains("new global::System.Windows.Markup.XamlSourceGeneratedResources.LazyEntry(__Create_", code);
        Assert.Contains("private object __Create_", code);
        Assert.Contains(", false)", code);
    }

    [Fact]
    public void ARootResourceDictionaryWithAClass_IsEager_WhenLazyDictionariesAreSwitchedOff()
    {
        const string xaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                x:Class="Sample.Res">
              <SolidColorBrush x:Key="Accent" Color="Red" />
            </ResourceDictionary>
            """;
        var (code, diagnostics) = Generate(xaml, path: "/src/Res.xaml", properties: [("MSBuildProjectDirectory", "/src"), ("LibreWpfLazyDictionaries", "false")]);
        Assert.Empty(diagnostics);
        Assert.DoesNotContain("LazyEntry", code);
        Assert.Contains("this[\"Accent\"] = ", code);
    }

    [Fact]
    public void ALooseResourceDictionary_CreatesItsEntriesLazily_UnlessSwitchedOff()
    {
        var (lazy, lazyDiagnostics) = Generate(Generic, path: "/src/Lib/Themes/Generic.xaml", properties: [("MSBuildProjectDirectory", "/src/Lib")]);
        Assert.Empty(lazyDiagnostics);
        Assert.DoesNotContain("OnGettingValue", lazy);   // ResourceDictionary resolves the entries itself
        Assert.Contains("private object __Create_", lazy);
        Assert.Contains("new global::System.Windows.Markup.XamlSourceGeneratedResources.LazyEntry(", lazy);

        var (eager, eagerDiagnostics) = Generate(Generic, path: "/src/Lib/Themes/Generic.xaml", properties: [("MSBuildProjectDirectory", "/src/Lib"), ("LibreWpfLazyDictionaries", "false")]);
        Assert.Empty(eagerDiagnostics);
        Assert.DoesNotContain("LazyEntry", eager);
        Assert.Contains("this[\"Accent\"] = ", eager);
    }

    [Fact]
    public void ALooseResourceDictionary_IsGeneratedAndRegisteredUnderItsThemePath()
    {
        var (code, diagnostics) = Generate(Generic, path: "/src/Lib/Themes/Generic.xaml", properties: [("MSBuildProjectDirectory", "/src/Lib")]);
        Assert.Empty(diagnostics);
        Assert.Contains("class __XsgResourceDictionary_themes_generic_xaml : global::System.Windows.ResourceDictionary", code);
        Assert.Contains("ResourcePath = \"themes/generic.xaml\"", code);
        Assert.Contains("this[\"Accent\"] = ", code);

        var context = new AssemblyLoadContext("xsg-themes", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(Compile(Generic, DictionaryStandIns, "/src/Lib/Themes/Generic.xaml", ("MSBuildProjectDirectory", "/src/Lib"))));
            RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
            var registered = (IDictionary)assembly.GetType("System.Windows.Markup.XamlSourceGeneratedResources")!.GetField("Registered")!.GetValue(null)!;
            var factory = (Delegate)registered["themes/generic.xaml"]!;
            var dictionary = factory.DynamicInvoke()!;
            // The stand-in's indexer (like the real ResourceDictionary's) creates a lazily registered entry on first access.
            var indexer = dictionary.GetType().GetProperty("Item", [typeof(object)])!;
            Assert.Equal("System.Windows.Media.SolidColorBrush", indexer.GetValue(dictionary, ["Accent"])!.GetType().FullName);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void AResourceDictionaryPath_ComesFromTheLinkWhenThereIsOne()
    {
        var (code, _) = Generate(Generic, path: "/elsewhere/Generic.xaml", fileProperties: [("build_metadata.AdditionalFiles.Link", "Themes\\Generic.xaml")]);
        Assert.Contains("ResourcePath = \"themes/generic.xaml\"", code);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------------------

    // ---- binding properties: generated, or reported, never dropped quietly ------------------------------------------------------

    private static string WindowWith(string binding) => $$"""
        <Window x:Class="Sample.MainWindow"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:vm="clr-namespace:Sample.Vm"
                x:DataType="vm:MainVm">
          <Grid><TextBlock Text="{{binding}}" /></Grid>
        </Window>
        """;

    private static void RunWindow(string xaml, Action<Assembly, IList, IList> check)
    {
        var context = new AssemblyLoadContext("xsg-generated-xaml", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(Compile(xaml)));
            Activator.CreateInstance(assembly.GetType("Sample.MainWindow", throwOnError: true)!);
            var element = assembly.GetType("System.Windows.FrameworkElement")!;
            check(assembly, (IList)element.GetField("Bindings")!.GetValue(null)!, (IList)element.GetField("BoundObjects")!.GetValue(null)!);
        }
        finally
        {
            context.Unload();
        }
    }

    private const string WindowStart = """
        <Window x:Class="Sample.MainWindow"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:sample="clr-namespace:Sample"
                xmlns:vm="clr-namespace:Sample.Vm"
                x:DataType="vm:MainVm">
        """;

    [Fact]
    public void ValidationRulesOfABindingElement_AreAddedToTheBinding()
    {
        RunWindow(WindowStart + """
              <Grid>
                <TextBox>
                  <TextBox.Text>
                    <Binding Path="Person.Name">
                      <Binding.ValidationRules><sample:Rule /></Binding.ValidationRules>
                    </Binding>
                  </TextBox.Text>
                </TextBox>
              </Grid>
            </Window>
            """, (assembly, bindings, _) =>
        {
            var rules = (IList)bindings[0]!.GetType().GetProperty("ValidationRules")!.GetValue(bindings[0])!;
            Assert.Single(rules);
            Assert.Equal("Rule", rules[0]!.GetType().Name);
        });
    }

    [Fact]
    public void ABindingOnAnObjectThatIsNotAnElement_UsesBindingOperations_AndSourceIsNotAUri()
    {
        RunWindow(WindowStart + """
              <Grid><sample:Holder Source="{Binding Person.Name}" /></Grid>
            </Window>
            """, (assembly, bindings, bound) =>
        {
            Assert.Single(bindings);
            Assert.Equal("Holder", bound[0]!.GetType().Name);
        });
    }

    [Fact]
    public void AParenthesizedPathToAnInternalTypeOfAnotherAssembly_IsFoundByNameWhenTheBindingIsCreated()
    {
        // (g:GlobalizationMode.Invariant): an internal class of System.Private.CoreLib, as the in-box themes read AccessibilitySwitches of
        // WindowsBase. The run-time path parser knows no prefix, so the generated code resolves the static property itself.
        var xaml = """
            <Window x:Class="Sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:g="clr-namespace:System.Globalization;assembly=System.Private.CoreLib">
              <Grid><TextBlock Text="{Binding Path=(g:GlobalizationMode.Invariant)}" /></Grid>
            </Window>
            """;

        RunWindow(xaml, (assembly, bindings, _) =>
        {
            Assert.Single(bindings);
            var path = bindings[0]!.GetType().GetProperty("Path")!.GetValue(bindings[0])!;
            var parameter = ((object[])path.GetType().GetProperty("PathParameters")!.GetValue(path)!).Single();
            Assert.Equal("Invariant", ((PropertyInfo)parameter).Name);
            Assert.True(((PropertyInfo)parameter).GetMethod!.IsStatic);
        });
        var (_, diagnostics) = Generate(xaml);
        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
    }

    [Fact]
    public void AParenthesizedPathInADataCondition_ToAnInternalTypeOfAnotherAssembly_IsFoundByName()
    {
        // The real failure site: a condition of a MultiDataTrigger in a theme (Aero2 reads AccessibilitySwitches this way).
        var xaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:g="clr-namespace:System.Globalization;assembly=System.Private.CoreLib">
              <Style TargetType="{x:Type Border}">
                <Style.Triggers>
                  <MultiDataTrigger>
                    <MultiDataTrigger.Conditions>
                      <Condition Binding="{Binding Path=(g:GlobalizationMode.Invariant)}" Value="false" />
                    </MultiDataTrigger.Conditions>
                  </MultiDataTrigger>
                </Style.Triggers>
              </Style>
            </ResourceDictionary>
            """;

        var (code, diagnostics) = Generate(xaml, "/src/Theme/Themes/Generic.xaml", [("MSBuildProjectDirectory", "/src/Theme")]);

        Assert.Contains("__XsgStaticPath(\"System.Globalization.GlobalizationMode, System.Private.CoreLib\", \"Invariant\", \"(g:GlobalizationMode.Invariant)\")", code);
        Assert.Contains("private static global::System.Windows.PropertyPath __XsgStaticPath(", code);
        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
    }

    private const string ConditionWithRules = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style TargetType="{x:Type Border}">
            <Style.Triggers>
              <DataTrigger Value="1">
                <DataTrigger.Binding>
                  <Binding Path="Name"><Binding.ValidationRules><Border /></Binding.ValidationRules></Binding>
                </DataTrigger.Binding>
              </DataTrigger>
            </Style.Triggers>
          </Style>
        </ResourceDictionary>
        """;

    [Fact]
    public void ALeftOutConstruct_IsAWarning_AndAnErrorInAotStrictMode()
    {
        var (_, lax) = Generate(ConditionWithRules, "/src/Theme/Themes/Generic.xaml", [("MSBuildProjectDirectory", "/src/Theme")]);
        var (_, strict) = Generate(ConditionWithRules, "/src/Theme/Themes/Generic.xaml", [("MSBuildProjectDirectory", "/src/Theme"), ("LibreWpfXsgAotStrict", "true")]);

        Assert.Contains(lax, d => d.Id == "LWXSG0008" && d.Severity == DiagnosticSeverity.Warning);
        Assert.Contains(strict, d => d.Id == "LWXSG0008" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ANotCompiledBinding_IsAWarning_AndAnErrorInAotStrictMode()
    {
        // A path through a base-typed source whose member no class can be chosen for stays reflective (LWXSG0007).
        var xaml = Window.Replace("{Binding Path=Person.Age}", "{Binding Path=Nope, RelativeSource={RelativeSource Self}}");
        var (_, lax) = Generate(xaml, "/src/MainWindow.xaml", [("LibreWpfCompiledBindings", "true")]);
        var (_, strict) = Generate(xaml, "/src/MainWindow.xaml", [("LibreWpfCompiledBindings", "true"), ("LibreWpfXsgAotStrict", "true")]);

        Assert.DoesNotContain(lax, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(strict, d => d.Id is "LWXSG0007" or "LWXSG0006" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void AParenthesizedPathWhoseAssemblyIsNotReferenced_IsStillReported()
    {
        var xaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:n="clr-namespace:Nowhere;assembly=Not.Referenced">
              <Style TargetType="{x:Type Border}">
                <Style.Triggers>
                  <DataTrigger Binding="{Binding Path=(n:Missing.Flag)}" Value="false" />
                </Style.Triggers>
              </Style>
            </ResourceDictionary>
            """;

        var (code, diagnostics) = Generate(xaml, "/src/Theme/Themes/Generic.xaml", [("MSBuildProjectDirectory", "/src/Theme")]);

        Assert.Contains(diagnostics, d => d.Id == "LWXSG0008" && d.GetMessage().Contains("(n:Missing.Flag)"));
        Assert.DoesNotContain("__XsgStaticPath(", code);
    }

    [Fact]
    public void ValidationRulesOfABindingInADataCondition_AreStillReported()
    {
        var xaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Style TargetType="{x:Type Border}">
                <Style.Triggers>
                  <DataTrigger Value="1">
                    <DataTrigger.Binding>
                      <Binding Path="Name"><Binding.ValidationRules><Border /></Binding.ValidationRules></Binding>
                    </DataTrigger.Binding>
                  </DataTrigger>
                </Style.Triggers>
              </Style>
            </ResourceDictionary>
            """;

        var (_, diagnostics) = Generate(xaml, "/src/Theme/Themes/Generic.xaml", [("MSBuildProjectDirectory", "/src/Theme")]);

        Assert.Contains(diagnostics, d => d.Id == "LWXSG0008" && d.GetMessage().Contains("Binding.ValidationRules"));
    }

    [Fact]
    public void ARelativeSourceAncestorTypeWithAPrefix_ResolvesThroughTheElementsNamespaces()
    {
        // Resolved against the fixed presentation table only, local:Foo became typeof(global::local:Foo): the file did not compile.
        var (code, diagnostics) = Generate(WindowWith("{Binding Name, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type vm:Person}}}"));

        Assert.Contains("typeof(global::Sample.Vm.Person)", code);
        Assert.DoesNotContain("global::vm:", code);
        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
    }

    [Fact]
    public void ARelativeSourceAncestorTypeOfThePresentationNamespace_StillResolves()
    {
        var (code, _) = Generate(WindowWith("{Binding Width, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type Grid}}}"));

        Assert.Contains("typeof(global::System.Windows.Controls.Grid)", code);
    }

    [Fact]
    public void ASourceOfAStaticResource_IsGenerated()
    {
        var (code, diagnostics) = Generate(WindowWith("{Binding Name, Source={StaticResource person}}"));

        Assert.Contains("Source = this.FindResource(\"person\")", code);
        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
    }

    [Fact]
    public void AConverterCulture_IsGenerated()
    {
        var (code, diagnostics) = Generate(WindowWith("{Binding Person.Age, ConverterCulture=en-US}"));

        Assert.Contains("ConverterCulture = global::System.Globalization.CultureInfo.GetCultureInfo(\"en-US\")", code);
        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
    }

    [Fact]
    public void AStaticConverterCulture_IsGenerated()
    {
        var (code, diagnostics) = Generate(WindowWith("{Binding Person.Age, ConverterCulture={x:Static vm:StaticCulture.Invariant}}"));

        Assert.Contains("ConverterCulture = global::Sample.Vm.StaticCulture.Invariant", code);
        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
    }

    [Theory]
    [InlineData("../Resources/banner.gif", ";component/resources/banner.gif")]
    [InlineData("../Resources/banner #50%.gif", ";component/resources/banner%20%2350%25.gif")]
    [InlineData("/Icons/banner.gif", ";component/icons/banner.gif")]
    [InlineData("\\Icons\\banner.gif", ";component/icons/banner.gif")]
    [InlineData("/Other;component/Images/Banner.gif", "pack://application:,,,/Other;component/Images/Banner.gif")]
    [InlineData("https://example.com/Banner.gif", "https://example.com/Banner.gif")]
    [InlineData("Icons;v1.0;component/Images/Banner.gif", "pack://application:,,,/Icons;v1.0;component/Images/Banner.gif")]
    [InlineData("pack://application:,,,/Icons;v1.0;component/Banner.gif", "pack://application:,,,/Icons;v1.0;component/Banner.gif")]
    public void ImageSource_PreservesExplicitUrisAndResolvesRelativeResources(string source, string expected)
    {
        var xaml = $"""
            <Window x:Class="Sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Image Source="{source}" />
            </Window>
            """;
        var (code, diagnostics) = Generate(xaml, "/src/Project/Src/Page.xaml", [("MSBuildProjectDirectory", "/src/Project")], extraSource: WpfStandIns);

        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
        Assert.Contains(expected + "\", global::System.UriKind.RelativeOrAbsolute)", code);
        Assert.Matches("BitmapImage\\(new global::System\\.Uri\\(\"(pack://application:,,,/[^\"]+;component/|https://)", code); // a relative URI would be read as a file path
        Assert.NotEmpty(Compile(xaml, WpfStandIns, "/src/Project/Src/Page.xaml", ("MSBuildProjectDirectory", "/src/Project")));
    }

    [Fact]
    public void TheRoot_GetsTheBaseUriOfItsXamlFile_SoRelativeUrisFromCodeResolve()
    {
        var window = WindowWith("{Binding Person.Age}");
        var (code, _) = Generate(window, "/src/Project/Views/Main #1.xaml", [("MSBuildProjectDirectory", "/src/Project")], extraSource: WpfStandIns);

        Assert.Contains("this.SetValue(global::System.Windows.Navigation.BaseUriHelper.BaseUriProperty, new global::System.Uri(\"pack://application:,,,/Sample;component/views/main%20%231.xaml\", global::System.UriKind.Absolute));", code);

        // An Application and a ResourceDictionary are no DependencyObject and have no such property.
        var dictionary = """
            <ResourceDictionary x:Class="Sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" />
            """;
        Assert.DoesNotContain("BaseUriProperty", Generate(dictionary, "/src/Project/Main.xaml", [("MSBuildProjectDirectory", "/src/Project")], extraSource: WpfStandIns).Code);
    }

    [Fact]
    public void ALiteralBindingSource_IsTheStringItself()
    {
        var (code, diagnostics) = Generate(WindowWith("{Binding Source=abc, Converter={x:Static vm:Conv.Instance}}"));

        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
        Assert.Contains("Source = \"abc\"", code);
    }

    [Theory]
    [InlineData("{Binding Source={}{abc}}", "Source = \"{abc}\"")]    // the XAML escape for a literal that starts with a brace
    [InlineData("{Binding Source='abc'}", "Source = \"abc\"")]
    public void ALiteralBindingSource_HonoursTheBraceEscapeAndQuotes(string markup, string expected)
    {
        var (code, diagnostics) = Generate(WindowWith(markup));

        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
        Assert.Contains(expected, code);
    }

    [Fact]
    public void XStaticBindingProperties_AreGenerated_AsTypedStaticMembers()
    {
        var (code, diagnostics) = Generate(WindowWith("{Binding Person.Name, Converter={x:Static vm:Conv.Instance}, ConverterParameter={x:Static vm:Conv.Parameter}}"));

        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
        Assert.Contains("Converter = (global::System.Windows.Data.IValueConverter)global::Sample.Vm.Conv.Instance", code);
        Assert.Contains("ConverterParameter = global::Sample.Vm.Conv.Parameter", code);
    }

    [Fact]
    public void ACustomMarkupExtensionConverter_UsesItsProvidedValue()
    {
        var (code, diagnostics) = Generate(WindowWith("{Binding Person.Name, Converter={vm:ConverterExtension}}"),
            "/src/MainWindow.xaml", extraSource: WpfStandIns + """
            namespace Sample.Vm
            {
                public sealed class ConverterExtension : System.Windows.Markup.MarkupExtension, System.Windows.Data.IValueConverter
                {
                    public override object ProvideValue(System.IServiceProvider serviceProvider) => this;
                }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "LWXSG0008");
        Assert.Contains("Converter = (global::System.Windows.Data.IValueConverter)__XsgProvideValue(new global::Sample.Vm.ConverterExtension())", code);
    }

    [Fact]
    public void ARelativeSourceWithAKnownAncestorType_IsCompiledAgainstThatType()
    {
        var (code, diagnostics) = Generate(WindowWith("{Binding Name, RelativeSource={RelativeSource AncestorType={x:Type vm:Person}}}"));

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("new __XsgCompiledProperty<global::Sample.Vm.Person, string>(\"Name\"", code);
        Assert.Contains("RelativeSource = new global::System.Windows.Data.RelativeSource(global::System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(global::Sample.Vm.Person), 1)", code);
    }

    [Theory]
    [InlineData("{Binding Person.Name, Source={x:Reference other}}", "Source")]
    [InlineData("{Binding Person.Name, Delay=soon}", "Delay")]
    [InlineData("{Binding Person.Name, NoSuchProperty=1}", "NoSuchProperty")]
    public void ABindingPropertyTheGeneratorCannotWrite_IsAWarning_NotQuietlyDropped(string binding, string property)
    {
        var (_, diagnostics) = Generate(WindowWith(binding));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "LWXSG0008");
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains(property, diagnostic.GetMessage());
    }

    // ---- {x:Bind} -------------------------------------------------------------------------------------------------------------

    private const string RootClass = "namespace Sample { public partial class MainWindow { public string Title { get; set; } public Sample.Vm.MainVm Vm { get; } = new(); public System.Collections.Generic.Dictionary<string, Sample.Vm.Person> Map { get; } = new(); public object Thing { get; set; } } }";

    private static string XBindWindow(string binding, string? content = null) => $$"""
        <Window x:Class="Sample.MainWindow"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:local="clr-namespace:Sample"
                xmlns:vm="clr-namespace:Sample.Vm">
          {{content ?? $"<TextBlock Text=\"{binding}\" />"}}
        </Window>
        """;

    [Fact]
    public void XBind_ReadsTheRootObject_OneTime_AndIsCompiled()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind Title}"), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("Source = this", code);
        Assert.Contains("Mode = global::System.Windows.Data.BindingMode.OneTime", code);
        Assert.Contains("new __XsgCompiledProperty<global::Sample.MainWindow, string>(\"Title\"", code);
        Assert.DoesNotContain("Binding(\"Title\")", code);
    }

    [Fact]
    public void XBind_ANamedElementOfTheFile_IsAnElementNameBinding()
    {
        var content = "<StackPanel><Slider x:Name=\"slider\" /><TextBlock Text=\"{x:Bind slider.Value, Mode=OneWay}\" /></StackPanel>";
        var (code, diagnostics) = Generate(XBindWindow("", content), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.DoesNotContain(diagnostics, d => d.Id is "LWXSG0006" or "LWXSG0015");
        Assert.DoesNotContain("Source = this", code);
        Assert.Contains("ElementName = \"slider\"", code);
    }

    [Fact]
    public void XBind_InAStyleSetter_ReadsTheRootObject()
    {
        var content = "<StackPanel><StackPanel.Resources><Style TargetType=\"TextBlock\"><Setter Property=\"Text\" Value=\"{x:Bind Title}\" /></Style></StackPanel.Resources></StackPanel>";
        var (code, diagnostics) = Generate(XBindWindow("", content), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        var setter = code.Split('\n').Single(l => l.Contains("new global::System.Windows.Setter("));
        Assert.Contains("Source = this", setter);
        Assert.Contains("\"Title\"", setter);
    }

    [Fact]
    public void XBind_DefaultBindMode_OfAnAncestor_ReplacesOneTime_AndAnExplicitModeWins()
    {
        var content = "<StackPanel x:DefaultBindMode=\"OneWay\"><TextBlock Text=\"{x:Bind Title}\" x:Phase=\"1\" /><TextBlock Text=\"{x:Bind Title, Mode=OneTime}\" /></StackPanel>";
        var (code, diagnostics) = Generate(XBindWindow("", content), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("BindingMode.OneWay", code);
        Assert.Contains("BindingMode.OneTime", code);
        Assert.DoesNotContain("DefaultBindMode", code);
        Assert.DoesNotContain("Phase", code);
    }

    [Fact]
    public void XBind_AnInvalidDefaultBindMode_IsABuildError()
    {
        var content = "<StackPanel x:DefaultBindMode=\"Sometimes\"><TextBlock Text=\"{x:Bind Title}\" /></StackPanel>";
        var (_, diagnostics) = Generate(XBindWindow("", content), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Contains(diagnostics, d => d.Id == "LWXSG0015" && d.GetMessage().Contains("DefaultBindMode"));
    }

    private const string BindBackRoot = "namespace Sample { public partial class MainWindow { public string Title { get; } = \"\"; public void SetTitle(string value) { } public void Many(string a, string b) { } } }";

    [Fact]
    public void XBind_BindBack_WritesThroughTheRootMethod()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind Title, Mode=TwoWay, BindBack=SetTitle}"), "/src/MainWindow.xaml", extraSource: BindBackRoot);
        Assert.Empty(diagnostics);
        Assert.Contains("(o, v) => this.SetTitle(v)", code);
        Assert.DoesNotContain("BindBack", code);
    }

    [Theory]
    [InlineData("{x:Bind Title, Mode=TwoWay, BindBack=Many}")]
    [InlineData("{x:Bind Title, Mode=TwoWay, BindBack=Nope}")]
    [InlineData("{x:Bind Title.ToUpper(), BindBack=SetTitle}")]
    public void XBind_BindBack_ThatDoesNotFit_IsABuildError(string binding)
    {
        var (_, diagnostics) = Generate(XBindWindow(binding), "/src/MainWindow.xaml", extraSource: BindBackRoot);
        Assert.Contains(diagnostics, d => d.Id == "LWXSG0015");
    }

    [Fact]
    public void XBind_InALooseResourceDictionary_IsABuildError_NotAReflectiveBinding()
    {
        var xaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Style x:Key="s" TargetType="TextBlock"><Setter Property="Text" Value="{x:Bind Title}" /></Style>
            </ResourceDictionary>
            """;
        var (code, diagnostics) = Generate(xaml, "/src/Themes/Dict.xaml", extraSource: RootClass);
        Assert.Contains(diagnostics, d => d.Id == "LWXSG0015");
        Assert.DoesNotContain("Binding(\"Title\")", code);
    }

    [Fact]
    public void XBind_ARootMember_WinsOverANamedElementOfTheSameName()
    {
        var content = "<StackPanel><TextBox x:Name=\"Title\" /><TextBlock Text=\"{x:Bind Title}\" /></StackPanel>";
        var (code, _) = Generate(XBindWindow("", content), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Contains("Source = this", code);
    }

    [Fact]
    public void XBind_AnExplicitMode_ReplacesTheOneTimeDefault()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind Vm.Person.Name, Mode=TwoWay}"), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("Mode = global::System.Windows.Data.BindingMode.TwoWay", code);
        Assert.DoesNotContain("BindingMode.OneTime", code);
        Assert.Contains("new global::System.Windows.PropertyPath(\"(0).(1).(2)\"", code);
    }

    [Fact]
    public void XBind_AnUnknownMember_IsABuildError()
    {
        var (_, diagnostics) = Generate(XBindWindow("{x:Bind Vm.Person.Nmae}"), "/src/MainWindow.xaml", extraSource: RootClass);
        var error = Assert.Single(diagnostics);
        Assert.Equal("LWXSG0006", error.Id);
        Assert.Contains("'Nmae'", error.GetMessage());
    }

    [Fact]
    public void XBind_WithCompiledBindingsOff_IsABuildError_NotASilentReflectiveBinding()
    {
        var (_, diagnostics) = Generate(XBindWindow("{x:Bind Title}"), "/src/MainWindow.xaml", [("LibreWpfCompiledBindings", "false")], [], RootClass);
        var error = Assert.Single(diagnostics);
        Assert.Equal("LWXSG0014", error.Id);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
    }

    [Theory]
    [InlineData("{x:Bind A..B}", "path is not valid")]
    [InlineData("{x:Bind Title, ElementName=box}", "'ElementName' is not supported")]
    [InlineData("{x:Bind Title, RelativeSource={RelativeSource Self}}", "'RelativeSource' is not supported")]
    public void XBind_WhatItCannotGenerate_IsABuildError(string binding, string reason)
    {
        var (_, diagnostics) = Generate(XBindWindow(binding), "/src/MainWindow.xaml", extraSource: RootClass);
        var error = Assert.Single(diagnostics);
        Assert.Equal("LWXSG0015", error.Id);
        Assert.Contains(reason, error.GetMessage());
    }

    [Fact]
    public void XBind_InADataTemplate_ReadsTheItem_NotTheRoot()
    {
        var xaml = XBindWindow("", """
            <ListBox>
              <ListBox.ItemTemplate>
                <DataTemplate DataType="vm:Person">
                  <TextBlock Text="{x:Bind Name}" />
                </DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """);
        var (code, diagnostics) = Generate(xaml, "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.DoesNotContain("Source = this", code);
        Assert.Contains("new __XsgCompiledProperty<global::Sample.Vm.Person, string>(\"Name\"", code);
        Assert.Contains("BindingMode.OneTime", code);
    }

    [Fact]
    public void XBind_InATemplateWithoutDataType_IsABuildError_NotAReflectiveBinding()
    {
        var xaml = XBindWindow("", """
            <ListBox>
              <ListBox.ItemTemplate>
                <DataTemplate>
                  <TextBlock Text="{x:Bind Name}" />
                </DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """);
        var (_, diagnostics) = Generate(xaml, "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Contains(diagnostics, d => d.Id == "LWXSG0015" && d.GetMessage().Contains("x:DataType"));
    }

    [Theory]
    [InlineData("{x:Bind Vm.Person.Name, Mode=TwoWay}")]
    [InlineData("{x:Bind Vm.People[0].Name}")]
    [InlineData("{x:Bind ((vm:Person)Thing).Name}")]
    public void XBind_PathBinds_PrintAsFSharp(string binding)
    {
        var (code, _) = Generate(XBindWindow(binding), "/src/MainWindow.xaml", extraSource: RootClass);
        var printer = Type.GetType("LibreWPF.Xaml.FSharp.FSharpPrinter, LibreWPF.Xaml.FSharp.Tool")!;
        var method = printer.GetMethod("TryPrint", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var arguments = new object?[] { code, null, null, false };
        Assert.True((bool)method.Invoke(null, arguments)!, (string?)arguments[2]);
        Assert.Contains("XsgCompiledProperty<", (string)arguments[1]!);
    }

    [Fact]
    public void XBind_AFunctionBind_InAnFSharpProject_PrintsAsFSharp()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind Title.ToUpper(), Mode=OneWay}"), "/src/MainWindow.xaml", [("LibreWpfXsgOutputLanguage", "FSharp")], [], RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("XsgBindings.WithBindings(", code);
        Assert.DoesNotContain("__XsgExpression", code);
        var printer = Type.GetType("LibreWPF.Xaml.FSharp.FSharpPrinter, LibreWPF.Xaml.FSharp.Tool")!;
        var method = printer.GetMethod("TryPrint", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var arguments = new object?[] { code, null, null, false };
        Assert.True((bool)method.Invoke(null, arguments)!, (string?)arguments[2]);
        var fs = (string)arguments[1]!;
        Assert.Contains("XsgBindings.WithBindings(", fs);
        Assert.Contains("XsgMultiConverter(", fs);
        Assert.Contains("ToUpper()", fs);
    }

    [Fact]
    public void XBind_AnIndexer_IsCompiled_AndNamedForTheCollectionChangeNotification()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind Vm.People[0].Name}"), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("(\"Item[]\", static o => o[0]!, static (o, v) => o[0] = v)", code);
        Assert.Contains("new __XsgCompiledProperty<global::Sample.Vm.Person, string>(\"Name\"", code);
        Assert.Contains("PropertyPath(\"(0).(1).(2).(3)\"", code);
    }

    [Fact]
    public void XBind_AStringIndexer_IsCompiled()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind Map['a b'].Name}"), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("static o => o[\"a b\"]!", code);
    }

    [Fact]
    public void XBind_ACastOfTheValue_UnlocksTheMembersOfTheCastType()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind ((vm:Person)Thing).Name}"), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("__XsgCompiledProperty<object, global::Sample.Vm.Person>(\"(cast)\"", code);
        Assert.Contains("new __XsgCompiledProperty<global::Sample.Vm.Person, string>(\"Name\"", code);
    }

    [Fact]
    public void XBind_ALeafCast_IsAppliedAfterThePath()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind (vm:Person)Thing}"), "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("PropertyPath(\"(0).(1)\"", code);
        Assert.Contains("(\"Thing\"", code);
        Assert.Contains("(\"(cast)\"", code);
    }

    [Fact]
    public void XBind_AnIndexerTheTypeDoesNotHave_IsABuildError()
    {
        var (_, diagnostics) = Generate(XBindWindow("{x:Bind Vm[0]}"), "/src/MainWindow.xaml", extraSource: RootClass);
        var error = Assert.Single(diagnostics);
        Assert.Equal("LWXSG0006", error.Id);
        Assert.Contains("this[0]", error.GetMessage());
    }

    private const string FunctionRoot = "namespace Sample { public static class Util { public static string Join(string a, int b) => a + b; public static string Over(string a) => a; public static string Over(int a) => a.ToString(); } public partial class MainWindow { public string Title { get; set; } public int Count { get; set; } public string Greet(string name) => \"hi \" + name; public string Over(string a) => a; public string Over(int a) => a.ToString(); public void Nothing(string a) { } } }";

    [Fact]
    public void XBind_AFunctionOnTheSource_IsAMultiBindingOverItsPathArguments()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind Greet(Title)}"), "/src/MainWindow.xaml", extraSource: FunctionRoot);
        Assert.Empty(diagnostics);
        Assert.Contains("new global::System.Windows.Data.MultiBinding { Mode = global::System.Windows.Data.BindingMode.OneTime, Converter = new __XsgExpressionConverter(__XsgExpression_0), Bindings = {", code);
        Assert.Contains("return (object?)this.Greet((string)(string)values[0]!);", code);
        Assert.Contains("Source = this", code);
    }

    [Fact]
    public void XBind_AStaticFunction_AndAFunctionOnAValue_AndLiterals()
    {
        var (code, diagnostics) = Generate(XBindWindow("{x:Bind local:Util.Join(Title, 3), Mode=OneWay}"), "/src/MainWindow.xaml", extraSource: FunctionRoot);
        Assert.Empty(diagnostics.Where(d => d.Id is "LWXSG0015"));
        Assert.Contains("return (object?)global::Sample.Util.Join((string)(string)values[0]!, (int)(3));", code);
        Assert.Contains("BindingMode.OneWay", code);

        (code, diagnostics) = Generate(XBindWindow("{x:Bind Title.ToUpper()}"), "/src/MainWindow.xaml", extraSource: FunctionRoot);
        Assert.Empty(diagnostics);
        Assert.Contains("return (object?)((string)values[0]!).ToUpper();", code);
    }

    [Theory]
    [InlineData("{x:Bind Missing(Title)}", "no accessible instance method 'Missing'")]
    [InlineData("{x:Bind Over(Title)}", "overloaded")]
    [InlineData("{x:Bind Nothing(Title)}", "must return a value")]
    [InlineData("{x:Bind Greet(Title), Converter={StaticResource c}}", "'Converter' is not supported on a function bind")]
    [InlineData("{x:Bind Greet('literal')}", "at least one path")]
    public void XBind_AFunctionBindItCannotGenerate_IsABuildError(string binding, string reason)
    {
        var (_, diagnostics) = Generate(XBindWindow(binding), "/src/MainWindow.xaml", extraSource: FunctionRoot);
        var error = Assert.Single(diagnostics, d => d.Id == "LWXSG0015");
        Assert.Contains(reason, error.GetMessage());
    }

    [Fact]
    public void XBind_TheGeneratedCodeCompiles_AndTheStepsReadTheRootThroughIndexersAndCasts()
    {
        const string members = "namespace Sample { public partial class MainWindow { public Sample.Vm.MainVm Vm { get; } = new(); public object Thing { get; set; } } }";
        var xaml = XBindWindow("", """
            <Grid>
              <TextBlock Text="{x:Bind Vm.People[0].Name}" />
              <TextBlock Text="{x:Bind ((vm:Person)Thing).Name, Mode=OneWay}" />
            </Grid>
            """);
        var context = new AssemblyLoadContext("xsg-xbind", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(Compile(xaml, WpfStandIns + members)));
            var window = Activator.CreateInstance(assembly.GetType("Sample.MainWindow", throwOnError: true)!)!;
            var bindings = (IList)assembly.GetType("System.Windows.FrameworkElement")!.GetField("Bindings")!.GetValue(null)!;
            Assert.Equal(2, bindings.Count);

            object[] Parameters(object binding)
            {
                var path = binding.GetType().GetProperty("Path")!.GetValue(binding)!;
                return (object[])path.GetType().GetProperty("PathParameters")!.GetValue(path)!;
            }

            // The source is the window itself, and a OneTime default.
            Assert.Same(window, bindings[0]!.GetType().GetProperty("Source")!.GetValue(bindings[0]));
            Assert.Equal("OneTime", bindings[0]!.GetType().GetProperty("Mode")!.GetValue(bindings[0])!.ToString());
            Assert.Equal("OneWay", bindings[1]!.GetType().GetProperty("Mode")!.GetValue(bindings[1])!.ToString());

            // Read through the steps as the binding engine does: window -> Vm -> People -> [0] -> Name.
            object? Read(object binding, object start)
            {
                var value = start;
                foreach (var step in Parameters(binding).Cast<PropertyDescriptor>())
                {
                    value = step.GetValue(value);
                }
                return value;
            }
            Assert.Equal("Item[]", Parameters(bindings[0]!).Cast<PropertyDescriptor>().ElementAt(2).Name);
            var vm = window.GetType().GetProperty("Vm")!.GetValue(window)!;
            var people = vm.GetType().GetProperty("People")!.GetValue(vm)!;
            var person = Activator.CreateInstance(assembly.GetType("Sample.Vm.Person", throwOnError: true)!)!;
            people.GetType().GetMethod("Add")!.Invoke(people, [person]);
            window.GetType().GetProperty("Thing")!.SetValue(window, person);
            Assert.Equal("Ada", Read(bindings[0]!, window));
            Assert.Equal("Ada", Read(bindings[1]!, window));
        }
        finally
        {
            context.Unload();
        }
    }

    private const string EventRoot = """
        namespace System.Windows { public class RoutedEventArgs : System.EventArgs { } public delegate void RoutedEventHandler(object sender, RoutedEventArgs e); }
        namespace System.Windows.Controls { public class Button { public static readonly object ClickEvent = null; public event System.Windows.RoutedEventHandler Click; } }
        namespace Sample
        {
            public class Actions { public void Save() { } public Actions Inner { get; } = new(); }
            public partial class MainWindow
            {
                public Actions Do { get; } = new();
                public void OnClick() { }
                public void WithArgs(System.Windows.RoutedEventArgs e) { }
                public void Both(object sender, System.Windows.RoutedEventArgs e) { }
                public void Twice(string a) { }
                public static void Static() { }
            }
        }
        """;

    [Theory]
    [InlineData("{x:Bind OnClick}", "(__a0, __a1) => this.OnClick()")]
    [InlineData("{x:Bind WithArgs}", "(__a0, __a1) => this.WithArgs(__a1)")]
    [InlineData("{x:Bind Both}", "(__a0, __a1) => this.Both(__a0, __a1)")]
    [InlineData("{x:Bind Do.Save}", "(__a0, __a1) => this.Do?.Save()")]
    [InlineData("{x:Bind Do.Inner.Save}", "(__a0, __a1) => this.Do?.Inner?.Save()")]
    public void XBind_AnEventBind_IsALambdaThatCallsTheMethod(string binding, string lambda)
    {
        var (code, diagnostics) = Generate(XBindWindow("", $"<Button Click=\"{binding}\" />"), "/src/MainWindow.xaml", extraSource: EventRoot);
        Assert.Empty(diagnostics);
        Assert.Contains(lambda, code);
        Assert.Contains("Click += this.__xsg_event_0", code);
    }

    [Theory]
    [InlineData("{x:Bind Missing}", "no accessible instance method 'Missing'")]
    [InlineData("{x:Bind Twice}", "no accessible instance method 'Twice'")]
    [InlineData("{x:Bind Static}", "no accessible instance method 'Static'")]
    [InlineData("{x:Bind OnClick, Mode=OneWay}", "takes only the method path")]
    [InlineData("{x:Bind Nope.Save}", "'Nope'")]
    public void XBind_AnEventBindItCannotGenerate_IsABuildError(string binding, string reason)
    {
        var (_, diagnostics) = Generate(XBindWindow("", $"<Button Click=\"{binding}\" />"), "/src/MainWindow.xaml", extraSource: EventRoot);
        var error = Assert.Single(diagnostics);
        Assert.Contains(reason, error.GetMessage());
    }

    private static string TemplateWithEvent(string dataType, string binding) => XBindWindow("", $$"""
        <ListBox>
          <ListBox.ItemTemplate>
            <DataTemplate {{dataType}}>
              <Button Click="{{binding}}" />
            </DataTemplate>
          </ListBox.ItemTemplate>
        </ListBox>
        """);

    [Fact]
    public void XBind_AnEventBindInATemplate_CallsTheMethodOfTheItem()
    {
        var (code, diagnostics) = Generate(TemplateWithEvent("DataType=\"vm:Person\"", "{x:Bind Remove}"), "/src/MainWindow.xaml", extraSource: EventRoot);
        Assert.Empty(diagnostics);
        Assert.Contains("(__a0 as global::System.Windows.FrameworkElement)?.DataContext as global::Sample.Vm.Person", code);
        Assert.Contains("?.Remove()", code);
        Assert.DoesNotContain("this.Remove", code);
    }

    [Fact]
    public void XBind_AnEventBindInATemplate_WithoutDataType_IsABuildError()
    {
        var (_, diagnostics) = Generate(TemplateWithEvent("", "{x:Bind Remove}"), "/src/MainWindow.xaml", extraSource: EventRoot);
        var error = Assert.Single(diagnostics);
        Assert.Equal("LWXSG0015", error.Id);
        Assert.Contains("x:DataType", error.GetMessage());
    }

    [Fact]
    public void ABindMarkupExtensionOfAnotherNamespace_IsNotAnXBind()
    {
        var xaml = XBindWindow("{local:Bind Title}").Replace("xmlns:vm=", "xmlns:local=\"clr-namespace:Sample\" xmlns:vm=");
        var (code, diagnostics) = Generate(xaml, "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.DoesNotContain(diagnostics, d => d.Id is "LWXSG0014" or "LWXSG0015");
        Assert.DoesNotContain("Source = this", code);
    }

    [Fact]
    public void XBind_AnotherPrefixForTheXamlNamespace_IsRecognised()
    {
        var xaml = XBindWindow("{k:Bind Title}").Replace("xmlns:vm=", "xmlns:k=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:vm=");
        var (code, diagnostics) = Generate(xaml, "/src/MainWindow.xaml", extraSource: RootClass);
        Assert.Empty(diagnostics);
        Assert.Contains("Source = this", code);
    }

    private static (string Code, ImmutableArray<Diagnostic> Diagnostics) Generate(string xaml, params (string Name, string Value)[] properties) =>
        Generate(xaml, "/src/MainWindow.xaml", properties, []);

    private static (string Code, ImmutableArray<Diagnostic> Diagnostics) Generate(string xaml, string path,
        (string Name, string Value)[]? properties = null, (string Name, string Value)[]? fileProperties = null, string? extraSource = null)
    {
        var compilation = CSharpCompilation.Create("Sample",
            [CSharpSyntaxTree.ParseText(ViewModels), CSharpSyntaxTree.ParseText(extraSource ?? "namespace Sample { public partial class MainWindow { } }")],
            References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = CreateDriver(xaml, path, properties ?? [], fileProperties ?? []).RunGenerators(compilation).GetRunResult();
        return (string.Join("\n", result.GeneratedTrees.Select(t => t.ToString())), result.Diagnostics);
    }

    private static byte[] Compile(string xaml, string standIns = WpfStandIns, string path = "/src/MainWindow.xaml", params (string Name, string Value)[] properties)
    {
        var compilation = CSharpCompilation.Create("Sample",
            [CSharpSyntaxTree.ParseText(standIns), CSharpSyntaxTree.ParseText(ViewModels)], References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));
        CreateDriver(xaml, path, properties, []).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);
        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        using var image = new MemoryStream();
        var emit = generated.Emit(image);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return image.ToArray();
    }

    private static CSharpGeneratorDriver CreateDriver(string xaml, string path, (string Name, string Value)[] properties, (string Name, string Value)[] fileProperties) =>
        CSharpGeneratorDriver.Create([new XamlSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryText(path, xaml)],
            optionsProvider: new Options(
                properties.ToDictionary(p => p.Name.StartsWith("build_", StringComparison.Ordinal) ? p.Name : "build_property." + p.Name, p => p.Value),
                fileProperties.ToDictionary(p => p.Name, p => p.Value)));

    private static IEnumerable<MetadataReference> References() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p));

    private sealed class Options(Dictionary<string, string> global, Dictionary<string, string> file) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(global);
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values([]);
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Values(file);
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
