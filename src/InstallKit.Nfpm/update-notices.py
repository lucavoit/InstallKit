#!/usr/bin/env python3
"""Writes nfpm-<version>-notices.txt: the licences of the Go modules inside the nfpm programs that the package ships.

Run after changing NfpmVersion and building once (the build downloads the programs). Needs network access:
    python3 src/InstallKit.Nfpm/update-notices.py
"""
import io, pathlib, re, urllib.request, zipfile

here = pathlib.Path(__file__).resolve().parent
version = re.search(r"<NfpmVersion>(.+?)<", (here / "InstallKit.Nfpm.csproj").read_text("utf-8"))[1]
root = here / "obj" / "nfpm" / version
programs = [(root / "linux-x64" / "nfpm").read_bytes(), (root / "win-x64" / "nfpm.exe").read_bytes()]

fetch = lambda url: urllib.request.urlopen(url).read()
escape = lambda path: re.sub("[A-Z]", lambda m: "!" + m[0].lower(), path)

# Go programs list their modules as "dep<TAB>path<TAB>version<TAB>hash".
modules = sorted({(m[1].decode(), m[2].decode()) for p in programs for m in re.finditer(rb"dep\t([^\t\n]+)\t(v[^\t\n]+)", p)})
go = re.search(rb"go1\.\d+(?:\.\d+)?(?=[\x00\n])", programs[0])[0].decode()

parts = [("nfpm v" + version, [(root / "linux-x64" / "LICENSE.md").read_text("utf-8")]),
         ("Go standard library " + go, [fetch(f"https://raw.githubusercontent.com/golang/go/{go}/LICENSE").decode()])]
for path, ver in modules:
    archive = zipfile.ZipFile(io.BytesIO(fetch(f"https://proxy.golang.org/{escape(path)}/@v/{escape(ver)}.zip")))
    prefix = f"{path}@{ver}/"
    names = [n for n in archive.namelist() if n.startswith(prefix)
             and re.fullmatch(r"(LICEN[SC]E|COPYING|NOTICE)[^/]*", n[len(prefix):], re.I)]
    if not names:
        raise SystemExit(f"no licence file in {path} {ver}")
    parts.append((f"{path} {ver}", [archive.read(n).decode("utf-8") for n in sorted(names)]))

out = [f"InstallKit.Nfpm ships the nfpm {version} programs. They contain the software below, under these licences.\n"]
for title, texts in parts:
    out.append("=" * 80 + f"\n{title}\n" + "=" * 80 + "\n\n" + "\n\n".join(t.replace("\r\n", "\n").strip() for t in texts) + "\n")
target = here / f"nfpm-{version}-notices.txt"
for old in here.glob("nfpm-*-notices.txt"):
    old.unlink()
target.write_text("\n".join(out), "utf-8", newline="\n")
print(f"{target.name}: {len(parts)} parts")
