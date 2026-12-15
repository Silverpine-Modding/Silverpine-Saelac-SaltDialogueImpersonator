"""Run the release plugin with offline dialogue in a disposable Silverpine copy."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time

project = Path(__file__).resolve().parents[1]
root = project.parents[1]
output = Path("bin/Release/netstandard2.1")


def copy_asset(source, target):
    # Unity data is read-only. Saves, configuration, assemblies and logs are separate.
    try:
        os.link(source, target)
    except OSError:
        shutil.copy2(source, target)


def exercise(folder, observer):
    for name in ("Silverpine.exe", "UnityPlayer.dll", "doorstop_config.ini", "winhttp.dll"):
        shutil.copy2(root / name, folder / name)
    for name in ("MonoBleedingEdge", "Silverpine_Data/Managed", "Silverpine_Data/Resources",
                 "Silverpine_Data/Plugins", "BepInEx/core"):
        shutil.copytree(root / name, folder / name)
    for asset in (root / "Silverpine_Data").iterdir():
        if asset.is_file():
            copy_asset(asset, folder / "Silverpine_Data" / asset.name)
    (folder / "Silverpine_Data/StreamingAssets").mkdir()
    (folder / "impersonator-test.instance").touch()
    plugins = folder / "BepInEx/plugins"
    patchers = folder / "BepInEx/patchers"
    plugins.mkdir()
    patchers.mkdir()
    shutil.copy2(project / "Tests/Isolation" / output / "ImpersonatorTestIsolation.dll", patchers)
    for dll in ("ModdingTools.dll", "Newtonsoft.Json.dll"):
        shutil.copy2(root / "BepInEx/plugins/ModdingTools" / dll, plugins)
    shutil.copy2(project / output / "SaltDialogueImpersonator.dll", plugins)
    shutil.copy2(project / "Tests" / output / "SaltDialogueImpersonator.Checks.dll", plugins)
    if observer:
        shutil.copy2(root / "BepInEx/plugins/ConversationObserver.dll", plugins)
        shutil.copy2(root / "BepInEx/patchers/InstantDialoguePatcher.dll", patchers)
        (folder / "observer-test").touch()
        if "--dialogue-mods" in sys.argv:
            (folder / "dialogue-mods-test").touch()
            for name in ("CompanionParty", "DialogueBoxControls", "DialogueConsequences",
                         "DialogueReplyRetry", "MultiNPCConversationResume"):
                shutil.copy2(root / "BepInEx/plugins" / name / (name + ".dll"), plugins)
            shutil.copy2(root / "BepInEx/plugins/AcaciaUnlocked.dll", plugins)
            config = folder / "BepInEx/config"
            config.mkdir(exist_ok=True)
            (config / "silverpine.companionparty.cfg").write_text(
                "[Wishes]\nAttemptsPerHalfHour = 0\n", encoding="utf-8")
    log = folder / "unity.log"
    result = folder / "result.txt"
    args = [str(folder / "Silverpine.exe"), "-batchmode", "-screen-width", "960",
            "-screen-height", "640", "-logFile", str(log)]
    with subprocess.Popen(args, cwd=folder, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)) as game:
        try:
            until = time.monotonic() + 90
            while not result.exists() and game.poll() is None and time.monotonic() < until:
                time.sleep(0.25)
        finally:
            if game.poll() is None:
                game.kill()
            game.wait()
    report = result.read_text(encoding="utf-8-sig") if result.exists() else "No report"
    bep_log = folder / "BepInEx/LogOutput.log"
    log_text = bep_log.read_text(encoding="utf-8", errors="replace") if bep_log.exists() else ""
    if not report.startswith("PASS ") or "[Error" in log_text:
        for path in (log, folder / "BepInEx/LogOutput.log", folder / "progress.txt"):
            if path.exists():
                print(path.read_text(encoding="utf-8", errors="replace")[-4500:])
        raise RuntimeError(report if not report.startswith("PASS ") else "Plugin error during checks")
    mode = "Base"
    if observer:
        mode = "Dialogue mods" if "--dialogue-mods" in sys.argv else "Observer + Instant Dialogue"
    print(f"{mode} | {report}", flush=True)


if __name__ == "__main__":
    for path in ("SaltDialogueImpersonator.csproj", "Tests/Checks.csproj", "Tests/Isolation/Isolation.csproj"):
        subprocess.run(["dotnet", "build", str(project / path), "-c", "Release", "--nologo",
                        "-v:q", "-p:NuGetAudit=false", "-p:UseSharedCompilation=false"]
                       + (["--no-restore"] if "--no-restore" in sys.argv else []),
                       check=True)
    artifact_dir = root / "artifacts"
    artifact_dir.mkdir(exist_ok=True)
    modes = [False, True] if "--with-observer" in sys.argv else [
        "--observer-only" in sys.argv or "--dialogue-mods" in sys.argv]
    for observer in modes:
        with tempfile.TemporaryDirectory(prefix="Impersonator-", dir=artifact_dir) as tmp:
            exercise(Path(tmp), observer)
