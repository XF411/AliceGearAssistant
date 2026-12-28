"""生成并复验可脱离工作区使用的审查副本。核对到入口摘要后才执行。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parent
LAUNCH = "AliceGearAssistant.exe"
RUNNER = "Launcher.Tests.exe"
LOADER = "BepInEx_win_x64_5.4.23.6.zip"
ENTRY = r"""param([switch]$HistoryOnly, [switch]$VerifyOnly, [string]$ZhCandidate,
      [string]$Sha256, [string]$Evidence)
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'frozen.py'
if ((Get-FileHash -LiteralPath $script -Algorithm SHA256).Hash -ne '@SCRIPT@') { throw '冻结校验程序不符' }
$argv = @('-I','-B','-S','-X','utf8',$script,'--hash','@MANIFEST@')
if ($HistoryOnly) { $argv += '--history-only' }
if ($VerifyOnly) { $argv += '--verify-only' }
if ($ZhCandidate) { $argv += @('--zh-candidate',$ZhCandidate) }
if ($Sha256) { $argv += @('--sha256',$Sha256) }
if ($Evidence) { $argv += @('--evidence',$Evidence) }
python.exe @argv
if ($LASTEXITCODE -ne 0) { throw '联合复核未通过' }
"""


def require(ok, msg):
    if not ok:
        raise RuntimeError(msg)


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


def copy(source, dest):
    dest.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, dest)


def exe_hash(p):
    if p.suffix.lower() == ".exe":
        return sha(p)
    with zipfile.ZipFile(p) as z:
        files = [n for n in z.namelist() if n.lower().endswith(".exe")]
        require(len(files) == 1, "安装包 EXE 数量不对")
        return hashlib.sha256(z.read(files[0])).hexdigest()


def seal(a):
    require(a.commit and re.fullmatch("[0-9a-f]{40}",a.commit), "冻结前必须核实源码提交号")
    directory = a.seal.resolve()
    directory.mkdir(parents=True, exist_ok=False)
    root = ROOT.parent
    sources = {"tests/"+n:root/"tests"/n for n in ("upgrade.py", "gate_checks.py", "simple.py", "upgrade-cases.json", "partial-roots.json")}
    for name in ("release/known-files.py", "src/Launcher/known-files.txt"):
        sources[name] = root/name
    sources["lib/"+LOADER] = root/"lib"/LOADER
    sources["candidate/"+a.candidate.name] = a.candidate
    for name in (RUNNER, RUNNER+".config", LAUNCH, LAUNCH+".config", "KeepUserPlugin.dll"):
        sources["runner/"+name] = a.runner.parent/name
    sys.path.insert(0, str(root/"tests"))
    from upgrade import HISTORY, OLD_LOADERS, DEV, DEV_SHA256
    development = a.history/DEV
    require(sha(development)==DEV_SHA256, "旧开发版来源不符")
    sources["archives/"+DEV]=development
    extra = {}
    if a.extra:
        extra = json.loads(a.extra.read_text(encoding="utf-8-sig"))
        sources["extra.json"] = a.extra
        require(not (extra.keys() & (HISTORY.keys() | OLD_LOADERS.keys())), "历史包重复")
    for name, h in (HISTORY | OLD_LOADERS | extra).items():
        require(Path(name).name == name and name.endswith((".zip", ".exe")) and name != DEV, "无效归档名")
        p = (a.zh_history if name.startswith("AliceGear-zhCN-") else a.history)/name
        require(sha(p) == h.lower(), "历史包校验失败 "+name)
        sources["archives/"+name] = p
    for name, p in sources.items():
        copy(p, directory/"inputs"/name)
    require(all(sha(directory/"inputs"/n) == sha(p) for n,p in sources.items()), "复制时输入发生变化")
    data = dict(commit=a.commit, version=a.version, previous=a.previous, released=a.released, files={n:sha(p) for n,p in sources.items()})
    manifest = directory/"manifest.json"
    manifest.write_text(json.dumps(data,indent=2,sort_keys=True), encoding="utf8")
    script = directory/"frozen.py"
    copy(Path(__file__), script)
    entry = directory/"联合复核.ps1"
    entry.write_text(ENTRY.replace("@SCRIPT@",sha(script)).replace("@MANIFEST@",sha(manifest)),encoding="utf-8-sig")
    for p in (entry, script, manifest):
        print(sha(p),p.name)


def verify(a):
    manifest = ROOT/"manifest.json"
    require(sha(manifest) == a.hash, "冻结输入清单不匹配")
    data = json.loads(manifest.read_text(encoding="utf8"))
    require(re.fullmatch("[0-9a-f]{40}",data.get("commit","")), "冻结清单缺源码提交号")
    inputs = ROOT/"inputs"
    files = data["files"]
    names = {p.relative_to(inputs).as_posix() for p in inputs.rglob("*") if p.is_file()}
    require(names == files.keys(), "冻结输入缺失或存在额外文件")
    require(a.history_only != bool(a.zh_candidate) and bool(a.zh_candidate) == bool(a.sha256),
            "必须明确只验历史包或提供汉化候选与 SHA-256")
    if not a.verify_only:
        require(a.evidence and not a.evidence.exists(), "需要独立的新证据目录")
    with tempfile.TemporaryDirectory(prefix="aga-") as folder:
        work = Path(folder).resolve()
        for name, h in files.items():
            p = inputs/name
            require(p.resolve().is_relative_to(inputs.resolve()) and sha(p) == h, "冻结输入校验失败 "+name)
            copy(p, work/name)
        def check():
            for name, h in files.items():
                require(sha(work/name) == h, "隔离输入发生变化 "+name)
            for folder in ("runner","tests","release","lib","archives","candidate","src"):
                for entry in (work/folder).rglob("*"):
                    require(not entry.is_file() or entry.relative_to(work).as_posix() in files,
                            "存在未验证的隔离输入 " + str(entry))
            require(not a.zh_candidate or sha(zh) == a.sha256.lower(), "汉化候选改变")
        candidate = work/"candidate"/("AliceGearAssistant-"+data["version"]+".zip")
        require(exe_hash(candidate) == sha(work/"runner"/LAUNCH), "运行器旁 EXE 不等于成品")
        args = ["--candidate",candidate,"--version",data["version"],"--runner",work/"runner"/RUNNER,
                "--history",work/"archives","--zh-history",work/"archives"]
        if a.zh_candidate:
            zh = work/("zh"+a.zh_candidate.suffix)
            require(zh.suffix.lower() in (".exe",".zip") and re.fullmatch("[0-9A-Fa-f]{64}",a.sha256),"汉化参数无效")
            copy(a.zh_candidate,zh)
            require(sha(zh) == a.sha256.lower(), "汉化候选摘要错误")
            require(all(exe_hash(p) != exe_hash(zh) for p in (work/"archives").glob("AliceGear-zhCN-*")),
                    "汉化候选不能使用历史 EXE")
            args.extend(["--zh-candidate",zh])
        if data["released"]:
            args.extend(["--released",data["released"]])
        if data["previous"]:
            args.extend(["--previous",data["previous"]])
        if (work/"extra.json").exists():
            args.extend(["--extra",work/"extra.json"])
        check()
        cases = json.loads((work/"tests/upgrade-cases.json").read_text(encoding="utf8"))
        table = work/"src/Launcher/known-files.txt"
        require(cases["table"] == sha(table), "共用判例对应的内容表不匹配")
        print("已核对冻结输入",len(files),"项",a.hash,flush=True)
        if a.verify_only:
            return
        env = dict(os.environ, TEMP=str(work), TMP=str(work))
        inventory = work/"history.json"
        subprocess.run([sys.executable, "-I", "-B", "-S", "-X", "utf8", work/"release/known-files.py", work/"archives",
                        "--check", table, "--inventory", inventory], cwd=work, env=env, check=True)
        check()
        readback = [work/"runner"/RUNNER, "--only", "embedded"]
        if a.zh_candidate:
            other = work/"partner-resources.exe"
            if zh.suffix.lower() == ".zip":
                with zipfile.ZipFile(zh) as package:
                    name, = [n for n in package.namelist() if n.lower().endswith(".exe")]
                    other.write_bytes(package.read(name))
            else:
                copy(zh, other)
            require(sha(other) == exe_hash(zh), "汉化候选解包不符")
            readback.extend(["--partner", other])
        result = subprocess.run(readback, cwd=work, env=env, check=True,
                                capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=30)
        embedded = json.loads(result.stdout.decode("utf-8-sig"))
        require(embedded["exe"] == exe_hash(candidate) and embedded["version"] == data["version"]
                and embedded["known-files.txt"] == sha(table) and embedded["loader.zip"] == sha(work/"lib"/LOADER),
                "实际加载的 EXE、版本、引导或内嵌内容表和冻结来源不同")
        if a.zh_candidate:
            require(embedded.get("zhExe") == exe_hash(zh) and embedded.get("zhTable") == sha(table),
                    "汉化安装器按资源名读取的共用表或 EXE 摘要不一致")
        for script, parameters in (("gate_checks.py",[]), ("upgrade.py",args+["--evidence",a.evidence.resolve()])):
            check()
            subprocess.run([sys.executable,"-I","-B","-S","-X","utf8",work/"tests"/script,*parameters],
                           cwd=work,env=env,check=True)
        check()
        require(not a.zh_candidate or sha(zh) == a.sha256.lower(), "汉化候选改变")
        result = json.loads((a.evidence/"result.json").read_text(encoding="utf8"))
        require(result["commands"] > 0 and result["groups"] > 0 and result.get("recovery",{}).get("groups",0) > 0, "无有效验收结果")
        require(result["dlls"]["new"] == embedded["plugin.dll"], "安装实际落盘的插件和 EXE 资源不符")
        index = a.evidence/"coverage.json"
        coverage = json.loads(index.read_text(encoding="utf8"))
        require(sha(index) == result["recovery"]["coverage"] and coverage["table"] == sha(table)
                and coverage["cases"] == sha(work/"tests/upgrade-cases.json")
                and set(coverage["topics"]) == set(cases["cases"]) and coverage["joint"] == bool(a.zh_candidate)
                and len(coverage["matrix"]) == result["groups"]
                and len(coverage["recovery"]) == result["recovery"]["groups"], "共享判例与验收证据不符")
        copy(inventory, a.evidence/"history.json")
        (a.evidence/"embedded.json").write_text(json.dumps(embedded,indent=2),encoding="utf8")
        (a.evidence/"frozen.json").write_text(json.dumps(dict(commit=data["commit"], manifest=a.hash, script=sha(Path(__file__)),
            entry=sha(ROOT/"联合复核.ps1"), zh=a.sha256, historyOnly=a.history_only, candidate=sha(candidate),
            cases=sha(work/"tests/upgrade-cases.json"), partial=sha(work/"tests/partial-roots.json"), table=sha(table), results=sha(a.evidence/"result.json"),
            embedded=sha(a.evidence/"embedded.json"), coverage=sha(index), history=sha(inventory)),indent=2),encoding="utf8")


def main():
    parser = argparse.ArgumentParser()
    for arg in ("seal","runner","history","zh-history","candidate","extra","zh-candidate","evidence"):
        parser.add_argument("--"+arg,type=Path)
    for arg in ("version","previous","released","hash","sha256","commit"):
        parser.add_argument("--"+arg)
    parser.add_argument("--history-only",action="store_true")
    parser.add_argument("--verify-only",action="store_true")
    a = parser.parse_args()
    require(bool(a.hash) != bool(a.seal), "必须明确生成或校验")
    if a.seal:
        seal(a)
    else:
        verify(a)


if __name__ == "__main__":
    main()
