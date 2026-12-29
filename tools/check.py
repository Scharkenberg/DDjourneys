#!/usr/bin/env python3
"""Pre-push check that needs no .NET SDK: python3 tools/check.py (exit code 1 on errors).

Errors: XAML that does not parse, unbalanced braces/parentheses in C#, a {localization:Tr Group.Key} or a
style class that does not exist, a density/text token read as StaticResource, a string key missing from a
language file or in the words of the iOS widgets, a rules file whose paths match nothing. Warnings: string keys nothing uses, names in CLAUDE.md
and .claude/rules that the sources no longer know.
"""
import itertools
import re
import sys
import xml.dom.minidom
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APP = ROOT / "DDjourneys"
LOC = APP / "Localization"
LANGS = ["EnglishUiStrings.cs", "GermanUiStrings.cs", "CzechUiStrings.cs"]
SKIP = ("/bin/", "/obj/")

errors: list[str] = []
warnings: list[str] = []


def files(pattern: str):
	for p in ROOT.rglob(pattern):
		s = p.as_posix()
		if not any(k in s for k in SKIP):
			yield p


def rel(p: Path) -> str:
	return p.relative_to(ROOT).as_posix()


def code_only(text: str) -> str:
	"""C# without comments, string and char literals (their braces do not count)."""
	out, i, n = [], 0, len(text)
	while i < n:
		c, nxt = text[i], text[i + 1 : i + 2]
		if c == "/" and nxt == "/":
			i = text.find("\n", i)
			i = n if i < 0 else i
		elif c == "/" and nxt == "*":
			i = text.find("*/", i + 2)
			i = n if i < 0 else i + 2
		elif text.startswith('"""', i):
			i = text.find('"""', i + 3)
			i = n if i < 0 else i + 3
			while i < n and text[i] == '"':
				i += 1
		elif c == '"':
			verbatim = i > 0 and text[i - 1] == "@" or i > 1 and text[i - 2 : i] in ("@$", "$@")
			i += 1
			while i < n:
				if text[i] == "\\" and not verbatim:
					i += 2
					continue
				if text[i] == '"':
					if verbatim and text[i + 1 : i + 2] == '"':
						i += 2
						continue
					break
				i += 1
			i += 1
		elif c == "'" and re.match(r"'(\\.|[^\\'])'", text[i : i + 4]) or c == "'" and text[i : i + 2] == "'\\":
			i = text.find("'", i + 2) + 1
		else:
			out.append(c)
			i += 1
	return "".join(out)


def check_csharp():
	for p in files("*.cs"):
		body = code_only(p.read_text(encoding="utf-8-sig"))
		if "Platforms" not in p.parts and p.parts[-2] in ("Controls", "Pages", "Support"):
			for size in re.findall(r"\bFontSize = ([0-9.]+)", body):
				errors.append(f"{rel(p)}: literal FontSize {size} (SetDynamicResource(Label.FontSizeProperty, \"Font...\"))")
		for o, c in ("{}", "()", "[]"):
			if body.count(o) != body.count(c):
				errors.append(f"{rel(p)}: unbalanced {o}{c} ({body.count(o)} vs {body.count(c)})")


def string_keys() -> dict[str, list[str]]:
	text = (LOC / "IUiStrings.cs").read_text(encoding="utf-8-sig")
	groups = dict(re.findall(r"(\w+Strings) (\w+) \{ get; \}", text))
	classes = {m.group(1): re.findall(r"required string (\w+)", m.group(2))
		for m in re.finditer(r"class (\w+Strings)\s*\{(.*?)\n\}", text, re.S)}
	return {group: classes.get(cls, []) for cls, group in groups.items()}


def check_strings(keys: dict[str, list[str]]):
	for lang in LANGS:
		text = (LOC / lang).read_text(encoding="utf-8-sig")
		for group, names in keys.items():
			m = re.search(rf"\b{group}\b[^\n]*= new\(\)\s*\{{(.*?)\n\t\}};", text, re.S)
			if not m:
				errors.append(f"{lang}: group {group} not found")
				continue
			present = set(re.findall(r"^\t+(\w+) =", m.group(1), re.M))
			for name in names:
				if name not in present:
					errors.append(f"{lang}: missing {group}.{name}")

	texts = (LOC / "LocalizedText.cs").read_text(encoding="utf-8-sig")
	for group in keys:
		if f'"{group}" =>' not in texts:
			errors.append(f"LocalizedText.cs: group {group} is missing, its texts would show their keys")

	used_xaml = set()
	for p in files("*.xaml"):
		for g, k in re.findall(r"\{localization:Tr (?:Key=)?(\w+)\.(\w+)\}", p.read_text(encoding="utf-8-sig")):
			used_xaml.add((g, k))
			if g not in keys or k not in keys[g]:
				errors.append(f"{rel(p)}: unknown string {g}.{k}")

	# A key counts as used by ".Key" only in a file that also names its group: other members share many key names.
	code = [p.read_text(encoding="utf-8-sig") for p in files("*.cs") if p.parent != LOC and "Tests" not in p.parts[-2]]
	members = [set(re.findall(r"\.(\w+)\b", text)) | set(re.findall(r"\b(\w+Strings)\b", text)) for text in code]
	for text in code:
		for g, k in re.findall(r"CurrentStrings\s*\.(\w+)\s*\.(\w+)", text):
			if g in keys and k not in keys[g]:
				errors.append(f"unknown string {g}.{k} in code")
	for group, ks in keys.items():
		for k in ks:
			if (group, k) not in used_xaml and not any(k in m and (group in m or f"{group}Strings" in m) for m in members):
				warnings.append(f"unused string {group}.{k}")


def check_widget_words():
	"""The iOS widgets bring their own words: the same keys in every language, and every one the Swift code names."""
	widgets = APP / "Platforms/iOS/LiveActivity/Widgets"
	words = {p.stem: set(re.findall(r'^"(.+?)" = "', p.read_text(encoding="utf-8"), re.M)) for p in (widgets / "Strings").glob("*.strings")}
	used = {k for p in widgets.glob("*.swift") for k in re.findall(r'Words\.text\("([^"\\]+)"', p.read_text(encoding="utf-8"))}
	for lang, keys in words.items():
		for key in sorted((set.union(*words.values()) | used) - keys):
			errors.append(f"widgets, {lang}.strings: missing \"{key}\"")


def with_namespaces(text: str) -> str:
	"""MAUI 11 implicit namespaces: declare every prefix the root leaves out, so the file parses as XML."""
	used = set(re.findall(r"[<\s/]([A-Za-z]\w*):\w", text)) - {"http", "https", "clr-namespace", "using", "xml", "xmlns"}
	declared = set(re.findall(r"xmlns:(\w+)=", text))
	extra = "".join(f' xmlns:{p}="urn:{p}"' for p in sorted(used - declared))
	if "xmlns=" not in text.split(">", 2)[1] if text.lstrip().startswith("<?") else "xmlns=" not in text.split(">", 1)[0]:
		extra += ' xmlns="urn:maui"'
	return re.sub(r"(<(?!\?|!)[\w:.]+)", lambda m: m.group(1) + extra, text, count=1)


def check_xaml():
	styles = (APP / "Resources/Styles/Controls.xaml").read_text(encoding="utf-8-sig")
	classes = set(re.findall(r'<Style\b[^>]*?\bClass="(\w+)"', styles))
	for p in files("*.xaml"):
		text = p.read_text(encoding="utf-8-sig")
		try:
			xml.dom.minidom.parseString(with_namespaces(text).encode("utf-8"))
		except Exception as e:
			errors.append(f"{rel(p)}: XAML does not parse: {e}")
		local = set(re.findall(r'<Style\b[^>]*?\bClass="(\w+)"', text))  # page resources
		for value in re.findall(r'StyleClass="([^"{]+)"', text):
			for c in value.replace(",", " ").split():
				if c not in classes and c not in local:
					errors.append(f"{rel(p)}: unknown style class {c}")
		for size in re.findall(r'\bFontSize="([0-9.]+)"', text):
			errors.append(f"{rel(p)}: literal FontSize {size} (use a Font* token: text size follows them)")
		for token in re.findall(r"StaticResource ((?:Space|Pad|SectionGap|Font(?:Micro|Caption|Body|Subtitle|Title|Headline|Time))\w*)", text):
			errors.append(f"{rel(p)}: {token} must be a DynamicResource (rewritten at run time)")


def check_rules():
	"""CLAUDE.md and .claude/rules name what exists, and every `paths` pattern still finds a file."""
	known = [p for p in ROOT.rglob("*") if p.is_file() and ".git/" not in p.as_posix() and not any(k in p.as_posix() for k in SKIP)]
	sources = [p for p in known if p.suffix in (".cs", ".java", ".swift", ".xaml", ".html", ".csproj", ".yml", ".xml", ".plist", ".sh", ".cfg")]
	words = set(re.findall(r"\w+", " ".join(p.read_text(encoding="utf-8-sig") for p in sources) + " ".join(p.name for p in known)))
	for p in [ROOT / "CLAUDE.md", *(ROOT / ".claude/rules").glob("*.md")]:
		_, front, body = p.read_text(encoding="utf-8-sig").split("---\n", 2) if p.name != "CLAUDE.md" else ("", "", p.read_text(encoding="utf-8-sig"))
		for pattern in re.findall(r'- "(.+)"', front):
			parts = [s.split(",") for s in re.split(r"[{}]", pattern)]
			if not any(next(ROOT.glob("".join(way)), None) for way in itertools.product(*parts)):
				errors.append(f"{rel(p)}: {pattern} matches no file")
		# Only what looks like one of our names: `ViaRouting.Keeps`, not commands, paths or lower-case words.
		for name in re.findall(r"`([A-Z]\w*[a-z]\w*(?:\.[A-Z]\w*)*)`", body):
			if missing := [w for w in name.split(".") if w not in words]:
				warnings.append(f"{rel(p)}: {name} is gone ({', '.join(missing)})")


def main() -> int:
	keys = string_keys()
	check_xaml()
	check_csharp()
	check_strings(keys)
	check_widget_words()
	check_rules()
	for w in warnings:
		print("warning:", w)
	for e in errors:
		print("error:", e)
	print(f"{len(errors)} errors, {len(warnings)} warnings")
	return 1 if errors else 0


if __name__ == "__main__":
	sys.exit(main())
