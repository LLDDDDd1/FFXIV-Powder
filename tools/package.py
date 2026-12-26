"""Build the GitHub Release ZIP and matching Dalamud repository manifest."""
import json
import time
import zipfile
from pathlib import Path

root = Path(__file__).resolve().parents[1]
release = root / "bin/Release"
asset = release / "PowderGif.zip"
with zipfile.ZipFile(release / "PowderGif/latest.zip") as src:
    manifest = json.loads(src.read("PowderGif.json"))
    with zipfile.ZipFile(asset, "w", compression=zipfile.ZIP_DEFLATED) as dst:
        for name in ("PowderGif.dll", "PowderGif.json", "PowderGif.deps.json", "Penumbra.Api.dll",
                     "NAudio.Core.dll", "NAudio.Wasapi.dll", "NAudio.WinMM.dll", "NVorbis.dll"):
            dst.writestr(name, src.read(name))
        for name in ("LICENSE", "NOTICE.txt", "icon.png"):
            dst.write(root / name, name)
with zipfile.ZipFile(asset) as check:
    assert check.testzip() is None
    assert check.read("PowderGif.dll") == (release / "PowderGif.dll").read_bytes()
    assert check.read("LICENSE") == (root / "LICENSE").read_bytes()

version = manifest["AssemblyVersion"]
tag = "v" + version.removesuffix(".0") if version.count(".") == 3 else "v" + version
url = f"{manifest['RepoUrl']}/releases/download/{tag}/{asset.name}"
manifest.update(DownloadLinkInstall=url, DownloadLinkUpdate=url, DownloadLinkTesting=url,
                TestingAssemblyVersion=version, TestingDalamudApiLevel=manifest["DalamudApiLevel"],
                IsHide=False, IsTestingExclusive=False, DownloadCount=0, LastUpdate=int(time.time()))
(root / "repo.json").write_text(json.dumps([manifest], ensure_ascii=False, indent=2) + "\n", encoding="utf8")
print(url)
