#!/usr/bin/env bash
# Exercises LibreWPF.Sdk.SingleProject.props/.targets with plain MSBuild (no WPF SDK or mobile workload needed): the platform each
# target framework selects, the net10.0-desktop alias, the Platforms/<name>/ convention and the mobile reference filters.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
props="$here/targets/LibreWPF.Sdk.SingleProject.props"
targets="$here/targets/LibreWPF.Sdk.SingleProject.targets"
dotnet_cmd="${DOTNET:-dotnet}"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Platforms/Desktop" "$work/Platforms/iOS" "$work/Platforms/Android" "$work/Platforms/Browser"
for f in Shared.cs Platforms/Desktop/D.cs Platforms/iOS/I.cs Platforms/Android/A.cs Platforms/Browser/B.cs; do : > "$work/$f"; done

# project <file name> <TargetFrameworks> <extra properties>
project() {
cat > "$work/$1" <<P
<Project DefaultTargets="Run">
  <PropertyGroup><TargetFrameworks>$2</TargetFrameworks>$3</PropertyGroup>
  <Import Project="$props" />
  <ItemGroup><Compile Include="**/*.cs" /></ItemGroup>
  <Import Project="$targets" />
  <Target Name="Run">
    <Message Importance="high" Text="PLATFORM=\$(LibreWpfPlatform) DESKTOPSDK=\$(_LibreWpfUseDesktopSdk) MOBILE=\$(IsLibreWpfMobile) TPS=\$(TargetPlatformSupported) TPV=\$(TargetPlatformVersion)" />
    <Message Importance="high" Text="COMPILE=@(Compile->'%(Identity)', ',')" />
    <Message Importance="high" Text="ROOTS=@(TrimmerRootAssembly->'%(Identity)', ',');" />
  </Target>
</Project>
P
}
# run <file> <TargetFramework>
run() { (cd "$work" && "$dotnet_cmd" msbuild "$1" -nologo -p:TargetFramework="$2" 2>&1) || true; }
fail() { echo "FAIL: $*"; exit 1; }
has() { grep -qF -- "$2" <<<"$1" || fail "$3 (expected '$2' in: $1)"; }
hasnt() { if grep -qF -- "$2" <<<"$1"; then fail "$3 (unexpected '$2' in: $1)"; fi; }

project s.csproj 'net10.0-desktop;net10.0-ios;net10.0-android' ''
out="$(run s.csproj net10.0-desktop)"
has "$out" 'PLATFORM=desktop DESKTOPSDK=true MOBILE=false TPS=true TPV=1.0' "net10.0-desktop is a supported desktop platform"
has "$out" 'COMPILE=Shared.cs,Platforms/Desktop/D.cs' "desktop compiles shared and Platforms/Desktop sources only"
hasnt "$out" 'SurfaceHost' "the desktop has its own window host"
out="$(run s.csproj net10.0-ios)"
has "$out" 'PLATFORM=ios DESKTOPSDK=false MOBILE=true' "iOS uses the base SDK"
has "$out" 'COMPILE=Shared.cs,Platforms/iOS/I.cs,'"$here"'/targets/LibreWPF.Sdk.SurfaceHost.cs' "iOS compiles Platforms/iOS and the surface host"
out="$(run s.csproj net10.0-android)"
has "$out" 'PLATFORM=android DESKTOPSDK=false MOBILE=true' "Android uses the base SDK"
has "$out" 'COMPILE=Shared.cs,Platforms/Android/A.cs,'"$here"'/targets/LibreWPF.Sdk.SurfaceHost.cs' "Android compiles Platforms/Android and the surface host"
out="$(run s.csproj net11.0-browser)"
has "$out" 'PLATFORM=browser DESKTOPSDK=false MOBILE=false' "browser uses the WebAssembly SDK"
has "$out" 'COMPILE=Shared.cs,Platforms/Browser/B.cs,'"$here"'/targets/LibreWPF.Sdk.SurfaceHost.cs' "browser compiles Platforms/Browser and the surface host"
out="$(run s.csproj net10.0-windows)"
has "$out" 'PLATFORM=desktop DESKTOPSDK=true' "net10.0-windows stays desktop"
hasnt "$out" 'TPS=true TPV=1.0' "net10.0-windows keeps the SDK's own Windows platform handling"

# A desktop-only project keeps a Platforms folder as ordinary sources.
project h.csproj 'net10.0' '<EnableLibreWpfSurfaceHost>true</EnableLibreWpfSurfaceHost>'
has "$(run h.csproj net10.0)" 'LibreWPF.Sdk.SurfaceHost.cs' "EnableLibreWpfSurfaceHost=true adds the surface host on the desktop"
project n.csproj 'net10.0-ios' '<EnableLibreWpfSurfaceHost>false</EnableLibreWpfSurfaceHost>'
hasnt "$(run n.csproj net10.0-ios)" 'SurfaceHost' "EnableLibreWpfSurfaceHost=false removes it from a phone head"

# Generated entry points: an iOS or Android app compiles LibreWPF's own, a library or an opted-out app does not.
project e.csproj 'net10.0-ios;net10.0-android;net10.0-desktop' '<OutputType>Exe</OutputType>'
has "$(run e.csproj net10.0-ios)" 'LibreWPF.Sdk.Entry.iOS.cs' "an iOS app gets the generated entry point"
has "$(run e.csproj net10.0-ios)" 'LibreWPF.Sdk.Accessibility.iOS.cs' "an iOS app serves screen readers"
has "$(run e.csproj net10.0-ios)" 'LibreWPF.Sdk.Printing.iOS.cs' "an iOS app prints"
hasnt "$(run e.csproj net10.0-ios)" 'LibreWPF.Sdk.Accessibility.Android.cs' "an iOS app does not compile the Android bridge"
hasnt "$(run e.csproj net10.0-ios)" 'LibreWPF.Sdk.Printing.Android.cs' "an iOS app does not compile the Android print service"
has "$(run e.csproj net10.0-android)" 'LibreWPF.Sdk.Entry.Android.cs' "an Android app gets the generated entry point"
has "$(run e.csproj net10.0-android)" 'LibreWPF.Sdk.Accessibility.Android.cs' "an Android app serves screen readers"
has "$(run e.csproj net10.0-android)" 'LibreWPF.Sdk.Printing.Android.cs' "an Android app prints"
hasnt "$(run e.csproj net10.0-android)" 'LibreWPF.Sdk.Accessibility.iOS.cs' "an Android app does not compile the iOS bridge"
hasnt "$(run e.csproj net10.0-android)" 'LibreWPF.Sdk.Printing.iOS.cs' "an Android app does not compile the iOS print service"
has "$(run e.csproj net10.0-android)" 'LibreWPF.Sdk.Media.Android.cs' "an Android app plays sounds and videos"
has "$(run e.csproj net10.0-android)" 'LibreWPF.Sdk.WebView.Android.cs' "an Android app shows web pages"
has "$(run e.csproj net10.0-android)" 'LibreWPF.Sdk.FileDialogs.Android.cs' "an Android app has file dialogs"
has "$(run e.csproj net10.0-ios)" 'LibreWPF.Sdk.FileDialogs.iOS.cs' "an iOS app has file dialogs"
hasnt "$(run e.csproj net10.0-desktop)" 'LibreWPF.Sdk.FileDialogs' "the desktop keeps its own file dialogs"
hasnt "$(run e.csproj net10.0-ios)" 'LibreWPF.Sdk.Media' "iOS has its player in ProGPU.Wpf"
hasnt "$(run e.csproj net10.0-desktop)" 'LibreWPF.Sdk.Entry' "the desktop keeps its own entry point"
hasnt "$(run e.csproj net10.0-desktop)" 'LibreWPF.Sdk.Accessibility' "the desktop host serves screen readers itself"
project aa.csproj 'net10.0-android' '<OutputType>Library</OutputType><AndroidApplication>true</AndroidApplication>'
has "$(run aa.csproj net10.0-android)" 'LibreWPF.Sdk.Entry.Android.cs' "an Android app is a Library with AndroidApplication=true after the workload's props"
project l.csproj 'net10.0-ios' '<OutputType>Library</OutputType>'
hasnt "$(run l.csproj net10.0-ios)" 'LibreWPF.Sdk.Entry' "a library gets no entry point"
project o2.csproj 'net10.0-android' '<OutputType>Exe</OutputType><LibreWpfGenerateEntryPoint>false</LibreWpfGenerateEntryPoint>'
hasnt "$(run o2.csproj net10.0-android)" 'LibreWPF.Sdk.Entry' "LibreWpfGenerateEntryPoint=false keeps the project's own entry"

# WPF loads its themes by name: a phone app roots the one it ships, the desktop and an opted-out app do not.
project r.csproj 'net10.0-ios;net10.0-android;net10.0-desktop' ''
has "$(run r.csproj net10.0-ios)" 'ROOTS=PresentationFramework.Fluent;' "iOS keeps Fluent when it trims"
has "$(run r.csproj net10.0-android)" 'ROOTS=PresentationFramework.Fluent;' "Android keeps Fluent when it trims"
hasnt "$(run r.csproj net10.0-desktop)" 'ROOTS=PresentationFramework' "the desktop roots no theme here"
project r2.csproj 'net10.0-ios' '<LibreWpfXsgRootThemes>false</LibreWpfXsgRootThemes>'
hasnt "$(run r2.csproj net10.0-ios)" 'ROOTS=PresentationFramework' "LibreWpfXsgRootThemes=false leaves the theme to the app"
project r3.csproj 'net10.0-ios' '<LibreWpfMobileFluentOnly>false</LibreWpfMobileFluentOnly>'
has "$(run r3.csproj net10.0-ios)" 'ROOTS=PresentationFramework.Fluent,PresentationFramework.Aero2;' "LibreWpfMobileFluentOnly=false keeps Aero2 too"

project d.csproj 'net10.0;net10.0-windows' ''
out="$(run d.csproj net10.0)"
has "$out" 'PLATFORM=desktop DESKTOPSDK=true' "plain net10.0 is desktop"
has "$out" 'Platforms/iOS/I.cs' "no head platform listed: the Platforms convention is off"
project o.csproj 'net10.0' '<EnableLibreWpfPlatformsFolder>true</EnableLibreWpfPlatformsFolder>'
has "$(run o.csproj net10.0)" 'COMPILE=Shared.cs,Platforms/Desktop/D.cs' "EnableLibreWpfPlatformsFolder=true turns it on"
project f.csproj 'net10.0-desktop;net10.0-ios' '<EnableLibreWpfPlatformsFolder>false</EnableLibreWpfPlatformsFolder>'
has "$(run f.csproj net10.0-ios)" 'Platforms/Desktop/D.cs' "EnableLibreWpfPlatformsFolder=false turns it off"

# Mobile filters: the Win32 shims leave the copy-local references, the Linux natives leave Android.
filters() {
cat > "$work/$1" <<P
<Project DefaultTargets="Run">
  <PropertyGroup><TargetFramework>$2</TargetFramework>${3:-}</PropertyGroup>
  <Import Project="$props" />
  <ItemGroup>
    <ReferenceCopyLocalPaths Include="/p/lib/net10.0/kernel32.dll;/p/lib/net10.0/user32.dll;/p/lib/net10.0/PresentationCore.dll;/p/lib/net10.0/kernel32.pdb;/p/lib/net10.0/PresentationFramework.Aero2.dll;/p/lib/net10.0/PresentationFramework.Fluent.dll" />
    <RuntimeCopyLocalItems Include="/p/lib/net10.0/PresentationFramework.Aero2.dll;/p/lib/net10.0/PresentationFramework.Fluent.dll" />
    <NativeCopyLocalItems Include="/p/runtimes/linux-arm64/native/libprogpu_native_dawn.so;/p/runtimes/android-arm64/native/libSDL2.so" />
  </ItemGroup>
  <Import Project="$targets" />
  <Target Name="ResolveAssemblyReferences" />
  <Target Name="ResolvePackageAssets" />
  <Target Name="Run" DependsOnTargets="ResolvePackageAssets;ResolveAssemblyReferences">
    <Message Importance="high" Text="COPY=@(ReferenceCopyLocalPaths->'%(Filename)%(Extension)', ',')" />
    <Message Importance="high" Text="PUBLISH=@(RuntimeCopyLocalItems->'%(Filename)%(Extension)', ',')" />
    <Message Importance="high" Text="NATIVE=@(NativeCopyLocalItems->'%(Filename)%(Extension)', ',')" />
  </Target>
</Project>
P
}
filters a.csproj net10.0-android
out="$(cd "$work" && "$dotnet_cmd" msbuild a.csproj -nologo 2>&1 || true)"
has "$out" 'COPY=PresentationCore.dll,kernel32.pdb,PresentationFramework.Fluent.dll' "Android drops only the Win32 shim assemblies and every theme but Fluent"
has "$out" 'PUBLISH=PresentationFramework.Fluent.dll' "Android publishes Fluent only"
has "$out" 'NATIVE=libSDL2.so' "Android drops runtimes/linux-* natives"
filters i.csproj net10.0-ios
out="$(cd "$work" && "$dotnet_cmd" msbuild i.csproj -nologo 2>&1 || true)"
has "$out" 'COPY=PresentationCore.dll,kernel32.pdb,PresentationFramework.Fluent.dll' "iOS drops the Win32 shim assemblies and every theme but Fluent"
has "$out" 'PUBLISH=PresentationFramework.Fluent.dll' "iOS publishes Fluent only"
has "$out" 'NATIVE=libprogpu_native_dawn.so,libSDL2.so' "iOS keeps native items (no Linux fallback there)"
filters w.csproj net10.0-desktop
out="$(cd "$work" && "$dotnet_cmd" msbuild w.csproj -nologo 2>&1 || true)"
has "$out" 'COPY=kernel32.dll,user32.dll,PresentationCore.dll,kernel32.pdb,PresentationFramework.Aero2.dll,PresentationFramework.Fluent.dll' "the desktop keeps the shims and the themes"
filters t.csproj net10.0-ios '<LibreWpfMobileFluentOnly>false</LibreWpfMobileFluentOnly>'
has "$(cd "$work" && "$dotnet_cmd" msbuild t.csproj -nologo 2>&1 || true)" 'PresentationFramework.Aero2.dll,PresentationFramework.Fluent.dll' "LibreWpfMobileFluentOnly=false ships Aero2"

# LibreWpfFluentOnly (ProGPU.Wpf.Sdk.FluentOnly.targets): a desktop app ships Fluent alone and turns on the runtime switch; off, nothing changes.
fluentonly() {
mkdir -p "$work/out"; : > "$work/out/PresentationFramework.Aero2.dll"; : > "$work/out/PresentationFramework.Fluent.dll"; : > "$work/out/App.dll"
cat > "$work/fo.csproj" <<P
<Project DefaultTargets="Run">
  <PropertyGroup><LibreWpfFluentOnly>$1</LibreWpfFluentOnly><TargetDir>$work/out/</TargetDir></PropertyGroup>
  <ItemGroup>
    <ReferenceCopyLocalPaths Include="/p/lib/PresentationFramework.dll;/p/lib/PresentationFramework.Aero.dll;/p/lib/PresentationFramework.Royale.dll;/p/lib/PresentationFramework.Fluent.dll" />
    <RuntimeCopyLocalItems Include="/p/lib/PresentationFramework.Classic.dll;/p/lib/PresentationFramework.Fluent.dll" />
  </ItemGroup>
  <Target Name="ResolvePackageAssets" />
  <Target Name="ResolveAssemblyReferences" />
  <Target Name="_ProGpuWpfSdkPreserveManagedTransportRuntimeAssetsInDependencyFile">
    <ItemGroup>
      <_ProGpuWpfManagedTransportDependencyRuntimeAsset Include="/p/lib/PresentationFramework.dll;/p/lib/PresentationFramework.Aero2.dll;/p/lib/PresentationFramework.Luna.dll" />
      <RuntimeCopyLocalItems Include="@(_ProGpuWpfManagedTransportDependencyRuntimeAsset)" />
    </ItemGroup>
  </Target>
  <Target Name="CopyFilesToOutputDirectory" />
  <Import Project="$here/targets/ProGPU.Wpf.Sdk.FluentOnly.targets" />
  <Target Name="Run" DependsOnTargets="ResolvePackageAssets;ResolveAssemblyReferences;_ProGpuWpfSdkPreserveManagedTransportRuntimeAssetsInDependencyFile;CopyFilesToOutputDirectory">
    <Message Importance="high" Text="COPY=@(ReferenceCopyLocalPaths->'%(Filename)', ',');" />
    <Message Importance="high" Text="DEPS=@(RuntimeCopyLocalItems->'%(Filename)', ',');" />
    <Message Importance="high" Text="TRANSPORT=@(_ProGpuWpfManagedTransportDependencyRuntimeAsset->'%(Filename)', ',');" />
    <Message Importance="high" Text="SWITCH=@(RuntimeHostConfigurationOption->'%(Identity)=%(Value)');" />
  </Target>
</Project>
P
(cd "$work" && "$dotnet_cmd" msbuild fo.csproj -nologo 2>&1) || true
}
out="$(fluentonly true)"
has "$out" 'COPY=PresentationFramework,PresentationFramework.Fluent;' "LibreWpfFluentOnly copies no other theme"
has "$out" 'DEPS=PresentationFramework.Fluent,PresentationFramework;' "LibreWpfFluentOnly lists no other theme in the dependency file"
has "$out" 'TRANSPORT=PresentationFramework;' "LibreWpfFluentOnly publishes no other theme"
has "$out" 'SWITCH=LibreWPF.Themes.FluentAsSystemTheme=true;' "LibreWpfFluentOnly makes Fluent the system theme"
[[ "$(cd "$work/out" && echo *.dll)" == 'App.dll PresentationFramework.Fluent.dll' ]] || fail "LibreWpfFluentOnly deletes the other themes from the output: $(ls "$work/out")"
out="$(fluentonly '')"
has "$out" 'COPY=PresentationFramework,PresentationFramework.Aero,PresentationFramework.Royale,PresentationFramework.Fluent;' "the desktop copies every theme by default"
has "$out" 'SWITCH=;' "the desktop leaves the switch alone by default"
[[ -e "$work/out/PresentationFramework.Aero2.dll" ]] || fail "the desktop keeps the theme files by default"

# A device Release build strips the executable to the names in the SDK's symbol list; ProGPU's exported entry points must be in it.
if [[ "$(uname)" == Darwin ]] && command -v clang >/dev/null && command -v nm >/dev/null; then
  mkdir -p "$work/nat ive"
  echo 'void progpu_native_text_a(void){} void other(void){} static void progpu_native_hidden(void){} int main(void){progpu_native_hidden();return 0;}' > "$work/nat ive/m.c"
  clang "$work/nat ive/m.c" -o "$work/nat ive/App"
  symbols() {
    printf '_SDL_malloc\n' > "$work/nat ive/symbols.list"
    cat > "$work/$1" <<P
<Project DefaultTargets="_LinkNativeExecutable">
  <PropertyGroup>
    <TargetFramework>net10.0-ios</TargetFramework><LibreWpfMobileNativeRoot>/art</LibreWpfMobileNativeRoot>$2
    <_IntermediateNativeLibraryDir>$work/nat ive/</_IntermediateNativeLibraryDir><_NativeExecutableName>App</_NativeExecutableName>
    <_MtouchSymbolsList>$work/nat ive/symbols.list</_MtouchSymbolsList>
  </PropertyGroup>
  <Import Project="$props" />
  <Import Project="$targets" />
  <Target Name="_LinkNativeExecutable" />
</Project>
P
    (cd "$work" && "$dotnet_cmd" msbuild "$1" -nologo 2>&1) || fail "the symbol list target failed"
    tr '\n' ',' < "$work/nat ive/symbols.list"
  }
  [[ "$(symbols y.csproj '')" == '_SDL_malloc,_progpu_native_text_a,' ]] || fail "ProGPU's entry points join the list strip keeps (got: $(cat "$work/nat ive/symbols.list"))"
  [[ "$(symbols z.csproj '<NoSymbolStrip>true</NoSymbolStrip>')" == '_SDL_malloc,' ]] || fail "nothing to keep when the app is not stripped"
fi
# Fonts, the app icon and the native engine, item by item per platform.
assets() {
cat > "$work/$1" <<P
<Project DefaultTargets="Run">
  <PropertyGroup><TargetFramework>$2</TargetFramework><LibreWpfMobileNativeRoot>/art</LibreWpfMobileNativeRoot></PropertyGroup>
  <Import Project="$props" />
  <ItemGroup>
    <Content Include="/pkg/assets/LibreWPF/Fonts/Sym.ttf" Link="LibreWPF/Fonts/Sym.ttf" />
    <Content Include="/pkg/notices/NOTICE.md" Link="LibreWPF/Notices/NOTICE.md" />
    <LibreWpfFont Include="Fonts/Brand.ttf" />
    <LibreWpfAppIcon Include="Assets/icon.svg" ForegroundFile="Assets/fg.svg" />
  </ItemGroup>
  <Import Project="$targets" />
  <Target Name="PrepareForBuild" />
  <Target Name="Run" DependsOnTargets="PrepareForBuild">
    <Message Importance="high" Text="CONTENT=@(Content->'%(Filename)', ',')" />
    <Message Importance="high" Text="BUNDLE=@(BundleResource->'%(LogicalName)', ',')" />
    <Message Importance="high" Text="ASSET=@(AndroidAsset->'%(Link)', ',')" />
    <Message Importance="high" Text="PKG=@(PackageReference->'%(Identity)', ',') ICON=@(UnoIcon->'%(Filename)|%(ForegroundFile)', ',')" />
    <Message Importance="high" Text="NATIVEREF=@(NativeReference->'%(Filename)%(Extension)', ',') SO=@(AndroidNativeLibrary->'%(Filename)|%(Abi)', ',')" />
  </Target>
</Project>
P
}
assets x.csproj net10.0-ios
out="$(cd "$work" && "$dotnet_cmd" msbuild x.csproj -nologo 2>&1 || true)"
has "$out" 'BUNDLE=LibreWPF/Fonts/Brand.ttf,LibreWPF/Fonts/Sym.ttf' "iOS bundles app and package fonts under LibreWPF/Fonts"
has "$out" 'CONTENT=NOTICE' "iOS takes the package font out of Content, leaves the rest"
has "$out" 'PKG=Uno.Resizetizer ICON=icon|Assets/fg.svg' "iOS renders the app icon with Uno.Resizetizer"
has "$out" 'NATIVEREF=webgpu_dawn.xcframework,progpu_native_dawn.xcframework' "iOS links Dawn and the ProGPU engine"
assets y.csproj net10.0-android
out="$(cd "$work" && "$dotnet_cmd" msbuild y.csproj -nologo 2>&1 || true)"
has "$out" 'ASSET=Assets/Brand.ttf,Assets/Sym.ttf' "Android packs fonts as assets"
has "$out" 'PKG=Uno.Resizetizer ICON=icon|Assets/fg.svg' "Android renders the app icon"
has "$out" 'SO=libwebgpu_dawn|arm64-v8a,libprogpu_native_dawn|arm64-v8a' "Android packs Dawn and the ProGPU engine"
assets z.csproj net10.0-desktop
out="$(cd "$work" && "$dotnet_cmd" msbuild z.csproj -nologo 2>&1 || true)"
has "$out" 'CONTENT=Sym,NOTICE,Brand' "the desktop copies fonts as Content"
has "$out" 'PKG= ICON=' "no Resizetizer on the desktop"
has "$out" 'NATIVEREF= SO=' "no phone natives on the desktop"
echo ok
