"""从指定的本地干净提交构建，所有测试引用和中间文件都只存在于临时目录。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
LOADER = "BepInEx_win_x64_5.4.23.6.zip"


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("commit")
    parser.add_argument("version")
    parser.add_argument("report", type=Path)
    parser.add_argument("game_types", type=Path)
    args = parser.parse_args()
    if not re.fullmatch("[a-f0-9]{40}", args.commit) or not (args.game_types / "Assembly-CSharp.dll").is_file():
        raise RuntimeError("需要准确的提交号和可以核对游戏类名的程序集目录")
    report = args.report.resolve()
    report.mkdir(exist_ok=False, parents=True)
    archive = report/"source.zip"
    subprocess.run(["git", "-C", ROOT, "archive", "--format=zip", "-o", archive, args.commit], check=True)
    with tempfile.TemporaryDirectory(prefix="aga-src-") as tmp:
        src = Path(tmp).resolve()
        with zipfile.ZipFile(archive) as content:
            content.extractall(src)
        if (ROOT/"lib"/LOADER).is_file():
            (src/"lib").mkdir(exist_ok=True)
            shutil.copyfile(ROOT/"lib"/LOADER, src/"lib"/LOADER)
        def run(label, *cmd):
            r = subprocess.run(cmd, cwd=src, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                               timeout=240, creationflags=subprocess.CREATE_NO_WINDOW,
                               env=dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1"))
            (report/(label+".log")).write_bytes(r.stdout)
            print(label, r.stdout.decode("utf-8-sig","replace").strip()[-900:],flush=True)
            r.check_returncode()
            return r.stdout.decode("utf-8-sig","replace")
        for test in ("Plugin.Tests", "Launcher.Tests"):
            run(test+"-build", "dotnet.exe", "build", src/"tests"/test, "-c", "Release", "--nologo", "-v", "q",
                "--no-incremental", "-p:Version="+args.version, "-p:SourceRevisionId="+args.commit)
        plugin = src/"tests/Plugin.Tests/bin/Release/net472"
        app = src/"tests/Launcher.Tests/bin/Release/net48"
        runner = app/"Launcher.Tests.exe"
        run("plugin", plugin/"Plugin.Tests.exe", "--game-types", args.game_types.resolve())
        for suite in ("logic","folder","install","wire","offline-cli","exit-guard"):
            run(suite, runner, "--only", suite, "--work", src/("test-"+suite))
        resources = json.loads(run("embedded",runner,"--only","embedded"))
        expected = {"version":args.version, "exe":sha(app/"AliceGearAssistant.exe"),
                    "known-files.txt":sha(src/"src/Launcher/known-files.txt"),"loader.zip":sha(src/"lib"/LOADER),
                    "plugin.dll":sha(plugin/"AliceGearAssistant.dll")}
        if resources != expected:
            raise RuntimeError("实际加载的插件、启动器和内嵌资源与受测件不符")
        (report/"runner").mkdir()
        for name in ("Launcher.Tests.exe", "Launcher.Tests.exe.config","AliceGearAssistant.exe","AliceGearAssistant.exe.config","KeepUserPlugin.dll"):
            shutil.copyfile(app/name, report/"runner"/name)
        checks = dict(commit=args.commit,archive=sha(archive), resources=resources, fixture=sha(app/"KeepUserPlugin.dll"),
                      types=sha(args.game_types/"Assembly-CSharp.dll"),
                      logs={p.name:sha(p) for p in sorted(report.glob("*.log"))})
        (report/"build.json").write_text(json.dumps(checks,indent=2),encoding="utf8")


if __name__ == "__main__":
    main()
