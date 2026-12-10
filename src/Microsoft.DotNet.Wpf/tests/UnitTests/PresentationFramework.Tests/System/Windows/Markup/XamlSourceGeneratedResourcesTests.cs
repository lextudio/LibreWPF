// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;

namespace System.Windows.Markup;

/// <summary>
/// The registry of resource dictionaries compiled by the XAML source generator. Every WPF theme lookup asks it first (see
/// SystemResources), so what matters most for stock (JIT, BAML) applications is that an EMPTY registry answers "no" without
/// side effects, which makes the lookup fall through to the assembly's BAML exactly as before.
/// </summary>
public class XamlSourceGeneratedResourcesTests
{
    // Names are unique per test: the registry is process-wide.
    private static string UniqueName([System.Runtime.CompilerServices.CallerMemberName] string test = "") => "Registry." + test;

    [Fact]
    public void AnEmptyRegistry_AnswersNoForAnAssemblyName()
    {
        XamlSourceGeneratedResources.TryCreateDictionary(UniqueName(), "themes/aero2.normalcolor.xaml", out var dictionary)
            .Should().BeFalse();
        dictionary.Should().BeNull();
    }

    [Fact]
    public void AnEmptyRegistry_AnswersNoForAnAssembly_AndDoesNotThrow()
    {
        // The path a stock application takes for every theme assembly it loads: nothing registered, so the BAML path continues.
        // Asking twice must be as harmless as asking once (the first call runs the assembly's module constructor).
        Assembly assembly = typeof(XamlSourceGeneratedResourcesTests).Assembly;

        XamlSourceGeneratedResources.TryCreateDictionary(assembly, "themes/not-registered.xaml", out var first).Should().BeFalse();
        XamlSourceGeneratedResources.TryCreateDictionary(assembly, "themes/not-registered.xaml", out var second).Should().BeFalse();

        first.Should().BeNull();
        second.Should().BeNull();
    }

    [Fact]
    public void ARegisteredDictionary_IsCreatedByAssemblyNameAndPath()
    {
        string name = UniqueName();
        XamlSourceGeneratedResources.RegisterDictionary(name, "Themes/Aero2.NormalColor.xaml", () => new ResourceDictionary { ["key"] = "value" });

        XamlSourceGeneratedResources.TryCreateDictionary(name, "Themes/Aero2.NormalColor.xaml", out var dictionary).Should().BeTrue();

        dictionary["key"].Should().Be("value");
    }

    [Theory]
    [InlineData("themes/aero2.normalcolor.xaml")]
    [InlineData("THEMES/AERO2.NORMALCOLOR.XAML")]
    [InlineData("/themes/aero2.normalcolor.xaml")]
    [InlineData("themes\\aero2.normalcolor.xaml")]
    public void ThePathIsMatchedWithoutRegardToCaseLeadingSlashOrSeparatorStyle(string lookup)
    {
        string name = UniqueName() + lookup.GetHashCode();
        XamlSourceGeneratedResources.RegisterDictionary(name, "Themes/Aero2.NormalColor.xaml", () => new ResourceDictionary());

        XamlSourceGeneratedResources.TryCreateDictionary(name, lookup, out var dictionary).Should().BeTrue();
        dictionary.Should().NotBeNull();
    }

    [Fact]
    public void TheAssemblyNameIsMatchedWithoutRegardToCase()
    {
        string name = UniqueName();
        XamlSourceGeneratedResources.RegisterDictionary(name.ToUpperInvariant(), "a.xaml", () => new ResourceDictionary());

        XamlSourceGeneratedResources.TryCreateDictionary(name.ToLowerInvariant(), "a.xaml", out _).Should().BeTrue();
    }

    [Fact]
    public void EveryLookupCreatesANewDictionary()
    {
        // A dictionary belongs to one theme load; sharing an instance across lookups would share mutable state.
        string name = UniqueName();
        XamlSourceGeneratedResources.RegisterDictionary(name, "a.xaml", () => new ResourceDictionary());

        XamlSourceGeneratedResources.TryCreateDictionary(name, "a.xaml", out var first).Should().BeTrue();
        XamlSourceGeneratedResources.TryCreateDictionary(name, "a.xaml", out var second).Should().BeTrue();

        first.Should().NotBeSameAs(second);
    }

    [Fact]
    public void ADictionaryOfAnotherPathOrAssemblyIsNotFound()
    {
        string name = UniqueName();
        XamlSourceGeneratedResources.RegisterDictionary(name, "a.xaml", () => new ResourceDictionary());

        XamlSourceGeneratedResources.TryCreateDictionary(name, "b.xaml", out _).Should().BeFalse();
        XamlSourceGeneratedResources.TryCreateDictionary(name + ".Other", "a.xaml", out _).Should().BeFalse();
    }

    [Fact]
    public void TheLastRegistrationForAPathWins()
    {
        string name = UniqueName();
        XamlSourceGeneratedResources.RegisterDictionary(name, "a.xaml", () => new ResourceDictionary { ["v"] = 1 });
        XamlSourceGeneratedResources.RegisterDictionary(name, "a.xaml", () => new ResourceDictionary { ["v"] = 2 });

        XamlSourceGeneratedResources.TryCreateDictionary(name, "a.xaml", out var dictionary).Should().BeTrue();

        dictionary["v"].Should().Be(2);
    }

    [Fact]
    public void ARegistrationMadeForAnAssemblyObjectIsFoundByThatAssembly()
    {
        // The generator registers a theme under the compiling assembly (or, for a stand-in theme, under another assembly's name).
        Assembly assembly = typeof(XamlSourceGeneratedResourcesTests).Assembly;
        XamlSourceGeneratedResources.RegisterDictionary(assembly, "themes/own.xaml", () => new ResourceDictionary { ["own"] = true });

        XamlSourceGeneratedResources.TryCreateDictionary(assembly, "themes/own.xaml", out var dictionary).Should().BeTrue();

        dictionary["own"].Should().Be(true);
    }

    [Fact]
    public void NullArguments_AreRejected()
    {
        Action nullName = () => XamlSourceGeneratedResources.TryCreateDictionary((string)null, "a.xaml", out _);
        Action nullPath = () => XamlSourceGeneratedResources.TryCreateDictionary("n", null, out _);
        Action nullFactory = () => XamlSourceGeneratedResources.RegisterDictionary("n", "a.xaml", null);

        nullName.Should().Throw<ArgumentNullException>();
        nullPath.Should().Throw<ArgumentNullException>();
        nullFactory.Should().Throw<ArgumentNullException>();
    }

    // ---- components: the root objects of XAML files, created by resource path (Application.StartupUri, LoadComponent) ------------------------

    // The pack:// scheme is registered by System.IO.Packaging: in an application that has happened long before LoadComponent runs.
    private static Uri Pack(string text)
    {
        _ = System.IO.Packaging.PackUriHelper.Create(new Uri("application:///", UriKind.Absolute));   // its static constructor registers the scheme
        return new Uri(text, UriKind.RelativeOrAbsolute);
    }

    [Fact]
    public void AComponentThatWasNeverRegistered_IsNotCreated()
    {
        XamlSourceGeneratedResources.TryCreateComponent(new Uri("/" + UniqueName() + "/never.xaml", UriKind.Relative), out var component).Should().BeFalse();
        component.Should().BeNull();
    }

    [Theory]
    [InlineData("pack://application:,,,/{0};component/Views/Page.xaml")]
    [InlineData("pack://application:,,,/{0};v1.2.3.4;component/views/page.xaml")]   // a version in the assembly part, and the path in any case
    [InlineData("/{0};component/Views/Page.xaml")]                                  // as Application.LoadComponent passes it
    public void ARegisteredComponent_IsCreatedByAssemblyAndPath(string uriTemplate)
    {
        string assembly = UniqueName();
        object made = new object();
        XamlSourceGeneratedResources.RegisterComponent(assembly, "views/page.xaml", () => made);

        XamlSourceGeneratedResources.TryCreateComponent(Pack(string.Format(uriTemplate, assembly)), out var component).Should().BeTrue();

        component.Should().BeSameAs(made);
    }

    [Fact]
    public void ARegisteredComponent_IsANewInstanceEveryTime()
    {
        string assembly = UniqueName();
        XamlSourceGeneratedResources.RegisterComponent(assembly, "w.xaml", () => new object());
        var uri = new Uri("/" + assembly + ";component/w.xaml", UriKind.Relative);

        XamlSourceGeneratedResources.TryCreateComponent(uri, out var first);
        XamlSourceGeneratedResources.TryCreateComponent(uri, out var second);

        first.Should().NotBeNull();
        second.Should().NotBeSameAs(first);
    }

    [Fact]
    public void ARelativeUri_FindsTheAssemblyThatRegisteredThatPath()
    {
        // Application.StartupUri="MainWindow.xaml" has no assembly in it: the entry assembly first, then whoever registered the path.
        string path = UniqueName().ToLowerInvariant() + "/startup.xaml";
        object made = new object();
        XamlSourceGeneratedResources.RegisterComponent(UniqueName(), path, () => made);

        XamlSourceGeneratedResources.TryCreateComponent(Pack("pack://application:,,,/" + path), out var component).Should().BeTrue();

        component.Should().BeSameAs(made);
    }

    [Fact]
    public void ARelativeUriRegisteredByTwoAssemblies_IsNotGuessed()
    {
        // Two libraries registering "shared.xaml": the result must not depend on dictionary enumeration order, so neither is chosen.
        string path = UniqueName().ToLowerInvariant() + "/shared.xaml";
        XamlSourceGeneratedResources.RegisterComponent(UniqueName() + ".A", path, () => new object());
        XamlSourceGeneratedResources.RegisterComponent(UniqueName() + ".B", path, () => new object());

        XamlSourceGeneratedResources.TryCreateComponent(Pack("pack://application:,,,/" + path), out var component).Should().BeFalse();

        component.Should().BeNull();
    }

    [Fact]
    public void AnExplicitAssemblyThatRegisteredNothing_DoesNotFindAnotherAssembliesComponent()
    {
        string registered = UniqueName() + ".Registered";
        XamlSourceGeneratedResources.RegisterComponent(registered, "main.xaml", () => new object());

        // "Other" names an assembly: only that assembly's registrations count, not any assembly that has the same path.
        XamlSourceGeneratedResources.TryCreateComponent(Pack("pack://application:,,,/" + UniqueName() + ".Other;component/main.xaml"), out var component).Should().BeFalse();

        component.Should().BeNull();
    }

    [Fact]
    public void AFactoryThatReturnsNull_IsReportedAsThat()
    {
        string assembly = UniqueName();
        XamlSourceGeneratedResources.RegisterComponent(assembly, "broken.xaml", () => null);

        Action create = () => XamlSourceGeneratedResources.TryCreateComponent(new Uri("/" + assembly + ";component/broken.xaml", UriKind.Relative), out _);

        create.Should().Throw<InvalidOperationException>().WithMessage("*returned null*");
    }

    [Fact]
    public void LoadComponent_CreatesARegisteredComponent_WithoutAnyBamlResource()
    {
        string assembly = UniqueName();
        object made = new object();
        XamlSourceGeneratedResources.RegisterComponent(assembly, "main.xaml", () => made);

        // The same call that BAML applications use for StartupUri and navigation: with a registered component it needs no resource.
        Application.LoadComponent(new Uri("/" + assembly + ";component/main.xaml", UriKind.Relative)).Should().BeSameAs(made);
    }

    [Fact]
    public void LoadComponent_OfAnUnregisteredUri_StillTakesTheResourcePath()
    {
        // The registry says no, so the BAML path runs exactly as before: this assembly has no such resource.
        Action load = () => Application.LoadComponent(new Uri("/" + UniqueName() + ";component/missing.xaml", UriKind.Relative));

        load.Should().Throw<Exception>().And.Should().NotBeOfType<NullReferenceException>();
    }

    [Fact]
    public void SetDynamicResource_OnAFreezable_StoresAResourceReference_ThatResolvesThroughTheTree()
    {
        // A SolidColorBrush has no SetResourceReference: generated code uses this helper for the Color of a brush in a theme.
        var brush = new System.Windows.Media.SolidColorBrush();
        XamlSourceGeneratedResources.SetDynamicResource(brush, System.Windows.Media.SolidColorBrush.ColorProperty, "k");

        brush.ReadLocalValue(System.Windows.Media.SolidColorBrush.ColorProperty).Should().BeAssignableTo<Expression>();

        var owner = new System.Windows.Controls.Border();
        owner.Resources["k"] = System.Windows.Media.Colors.Red;
        owner.Resources["brush"] = brush;
        owner.BeginInit();
        owner.EndInit();
        ((System.Windows.Media.SolidColorBrush)owner.Resources["brush"]).Color.Should().Be(System.Windows.Media.Colors.Red, "the dynamic reference resolves through the resource tree of the dictionary's owner");
    }

    [Fact]
    public void SetDynamicResource_RejectsNull()
    {
        var brush = new System.Windows.Media.SolidColorBrush();
        Action noTarget = () => XamlSourceGeneratedResources.SetDynamicResource(null!, System.Windows.Media.SolidColorBrush.ColorProperty, "k");
        Action noKey = () => XamlSourceGeneratedResources.SetDynamicResource(brush, System.Windows.Media.SolidColorBrush.ColorProperty, null!);

        noTarget.Should().Throw<ArgumentNullException>();
        noKey.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void AFrameNavigatingToARegisteredComponent_ShowsIt_WithoutAResourceStream()
    {
        // Frame.Source / NavigationService read a pack URI through a web request and parse BAML; a registered component has neither.
        string assembly = UniqueName();
        var page = new System.Windows.Controls.Page { Title = "generated" };
        XamlSourceGeneratedResources.RegisterComponent(assembly, "nav.xaml", () => page);

        var frame = new System.Windows.Controls.Frame();
        frame.Navigate(new Uri($"pack://application:,,,/{assembly};component/nav.xaml"));
        frame.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));

        frame.Content.Should().BeSameAs(page);
    }

    [Fact]
    public void ADynamicResourceEntry_IsResolvedInTheScopeFirst_AndFollowsAliases()
    {
        var scope = new ResourceDictionary();
        scope["real"] = System.Windows.Media.Colors.Green;
        scope["alias"] = XamlSourceGeneratedResources.DynamicResourceEntry("real");
        scope["alias2"] = XamlSourceGeneratedResources.DynamicResourceEntry("alias");

        XamlSourceGeneratedResources.ResolveEntry(scope["alias2"], scope).Should().Be(System.Windows.Media.Colors.Green);
        XamlSourceGeneratedResources.ResolveEntry("plain", scope).Should().Be("plain", "anything that is not a dynamic entry is returned as it is");
    }

    [Fact]
    public void ADynamicResourceEntry_ForASystemKey_IsResolvedFromTheSystem_AndAnUnknownKeyStaysTheEntry()
    {
        var scope = new ResourceDictionary();
        var system = XamlSourceGeneratedResources.DynamicResourceEntry(SystemColors.WindowBrushKey);
        var unknown = XamlSourceGeneratedResources.DynamicResourceEntry("no such resource anywhere");

        XamlSourceGeneratedResources.ResolveEntry(system, scope).Should().BeAssignableTo<System.Windows.Media.Brush>();
        XamlSourceGeneratedResources.ResolveEntry(unknown, scope).Should().BeSameAs(unknown);
        Action noKey = () => XamlSourceGeneratedResources.DynamicResourceEntry(null!);
        noKey.Should().Throw<ArgumentNullException>();
    }

    // ---- libraries whose first use is a URI: nothing has run their code, so nothing is registered until WPF initializes them ----------------

    private static readonly Dictionary<string, Action> s_libraryRegistrations = new();

    /// <summary>Called by the libraries emitted below, from where generated code registers.</summary>
    public static void OnLibraryInitialized(string library) => s_libraryRegistrations[library]();

    /// <summary>
    /// An assembly that can be loaded by name while this exists and that calls <paramref name="register"/> the way generated code registers: a C#
    /// library from its module initializer, a Visual Basic or F# library (which have none) from XsgSupport.registerComponents.
    /// </summary>
    private sealed class UnusedLibrary : IDisposable
    {
        private readonly AssemblyLoadContext _context = AssemblyLoadContext.GetLoadContext(typeof(Application).Assembly)!;
        private readonly string _name;
        private readonly MemoryStream _image = new();
        private Assembly? _assembly;

        /// <param name="plugin">The library is loaded in a context of its own, as a plug-in host does, and cannot be loaded by name.</param>
        public UnusedLibrary(string name, bool moduleInitializer, Action register, bool plugin = false)
        {
            _name = name;
            s_libraryRegistrations.Add(name, () =>
            {
                Initializations++;
                register();
            });

            var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            ModuleBuilder module = builder.DefineDynamicModule(name);
            if (moduleInitializer)
            {
                EmitRegistration(module.DefineGlobalMethod(".cctor",
                    MethodAttributes.Static | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, typeof(void), Type.EmptyTypes));
            }

            module.CreateGlobalFunctions();
            if (!moduleInitializer)
            {
                TypeBuilder support = module.DefineType("LibreWPF.Xaml.Generated.XsgSupport", TypeAttributes.Abstract | TypeAttributes.Sealed);
                EmitRegistration(support.DefineMethod("registerComponents", MethodAttributes.Static | MethodAttributes.Assembly, typeof(void), [typeof(Assembly)]));
                support.CreateType();
            }

            builder.Save(_image);
            _image.Position = 0;
            if (plugin)
            {
                _assembly = new AssemblyLoadContext(name).LoadFromStream(_image);
            }
            else
            {
                _context.Resolving += Resolve;
            }
        }

        public int Initializations { get; private set; }

        public void Dispose() => _context.Resolving -= Resolve;

        private void EmitRegistration(MethodBuilder method)
        {
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldstr, _name);
            il.Emit(OpCodes.Call, typeof(XamlSourceGeneratedResourcesTests).GetMethod(nameof(OnLibraryInitialized))!);
            il.Emit(OpCodes.Ret);
        }

        private Assembly? Resolve(AssemblyLoadContext context, AssemblyName requested) =>
            requested.Name == _name ? _assembly ??= context.LoadFromStream(_image) : null;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LoadComponent_IsTheFirstUseOfALibrary_InitializesItOnce(bool moduleInitializer)
    {
        string name = UniqueName() + moduleInitializer;
        using var library = new UnusedLibrary(name, moduleInitializer,
            () => XamlSourceGeneratedResources.RegisterComponent(name, "views/control.xaml", () => new object()));
        var uri = new Uri("/" + name + ";component/Views/Control.xaml", UriKind.Relative);

        object first = Application.LoadComponent(uri);
        object second = Application.LoadComponent(uri);

        first.Should().NotBeNull();
        second.Should().NotBeNull().And.NotBeSameAs(first);
        library.Initializations.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LoadComponent_OfADictionary_IsTheFirstUseOfALibrary(bool moduleInitializer)
    {
        string name = UniqueName() + moduleInitializer;
        using var library = new UnusedLibrary(name, moduleInitializer,
            () => XamlSourceGeneratedResources.RegisterDictionary(name, "colors.xaml", () => new ResourceDictionary { ["k"] = "v" }));

        object loaded = Application.LoadComponent(new Uri("/" + name + ";component/Colors.xaml", UriKind.Relative));

        loaded.Should().BeOfType<ResourceDictionary>().Which["k"].Should().Be("v");
        library.Initializations.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADictionarySource_IsTheFirstUseOfALibrary(bool moduleInitializer)
    {
        string name = UniqueName() + moduleInitializer;
        using var library = new UnusedLibrary(name, moduleInitializer,
            () => XamlSourceGeneratedResources.RegisterDictionary(name, "colors.xaml", () => new ResourceDictionary { ["k"] = "v" }));

        var dictionary = new ResourceDictionary { Source = new Uri("/" + name + ";component/Colors.xaml", UriKind.Relative) };

        dictionary["k"].Should().Be("v");
        library.Initializations.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFrameNavigation_IsTheFirstUseOfALibrary(bool moduleInitializer)
    {
        string name = UniqueName() + moduleInitializer;
        var page = new System.Windows.Controls.Page { Title = "library" };
        using var library = new UnusedLibrary(name, moduleInitializer,
            () => XamlSourceGeneratedResources.RegisterComponent(name, "nav.xaml", () => page));

        var frame = new System.Windows.Controls.Frame();
        frame.Navigate(Pack($"pack://application:,,,/{name};component/Nav.xaml"));
        frame.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));

        frame.Content.Should().BeSameAs(page);
        library.Initializations.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LoadComponent_IsTheFirstUseOfAPluginLibrary_FindsTheLoadedAssembly(bool moduleInitializer)
    {
        // BAML finds an assembly that is loaded in any context before it tries to load one by name.
        string name = UniqueName() + moduleInitializer;
        using var library = new UnusedLibrary(name, moduleInitializer,
            () => XamlSourceGeneratedResources.RegisterComponent(name, "page.xaml", () => new object()), plugin: true);

        Application.LoadComponent(new Uri("/" + name + ";component/page.xaml", UriKind.Relative)).Should().NotBeNull();
        library.Initializations.Should().Be(1);
    }

    [Fact]
    public void LoadComponent_OfAFileTheLibraryDoesNotHave_ReportsTheMissingResource_EveryTime()
    {
        string name = UniqueName();
        using var library = new UnusedLibrary(name, moduleInitializer: true,
            () => XamlSourceGeneratedResources.RegisterComponent(name, "present.xaml", () => new object()));
        Action load = () => Application.LoadComponent(new Uri("/" + name + ";component/absent.xaml", UriKind.Relative));

        load.Should().Throw<IOException>().WithMessage("*absent.xaml*");
        load.Should().Throw<IOException>().WithMessage("*absent.xaml*");
        library.Initializations.Should().Be(1);
    }

    [Fact]
    public void LoadComponent_OfALibraryThatDoesNotExist_ReportsTheMissingAssembly()
    {
        string name = UniqueName();
        Action load = () => Application.LoadComponent(new Uri("/" + name + ";component/page.xaml", UriKind.Relative));

        load.Should().Throw<IOException>().WithMessage("*" + name + "*");
    }

    // ---- lazy entries, resource URIs ----------------------------------------------------------------------------------------------

    [Fact]
    public void ALazyEntry_IsCreatedOnFirstLookup_AndCachedWhenShared()
    {
        int created = 0;
        var dictionary = new ResourceDictionary { ["k"] = new XamlSourceGeneratedResources.LazyEntry(() => { created++; return new object(); }, shared: true) };

        created.Should().Be(0, "nothing is created until the entry is asked for");
        object first = dictionary["k"];
        object second = dictionary["k"];

        created.Should().Be(1);
        first.Should().BeSameAs(second);
    }

    [Fact]
    public void ALazyEntry_OfXSharedFalse_IsCreatedAgainForEveryLookup()
    {
        int created = 0;
        var dictionary = new ResourceDictionary { ["k"] = new XamlSourceGeneratedResources.LazyEntry(() => { created++; return new object(); }, shared: false) };

        object first = dictionary["k"];
        object second = dictionary["k"];

        created.Should().Be(2);
        first.Should().NotBeSameAs(second);
    }

    [Fact]
    public void ALazyEntry_IsBeingCreatedOnlyWhileItsCreateMethodRuns()
    {
        var dictionary = new ResourceDictionary();
        bool duringCreation = false;
        dictionary["k"] = new XamlSourceGeneratedResources.LazyEntry(() =>
        {
            duringCreation = XamlSourceGeneratedResources.IsEntryBeingCreated(dictionary, "k");
            return new object();
        }, shared: true);
        dictionary["plain"] = "value";

        XamlSourceGeneratedResources.IsEntryBeingCreated(dictionary, "k").Should().BeFalse();
        _ = dictionary["k"];

        duringCreation.Should().BeTrue();
        XamlSourceGeneratedResources.IsEntryBeingCreated(dictionary, "k").Should().BeFalse();
        XamlSourceGeneratedResources.IsEntryBeingCreated(dictionary, "plain").Should().BeFalse();
        XamlSourceGeneratedResources.IsEntryBeingCreated(dictionary, "missing").Should().BeFalse();
    }

    [Theory]
    [InlineData("/{0};component/Lib/Dict.xaml", UriKind.Relative)]
    [InlineData("/{0};v1.0.0.0;component/Lib/Dict.xaml", UriKind.Relative)]
    [InlineData("/{0};V1.0.0.0;COMPONENT/lib/dict.xaml", UriKind.Relative)]
    [InlineData("pack://application:,,,/{0};component/Lib/Dict.xaml", UriKind.Absolute)]
    [InlineData("pack://application:,,,/{0};v1.0.0.0;component/Lib/Dict.xaml", UriKind.Absolute)]
    public void AResourceUri_FindsTheDictionaryByAssemblyNameAndPath(string format, UriKind kind)
    {
        string name = UniqueName() + kind + format.Length;
        XamlSourceGeneratedResources.RegisterDictionary(name, "lib/dict.xaml", () => new ResourceDictionary { ["key"] = "value" });

        XamlSourceGeneratedResources.TryCreateDictionary(new Uri(string.Format(format, name), kind), false, out var dictionary).Should().BeTrue();

        dictionary["key"].Should().Be("value");
    }

    [Fact]
    public void AResourceUri_OfAnUnknownAssembly_AnswersNo_AndDoesNotThrowOnRepeatedInitializationAttempts()
    {
        var uri = new Uri("/No.Such.Assembly." + Guid.NewGuid().ToString("N") + ";component/dict.xaml", UriKind.Relative);

        XamlSourceGeneratedResources.TryCreateDictionary(uri, true, out var first).Should().BeFalse();
        XamlSourceGeneratedResources.TryCreateDictionary(uri, true, out var second).Should().BeFalse();

        first.Should().BeNull();
        second.Should().BeNull();
    }

    [Fact]
    public void ASourceThatNamesAGeneratedDictionary_LoadsItWithoutCreatingItsLazyEntries()
    {
        string name = UniqueName();
        int created = 0;
        XamlSourceGeneratedResources.RegisterDictionary(name, "lazy.xaml", () => new ResourceDictionary
        {
            ["k"] = new XamlSourceGeneratedResources.LazyEntry(() => { created++; return new object(); }, shared: true),
            ["fresh"] = new XamlSourceGeneratedResources.LazyEntry(() => new object(), shared: false),
        });

        var loaded = new ResourceDictionary { Source = new Uri($"/{name};component/lazy.xaml", UriKind.Relative) };

        created.Should().Be(0, "the markers travel with the dictionary a Source loads, and stay lazy");
        object first = loaded["k"];
        object second = loaded["k"];
        created.Should().Be(1);
        first.Should().BeSameAs(second);
        loaded["fresh"].Should().NotBeSameAs(loaded["fresh"], "x:Shared=False survives Source");
    }
}
