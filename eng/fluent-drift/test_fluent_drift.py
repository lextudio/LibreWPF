"""Run with: python3 -m unittest discover -s eng/fluent-drift"""
import contextlib
import io
import json
import shutil
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import fluent_drift as drift

NAMESPACES = ('xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" '
              'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"')
WINUI = f"""<ResourceDictionary {NAMESPACES}>
  <ResourceDictionary.ThemeDictionaries>
    <ResourceDictionary x:Key="Light"><Color x:Key="Fill">#112233</Color>
      <StaticResource x:Key="BoxBackground" ResourceKey="FillBrush" /><SolidColorBrush x:Key="FillBrush" Color="{{StaticResource Fill}}" /></ResourceDictionary>
    <ResourceDictionary x:Key="Default"><Color x:Key="Fill">#445566</Color>
      <StaticResource x:Key="BoxBackground" ResourceKey="FillBrush" /><SolidColorBrush x:Key="FillBrush" Color="{{StaticResource Fill}}" /></ResourceDictionary>
    <ResourceDictionary x:Key="HighContrast"><Color x:Key="Fill">#FF0000</Color>
      <SolidColorBrush x:Key="BoxBackground" Color="{{ThemeResource SystemColorWindowColor}}" /></ResourceDictionary>
  </ResourceDictionary.ThemeDictionaries>
  <Thickness x:Key="BoxPadding">4,2</Thickness>
  <Thickness x:Key="OnlyWinUI">1</Thickness>
  <Style TargetType="Box"><Setter Property="Padding" Value="{{StaticResource BoxPadding}}" />
    <Setter Property="Template"><Setter.Value><ControlTemplate><Border Margin="1" /></ControlTemplate></Setter.Value></Setter></Style>
</ResourceDictionary>"""
WPF = f"""<ResourceDictionary {NAMESPACES}>
  <Color x:Key="Fill">FILL</Color>
  <SolidColorBrush x:Key="BoxBackground" Color="BACKGROUND" />
  <Thickness x:Key="BoxPadding">4,2,4,2</Thickness>
  <Style x:Key="DefaultBoxStyle" TargetType="{{x:Type Box}}"><Setter Property="Padding" Value="{{DynamicResource BoxPadding}}" />
    <Setter Property="Template"><Setter.Value><ControlTemplate><Border x:Name="Part" Margin="3" /></ControlTemplate></Setter.Value></Setter></Style>
  <Style BasedOn="{{StaticResource DefaultBoxStyle}}" TargetType="{{x:Type Box}}" />
  <DynamicResource x:Key="SystemColorWindowColor" ResourceKey="{{x:Static SystemColors.WindowColorKey}}" />
</ResourceDictionary>"""
PALETTE = {"Light": ("#112233", "#FF112233"), "Dark": ("#445566", "{StaticResource Fill}"),
           "HC": ("#2D3236", "{StaticResource SystemColorWindowColor}")}


class DriftTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.winui, self.upstream, self.fork = (self.root / n for n in ("winui", "wpf", "fork"))
        self.file = self.winui / "controls/dev/Box/Box_themeresources.xaml"
        self.file.parent.mkdir(parents=True)
        self.file.write_text(WINUI)
        generic = self.winui / drift.WINUI_GENERIC
        generic.parent.mkdir(parents=True)
        generic.write_text(f'<ResourceDictionary {NAMESPACES}><Thickness x:Key="BoxPadding">99</Thickness></ResourceDictionary>')
        for root in (self.upstream, self.fork):
            (root / drift.FLUENT).mkdir(parents=True)
            for theme, (fill, background) in PALETTE.items():
                self.theme(root, theme).write_text(WPF.replace("FILL", fill).replace("BACKGROUND", background))
        here = self.root / "tool"
        here.mkdir()
        margin = {"style": "DefaultBoxStyle", "find": ".//Border[@Name='Part']", "attribute": "Margin"}
        (here / "mappings.json").write_text(json.dumps({"watch": [], "elements": [
            {"name": "Box: margin", "wpf": margin, "winui": {"resource": "OnlyWinUI"}}]}))
        for target, value in (("HERE", here), ("MINIMUM", dict.fromkeys(drift.MINIMUM, 3))):
            patch = mock.patch.object(drift, target, value)
            patch.start()
            self.addCleanup(patch.stop)
        commit = lambda name, given, work: (  # noqa: E731
            self.winui if name == "winui" else self.upstream, {"repository": name, "commit": "a" * 40, "date": "2026-01-01"})
        patch = mock.patch.object(drift, "fetch", commit)
        patch.start()
        self.addCleanup(patch.stop)
        self.assertEqual(self.run_tool("update")[0], 0)

    @staticmethod
    def theme(root, name):
        return root / drift.FLUENT / f"Fluent.{name}.xaml"

    def run_tool(self, *arguments):
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = drift.main([*arguments, "--fork", str(self.fork)])
        return code, out.getvalue()

    def edit(self, path, old, new):
        text = path.read_text()
        self.assertIn(old, text)
        path.write_text(text.replace(old, new))

    def baseline(self, name):
        return (drift.HERE / "baseline" / f"{name}.txt").read_text()

    def test_unchanged_sources_pass(self):
        self.assertEqual(self.run_tool("check")[0], 0)
        self.assertEqual(self.run_tool("check", "--offline")[0], 0)

    def test_values_compare_after_resolution(self):
        # Aliases, color notation, short thickness and system colors are the same value written differently,
        # and WinUI's red HighContrast placeholder is not a value at all.
        self.assertEqual(self.baseline("differences").strip(), "")
        self.assertIn("element\tBox: margin\tLight,Dark,HC\tdiffers\twinui=1\twpf=3", self.baseline("elements"))

    def test_winui_color_change_is_reported_in_its_theme(self):
        self.edit(self.file, "#445566", "#778899")
        code, report = self.run_tool("check")
        self.assertEqual(code, 1)
        self.assertIn("`BoxBackground` (resource, Dark): `#FF445566` -> `#FF778899`; this theme has `#FF445566`", report)
        self.assertNotIn("Light", report)

    def test_winui_template_change_is_reported(self):
        self.edit(self.file, 'Margin="1"', 'Margin="2"')
        code, report = self.run_tool("check")
        self.assertEqual(code, 1)
        self.assertIn("`{x:Type Box} Template`", report)

    def test_formatting_is_not_a_change(self):
        self.edit(self.file, '<Border Margin="1" />', '<!-- note -->\n   <Border\n  Margin="1" />')
        self.assertEqual(self.run_tool("check")[0], 0)

    def test_winui_only_change_does_not_fail(self):
        self.edit(self.file, "</ResourceDictionary.ThemeDictionaries>",
                  '</ResourceDictionary.ThemeDictionaries><Thickness x:Key="New">5</Thickness>')
        self.assertEqual(self.run_tool("check")[0], 0)

    def test_alternate_winui_files_diverging_is_reported(self):
        shutil.copy(self.file, self.file.with_stem("Box_themeresources_perf2026"))
        self.assertEqual(self.run_tool("check")[0], 0)
        self.edit(self.file.with_stem("Box_themeresources_perf2026"), "#112233", "#AABBCC")
        code, report = self.run_tool("check")
        self.assertEqual(code, 1)
        self.assertIn("plain=#FF112233 perf2026=#FFAABBCC", report)

    def test_dotnet_wpf_change_is_reported(self):
        self.edit(self.theme(self.upstream, "Dark"), "4,2,4,2", "6")
        code, report = self.run_tool("check")
        self.assertEqual(code, 1)
        self.assertIn("dotnet/wpf changed its Fluent theme", report)

    def test_local_edit_is_found_offline(self):
        self.edit(self.theme(self.fork, "Light"), "#FF112233", "#FF000001")
        code, report = self.run_tool("check", "--offline")
        self.assertEqual(code, 1)
        self.assertIn("winui=#FF112233 wpf=#FF000001", report)
        self.assertIn("dotnet-wpf=#FF112233 fork=#FF000001", report)

    def test_fixed_high_contrast_color_is_found(self):
        # A color key is fixed in HC.xaml while the brush of the same name follows the system.
        for old, new, expected in (('Margin="3"', 'Margin="3" Background="{DynamicResource BoxBackground}"', False),
                                   ("{DynamicResource BoxBackground}", "{DynamicResource Fill}", True)):
            self.edit(self.theme(self.fork, "HC"), old, new)
            report = self.run_tool("check", "--offline")[1]
            self.assertEqual("Border.Background {DynamicResource Fill}` (fixed, HC)" in report, expected)

    def test_lost_element_is_reported_and_cannot_become_the_baseline(self):
        for theme in drift.THEMES:
            self.edit(self.theme(self.fork, theme), 'x:Name="Part"', 'x:Name="Renamed"')
        code, report = self.run_tool("check")
        self.assertEqual(code, 1)
        self.assertIn("lost winui=1 wpf=(missing)", report)
        self.assertEqual(self.run_tool("update")[0], 2)

    def test_moved_files_are_an_error_not_a_pass(self):
        self.file.rename(self.winui / "Box.xaml")
        self.assertEqual(self.run_tool("check")[0], 2)
        self.theme(self.upstream, "HC").unlink()
        self.assertEqual(self.run_tool("check", "--winui", str(self.winui))[0], 2)

    def test_damaged_baseline_is_an_error_not_drift(self):
        path = drift.HERE / "baseline/differences.txt"
        path.write_text("no tabs\n")
        self.assertEqual(self.run_tool("check", "--offline")[0], 2)
        path.unlink()
        self.assertEqual(self.run_tool("check", "--offline")[0], 2)


if __name__ == "__main__":
    unittest.main()
