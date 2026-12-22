# -*- coding: utf-8 -*-
"""Publie une version de ZelyTooth.

Usage : python scripts/release.py 0.2.0

Il faut d'abord écrire release-notes/v<version>.md.
1. met la version à jour (Windows + Android) ;
2. construit sur ce poste l'APK signé (la clé ne quitte jamais signing/), le logiciel et l'installeur ;
3. commit, tag, push ;
4. crée la release GitHub avec l'installeur Windows et l'APK. Les logiciels installés se mettent à jour seuls.
L'accès GitHub est celui du gestionnaire d'identifiants Git (jamais affiché ni écrit).
"""
import json, os, re, shutil, subprocess, sys, urllib.parse, urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
os.chdir(ROOT)
REPO = "PrimeSyntaxTiktok/ZelyTooth"
SETUP = "artifacts/ZelyTooth-Windows-x64-Setup.exe"
APK = "artifacts/ZelyTooth-Android.apk"


def run(*cmd):
    print(">", " ".join(cmd[:4]), "…" if len(cmd) > 4 else "")
    subprocess.run(cmd, check=True)


def git(*a):
    run("git", "-c", "user.name=PrimeSyntaxTiktok", "-c", "user.email=PrimeSyntaxTiktok@users.noreply.github.com", *a)


def github_token():
    cred = subprocess.run(["git", "credential", "fill"], input="protocol=https\nhost=github.com\n\n",
                          capture_output=True, text=True).stdout
    t = next((l.split("=", 1)[1] for l in cred.splitlines() if l.startswith("password=")), None)
    return t or sys.exit("Aucun accès GitHub dans le gestionnaire d'identifiants Git.")


def api(token, method, url, body=None, kind="application/json"):
    if not url.startswith("http"):
        url = "https://api.github.com" + url
    data = body if isinstance(body, (bytes, type(None))) else json.dumps(body).encode()
    req = urllib.request.Request(url, method=method, data=data, headers={
        "Authorization": "Bearer " + token, "Accept": "application/vnd.github+json",
        "User-Agent": "zelytooth-release", "Content-Type": kind})
    with urllib.request.urlopen(req, timeout=900) as r:
        return json.loads(r.read() or b"null")


def set_version(v):
    p = "Directory.Build.props"
    s = open(p, encoding="utf-8").read()
    open(p, "w", encoding="utf-8").write(re.sub(r"<Version>[^<]+</Version>", f"<Version>{v}</Version>", s, count=1))
    p = "apps/android/gradle.properties"
    s = open(p, encoding="utf-8").read()
    open(p, "w", encoding="utf-8").write(re.sub(r"(?m)^zelytooth\.version=.*$", f"zelytooth.version={v}", s, count=1))


def main():
    if len(sys.argv) != 2 or not re.fullmatch(r"\d+\.\d+\.\d+", sys.argv[1]):
        sys.exit("Usage : python scripts/release.py X.Y.Z")
    v = sys.argv[1]
    notes_file = f"release-notes/v{v}.md"
    if not os.path.exists(notes_file):
        sys.exit(f"Écris d'abord {notes_file}")
    if not os.path.exists("signing/android.properties"):
        sys.exit("Clé de signature Android absente (signing/)")
    token = github_token()

    set_version(v)
    run("powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "scripts/package-windows.ps1")
    shutil.copyfile("dist/payload/zelytooth.apk", APK)

    git("add", "-A")
    if subprocess.run(["git", "diff", "--cached", "--quiet"]).returncode != 0:
        git("commit", "-q", "-m", f"ZelyTooth {v}")
    git("tag", f"v{v}")
    git("push", "-q", "origin", "HEAD", f"v{v}")

    notes = open(notes_file, encoding="utf-8").read()
    rel = api(token, "POST", f"/repos/{REPO}/releases",
              {"tag_name": f"v{v}", "name": f"ZelyTooth {v}", "body": notes, "draft": True})
    upload = rel["upload_url"].split("{")[0]
    # « Relais-Windows-x64-Setup.exe » : même installeur sous l'ancien nom, cherché par Relais 0.1.0 pour se mettre à jour.
    for path, name in ((SETUP, None), (APK, None), (SETUP, "Relais-Windows-x64-Setup.exe")):
        name = name or os.path.basename(path)
        print("> envoi", name)
        with open(path, "rb") as f:
            api(token, "POST", f"{upload}?name={urllib.parse.quote(name)}", f.read(), "application/octet-stream")
    api(token, "PATCH", f"/repos/{REPO}/releases/{rel['id']}", {"draft": False, "make_latest": "true"})
    print(f"Publié : https://github.com/{REPO}/releases/tag/v{v}")


if __name__ == "__main__":
    main()
