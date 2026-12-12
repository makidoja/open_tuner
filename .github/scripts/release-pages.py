#!/usr/bin/env python3
"""Puts one Download table at the top of the latest Windows and the latest Linux release pages,
like the DATV TX release page: both platforms in one place, newest files, plain instructions.

Run in GitHub Actions with GH_TOKEN (contents: write) and GITHUB_REPOSITORY set. Safe to run
again: the table sits between markers and is replaced each time."""
import json, os, re, subprocess, sys

REPO = os.environ["GITHUB_REPOSITORY"]
START, END = "<!-- downloads -->", "<!-- /downloads -->"


def api(path, *args):
    out = subprocess.run(["gh", "api", path, *args], check=True, capture_output=True, text=True).stdout
    return json.loads(out) if out.strip() else None


def releases():
    out = subprocess.run(["gh", "api", "--paginate", f"repos/{REPO}/releases?per_page=100"],
                         check=True, capture_output=True, text=True).stdout
    # --paginate joins the pages' arrays as "][": make it one list
    return json.loads("[" + out.strip()[1:-1].replace("]\n[", ",").replace("][", ",") + "]") if out.strip() else []


def asset(rel, pattern):
    for a in rel.get("assets", []):
        if re.search(pattern, a["name"]):
            return a
    return None


def link(a):
    return f"[`{a['name']}`]({a['browser_download_url']})" if a else ""


all_rel = [r for r in releases() if not r["draft"]]
# GitHub does not list releases newest first: sort by publish date.
all_rel.sort(key=lambda r: r.get("published_at") or r.get("created_at") or "", reverse=True)
def is_windows(tag):
    return tag.startswith("OpenTuner") or (tag.startswith("DATV-OT-") and "Linux" not in tag)


win = next((r for r in all_rel if is_windows(r["tag_name"]) and not r["prerelease"]), None)
lin = next((r for r in all_rel if r["tag_name"].startswith("Linux-v") and not r["prerelease"]), None)
if not win or not lin:
    sys.exit("no Windows or Linux release found")

wv = re.search(r"(\d+\.\d+\.\d+.*)$", win["tag_name"]).group(1)
lv = lin["tag_name"].replace("Linux-v", "")
setup = asset(win, r"Setup\.exe$")
manual = asset(win, r"Manual\.html$")
fw = asset(win, r"firmware-README\.txt$")
run = asset(lin, r"\.run$")
appimage = asset(lin, r"\.AppImage$")
tgz = asset(lin, r"\.tar\.gz$")

rows = [
    ("**Windows** (most people)", setup,
     "Installer: run it, then start *DATV-OT* from the Start menu"),
    ("**Linux** (PC, 64-bit)", run,
     f"Run `sh {run['name']}` (no sudo): adds it to your applications menu" if run else ""),
    ("Linux, no install", appimage, "`chmod +x` it and run it"),
    ("Linux, unpack by hand", tgz, "The same as the installer, as a tarball"),
    ("User manual", manual, "Open it in your browser (also under HELP in the app)"),
    ("PicoTuner (Winter Hill) firmware", fw,
     "Only if you have a PicoTuner: the `.uf2` files are below, this says which one to use"),
]
table = ["## Download", "",
         (f"Newest version: **{wv}** for Windows and Linux." if wv == lv else
          f"Newest versions: **Windows {wv}** and **Linux {lv}**.") +
         " DATV-OT was called OpenTuner M0CKE up to Windows 1.7.16 / Linux 1.0.13.", "",
         "| Your computer | Download | |", "|---|---|---|"]
table += [f"| {who} | {link(a)} | {how} |" for who, a, how in rows if a]
table += ["",
          "Already using DATV-OT or OpenTuner M0CKE? Install over the old version, your settings are kept "
          "(on Linux the UPDATE button does it for you). Bugs: jim@m0cke.co.uk (attach the log file). "
          "Support: [ko-fi.com/m0cke](https://ko-fi.com/m0cke)", "",
          f"All versions: [Windows and Linux releases](https://github.com/{REPO}/releases)", "",
          "## What's new", ""]
block = START + "\n" + "\n".join(table) + "\n" + END + "\n\n"

for rel in (win, lin):
    body = rel.get("body") or ""
    body = re.sub(re.escape(START) + r".*?" + re.escape(END) + r"\n*", "", body, flags=re.S)
    # the notes' own title line repeats the release title: drop it under "What's new"
    body = re.sub(r"\A\s*#{1,2} (OpenTuner|DATV-OT)[^\n]*\n+", "", body)
    new = block + body.lstrip()
    if new != rel.get("body"):
        api(f"repos/{REPO}/releases/{rel['id']}", "-X", "PATCH", "-f", f"body={new}")
        print("updated", rel["tag_name"])
    else:
        print("unchanged", rel["tag_name"])
