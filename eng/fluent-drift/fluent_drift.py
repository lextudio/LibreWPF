#!/usr/bin/env python3
"""Watch how the WPF Fluent theme differs from WinUI, and what Microsoft changes in either.

Three sets of XAML are reduced to final values per theme (Light, Dark, HighContrast):
  winui       microsoft/microsoft-ui-xaml, the Fluent specification in code
  dotnet-wpf  dotnet/wpf, where this repository's Fluent theme comes from
  fork        the Fluent theme in this checkout

`check` compares them with the files in baseline/ and fails when something moved.
`update` accepts the current state as the new baseline. See README.md.
"""
import argparse
import hashlib
import json
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

HERE = Path(__file__).resolve().parent
FLUENT = "src/Microsoft.DotNet.Wpf/src/Themes/PresentationFramework.Fluent/Themes"
THEMES = ("Light", "Dark", "HC")
WINUI_THEMES = {"Light": "Light", "Default": "Dark", "HighContrast": "HC"}
WINUI_GENERIC = "dxaml/xcp/dxaml/themes/generic.xaml"
SOURCES = {
    "winui": ("microsoft/microsoft-ui-xaml", "main", ["/controls/dev/**/*.xaml", "/" + WINUI_GENERIC]),
    "dotnet-wpf": ("dotnet/wpf", "main", [f"/{FLUENT}/*.xaml"]),
}
# Fewer entries than this mean that a repository moved its files, not that the theme shrank.
MINIMUM = {"winui": 4000, "dotnet-wpf": 1000, "fork": 1000}

X = "{http://schemas.microsoft.com/winfx/2006/xaml}"
REFERENCE = re.compile(r"\{\s*(?:StaticResource|ThemeResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?(.+?)\s*\}")
LITERALS = {"Color", "Double", "Thickness", "CornerRadius", "FontWeight", "String", "Int32", "GridLength",
            "Boolean", "Visibility", "FontFamily", "KeyTime", "KeySpline", "Duration"}
NAMED = {"transparent": "#00FFFFFF", "white": "#FFFFFFFF", "black": "#FF000000"}
# WinUI paints the colors that HighContrast must not use in red.
NOT_FOR_USE = "#FFFF0000"
MISSING = "(missing)"


class DriftError(Exception):
    """The comparison could not be made, which is not the same as finding no drift."""


# ---------------------------------------------------------------- reading XAML

def local(name):
    return name.rsplit("}", 1)[-1]


def parse(path):
    """Parse a dictionary and drop the namespaces, so that both dialects use the same paths."""
    root = ET.parse(path).getroot()
    for element in root.iter():
        element.tag = local(element.tag)
        element.attrib = {("x:Key" if k == X + "Key" else local(k)): v for k, v in element.attrib.items()}
    return root


def type_name(text):
    text = re.sub(r"^\{x:Type\s+(.+)\}$", r"\1", (text or "").strip())
    return text.rsplit(":", 1)[-1]


def entry_key(element):
    key = element.get("x:Key")
    if key is None and element.tag == "Style":
        key = "{x:Type %s}" % type_name(element.get("TargetType"))
    elif key and key.startswith("{x:Type"):
        key = "{x:Type %s}" % type_name(key)
    return key


class Theme:
    """The resources one theme can see: its own dictionary, then the common one."""

    def __init__(self, own, common):
        self.own, self.common = own, common

    def get(self, key):
        found = self.own.get(key)
        return found if found is not None else self.common.get(key)

    def keys(self):
        return set(self.own) | set(self.common)


def add_all(elements, into):
    for element in elements:
        key = entry_key(element)
        if key and element.tag != "ResourceDictionary":
            into.setdefault(key, element)


def load_winui(root, alternate=False):
    """Files named *_perf2026 and *_vN are alternatives to the plain file of the same name.

    With `alternate`, the perf2026 files come first and so win.
    """
    files = [p for p in sorted((root / "controls/dev").rglob("*.xaml"))
             if not re.search(r"(_perf2026|_v[\d.]+)$", p.stem)
             and not any(re.search(r"TestUI|Tests?$|DensityStyles", part) for part in p.relative_to(root).parts[:-1])]
    if alternate:
        files = sorted((root / "controls/dev").rglob("*_perf2026.xaml")) + files
    own, common = {t: {} for t in THEMES}, {}
    # generic.xaml keeps older copies of the styles, so it only supplies what the others leave out.
    for path in files + [root / WINUI_GENERIC]:
        dictionary = parse(path)
        if dictionary.tag != "ResourceDictionary":
            continue
        for child in dictionary:
            if child.tag == "ResourceDictionary.ThemeDictionaries":
                for theme in child:
                    name = WINUI_THEMES.get(theme.get("x:Key"))
                    if name:
                        add_all(theme, own[name])
        add_all(dictionary, common)
    return {t: Theme(own[t], common) for t in THEMES}


def load_wpf(root):
    themes = {}
    for name in THEMES:
        entries = {}
        add_all(parse(root / FLUENT / f"Fluent.{name}.xaml"), entries)
        themes[name] = Theme(entries, {})
    return themes


# ---------------------------------------------------------------- final values

def normalize(text):
    text = " ".join((text or "").split())
    if text.lower() in NAMED:
        return NAMED[text.lower()]
    if re.fullmatch(r"#[0-9A-Fa-f]{6}", text):
        return "#FF" + text[1:].upper()
    if re.fullmatch(r"#[0-9A-Fa-f]{8}", text):
        return text.upper()
    if re.fullmatch(r"-?[\d.]+(?:[, ]+-?[\d.]+)*", text):
        numbers = [float(n) for n in re.split(r"[, ]+", text)]
        if len(numbers) == 2:
            numbers *= 2
        if len(set(numbers)) == 1:
            numbers = numbers[:1]
        return ",".join(f"{n:g}" for n in numbers)
    return {"True": "true", "False": "false"}.get(text, re.sub(r"\s*,\s*", ",", text))


def canonical(element):
    attributes = " ".join(f'{k}="{" ".join(v.split())}"' for k, v in sorted(element.attrib.items()))
    text = " ".join((element.text or "").split())
    return f"<{element.tag} {attributes}>{text}{''.join(canonical(c) for c in element)}</>"


def fingerprint(element):
    return "xaml:" + hashlib.sha256(canonical(element).encode()).hexdigest()[:12]


def resolve(text, theme, depth=0):
    match = REFERENCE.fullmatch((text or "").strip())
    return value_of(match.group(1), theme, depth + 1) if match else normalize(text)


def value_of(key, theme, depth=0):
    element = theme.get(key)
    # WPF forwards these keys to SystemColors; WinUI gets them from the system. Compare them by name.
    if element is None or element.tag == "DynamicResource":
        return "@" + key
    if depth > 20:
        raise DriftError(f"resource {key} refers to itself")
    return final(element, theme, depth)


def final(element, theme, depth=0):
    if element.tag in ("StaticResource", "ThemeResource"):
        return value_of(element.get("ResourceKey"), theme, depth + 1)
    if element.tag in LITERALS:
        return resolve(element.text, theme, depth)
    if element.tag in ("SolidColorBrush", "AcrylicBrush"):
        # WPF has no acrylic; the fallback color is what WinUI shows without it.
        color = element.get("Color") if element.tag == "SolidColorBrush" else element.get("FallbackColor")
        value = resolve(color or element.text, theme, depth)
        opacity = resolve(element.get("Opacity") or "1", theme, depth)
        return value if opacity == "1" or element.tag == "AcrylicBrush" else f"{value}*{opacity}"
    if element.tag == "LinearGradientBrush":
        stops = [(float(s.get("Offset") or 0), resolve(s.get("Color"), theme, depth))
                 for s in element.iter("GradientStop")]
        return "gradient(%s)" % " ".join(f"{o:g}:{c}" for o, c in sorted(stops))
    if element.tag == "Style":
        return "(style)"
    return fingerprint(element)


def setter_value(setter, theme):
    if setter.get("Value") is not None:
        return resolve(setter.get("Value"), theme)
    content = setter.find("Setter.Value")
    children = list(content) if content is not None else list(setter)
    if len(children) == 1:
        return final(children[0], theme)
    return fingerprint(setter)


def style_setters(key, theme, seen=()):
    """The setters of a style with those it inherits."""
    style = theme.get(key)
    if style is None or style.tag != "Style" or key in seen:
        return {}
    based_on = REFERENCE.fullmatch((style.get("BasedOn") or "").strip())
    setters = {}
    if based_on:
        base = based_on.group(1)
        base = "{x:Type %s}" % type_name(base + "}" * base.startswith("{x:Type")) if "x:Type" in base else base
        setters = style_setters(base, theme, (*seen, key))
    children = list(style) + [c for group in style.findall("Style.Setters") for c in group]
    for child in children:
        if child.tag == "Setter" and child.get("Property"):
            setters[child.get("Property").rsplit(".", 1)[-1]] = setter_value(child, theme)
    return setters


def snapshot(themes):
    """Everything comparable: {(kind, name): {theme: value}}."""
    result = {}
    for theme_name, theme in themes.items():
        for key in theme.keys():
            if theme.get(key).tag == "Style":
                for prop, value in style_setters(key, theme).items():
                    result.setdefault(("setter", f"{key} {prop}"), {})[theme_name] = value
            else:
                result.setdefault(("resource", key), {})[theme_name] = value_of(key, theme)
    return result


def same(left, right):
    if left == right:
        return True
    transparent = re.compile(r"#00[0-9A-F]{6}")
    return bool(transparent.fullmatch(left) and transparent.fullmatch(right)) or \
        (not left.startswith(("#", "xaml:")) and left.lower() == right.lower())


# ---------------------------------------------------------------- elements without a shared name

def locate(where, theme):
    """Read one value. `null` in mappings.json says that this side has no such thing."""
    if where is None:
        return "(none)"
    if "value" in where:
        return normalize(where["value"])
    if "resource" in where:
        return value_of(where["resource"], theme) if theme.get(where["resource"]) is not None else MISSING
    style = theme.get(where["style"])
    if style is None:
        return MISSING
    if "setter" in where:
        return style_setters(where["style"], theme).get(where["setter"], MISSING)
    found = style.find(where["find"])
    if found is None:
        return MISSING
    if where.get("attribute", "Value") in found.attrib:
        return resolve(found.get(where.get("attribute", "Value")), theme)
    return MISSING


def compare_elements(mappings, winui, wpf):
    result = {}
    for mapping in mappings:
        for theme in THEMES:
            spec, actual = locate(mapping["winui"], winui[theme]), locate(mapping["wpf"], wpf[theme])
            lost = [side for side, v in (("winui", spec), ("wpf", actual)) if v == MISSING]
            verdict = "lost" if lost else "equal" if same(spec, actual) else "differs"
            result.setdefault(("element", mapping["name"]), {})[theme] = f"{verdict}\twinui={spec}\twpf={actual}"
    return result


def without_repeats(data):
    """Most implicit styles only repeat Default<Type>Style; report such a pair once."""
    def repeats(item):
        match = re.fullmatch(r"Default(\w+)Style (\S+)", item[1])
        return match and data.get((item[0], "{x:Type %s} %s" % match.groups())) == data[item]
    return {item: value for item, value in data.items() if not repeats(item)}


def differences(winui, wpf):
    """Same key, different value. A style template is never comparable between the two frameworks."""
    result = {}
    for item in winui.keys() & wpf.keys():
        for theme in THEMES:
            spec, actual = winui[item].get(theme), wpf[item].get(theme)
            if spec is None or actual is None or NOT_FOR_USE in spec or same(spec, actual):
                continue
            if spec.startswith("xaml:") or actual.startswith("xaml:"):
                continue
            result.setdefault(item, {})[theme] = f"winui={spec}\twpf={actual}"
    return without_repeats(result)


def fixed_high_contrast(theme):
    """Colors in the styles and templates of the HighContrast theme that do not follow the system."""
    result = {}
    for key in theme.keys():
        root = theme.get(key)
        if root.tag not in ("Style", "ControlTemplate", "DataTemplate"):
            continue
        for element in root.iter():
            for name, text in element.attrib.items():
                if element.tag == "Setter" and name == "Value":
                    name = element.get("Property")
                value = resolve(text, theme)
                if re.search(r"#(?!00)[0-9A-F]{8}", value):
                    item = ("fixed", f"{key} {element.tag}.{name} {text}")
                    result.setdefault(item, {})["HC"] = value
    return result


def fork_changes(upstream, fork):
    result = {}
    for item in upstream.keys() | fork.keys():
        for theme in THEMES:
            before, after = upstream.get(item, {}).get(theme, MISSING), fork.get(item, {}).get(theme, MISSING)
            if before != after:
                result.setdefault(item, {})[theme] = f"dotnet-wpf={before}\tfork={after}"
    return without_repeats(result)


# ---------------------------------------------------------------- baseline files

def write(path, data):
    lines = []
    for (kind, name), values in sorted(data.items()):
        by_value = {}
        for theme in THEMES:
            if theme in values:
                by_value.setdefault(values[theme], []).append(theme)
        lines += [f"{kind}\t{name}\t{','.join(themes)}\t{value}" for value, themes in by_value.items()]
    path.write_text("".join(line + "\n" for line in lines), encoding="utf-8", newline="\n")


def read(path):
    result = {}
    for line in path.read_text(encoding="utf-8").splitlines():
        kind, name, themes, value = line.split("\t", 3)
        for theme in themes.split(","):
            result.setdefault((kind, name), {})[theme] = value
    return result


def changes(before, after):
    result = {}
    for item in before.keys() | after.keys():
        for theme in THEMES:
            old, new = before.get(item, {}).get(theme, MISSING), after.get(item, {}).get(theme, MISSING)
            if old != new:
                result.setdefault(item, {})[theme] = (old, new)
    return without_repeats(result)


# ---------------------------------------------------------------- sources

def git(*arguments, cwd=None):
    done = subprocess.run(["git", *arguments], cwd=cwd, capture_output=True, text=True)
    if done.returncode:
        raise DriftError(f"git {arguments[0]} failed: {done.stderr.strip()}")
    return done.stdout.strip()


def fetch(name, revision, into):
    """Download only the theme files of one commit."""
    repository, branch, patterns = SOURCES[name]
    target = into / name
    git("init", "-q", str(target))
    git("remote", "add", "origin", f"https://github.com/{repository}.git", cwd=target)
    git("config", "core.autocrlf", "false", cwd=target)
    git("sparse-checkout", "set", "--no-cone", *patterns, cwd=target)
    git("fetch", "-q", "--depth", "1", "--filter=blob:none", "origin", revision or branch, cwd=target)
    git("checkout", "-q", "FETCH_HEAD", cwd=target)
    commit, date = git("log", "-1", "--format=%H %cs", cwd=target).split()
    return target, {"repository": repository, "commit": commit, "date": date}


def load(name, root):
    try:
        themes = load_winui(root) if name == "winui" else load_wpf(root)
        alternate = load_winui(root, alternate=True) if name == "winui" else None
    except (OSError, ET.ParseError) as error:
        raise DriftError(f"cannot read the {name} theme: {error}") from error
    data = snapshot(themes)
    if len(data) < MINIMUM[name]:
        raise DriftError(f"{name} has only {len(data)} entries, at least {MINIMUM[name]} expected: "
                         "its theme files probably moved")
    if alternate:
        # WinUI keeps two sets of theme files. Record where they disagree, so that this does not go on
        # reading the plain set after Microsoft stops maintaining it. Their templates always differ.
        for (kind, item), values in changes(data, snapshot(alternate)).items():
            if not item.endswith(" Template"):
                data["alternate", f"{kind} {item}"] = {t: f"plain={old} perf2026={new}" for t, (old, new) in values.items()}
    return themes, data


# ---------------------------------------------------------------- report

def section(title, explanation, moved, describe):
    if not moved:
        return []
    lines = [f"## {title} ({len(moved)})", "", explanation, ""]
    for (kind, name), values in sorted(moved.items()):
        by_value = {}
        for theme, value in values.items():
            by_value.setdefault(describe((kind, name), theme, value), []).append(theme)
        lines += [f"- `{name}` ({kind}, {'/'.join(themes)}): {text}" for text, themes in by_value.items()]
    return lines + [""]


def arrow(item, theme, value):
    return f"`{value[0]}` -> `{value[1]}`".replace("\t", " ")


def build_report(args, work):
    baseline = {n: read(HERE / "baseline" / f"{n}.txt") for n in
                ("winui", "dotnet-wpf", "differences", "elements", "fork-changes", "high-contrast")}
    commits = json.loads((HERE / "baseline/sources.json").read_text())
    mappings = json.loads((HERE / "mappings.json").read_text(encoding="utf-8"))
    fork_themes, fork = load("fork", args.fork)
    lines, failed = [], False

    def add(title, explanation, moved, describe=arrow):
        nonlocal failed
        lines.extend(section(title, explanation, moved, describe))
        failed |= bool(moved)

    if args.offline:
        winui, upstream, elements = baseline["winui"], baseline["dotnet-wpf"], None
        lines += ["Compared with the recorded baseline only; nothing was downloaded.", ""]
    else:
        (winui_themes, winui), (_, upstream), now = load_sources(args, work)
        for name in SOURCES:
            old, new = commits[name], now[name]
            link = f"https://github.com/{old['repository']}/compare/{old['commit']}...{new['commit']}"
            state = "no new commit" if old["commit"] == new["commit"] else f"[changes]({link})"
            lines.append(f"- {old['repository']}: {old['date']} `{old['commit'][:9]}` -> "
                         f"{new['date']} `{new['commit'][:9]}`, {state}")
        lines.append("")
        winui = relevant(winui, fork, mappings)
        add("WinUI changed something this theme also has",
            "Decide whether the Fluent theme should follow.", changes(baseline["winui"], winui),
            lambda i, t, v: arrow(i, t, v) + (f"; this theme has `{fork[i][t]}`" if t in fork.get(i, {}) else ""))
        add("dotnet/wpf changed its Fluent theme", "Merge it, or record why not.",
            changes(baseline["dotnet-wpf"], upstream))
        elements = compare_elements(mappings["elements"], winui_themes, fork_themes)
    add("Difference from WinUI appeared, changed or went away",
        "Old and new state of the recorded list `differences.txt`.",
        changes(baseline["differences"], differences(winui, fork)))
    if elements is not None:
        add("Mapped element moved", "Old and new state of the recorded list `elements.txt`. "
            "`lost` means that a locator in `mappings.json` no longer finds its target.",
            changes(baseline["elements"], elements))
    add("Difference between this repository and dotnet/wpf moved",
        "Old and new state of the recorded list `fork-changes.txt`.",
        changes(baseline["fork-changes"], fork_changes(upstream, fork)))
    add("Fixed color in the HighContrast theme appeared, changed or went away",
        "These ignore the contrast theme that the user chose. Use a brush that follows `SystemColors`.",
        changes(baseline["high-contrast"], fixed_high_contrast(fork_themes["HC"])))
    head = ["# Fluent theme drift", "", "**Something moved.** Review it, then run "
            "`python3 eng/fluent-drift/fluent_drift.py update`." if failed else "Nothing moved since the baseline.", ""]
    return "\n".join(head + lines), failed


def relevant(winui, fork, mappings):
    """WinUI has many controls that WPF lacks; leave those out."""
    return {i: v for i, v in winui.items() if i in fork or watched(i, fork, mappings["watch"])}


def watched(item, fork, styles):
    """A setter or template of a listed style, or of a control type that this theme also styles."""
    kind, name = item
    if kind == "alternate":
        inner = tuple(name.split(" ", 1))
        return inner in fork or watched(inner, fork, styles)
    if kind != "setter":
        return False
    key, _, prop = name.rpartition(" ")
    match = re.fullmatch(r"\{x:Type (\w+)\}|Default(\w+)Style", key)
    if not match:
        return key in styles
    control = match.group(1) or match.group(2)
    return control in styles or any(("setter", f"{k} {prop}") in fork
                                    for k in (f"{{x:Type {control}}}", f"Default{control}Style"))


def load_sources(args, work):
    result, commits = [], {}
    for name, given in (("winui", args.winui), ("dotnet-wpf", args.dotnet_wpf)):
        if given and Path(given).is_dir():
            root, commits[name] = Path(given), {"repository": SOURCES[name][0], "commit": "local", "date": "local"}
        else:
            root, commits[name] = fetch(name, given, work)
        result.append(load(name, root))
    return (*result, commits)


def update(args, work):
    (winui_themes, winui), (_, upstream), commits = load_sources(args, work)
    if any(c["commit"] == "local" for c in commits.values()):
        raise DriftError("a baseline needs commits, not local folders")
    fork_themes, fork = load("fork", args.fork)
    mappings = json.loads((HERE / "mappings.json").read_text(encoding="utf-8"))
    elements = compare_elements(mappings["elements"], winui_themes, fork_themes)
    lost = sorted({name for (_, name), v in elements.items() if any(x.startswith("lost") for x in v.values())})
    if lost:
        raise DriftError("mappings.json no longer finds: " + "; ".join(lost))
    folder = HERE / "baseline"
    folder.mkdir(exist_ok=True)
    winui = relevant(winui, fork, mappings)
    different = differences(winui, fork)
    for name, data in (("winui", winui), ("dotnet-wpf", upstream), ("differences", different),
                       ("elements", elements), ("fork-changes", fork_changes(upstream, fork)),
                       ("high-contrast", fixed_high_contrast(fork_themes["HC"]))):
        write(folder / f"{name}.txt", data)
    (folder / "sources.json").write_text(json.dumps(commits, indent=2) + "\n")
    print(f"{len(winui.keys() & fork.keys())} shared entries, {len(different)} differ; "
          f"{len(elements)} mapped elements, "
          f"{sum(any(x.startswith('differs') for x in v.values()) for v in elements.values())} differ")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=("check", "update"))
    parser.add_argument("--winui", help="commit, branch or local checkout (default: the head of main)")
    parser.add_argument("--dotnet-wpf", help="commit, branch or local checkout (default: the head of main)")
    parser.add_argument("--fork", type=Path, default=HERE.parents[1], help="this repository's root")
    parser.add_argument("--offline", action="store_true", help="check only local edits against the baseline")
    parser.add_argument("--report", type=Path, help="also write the report to this file")
    args = parser.parse_args(argv)
    try:
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as work:
            if args.command == "update":
                update(args, Path(work))
                return 0
            report, failed = build_report(args, Path(work))
    except (DriftError, OSError, ValueError, KeyError) as error:
        # Python itself exits with 1, which would read as drift.
        print(f"error: {error!r}", file=sys.stderr)
        return 2
    print(report)
    if args.report:
        args.report.write_text(report + "\n", encoding="utf-8")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
