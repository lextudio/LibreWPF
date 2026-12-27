// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Win32;
using System.Windows;

internal static class ModuleInitializer
{
#pragma warning disable CA2255
    [ModuleInitializer]
    public static void Initialize()
    {
        PortableWindowActivationService.RegisterPortableInteropService();
        PortableLauncherService.RegisterPortableInteropService();
        PortableMessageBoxService.RegisterPortableInteropService();
        PortableDialogViews.RegisterPortableInteropService();
        PortableFileDialogService.RegisterPortableInteropService();
        StartVisualBasicApplication();
    }

    // Visual Basic and F# have no module initializer, so LibreWPF.Sdk compiles its desktop start-up into such a program as this type and it is called from
    // here: before the program's first PresentationFramework object, whoever wrote its entry point. C# programs start themselves and have no such type. The delegate, unlike MethodInfo.Invoke, lets the original exception out.
    private static void StartVisualBasicApplication()
    {
        Assembly.GetEntryAssembly()?
            .GetType("ProGPU.Wpf.Sdk.ProGpuWpfSdkPortableBootstrapVisualBasic", throwOnError: false)?
            .GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static)?
            .CreateDelegate<Action>()();
    }
#pragma warning restore CA2255
}
