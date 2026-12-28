"""真实发行包升级验收。只调用安装器的离线命令，不运行游戏或读取 DMM 配置。"""
import argparse
import hashlib
import gzip
from collections import Counter
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import time
import sys
import zipfile

# 只保存公开给测试者的校验值，不入库旧二进制。历史安装器一律先核验再运行。
HISTORY = {
    "AliceGearAssistant-0.1.0-beta.1.zip": "53c26117764a50b59afb06effcb89eac65899a195ed51120cc150e737d485f73",
    "AliceGearAssistant-0.1.0-beta.2.zip": "c8e47477d6f7cc7a3b9d267304526f596ab3a0ce3574975f959433bdb9f04cb4",
    "AliceGearAssistant-0.1.0-beta.3.zip": "2b706bfa1c03e5097b7579ab2093490ca074db871beddcf68ea646a0528f18a1",
    # 历史送审包也要按原件验收，不能把它们当成已交付版本。
    "AliceGearAssistant-0.1.0-beta.4.zip": "659131764afb1f78cefb6f2c1c3cd43c054da644ad211956a850aa173a106a78",
    "AliceGearAssistant-0.1.0-beta.5.zip": "f352c92a57e88fbe71f44ae2fe34c613d6e2ea7a106c781b108df878e2531292",
    "AliceGearAssistant-0.1.0-beta.6.zip": "8ee53f1b37e39f54dacbb3a3fe0470f313fba561cb1e00e6fc21f561f0bdb4db",
    "AliceGearAssistant-0.1.0-beta.7.zip": "e7bf4abc7ea8da69627471cadb88838d41f01a260262243d22759211d9dee006",
    "AliceGearAssistant-0.1.0-beta.8.zip": "e1776204961aa9490212833d5137f2fe42218e2b5522864bcb2ef6dcce9a2a81",
    "AliceGear-zhCN-0.1.0-beta.2-artbase.exe": "0e1de54f5e6e31d509759778e349d5a01994181d7e33c71bfe13b6ad5a13e366",
    "AliceGear-zhCN-0.1.0-beta.2-penbase.exe": "9bedc15bcff579823f181017aa64c574e4f1a7e146cc774b884ba08265c86c0d",
    "AliceGear-zhCN-0.1.0-beta.1.zip": "9c9397b387d98388d8fffb3e5e445ddb0ce570036acf84e06dd6e83526898c55",
    "AliceGear-zhCN-0.1.0-beta.2.zip": "266046a24a3ff26b4d5cf42de12c3a3f42e57fb6b0a285bdaf3e2f94ff8ada13",
}
# 仅用于验证早期开发构建的卸载例外，不属于发布序列。
DEV = "AliceGearAssistant-0.1.0-dev.exe"
DEV_SHA256 = "1c41fbdfc34cbe998eb1a8fa1a0b95fe9e242433e1f11036eecee1f6a054f2b2"
OLD_LOADERS = {
    "BepInEx_x64_5.4.21.0.zip": "2af69fe0aaf821e95c4cd3e4d53860e667c54648f97dca6f971a5bcd3c22aa34",
    "BepInEx_x86_5.4.21.0.zip": "f89f3f6b97e8f486ec8eeea489415d058233240fd6de79b3cbdd90e601fa6bbf",
}
A = Path("BepInEx/plugins/AliceGearAssistant")
Z = A.with_name("AliceGearZhCN")
DLL = A / "AliceGearAssistant.dll"
RECORD = A / "installed.json"
MIRROR = A / "installed.json.recovery"
LOG = Path("BepInEx/LogOutput.log")
JOURNAL = A / "installed.json.aga-transaction"
CORE = Path("BepInEx/core/BepInEx.dll")
INI = Path("doorstop_config.ini")
PROXY = Path("winhttp.dll")


def require(condition, why):
    if not condition:
        raise RuntimeError(why)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def put(path, content):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content if isinstance(content, bytes) else content.encode("utf-8"))


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def tree(folder):
    return {file.relative_to(folder): digest(file) for file in folder.rglob("*") if file.is_file()}


def validate_history(hist, version, previous=None):
    versions = [k[1:] for k in hist]
    def parts(v):
        match = re.fullmatch(r"(\d+)\.(\d+)\.(\d+)(?:-(beta|rc)\.([1-9]\d*))?", v)
        require(match, f"无法判定版本顺序 {v}")
        return tuple(map(int, match.groups()[:3])) + ({"beta": 0, "rc": 1, None: 2}[match[4]], int(match[5] or 0))
    require(versions and (not previous or versions[-1] == previous), "缺少明确指定的上一版助手")
    ordered = list(map(parts, versions + [version]))
    require(all(a < b for a, b in zip(ordered, ordered[1:])), "历史包顺序错误或候选未递增")
    for i, current in enumerate(ordered):
        if current[-1] > 1:
            require(i and ordered[i-1] == current[:-1] + (current[-1]-1,), "缺少紧邻上一版或中间的历史包")
    if ordered[-1][-2] != 0 or ordered[-1][-1] == 1:
        require(previous == versions[-1], "正式版、rc 或首个 beta 必须显式指定上一版助手")


def released_versions(history, explicit=None):
    # 内部送审而未发布的真实 ZIP 仍做逐包升级，不挤掉玩家实际拿到的正式前版。
    local = {f"A0.1.0-beta.{i}" for i in range(4, 9)}
    published = [k for k in history if k not in local]
    require(published and "A0.1.0-beta.3" in published, "缺少真实已发行历史")
    latest = published[-1]
    require(not explicit or "A"+explicit == latest, "必须使用历史归档中最新的已发行助手，不能指定更早版本或内部候选")
    return list(dict.fromkeys(["A0.1.0-beta.3", latest]))


def routes(zh, last, keys):
    pairs = [("Z0.1.0-beta.1", "Z0.1.0-beta.2"), (last, zh)]
    pairs.extend((k, last) for k in keys if k.endswith(("-artbase", "-penbase")))
    if zh == "Znew":
        pairs.extend((k, zh) for k in keys if k.startswith("Z") and k != zh)
    return list(dict.fromkeys(pairs))


def verified_legacy_log(origin):
    # 6502454 留存的 24 例全部来自这份原版 A3。新增历史包和两个候选都不继承此例外。
    return (origin and origin["createdBy"] == "A0.1.0-beta.3"
            and origin["zip"] == HISTORY["AliceGearAssistant-0.1.0-beta.3.zip"]
            and origin["exe"] == "430f393aa851991a9168f7bef8b6c55075f3b0ce66e9b3f00d1b31ed0822a355"
            and origin["hash"] == hashlib.sha256(b"").hexdigest())


def unpack(src, folder, zh):
    # 仅提取唯一的 EXE，始终另建 local，不复用真实设置。
    exe = folder / ("安装汉化.exe" if zh else "AliceGearAssistant.exe")
    (folder / "local").mkdir(parents=True)
    if src.suffix.lower() == ".exe":
        shutil.copyfile(src, exe)
    else:
        with zipfile.ZipFile(src) as z:
            names = [n for n in z.namelist() if n.lower().endswith(".exe")]
            require(len(names) == 1 and Path(names[0]).name == exe.name, f"{src.name} 的安装程序不唯一或命名不对")
            put(exe, z.read(names[0]))
    return exe


# 共享判例名称和现场编号同时记录，长时压力测试的观察行不能当成一次程序执行。
CASES = {
    "preinstalled": ("预置同版官方引导仅剩根目录原件", "玩家的 BepInEx：5.4.21 能用", "玩家的 BepInEx：5.4.23.6 能用", "玩家自己装的官方 BepInEx：正常装卸"),
    "clean": ("全新 装卸", "全新 玩过再卸"),
    "placed": ("手装的插件", "相同字节放在不同位置与多份空原件", "旧汉化卸载前的设置和手改词包"),
    "edited": ("保留同目录用户设置与常驻静音偏好", "玩家换掉或改过装好的文件", "别的插件"),
    "ledger": ("安装记录丢失", "安装记录为空", "安装记录截断", "安装记录来自别处", "预置引导不因错误或异地清单被认领"),
    "older": ("升级 A1", "升级 A2", "升级 A3", "和汉化 Z1 干净", "和汉化 Z2 干净", "和汉化 中途升级汉化"),
    "config": ("带引号的目标和同名非目标开关", "备份丢失或被盖 5.4.21 缺 winhttp", "备份丢失或被盖 旧写法的配置",
               "坏的 winhttp.dll 空目录", "坏的 winhttp.dll 5.4.21", "坏的 winhttp.dll 5.4.23.6", "坏的 winhttp.dll 旧版留在旁边"),
    "incomplete": ("旧助手只写到临时清单就退出", "汉化插件没了，记录还在 Z1", "汉化插件没了，记录还在 Z2", "识别汉化未完成操作并按提示重试"),
    "recover": ("备份暂存后尚未写清单就卸载", "文件被占用 N install", "文件被占用 N uninstall", "临时文件被占用 全新", "另存的位置写不进去"),
    "mutex": ("两个安装器同时跑",),
    "conflict": ("该拒绝的几种", "助手装着，又解压了 BepInEx 6"),
    "archive": ("文件夹是目录联接 plugins", "路径 很长、带空格和中文", "路径 尾部反斜杠"),
}


def evidence_step(path, group):
    installers, notes, refused = Counter(), 0, Counter()
    stopped, exceptions = 0, []
    with gzip.open(path, "rt", encoding="utf8") as stream:
        for line, content in enumerate(stream, 1):
            item = json.loads(content)
            if item["action"] in ("legacy-loss", "follow-notice"):
                notes += 1
                continue
            installers[item["installer"]] += 1
            stopped += int(item.get("forced", False))
            if item.get("expected"):
                reason = item["expected"]
                if item["installer"] == "Zn":
                    require(item["exit"] == 1 and reason in (r"doorstop_config\.ini", r"winhttp\.dll")
                            and re.search(reason, item["detail"]) and item["before"] == item["after"],
                            "汉化冲突未明确拒绝或改了文件 " + path.name)
                else:
                    require(item["installer"] == "N" and item["exit"] == 4, "预期拒绝但退出码异常 " + path.name)
                refused[reason] += 1
                if item["before"] != item["after"]:
                    require(reason in ("写不进去", "杀毒", "权限"), "拒绝发生写入 " + path.name)
                    exceptions.append([line, reason])
    require(group["ok"] and sum(installers.values()) == group["commands"] and notes == group["observations"],
            "命令数或观察数与实证不符 " + path.name)
    return dict(index=group["index"], file="recovery/" + path.name, sha256=digest(path), installers=installers,
                observations=notes, stopped=stopped, refusals=refused, interruptedWrites=exceptions)


def loader_cases(samples, evidence, joint, executables):
    """按实际执行顺序、返回值和下载样本身份核实。不能用同顺序的另一条回放充数。"""
    def check(title, expected, *, blocked_at=(), download=None):
        require(title in samples, "没有覆盖 " + title)
        sample = samples[title]
        with gzip.open(evidence / sample["file"], "rt", encoding="utf8") as stream:
            rows = [json.loads(line) for line in stream]
        actual = [(r["installer"], r["action"]) for r in rows]
        require(actual == expected and all(r.get("scenario") == title for r in rows), "场景或执行顺序不符 " + title)
        for i, row in enumerate(rows):
            refused = i in blocked_at
            require(row["exit"] == (4 if refused else 0) and row.get("expected") == ("写不进去" if refused else None),
                    "退出码或拒绝原因不符 " + title)
            if download:
                require(row.get("zone") == 3 and row.get("executable") == executables[download],
                        "下载标记或可执行文件摘要不符 " + title)
        return title

    cases = []
    for setting in ("旧套新配置", "新套旧配置缺代理", "新套旧配置", "旧套短配置后换成新套", "旧套缺目标行", "新套缺目标行"):
        cases.append(check("配置归属 " + setting, [("N", "install")] * 2 + [("N", "uninstall")]))
    orders = [("N", "N")]
    if joint:
        orders.append(("Zn", "Zn"))
        pairs = ("N-Zn", "Zn-N")
        orders.extend((first, last) for first in pairs for last in pairs)
    for first, last in orders:
        install = [(t, "install") for t in first.split("-")]
        remove = [(t, "uninstall") for t in last.split("-")]
        run = install + remove
        suffix = f" {first} 卸 {last}"
        for issue in ("停用", "补齐", "换代"):
            for version in ("5.4.21", "5.4.23.6"):
                cases.append(check(f"预装 {issue}{version}" + suffix, run))
        for mode in ("缺配置", "同字节已有", "原有旧配置后换短", "新写法原件", "自定义变更", "换成另一代", "短模板旁有备份"):
            cases.append(check("短配置 " + mode + suffix, run))
        for title in ("预加载器全零", "预加载器截断", "换掉前先备份 旧套整模板", "换掉前先备份 新套短模板"):
            cases.append(check(title + suffix, run))
        for target in ("MonoMod.Utils.dll", "Mono.Cecil.dll"):
            cases.append(check("坏件后盖 " + target + suffix, run + install + [install[0]] + remove))
            for cause in ("缺件", "全零"):
                cases.append(check(f"补单后覆盖 {cause} " + target + suffix, run * 2 + install + [install[0]] + remove))
    for f in ("BepInEx.dll", "HarmonyXInterop.dll", "winhttp.dll"):
        cases.append(check("整套替换中途卸载 " + f, [("N", "install"), ("N", "uninstall"), ("N", "install")] + [("N", "uninstall")] * 3, blocked_at=(0, 3, 4)))
    for phase in ("还原", "移除"):
        for count in (1, 2):
            steps = [("N", "install")] + [("N", "uninstall")] * (count + 1)
            cases.append(check(f"卸完代理再占配置 {phase} {count}次", steps, blocked_at=range(1, count+1)))
    for owner in ("A1", "A3", "A4", "A8", "Adev"):
        for name in ("整", "短", "官方"):
            steps = [(owner, "install"), ("N", "uninstall"), (owner, "install"), ("N", "install"), ("N", "uninstall")]
            cases.append(check(f"同版预置关 {owner} {name}", steps))
    for tool in (("N", "Zn") if joint else ("N",)):
        cases.append(check("补件提示和代理 " + tool, [(tool, "install"), (tool, "install"), (tool, "uninstall")] * 3))
        cases.append(check("整套盖回后旧备份收进保留目录 " + tool, [(tool, "install"), (tool, "uninstall")] * 2))
        for version in ("x64", "new"):
            steps = [(tool, act) for act in ("install", "check", "install", "uninstall")]
            cases.append(check(f"浏览器下载后使用 {tool} {version}", steps, download=tool))
    return cases


def coverage(evidence, results, total, commands, joint, executables):
    root = Path(__file__).resolve().parents[1]
    path = root / "tests/upgrade-cases.json"
    table = root / "src/Launcher/known-files.txt"
    rules = read(path)
    require(rules["table"] == digest(table) and set(CASES) == set(rules["cases"]), "两款工具的判例或内容表不同")
    ids = sorted(r["index"] for r in results.values())
    require(ids == list(range(1, len(ids) + 1)), "压力测试编号有跳过或重复")
    samples = {name:evidence_step(evidence / "recovery" / f"{r['index']:03d}.jsonl.gz", r)
               for name, r in sorted(results.items(), key=lambda entry:entry[1]["index"])}
    require(len(samples) == len(list((evidence / "recovery").glob("*.jsonl.gz"))), "多出未归档的回放文件")
    groups = {}
    by_topic = {"older": "初装 ", "mutex": "同一游戏目录", "conflict": "预装官方引导", "edited": "玩家另装插件"}
    locks, steps = 0, 0
    for nr in range(1, total + 1):
        d = evidence / f"{nr:02d}"
        name = read(d / "initial.json")["title"]
        require((d / "final.json").is_file(), "缺少场景结束快照")
        rows = sorted(d.glob("[0-9]*-*-*.json"))
        counts = Counter(read(p)["app"] for p in rows)
        steps += sum(counts.values())
        lock_rows = sorted(d.glob("lock-*.json"))
        for row in lock_rows:
            state = read(row)
            require(state["blocked"] and state["before"] == state["waiting"], "等待互斥时发生写入")
            require(not joint or set(state["results"]) == {"new", "Znew"}, "没有实际启动双方候选")
            locks += len(state["results"])
        groups[d.name] = dict(title=name, installers=counts, locks=[x.name for x in lock_rows])
    require(steps == commands and locks == (8 if joint else 4), "历史步骤或互斥子进程数不符")
    out = {}
    for key, names in CASES.items():
        required = list(names)
        if joint and key == "clean":
            required.append("和汉化 Zn 干净")
        if key == "edited":
            required.extend(("二百份运行记录只报一个文件夹", "保留和另存各五件六件"))
        if joint and key == "edited":
            required.extend(("两新版轮换重装 已修改词库和其他插件", "两新版正常交接 不重复另存设置和运行日志"))
        if key == "preinstalled":
            required.extend(loader_cases(samples, evidence, joint, executables))
            overlays = [n for n in samples if n.startswith("安装后玩家改装完整旧引导 ")]
            require(len(overlays) == (6 if joint else 1), "没有覆盖后装完整旧引导的所有装卸顺序")
            required.extend(["第三方组件可用或损坏", "换过整套卸完，以后再装再卸", "装好以后 BepInEx.dll 坏了或不见了", *overlays])
            if joint:
                handover = "两新版完整或残缺旧引导交接"
                required.append(handover)
                require(handover in samples and samples[handover]["installers"] == {"N":40, "Zn":40}
                        and not samples[handover]["refusals"], "旧引导五种现场未跑完两种安装和两种卸载顺序")
        if key == "incomplete":
            required.append("核实临时件来源再清理")
        if key == "conflict":
            required.extend(("其他插件的联接不进入", "按提示移开错放的程序集再补装"))
        if joint and key == "recover":
            retry = "汉化拒绝损坏配置或代理后按提示重试"
            required.append(retry)
            require(retry in samples and samples[retry]["refusals"] == {r"doorstop_config\.ini":1, r"winhttp\.dll":1}
                    and samples[retry]["installers"] == {"N":3, "A3":1, "Zn":5}
                    and samples[retry]["observations"] == 6, "汉化冲突未逐项拒绝、重试和核对原件")
            require(sum(n.startswith("双新包中断 ") and row["stopped"] > 0 for n,row in samples.items()) == 4, "双包中断重试覆盖不全")
        if key == "recover":
            required.append("保留目录刚建完就中断")
            staged = "旧助手已写清单但尚未换入插件"
            required.append(staged)
            require(staged in samples and samples[staged]["installers"] == {"A1":1, "N":2}
                    and samples[staged]["observations"] == 1 and not samples[staged]["refusals"],
                    "没有核对旧版清单中断后的两份配置及按说明恢复")
            required.extend(n for n in samples if n.startswith(("随机中断 ", "双新包中断 ")))
        require(all(n in samples and samples[n]["installers"] for n in required), "判例没有真实证据 " + key)
        covered = [k for k, g in groups.items() if key in by_topic and g["title"].startswith(by_topic[key])]
        require(covered or key not in by_topic, "历史组缺少判例 " + key)
        out[key] = dict(rule=rules["cases"][key], recovery=[samples[n]["index"] for n in required], matrix=covered)
    return dict(table=digest(table), cases=digest(path), joint=joint, topics=out, matrix=groups, concurrent=locks, recovery=samples)


class Matrix:
    def __init__(self, work, args):
        self.work = work
        self.evidence = args.evidence
        if self.evidence:
            self.evidence.mkdir(parents=True, exist_ok=False)
        self.count = 0
        self.components = {}
        self.sources = {}
        self.apps = {}
        self.hashes = {}
        self.scenarios = 0
        self.dev = args.history / DEV
        require(digest(self.dev) == DEV_SHA256, "开发版安装器摘要不符")
        self.old_loaders = {}
        for filename, expected in OLD_LOADERS.items():
            path = args.history / filename
            require(path.is_file() and digest(path) == expected, "缺少官方历史引导或哈希不符 " + filename)
            self.old_loaders[filename.split("_")[1]] = path
        self.write("old-loaders", OLD_LOADERS)
        sources = dict(HISTORY)
        if args.extra:
            for name, expected in read(args.extra).items():
                require(name not in sources and Path(name).name == name and name.endswith((".zip", ".exe"))
                        and name.startswith(("AliceGearAssistant-", "AliceGear-zhCN-")), "额外历史清单不合法")
                sources[name] = expected
        for file, expected in sources.items():
            zh = file.startswith("AliceGear-")
            src = (args.zh_history if zh else args.history) / file
            require(src.is_file() and digest(src) == expected.lower(), f"历史包缺失或哈希不符，拒绝执行 {file}")
            version = src.stem.removeprefix("AliceGear-zhCN-" if zh else "AliceGearAssistant-")
            key = ("Z" if zh else "A") + version
            self.apps[key] = unpack(src, work / key, zh)
            self.sources[key] = src
            print("已核对", file, expected, flush=True)
        self.apps["new"] = unpack(args.candidate, work / "候选 助手", False)
        self.sources["new"] = args.candidate
        self.zh = self.last_zh = [k for k in self.apps if k.startswith("Z") and not k.endswith(("-artbase", "-penbase"))][-1]
        if args.zh_candidate:
            self.zh = "Znew"
            self.sources[self.zh] = args.zh_candidate
            self.apps[self.zh] = unpack(args.zh_candidate, work / "候选 汉化", True)
        self.runner = args.runner.resolve()
        require(self.runner.is_file() and digest(self.runner.with_name("AliceGearAssistant.exe")) == digest(self.apps["new"]),
                "测试程序旁的助手与成品不符")
        self.current = args.version
        self.hist = [k for k in self.apps if k.startswith("A")]

        validate_history(self.hist, self.current, getattr(args, "previous", None))
        self.released = released_versions(self.hist, getattr(args, "released", None))
        self.write("coexist-history", self.released)
        if args.zh_candidate:
            require(all(digest(self.apps[self.zh]) != digest(self.apps[k]) for k in self.apps if k.startswith("Z") and k != self.zh), "汉化候选和上一版是同一 EXE")
        self.packages = {k: {"source": src.name, "sha256": digest(src), "exe": digest(self.apps[k])}
                         for k, src in self.sources.items()}
        self.write("packages", self.packages)
        self.refusals = 0
        self.terms = {}

    def write(self, name, value):
        if self.evidence:
            put(self.evidence / (name + ".json"), json.dumps(value, indent=2, ensure_ascii=False))

    def snapshot(self):
        result = {"files": {str(f): h for f, h in tree(self.g).items()},
                  "local": {str(f): h for f, h in tree(self.local).items()},
                  "directories": sorted(str(d.relative_to(self.g)) for d in self.g.rglob("*") if d.is_dir()),
                  "localDirs": sorted(str(d.relative_to(self.local)) for d in self.local.rglob("*") if d.is_dir())}
        for name, path in (("assistant", RECORD), ("mirror", MIRROR), ("zh", Z / "installed.json"),
                           ("zhMirror", Z / "installed.json.recovery")):
            if (self.g / path).exists():
                try:
                    result[name] = read(self.g / path)
                except ValueError:
                    result[name] = "损坏"
        return result

    def finish(self):
        if self.scenarios:
            self.write(f"{self.scenarios:02d}/final", self.snapshot())

    def fresh(self, title):
        self.finish()
        self.scenarios += 1
        print(f"{self.scenarios:02d} {title}", flush=True)
        self.base = self.work / f"已使用的游戏 & 测试 ({self.scenarios})"
        self.g = self.base / "alicegearaegisexe"
        self.local = self.base / "工具" / "local"
        self.local.mkdir(parents=True)
        put(self.g / "alice_main.exe", "仅用于目录识别，不可执行")
        put(self.g / "alice_main_Data/globalgamemanagers", "游戏文件")
        put(self.g / "存档 玩家/save.dat", b"\x01\xff\x04")
        # 便携模式覆盖同一路径的旧启动器，保持账户无关的非默认选项及历史。
        settings = dict(gameDir=str(self.g), minimize=False, restart=False, navigator=3,
                        tasks=dict(auto_battle=False, private_multi=True, story=False, free_gacha=False, analyze_loop=True),
                        checkUpdates=False,
                        known=[dict(id="free_gacha", name="免费招募", defaultOn=True, desc="旧版任务")],
                        options=dict(auto_battle=dict(switchParty=False, regularBattle=True, evenIfFull=False),
                                     enter=dict(muteMinimized=False, fullDownload=False)),
                        scheduleOn=False, scheduleTime="05:39")
        put(self.local / "settings.json", json.dumps(settings, ensure_ascii=False))
        put(self.local / "runs/20261225-010203.json", json.dumps(dict(
            startedAt="2026-12-25T01:02:03+09:00", finishedAt="2026-12-25T01:03:51+09:00",
            exitCode=2, problem="测试历史", restarts=1, names={"auto_battle": "曜日活动", "free_gacha": "免费招募"}, results=[]), ensure_ascii=False))
        put(self.local / "logs/2026-12-25.log", "01:03:51  旧日志")
        self.original = tree(self.g)
        self.created_log = None
        self.user = tree(self.local)
        self.title = title
        self.write(f"{self.scenarios:02d}/initial", dict(title=title, settings=settings, **self.snapshot()))

    def run(self, key, action="install", expect=0, game=None, note=None):
        require(self.g.resolve().is_relative_to(self.work) and action in ("install", "check", "uninstall"), "非测试目录或无效动作")
        zh = key.startswith("Z")
        exe = self.apps[key]
        if zh:
            cmd = [exe, "--cli", "status" if action == "check" else action, self.g]
        else:
            tool = self.local.parent / exe.name
            if not tool.exists() or digest(tool) != digest(exe):
                # 刚退出的 exe 有时仍被系统映射，模拟关闭后换文件。
                swap = tool.with_suffix(".tmp")
                shutil.copyfile(exe, swap)
                for retry in range(31):
                    try:
                        os.replace(swap, tool)
                        break
                    except OSError:
                        if retry == 30:
                            raise
                        time.sleep(0.1)
            # 有意省略游戏路径的调用只允许 check，验证配置读取时绝不安装到自动检测的目录。
            cmd = [tool, "--" + action, "--game", self.g]
            if action == "check":
                cmd = cmd[:2]
        if game is not None:
            require(action != "check" and game.rstrip(chr(92)+chr(34)).lower() == str(self.g).lower(), "路径变体越界")
            cmd[-1] = game
        if note is not None:
            require(key == "new", "仅检查新版内部结果回传")
            cmd.extend(["--note",note])
        require(digest(Path(cmd[0])) == self.packages[key]["exe"], "执行前安装器哈希改变")
        before = self.snapshot()
        log = self.g / LOG
        prior_id = log.stat().st_ino if log.is_file() else None
        proc = subprocess.run(cmd, cwd=self.base, stdin=subprocess.DEVNULL, capture_output=True,
                              env=dict(os.environ, TEMP=str(self.base), TMP=str(self.base)) if note is not None else None,
                              creationflags=subprocess.CREATE_NO_WINDOW, timeout=45)
        self.count += 1
        output = (proc.stdout + proc.stderr).decode("utf-8-sig", "replace").strip()
        after = self.snapshot()
        old_hash = before["files"].get(str(LOG))
        new_hash = after["files"].get(str(LOG))
        if old_hash != new_hash or (key in ("new", "Znew") and prior_id is not None and (not log.is_file() or log.stat().st_ino != prior_id)):
            self.created_log = None
        if old_hash is None and new_hash and action == "install" and not expect and not proc.returncode:
            pkg = self.packages[key]
            self.created_log = dict(createdBy=key, hash=new_hash, zip=pkg["sha256"], exe=pkg["exe"], command=self.count)
        diffs = {f: [before["files"].get(f), after["files"].get(f)] for f in sorted(before["files"].keys() | after["files"].keys())
                 if before["files"].get(f) != after["files"].get(f)}
        self.write(f"{self.scenarios:02d}/{self.count:03d}-{key}-{action}", dict(
            title=self.title, app=key, action=action, expected=expect, exit=proc.returncode, output=output,
            diff=diffs, unchanged=before == after, before=before, after=after))
        require(proc.returncode == expect, f"{key} {action} 退出码 {proc.returncode}，预期 {expect}。{output[:350]}")
        require(tree(self.local) == self.user, "设置或用户历史被改写")
        require(all((self.g / f).is_file() and digest(self.g / f) == h for f, h in self.original.items()), "原有文件改变")
        if action == "check":
            require(before == after, "检查不应修改文件")
        if expect:
            # 拒绝执行没有写入例外。先落盘证据，再比较整个游戏目录和便携用户目录。
            require(before == after, f"{key} {action} 拒绝执行后目录发生变化 {sorted(diffs)}")
            self.refusals += 1
            return output
        if action == "uninstall":
            return output
        if not zh and action != "uninstall":
            result = json.loads(proc.stdout.decode("utf-8-sig"))
            v = self.current if key == "new" else key[1:]
            require(result["ok"] and not result["gameRunning"] and Path(result["gameDir"]) == self.g
                    and result["plugin"] == "ready" and result["pluginVersion"] == result["bundledVersion"] == v,
                    f"旧版识别或路径有误 {result}")
            h = digest(self.g / DLL)
            require(h == self.hashes.setdefault(key, h) and read(self.g / RECORD)["version"] == v, "实际 DLL 或安装记录不符")
        if action != "uninstall":
            dll = self.g / (Z / "AliceGearZhCN.dll" if zh else DLL)
            if key not in self.terms:
                import gzip
                source = self.g / Z / "zh.pack" if zh else dll
                raw = gzip.decompress(source.read_bytes()) if zh else source.read_bytes()
                require(not zh or raw.startswith(b"AGZH"), "汉化包头不符")
                phrases = ("免费招募", "免费选拔", "招募点", "选拔点", "招募券", "选拔券", "招募中", "GachaPt", "ticket_001_01", "free_gacha")
                counts = {s:raw.count(s.encode("utf8" if zh else "utf-16-le")) for s in phrases}
                if key == "new":
                    require(all(counts[s] for s in ("选拔点", "选拔券", "免费选拔", "GachaPt", "ticket_001_01", "free_gacha"))
                            and not any(counts[s] for s in ("免费招募", "招募点", "招募券")), "助手术语或标识不符")
                self.terms[key] = {"sha256":digest(source), "counts":counts}
                self.write("terms", self.terms)
            if key == "new" and action == "install":
                require(digest(self.g / MIRROR) == digest(self.g / RECORD), "候选助手记录副本不同步")
            if key == "Znew" and action == "install" and (self.g / Z / "installed.json.recovery").exists():
                require(digest(self.g / Z / "installed.json.recovery") == digest(self.g / Z / "installed.json"), "汉化记录副本不同步")
            require(digest(dll) == self.components.setdefault(key, digest(dll)), f"{key} 实际插件内容不同")
            for f in (PROXY, CORE, CORE.with_name("BepInEx.Preloader.dll")):
                require((self.g / f).stat().st_size > 0, f"缺少 {f}")
            if action == "check":
                # 让 CLR 读取插件身份，检查引导与插件可被解析。离线不执行 Unity 生命周期。
                loaded = subprocess.run([self.runner, "--only", "metadata", "--dll", dll], cwd=self.base,
                                        capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=20)
                require(loaded.returncode == 0, f"{key} 程序集不能读取")
                self.write(f"{self.scenarios:02d}/{self.count:03d}-metadata", loaded.stdout.decode("utf-8-sig"))
        if zh and action != "uninstall":
            record = read(self.g / Z / "installed.json")
            require(bool(record["Version"]) and (record["Version"] != self.last_zh[1:] if key == "Znew" else record["Version"] == key[1:].removesuffix("-artbase").removesuffix("-penbase"))
                    and all((self.g / p).is_file() for p in record["Plugin"]), "汉化清单与文件不符")
            if action == "check":
                require("Good" in output and "缺文件" not in output, output)

        return output

    def used(self):
        put(self.g / A / "runtime/results/20261225-01.json", '{"summary":"历史"}')
        put(self.g / "BepInEx/LogOutput.log", "先前日志")
        put(self.g / "BepInEx/config/BepInEx.cfg", "[Logging]\nUnityLogListening = false")
        put(self.g / INI, (self.g / INI).read_bytes() + b"\r\n# keep these preferences\r\n")
        return {f: h for f, h in tree(self.g).items() if f not in (DLL, RECORD, MIRROR)}

    def same(self, before):
        after = tree(self.g)
        diff = [str(f) for f, h in before.items() if after.get(f) != h]
        require(not diff, f"不应更改的文件 {diff}")

    def cleared(self):
        result = tree(self.g)
        # 仅核准这一种无法倒推的旧记录：测试亲眼看到旧安装程序提权生成了日志，
        # 而接手的安装程序没见过初装，不能猜它是否来自用户。逐项留证，绝不放行其它差异。
        if LOG not in self.original and verified_legacy_log(self.created_log) and result.get(LOG) == self.created_log["hash"]:
            self.write(f"{self.scenarios:02d}/legacy-log", self.created_log)
            result.pop(LOG)
        require(result == self.original, f"卸载后存在残留 {set(result) ^ set(self.original)}")

    def upgrade(self):
        for route in [self.hist, self.hist[:3], [self.hist[0], self.hist[2]], *[[k] for k in self.hist]]:
            self.fresh(" → ".join(route + ["候选"]))
            for i, key in enumerate(route):
                self.run(key)
                if i == 0:
                    keep = self.used()
                self.same(keep)
            previous = self.base / "上版.dll"
            shutil.copyfile(self.g / DLL, previous)
            old = json.loads(self.run("new", "check", 4))
            require(old["plugin"] == "outdated" and old["pluginVersion"] == route[-1][1:], "未识别旧插件")
            self.run("new")
            self.same(keep)
            require(read(self.g / MIRROR) == read(self.g / RECORD) and
                    digest(self.g / MIRROR) == digest(self.g / RECORD), "新版恢复清单没有与主清单同步")
            self.run("new", "check")
            # 复用新安装器的正式保护逻辑，把原包真实旧 DLL 作为待安装内容。
            check = subprocess.run([self.runner, "--only", "packages", "--previous", previous, "--current", self.g / DLL,
                                    "--config", self.local, "--expected-game", self.g], cwd=self.base, capture_output=True,
                                   creationflags=subprocess.CREATE_NO_WINDOW, timeout=30)
            print((check.stdout + check.stderr).decode("utf8", "replace").strip(), flush=True)
            self.write(f"{self.scenarios:02d}/package-check", {"previous": digest(previous), "current": digest(self.g / DLL),
                       "exit": check.returncode, "output": (check.stdout + check.stderr).decode("utf-8-sig", "replace").strip()})
            require(check.returncode == 0, "真实 DLL 降级保护或旧设置读取失败")
            done = tree(self.g)
            self.run("new")
            require(tree(self.g) == done, "同版重装改变内容")
            removed = self.run("new", "uninstall")
            require(not (self.g / MIRROR).exists(), "卸载残留恢复清单")
            for f in (Path("BepInEx/config/BepInEx.cfg"), LOG):
                require(str(f) in removed, "未说明保留的位置 " + str(f))
                self.original[f] = keep[f]
            # 玩家在旧版上修改过启动配置。即使没有原件旁备，也要保留在原地，并把实际位置告诉玩家。
            final = tree(self.g)
            require(final.get(INI) == keep[INI] and f"保留了现在的 {self.g / INI}" in removed.splitlines(),
                    "没有按原字节保留玩家改过的启动配置，或提示位置不对")
            self.original[INI] = keep[INI]
            history = A / "runtime/results/20261225-01.json"
            preserved = [p for p, h in final.items() if p.parts[0] == "AliceGear-保留" and p.parts[2:] == history.parts and h == keep[history]]
            require(len(preserved) == 1 and history not in final and
                    f"原来的运行记录（1 份）另存到了 {self.g / preserved[0].parent}" in removed.splitlines(),
                    "运行记录没有按原相对路径另存，或提示位置和份数不对")
            self.original[preserved[0]] = keep[history]
            self.cleared()
        require(len(set(self.hashes.values())) == len(self.hashes), "历史包未使用不同的真实插件")

    def coexist(self):
        for old in self.released:
            self.coexist_version(old)

    def coexist_version(self, old):
        z1, z2 = "Z0.1.0-beta.1", self.zh
        # 原始问题必须连续卸载，不在两次卸载间重装，否则会掩盖 Z1 没有移交清单的缺陷。
        self.fresh(f"Z1 → {old} → 候选助手 → 先卸 Z1 → 再卸候选助手")
        self.run(z1)
        old_pack = (self.g / Z / "zh.pack").read_bytes()
        owned = read(self.g / Z / "installed.json")["Loader"]
        self.run(old)
        self.run("new")
        require(len(owned) == 22 and set(owned) == set(read(self.g / RECORD)["loader"]), "未接管汉化的引导")
        self.run(z1, "uninstall")
        self.run("new", "check")
        self.run("new", "uninstall")
        self.cleared()

        for start, target in routes(z2, self.last_zh, self.apps):
            for initial in ([old, start], [start, old]):
                for updates in (["new"], [target], ["new", target], [target, "new"]):
                    # 没有下一版汉化时，这里只验证同版重装，不将它称作汉化跨版本升级。
                    end_a = "new" if "new" in updates else old
                    end_z = target if target in updates else start
                    for remove in ([end_a, end_z], [end_z, end_a]):
                        self.fresh(f"初装 {initial} 更新 {updates} 卸载 {remove}")
                        for key in initial:
                            self.run(key)
                        for key in updates:
                            other = self.g / (A if key.startswith("Z") else Z)
                            keep = tree(other)
                            self.run(key)
                            require(tree(other) == keep, "单方升级改动了另一方文件")
                        for key in remove:
                            self.run(key, "check")
                        first, last = remove
                        self.run(first, "uninstall")
                        self.run(last, "check")
                        self.run(last, "uninstall")
                        self.cleared()

        for pair in (["new", z2], [z2, "new"]):
            self.fresh(f"最终两包初装 {pair}，两侧轮流卸载重装")
            for key in pair:
                self.run(key)
            for first, last in (pair, pair[::-1]):
                self.run(first, "uninstall")
                self.run(last, "check")
                self.run(first)
                self.run(first, "check")
            self.run(pair[0], "uninstall")
            self.run(pair[1], "uninstall")
            self.cleared()

        self.customized(old)

    def customized(self, old):
        # 修改配置和自定义词库不依赖装卸顺序，第三方 DLL 仍要能独立加载。
        for start in ("Z0.1.0-beta.1", "Z0.1.0-beta.2-artbase", "Z0.1.0-beta.2-penbase", "Z0.1.0-beta.2"):
            for first in ("new", self.zh):
                self.fresh(f"{start} 和 {old} 游戏运行后再升级，先卸 {first}")
                self.run(start)
                self.run(old)
                self.run("new")
                self.run(self.zh)
                self.run("new", "check")
                self.run(self.zh, "check")
                custom = Path("BepInEx/config/自定义用语.tsv")
                cfg = Path("BepInEx/config/alicegear.zhcn.cfg")
                log = Path("BepInEx/config/BepInEx.cfg")
                cache = [Path("BepInEx/cache") / f for f in ("chainloader_typeloader.dat", "harmony_interop_cache.dat")]
                original = {cfg:"[显示]\n翻译图片 = false\n", custom:"用语\t自定义\n", log:"[Logging.Console]\nEnabled = false\n", LOG:"运行日志"}
                for path, body in original.items():
                    put(self.g/path, body)
                for path in cache:
                    put(self.g/path, path.name)
                run = A / "runtime/results/20261228-01.json"
                put(self.g/run, '{"summary":"上次结果"}')
                self.run("new")
                self.run(self.zh)
                put(self.g/log, "[Logging.Console]\nEnabled = true\n")
                put(self.g/LOG, "下次运行后的日志")
                protected = {p:digest(self.g/p) for p in (*original, *cache, run)}
                last = self.zh if first == "new" else "new"
                self.run(first, "uninstall")
                self.run(last, "check")
                self.run(last, "uninstall")
                self.check_kept(protected, self.zh == "Znew")
                require(not (self.g / PROXY).exists() and not (self.g / CORE).exists(), "运行记录导致引导未卸载")

    def check_kept(self, protected, modern):
        final = tree(self.g)
        saved = {}
        for p, value in protected.items():
            if final.get(p) == value:
                saved[str(p)] = str(p)
                continue
            require(p.is_relative_to(A) or not modern, "最新设置或词库不在原处 " + str(p))
            matches = [q for q in final if q.parts[0] == "AliceGear-保留" and q.parts[2:] == p.parts and final[q] == value]
            require(len(matches) == 1, f"{p} 保留位置或内容不符")
            saved[str(p)] = str(matches[0])
        self.write(f"{self.scenarios:02d}/kept", {"locations":saved, "hashes":{str(p):h for p,h in protected.items()}})

    def concurrency(self):
        # 两款安装器都要等待同一目录锁。持锁时不得写文件，放开或持有者退出后都应成功。
        import ctypes
        import threading
        from ctypes import wintypes
        api = ctypes.WinDLL("kernel32", use_last_error=True)
        api.CreateMutexW.argtypes = [ctypes.c_void_p, wintypes.BOOL, wintypes.LPCWSTR]
        api.CreateMutexW.restype = wintypes.HANDLE
        api.ReleaseMutex.argtypes = api.CloseHandle.argtypes = [wintypes.HANDLE]
        keys = ["new", "Znew"] if self.zh == "Znew" else ["new"]
        for abandon in (False, True):
            self.fresh("同一游戏目录的安装器同时打开，" + ("持锁方退出" if abandon else "释放锁"))
            for action in ("install", "uninstall"):
                name = "Local\\AliceGear.Install." + hashlib.sha256(str(self.g.resolve()).upper().encode()).hexdigest().upper()
                entered, finish, handles = threading.Event(), threading.Event(), []

                def hold():
                    h = api.CreateMutexW(None, True, name)
                    if not h or ctypes.get_last_error() == 183:
                        return
                    handles.append(h)
                    entered.set()
                    finish.wait(10)
                    if not abandon:
                        api.ReleaseMutex(h)

                owner = threading.Thread(target=hold)
                owner.start()
                require(entered.wait(3), "没有取得测试目录互斥锁")
                procs = {}
                before = self.snapshot()
                try:
                    for k in keys:
                        exe = self.apps[k]
                        args = ["--cli",action,str(self.g)] if k.startswith("Z") else ["--"+action,"--game",str(self.g).swapcase()+"\\"]
                        procs[k] = subprocess.Popen([exe,*args], cwd=self.base, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                                    stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
                    time.sleep(1.3)
                    waiting = self.snapshot()
                    blocked = all(p.poll() is None for p in procs.values())
                finally:
                    finish.set()
                    owner.join()
                results = {}
                for k, p in procs.items():
                    out, err = p.communicate(timeout=85)
                    results[k] = dict(exit=p.returncode, output=(out+err).decode("utf8","replace"))
                api.CloseHandle(handles[0])
                self.write(f"{self.scenarios:02d}/lock-{action}",dict(before=before,waiting=waiting,blocked=blocked,after=self.snapshot(),results=results))
                require(before == waiting and blocked, "安装器没有等待共同的目录锁")
                require(all(r["exit"] == 0 for r in results.values()), f"等待后未能继续 {results}")
                if action == "install":
                    for k in keys:
                        self.run(k,"check")
                else:
                    self.cleared()
                    for k in keys:
                        self.run(k)
                    for k in keys:
                        self.run(k,"uninstall")
                    self.cleared()

    def third_party(self):
        for component in ("BepInEx.Core.dll", "BepInEx.Preloader.dll"):
            self.fresh("预装官方引导，冲突组件 " + component)
            with zipfile.ZipFile(Path(__file__).resolve().parents[1]/"lib/BepInEx_win_x64_5.4.23.6.zip") as z:
                for name in z.namelist():
                    if not name.endswith("/"):
                        put(self.g/name, z.read(name))
            before = tree(self.g)
            file = self.g / CORE.with_name(component)
            shutil.copyfile(self.g/CORE, file)
            for action in ("check", "install"):
                reason = self.run("new", action, 4)
                require("BepInEx" in reason, "应指出具体引导冲突")
            if component == "BepInEx.Core.dll":
                file.unlink()
            else:
                with zipfile.ZipFile(Path(__file__).resolve().parents[1]/"lib/BepInEx_win_x64_5.4.23.6.zip") as z:
                    file.write_bytes(z.read(CORE.with_name(component).as_posix()))
            self.run("new")
            self.run("new", "check")
            self.run("new","uninstall")
            require(before == tree(self.g), "未保留原装官方组件")
        for first, second in (("new", self.zh), (self.zh, "new")):
            self.fresh("玩家另装插件，先卸 " + first)
            self.run(self.zh)
            other = Path("BepInEx/plugins/其他插件/third-party.dll")
            put(self.g / other, self.runner.with_name("KeepUserPlugin.dll").read_bytes())
            self.original[other] = digest(self.g / other)
            self.run("new")
            self.run(first,"uninstall")
            self.run(second,"check")
            self.run(second,"uninstall")
            require((self.g/PROXY).is_file() and (self.g/CORE).is_file(), "另一个插件还在使用引导")

        if self.zh == "Znew":
            # 旧助手自己最后卸载的情形单列，使用实际可识别的无动作测试插件。测试插件不会装进候选 ZIP。
            for old in ("A0.1.0-beta.1", "A0.1.0-beta.2", "A0.1.0-beta.3"):
                for order in ((old, self.zh), (self.zh, old)):
                    self.fresh("玩家另装插件，旧助手最后卸载 " + " → ".join(order))
                    for k in order:
                        self.run(k)
                    others = {
                        Path("BepInEx/plugins/其他插件/KeepUserPlugin.dll"): self.runner.with_name("KeepUserPlugin.dll").read_bytes(),
                        Path("BepInEx/config/Other.cfg"): "[Other]\r\nEnabled = false\r\n",
                        Path("BepInEx/config/玩家词典.tsv"): "custom\t自己的词\r\n",
                        Path("BepInEx/config/BepInEx.cfg"): "[Logging.Console]\r\nEnabled = true\r\n",
                        LOG: "玩家自己的运行日志",
                        Path("BepInEx/cache/chainloader_typeloader.dat"): b"local data 1",
                        Path("BepInEx/cache/harmony_interop_cache.dat"): b"local data 2",
                    }
                    for name, data in others.items():
                        put(self.g/name, data)
                        self.original[name] = digest(self.g/name)
                    self.run(self.zh, "uninstall")
                    self.run(old, "uninstall")
                    require((self.g/PROXY).is_file() and (self.g/CORE).is_file(), "混装时其他插件仍在使用引导")
                    require(not (self.g/DLL).exists() and not (self.g/Z/"AliceGearZhCN.dll").exists(), "双卸还剩活动插件")

    def recovery(self, args):
        # 故障和随机用例单列，不与上面的真包迁移步骤重复统计。
        app = self.apps["new"]
        root = Path(__file__).resolve().parents[1]
        report = self.evidence/"recovery.json"
        cmd = [sys.executable, "-I", "-B", "-S", "-X", "utf8", root/"tests/simple.py",
               "--history", args.history, "--zh-history", args.zh_history, "--exe", app, "--sha256", digest(app),
               "--jobs", str(args.jobs), "--rounds", str(args.rounds), "--seed", "14",
               "--report", report, "--evidence", self.evidence/"recovery"]
        if args.zh_candidate:
            cmd += ["--zn", args.zh_candidate, "--zn-sha", digest(args.zh_candidate)]
        subprocess.run(cmd, check=True)
        result = read(report)
        require(result["exe"] == digest(app) and result["plugin"] == self.components["new"] and not result["filter"], "故障复核成品不匹配或跳过了用例")
        require(result["results"] and all(r["ok"] for r in result["results"].values()), "有故障未通过")
        require(result["zn"] == (digest(args.zh_candidate) if args.zh_candidate else None), "实跑的汉化候选不符")
        executables = {"N": self.packages["new"]["exe"]}
        if args.zh_candidate:
            executables["Zn"] = self.packages["Znew"]["exe"]
        index = coverage(self.evidence, result["results"], self.scenarios, self.count, bool(args.zh_candidate), executables)
        self.write("coverage", index)
        return dict(groups=len(result["results"]), commands=sum(r["commands"] for r in result["results"].values()),
                    kills=result["kills"], report=digest(report), coverage=digest(self.evidence/"coverage.json"))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--runner", type=Path, required=True)
    parser.add_argument("--history", type=Path, required=True)
    parser.add_argument("--zh-history", type=Path, required=True)
    parser.add_argument("--zh-candidate", type=Path)
    parser.add_argument("--extra", type=Path)
    parser.add_argument("--previous")
    parser.add_argument("--released")
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--jobs", type=int, default=12)
    parser.add_argument("--rounds", type=int, default=10)
    parser.add_argument("--matrix-only", action="store_true", help="排查单用，不出总结果")
    args = parser.parse_args()
    require(os.name == "nt", "安装器验收需要 Windows")
    with tempfile.TemporaryDirectory(prefix="AGA-upgrade-") as tmp:
        matrix = Matrix(Path(tmp).resolve(), args)
        matrix.upgrade()
        matrix.coexist()
        matrix.third_party()
        matrix.concurrency()
        matrix.finish()
        summary = dict(groups=matrix.scenarios,commands=matrix.count,refusals=matrix.refusals,
                       dlls=matrix.components, packages=digest(args.evidence/"packages.json"))
        matrix.write("matrix", summary)
        if not args.matrix_only:
            summary["recovery"] = matrix.recovery(args)
            matrix.write("result", summary)
        print(json.dumps(summary, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
