"""真实发行包升级验收。只调用安装器的离线命令，不运行游戏或读取 DMM 配置。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import time
import zipfile

# 只保存公开给测试者的校验值，不入库旧二进制。历史安装器一律先核验再运行。
HISTORY = {
    "AliceGearAssistant-0.1.0-beta.1.zip": "53c26117764a50b59afb06effcb89eac65899a195ed51120cc150e737d485f73",
    "AliceGearAssistant-0.1.0-beta.2.zip": "c8e47477d6f7cc7a3b9d267304526f596ab3a0ce3574975f959433bdb9f04cb4",
    "AliceGearAssistant-0.1.0-beta.3.zip": "2b706bfa1c03e5097b7579ab2093490ca074db871beddcf68ea646a0528f18a1",
    # 首轮仅本地送审的真实包，未发布。也必须验证其恢复清单迁移。
    "AliceGearAssistant-0.1.0-beta.4.zip": "659131764afb1f78cefb6f2c1c3cd43c054da644ad211956a850aa173a106a78",
    "AliceGearAssistant-0.1.0-beta.5.zip": "f352c92a57e88fbe71f44ae2fe34c613d6e2ea7a106c781b108df878e2531292",
    "AliceGearAssistant-0.1.0-beta.6.zip": "8ee53f1b37e39f54dacbb3a3fe0470f313fba561cb1e00e6fc21f561f0bdb4db",
    "AliceGearAssistant-0.1.0-beta.7.zip": "e7bf4abc7ea8da69627471cadb88838d41f01a260262243d22759211d9dee006",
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


def saved_name(root, prefix, sha, suffix=""):
    full = Path(prefix + sha.upper() + suffix)
    return full if len(str(root / full)) < 255 else Path(prefix + sha[:24].upper() + suffix)


def saved_file(root, path, sha):
    return saved_name(root, str(Path("AliceGearAssistant-保留") / (path.name + ".")), sha, ".saved")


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
    local = {f"A0.1.0-beta.{i}" for i in range(4, 8)}
    published = [k for k in history if k not in local]
    require(published and "A0.1.0-beta.3" in published, "缺少真实已发行历史")
    latest = published[-1]
    require(not explicit or "A"+explicit == latest, "必须使用历史归档中最新的已发行助手，不能指定更早版本或内部候选")
    return list(dict.fromkeys(["A0.1.0-beta.3", latest]))


def routes(zh, last, keys):
    pairs = [("Z0.1.0-beta.1", "Z0.1.0-beta.2"), (last, zh)]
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
        self.old_loaders = {}
        for filename, expected in OLD_LOADERS.items():
            path = args.history / filename
            require(path.is_file() and digest(path) == expected, "缺少官方历史引导或哈希不符 " + filename)
            self.old_loaders[filename.split("_")[1]] = path
        self.write("old-loaders", OLD_LOADERS)
        sources = dict(HISTORY)
        if args.extra:
            for name, expected in read(args.extra).items():
                require(name not in sources and Path(name).name == name and name.endswith(".zip")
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
        self.zh = self.last_zh = [k for k in self.apps if k.startswith("Z")][-1]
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
                        tasks=dict(auto_battle=False, private_multi=True, story=False, free_gacha=False),
                        known=[dict(id="free_gacha", name="免费招募", defaultOn=True, desc="旧版任务")],
                        options=dict(auto_battle=dict(switchParty=False, regularBattle=True, evenIfFull=False)),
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
        if old_hash != new_hash or (key in ("new", "Znew") and prior_id is not None and log.stat().st_ino != prior_id):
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
            if key == "Znew" and action == "install":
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
            require(bool(record["Version"]) and (record["Version"] != self.last_zh[1:] if key == "Znew" else record["Version"] == key[1:])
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
        for route in [self.hist, [self.hist[0], self.hist[2]], *[[k] for k in self.hist]]:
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
            for f in (Path("BepInEx/config/BepInEx.cfg"), LOG, A / "runtime/results/20261225-01.json", INI):
                target = saved_file(self.g,f,keep[f]) if f == INI else f
                require(str(A / "runtime" if f.is_relative_to(A) else target) in removed, "未列出主动保留的原件")
                self.original[target] = keep[f]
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
        require(len(owned) == 22 and read(self.g / RECORD)["legacyZhLoader"] == owned, "未记录汉化原归属")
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
                        if (first == "Znew" and last == old and "preserve" not in read(self.g / RECORD)
                                and read(self.g / Z / "installed.json").get("Preserve")):
                            # A3 不理解 preserve，汉化必须先提示更新助手。拒绝必须完全不写盘。
                            reason = self.run(first, "uninstall", 1)
                            require("更新助手" in reason, "拒绝原因与旧助手保护无关")
                            self.run("new")
                            self.run("new", "check")
                            last = "new"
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

        self.fresh("助手交接给汉化，保留 Previous、配置、未知字段")
        self.run(old)
        # 提取真实 Z1 词包模拟手装，再另留一份自定义词表。均留在临时目录。
        prior = {Z / "zh.pack": old_pack, Path("BepInEx/config/alicegear.zhcn.cfg"): "[显示]\n翻译图片 = false"}
        custom = Path("BepInEx/config/自定义用语.tsv")
        put(self.g / custom, "ホーム\t事务所\nスカウト\t招募\n")
        self.original[custom] = digest(self.g / custom)
        for f, text in prior.items():
            put(self.g / f, text)
            self.original[f] = digest(self.g / f)
        # 汉化安装时会把手动版原文件暂存，卸载后才应和原件一致。
        before = self.original.copy()
        for f in prior:
            del self.original[f]
        self.run(z2)
        path = self.g / Z / "installed.json"
        doc = read(path)
        require(len(doc["Previous"]) >= 2, "未识别已有汉化原件")
        doc["FutureField"] = {"Custom": [1, "保留", True]}
        put(path, json.dumps(doc))
        if z2 == "Znew":
            put(self.g / Z / "installed.json.recovery", path.read_bytes())
        self.run("new")
        with path.open("rb"):
            snap = tree(self.g)
            self.run("new", "uninstall", 4)
            require(snap == tree(self.g), "交接被锁定时不应删掉任何一方")
        self.run("new", "uninstall")
        updated = read(path)
        require(all(updated[k] == v for k, v in doc.items() if k not in ("Loader", "Backup", "Preserve", "Originals", "assistantLogStamp")), "交接丢失汉化字段")
        if z2 == "Znew":
            require(all(set(doc.get(k, [])) <= set(updated[k]) for k in ("Loader", "Backup", "Preserve")) and
                    all(updated["Originals"][k] == v for k, v in doc.get("Originals", {}).items()) and
                    digest(path) == digest(self.g / Z / "installed.json.recovery"), "汉化镜像或保护记录不同步")
        self.run(z2, "check")
        self.run(z2, "uninstall")
        self.original = before
        self.cleared()

        self.fresh("共用引导损坏的汉化记录，拒绝丢失交接")
        self.run("new")
        self.run(z2)
        path = self.g / Z / "installed.json"
        orig = path.read_bytes()
        put(path, "{")
        snap = tree(self.g)
        self.run("new", "uninstall", 4)
        require(tree(self.g) == snap, "清单异常不能继续卸载")
        put(path, orig)
        self.run("new", "uninstall")
        self.run(z2, "uninstall")
        self.cleared()

    def third_party(self):
        for reverse in (False, True):
            self.fresh("预装第三方 BepInEx 和插件 " + ("先卸汉化" if reverse else "先卸助手"))
            with zipfile.ZipFile(Path(__file__).resolve().parents[1] / "lib/BepInEx_win_x64_5.4.23.6.zip") as zipfile5:
                for f in zipfile5.namelist():
                    if not f.endswith("/"):
                        require((self.g / f).resolve().is_relative_to(self.g), "引导压缩包路径异常")
                        put(self.g / f, zipfile5.read(f))
            put(self.g / INI, (self.g / INI).read_bytes() + b"\r\n# custom\r\n")
            put(self.g / "BepInEx/plugins/Other/Helper.dll", "其他插件")
            put(self.g / "BepInEx/patchers/Hooks.dll", "其他补丁")
            put(self.g / "BepInEx/config/BepInEx.cfg", "已有配置")
            put(self.g / "BepInEx/LogOutput.log", "已有日志")
            self.original = tree(self.g)
            pair = ["new", self.zh]
            if reverse:
                pair.reverse()
            for key in pair:
                self.run(key)
            require(not read(self.g / RECORD)["loader"] and not read(self.g / Z / "installed.json")["Loader"], "接管了第三方文件")
            for key in pair:
                self.run(key, "uninstall")
            self.cleared()

        self.fresh("原有配置禁用且缺代理，助手修复后交给汉化还原")
        put(self.g / INI, "[General]\r\nenabled = false\r\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\r\n# 中文")
        expected = tree(self.g)
        self.run("new")
        require("# 中文" in (self.g / INI).read_text(encoding="utf8"), "修复覆盖自定义配置")
        self.run(self.zh)
        self.run("new", "uninstall")
        if self.zh == "Znew":
            doc = read(self.g / Z / "installed.json")
            require(doc["Originals"][str(INI)] == expected[INI].upper()
                    and digest(self.g / Z / "installed.json") == digest(self.g / Z / "installed.json.recovery"),
                    "交接后汉化原件摘要或镜像不匹配")
        self.run(self.zh, "uninstall")
        require(expected == tree(self.g), "未恢复原有禁用配置")

        self.fresh("助手产生的引导供第三方继续使用")
        self.run("new")
        put(self.g / "BepInEx/plugins/Other.dll", "其他插件")
        self.run("new", "uninstall")
        require((self.g / PROXY).exists() and (self.g / CORE).exists() and (self.g / "BepInEx/plugins/Other.dll").exists(),
                "第三方插件仍需引导")

    def shared_files(self):
        for initial in (["new"], ["new", self.zh], [self.zh, "new"]):
            self.fresh(f"核心缺失但保留预先存在的设置与日志 {initial}")
            put(self.g / "BepInEx/config/BepInEx.cfg", "[Logging]\nUnityLogListening = false")
            put(self.g / "BepInEx/LogOutput.log", "先前的日志")
            self.original = tree(self.g)
            for key in initial:
                self.run(key)
            if self.zh == "Znew" and len(initial) > 1:
                require("Preserve" in read(self.g / Z / "installed.json"), "新汉化没有声明 Preserve 交接能力")
            if len(initial) > 1:
                if initial[0] == "new":
                    self.run("new", "uninstall")
                    self.run(self.zh, "check")
                    self.run(self.zh, "uninstall")
                    self.cleared()
                    continue
                self.run(self.zh, "uninstall")
                self.run("new", "check")
            self.run("new", "uninstall")
            self.cleared()

        if self.zh == "Znew":
            for initial in (pair for old in self.released for pair in ([old, self.last_zh], [self.last_zh, old])):
                for updates in (["new", self.zh], [self.zh, "new"]):
                    for remove in (["new", self.zh], [self.zh, "new"]):
                        self.fresh(f"旧版配置与缓存 初装 {initial} 更新 {updates} 卸载 {remove}")
                        for file in ("config/BepInEx.cfg", "LogOutput.log", "cache/chainloader_typeloader.dat", "cache/harmony_interop_cache.dat"):
                            put(self.g / "BepInEx" / file, "先前已有的非默认文件 " + file)
                        self.original = tree(self.g)
                        for key in initial + updates:
                            self.run(key)
                        self.run(remove[0], "uninstall")
                        self.run(remove[1], "check")
                        self.run(remove[1], "uninstall")
                        self.cleared()

        self.fresh("手装词库还原后先卸汉化，残留词库不应当作其他插件")
        z1 = "Z0.1.0-beta.1"
        self.run(z1)
        old = (self.g / Z / "zh.pack").read_bytes()
        self.run(z1, "uninstall")
        self.run(self.hist[-1])
        put(self.g / Z / "zh.pack", old)
        self.run(self.zh)
        self.run("new")
        self.run(self.zh, "uninstall")
        self.run("new", "check")
        self.run("new", "uninstall")
        self.original[Z / "zh.pack"] = hashlib.sha256(old).hexdigest()
        self.cleared()

    def reverse_handover(self):
        files = [Path("BepInEx") / name for name in ("config/BepInEx.cfg", "LogOutput.log",
                 "cache/chainloader_typeloader.dat", "cache/harmony_interop_cache.dat")]
        zh_record = Z / "installed.json"

        def setup(zh, route, title):
            self.fresh(f"{zh} 先装，{title}")
            for f in files:
                put(self.g / f, "最初已有，逐字节保留 " + str(f))
            self.original = tree(self.g)
            self.run(zh)
            for app in route:
                self.run(app)
            owner = read(self.g / zh_record)
            a = read(self.g / RECORD)
            require(not a["loader"] and str(CORE) in owner["Loader"] and set(a["preserve"]) == set(map(str, files)),
                    "没有覆盖汉化独自持有核心、助手持有四份保护项的条件")

        def verify(zh):
            owner = read(self.g / zh_record)
            if "Preserve" in owner:
                require(set(map(str, files)).issubset(owner["Preserve"]), "缺少 Preserve 交接")
            else:
                for f in files:
                    require(str(f) in owner["Backup"] and digest(Path(str(self.g / f) + ".zhcn-backup")) == self.original[f],
                            f"备份清单或原件不符 {f}")
            self.run(zh, "check")

        for zh in dict.fromkeys(("Z0.1.0-beta.1", "Z0.1.0-beta.2", self.zh)):
            for route in (["new"], *[[old, "new"] for old in self.released]):
                setup(zh, route, f"助手 {route} 先卸，交接四份原件")
                with (self.g / files[-1]).open("rb"):
                    self.run("new", "uninstall", 4)
                with (self.g / zh_record).open("rb"):
                    self.run("new", "uninstall", 4)
                self.run("new", "uninstall")
                verify(zh)
                self.run(zh, "uninstall")
                self.cleared()

            setup(zh, ["new"], "助手先卸再装，汉化先卸，助手最后收尾")
            self.run("new", "uninstall")
            verify(zh)
            self.run("new")
            self.run(zh, "uninstall")
            self.run("new", "check")
            (self.g / RECORD).unlink()
            self.run("new", "uninstall")
            self.cleared()

            if zh == "Znew":
                continue
            setup(zh, ["new"], "已写部分备份但清单尚未换入，核验后接续")
            # 从相同的真实目录取得本程序实际生成的待交接清单，再还原为断点状态。
            prior = read(self.g / zh_record)
            before = {p: (self.g / p).read_bytes() for p in tree(self.g) if p.is_relative_to(A) or p == zh_record}
            self.run("new", "uninstall")
            verify(zh)
            pending = (self.g / zh_record).read_bytes()
            require(len(read(self.g / zh_record)["Backup"]) >= 4 and not prior["Backup"], "中断场景失效")
            for path, content in before.items():
                put(self.g / path, content)
            put(Path(str(self.g / zh_record) + ".aga-next"), pending)
            for f in files[1:]:
                Path(str(self.g / f) + ".zhcn-backup").unlink()
            put(Path(str(self.g / files[1]) + ".zhcn-backup.aga-part"), "半写入")
            first = Path(str(self.g / files[0]) + ".zhcn-backup")
            put(first, "别的原件")
            self.run("new", "uninstall", 4)
            put(first, (self.g / files[0]).read_bytes())
            # 配置分片不得凭同名认领，日志的旧分片若与新内容不符则原样留存，走独立复制。
            stray=Path(str(first)+".aga-part")
            put(stray,"不能认领的配置")
            detail=self.run("new", "uninstall", 4)
            require(stray.name in detail,"未提示要保留的临时文件")
            stray.rename(self.base/"配置分片保留")
            stale=Path(str(files[1])+".zhcn-backup.aga-part")
            self.original[stale]=digest(self.g/stale)
            put(Path(str(self.g / files[2]) + ".zhcn-backup.aga-part"), (self.g / files[2]).read_bytes()[:5])
            note=self.run("new", "uninstall")
            require(str(stale) in note,"未告知旧日志分片留存")
            verify(zh)
            self.run(zh, "uninstall")
            self.cleared()

    def review(self):
        import configparser
        import stat
        managed = "A0.1.0-beta.3"
        official = Path(__file__).resolve().parents[1] / "lib/BepInEx_win_x64_5.4.23.6.zip"
        with zipfile.ZipFile(official) as z:
            proxy = z.read("winhttp.dll")
        cfg = "[General]\nenabled=false\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\n"
        with zipfile.ZipFile(self.old_loaders["x86"]) as z:
            x86 = z.read("winhttp.dll")
        self.fresh("取真实旧插件用于手装冲突验证")
        self.run(managed)
        prev = (self.g / DLL).read_bytes()
        self.run(managed, "uninstall")
        self.cleared()
        for manual in (True, False):
            for key, path, data in (("BepInEx 6", CORE.with_name("BepInEx.Core.dll"), b"6"), ("32 位", PROXY, x86),
                                    ("mod", INI, "[General]\ntarget_assembly=Other.dll\n")):
                self.fresh(f"手装 {manual}，缺主记录或副本时拒绝 {key}")
                if manual:
                    put(self.g / DLL, prev)
                else:
                    self.run("new")
                    (self.g / MIRROR).unlink()
                put(self.g / path, data)
                self.run("new", "check", 4)
                require(key in self.run("new", "install", 4), "未给出冲突原因")
        for legacy in ("A0.1.0-beta.1","A0.1.0-beta.2","A0.1.0-beta.3"):
            for action in ("install", "uninstall"):
                self.fresh(f"真实 {legacy} 锁 DLL 卸载中途失败，候选 {action} 续接")
                put(self.g / INI, cfg)
                before = tree(self.g)
                self.run(legacy)
                # 仅此处直接运行已知旧故障，专门核实它确实发生了部分写入。不能弱化 run 的拒写断言。
                tool = self.local.parent / self.apps[legacy].name
                require(digest(tool) == self.packages[legacy]["exe"], "故障来源错误")
                initial = self.snapshot()
                with (self.g / DLL).open("rb"):
                    result = subprocess.run([tool, "--uninstall", "--game", self.g], cwd=self.base,
                        capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=30)
                self.write(f"{self.scenarios:02d}/legacy-partial", dict(exe=digest(tool), app=legacy,
                    exit=result.returncode, before=initial, after=self.snapshot(), output=result.stderr.decode("utf8","replace")))
                require(result.returncode == 4 and tree(self.local) == self.user and tree(self.g) ==
                        before | {f: initial["files"][str(f)] for f in (DLL, RECORD)}, f"{legacy} 半卸载反例不成立")
                self.run("new", action)
                if action == "install":
                    self.run("new", "check")
                    self.run("new", "uninstall")
                require(tree(self.g) == before, "旧版还原的原件受损")
        for reinstall in (False, True):
            for pair in (["new", "Z0.1.0-beta.2"], ["Z0.1.0-beta.2", "new"]):
                self.fresh(f"旧汉化卸掉后再全新装 Z2，助手重装 {reinstall}，卸载 {pair}")
                self.run("Z0.1.0-beta.1")
                self.run("new")
                self.run("Z0.1.0-beta.1", "uninstall")
                self.run("Z0.1.0-beta.2")
                require(not read(self.g / Z / "installed.json")["Loader"], "没有覆盖旧版归属切换")
                if reinstall:
                    self.run("new")
                self.run(pair[0], "uninstall")
                self.run(pair[1], "check")
                self.run(pair[1], "uninstall")
                self.cleared()
        for damaged in (b"\x00"*32, None):
            self.fresh(f"旧版无副本，{'截半' if damaged is None else '全 NUL'} 时保守按手装接管")
            self.run(managed)
            manifest = self.g / RECORD
            keep = {k:v for k,v in tree(self.g).items() if k != RECORD}
            put(manifest, damaged or manifest.read_bytes()[:manifest.stat().st_size//2])
            self.run("new", "check", 4)
            self.run("new")
            self.run("new", "check")
            self.run("new", "uninstall")
            require(keep == tree(self.g), "无证据的原文件被移除")
        for missing in ("完整", "空配置", "无配置", "仅代理"):
            self.fresh(f"真实 BepInEx 5.4.21.0 x64 {missing}，原件还原")
            with zipfile.ZipFile(self.old_loaders["x64"]) as z:
                for name in z.namelist():
                    if name.endswith("/") or missing == "仅代理" and name != "winhttp.dll":
                        continue
                    put(self.g / name, z.read(name))
            if missing == "空配置":
                put(self.g / INI, b"")
            if missing == "无配置":
                (self.g / INI).unlink()
            before = tree(self.g)
            self.run("new")
            if missing == "完整":
                self.same(before)
            else:
                c = configparser.ConfigParser()
                c.read(self.g / INI, encoding="utf-8-sig")
                target = c["General"]["target_assembly"].replace("\\", "/")
                require(c.getboolean("General", "enabled") and target == "BepInEx/core/BepInEx.Preloader.dll"
                        and (self.g / target).is_file() and (self.g / PROXY).read_bytes() == proxy, "配置与代理不成对")
            self.run("new", "check")
            self.run("new", "uninstall")
            require(tree(self.g) == before, "旧版配置或代理丢失")
        self.fresh("默认 enabled，Custom 节无关")
        put(self.g / INI, cfg.replace("enabled=false\n", "")+"[Custom]\nenabled=false\n")
        self.original = tree(self.g)
        self.run("new")
        self.run("new", "check")
        self.run("new", "uninstall")
        self.cleared()
        for invalid in (cfg+"enabled=true\n", cfg+"[General]\n", "??"):
            self.fresh("不改写无效或有歧义的用户配置")
            put(self.g / INI, invalid)
            self.run("new", "install", 4)
        self.fresh("自装配置损坏后恢复")
        self.run("new")
        good = tree(self.g)
        put(self.g / INI, "??")
        damaged = digest(self.g / INI)
        self.run("new", "check", 4)
        self.run("new")
        self.original[saved_file(self.g,INI,damaged)] = damaged
        require(good | self.original == tree(self.g), "修复时没有保留无法识别的现存配置")
        self.run("new", "uninstall")
        self.cleared()
        for has_proxy in (True, False):
            self.fresh(f"已有代理 {has_proxy}，只修改 General 的开关，恢复只读目标")
            original = cfg+"[Custom]\nenabled=false\n"
            put(self.g / INI, original)
            if has_proxy:
                put(self.g / PROXY, proxy)
            before = tree(self.g)
            self.run("new")
            require((self.g / INI).read_bytes() == original.replace("false", "true",1).encode(), "改写了 Custom")
            (self.g / INI).chmod(stat.S_IREAD)
            self.run("new", "uninstall")
            require(tree(self.g) == before, "只读目标未恢复")
        self.fresh("安装后新增插件，提示恢复的旧配置可能影响加载")
        old_ini = "[UnityDoorstop]\nenabled=false\ntargetAssembly=BepInEx\\core\\BepInEx.Preloader.dll\n"
        put(self.g / INI, old_ini)
        self.run("new")
        put(self.g / "BepInEx/plugins/Other.dll", "后装")
        msg = self.run("new", "uninstall")
        require("重新启用" in msg and (self.g / INI).read_text() == old_ini and (self.g / CORE).exists(), "缺少保留提示")
        self.fresh("Z1 卸掉后引导变动，只卸助手")
        self.run("Z0.1.0-beta.1")
        self.run("new")
        self.run("Z0.1.0-beta.1", "uninstall")
        put(self.g / CORE, "用户修改")
        put(self.g / LOG, "用户日志")
        kept = {k:v for k,v in tree(self.g).items() if not k.is_relative_to(A)}
        self.run("new", "uninstall")
        require(kept == tree(self.g), "变化引导被接管")
        self.fresh("汉化已备份禁用配置，重新禁用后助手修复不重复备份")
        put(self.g / INI, cfg)
        before = tree(self.g)
        self.run(self.zh)
        bak = Path(str(self.g / INI) + ".zhcn-backup")
        require(digest(bak) == before[INI], "未覆盖汉化先备份")
        put(self.g / INI, cfg+"# 用户二次修改\n")
        custom = digest(self.g / INI)
        saved = saved_file(self.g,INI,custom)
        out = self.run("new")
        require(str(saved) in out and digest(self.g / saved)==custom, "未保留再次调整的启动配置")
        before[saved] = custom
        require(digest(bak) == before[INI], "覆盖了既有备份")
        self.run("new", "uninstall")
        self.run(self.zh, "check")
        self.run(self.zh, "uninstall")
        require(tree(self.g) == before, "汉化旧备份未恢复")
        for initial in (["new", self.zh], [self.zh, "new"]):
            for remove in (initial, initial[::-1]):
                self.fresh(f"运行后的非空配置、日志与两份缓存 {initial} 卸载 {remove}")
                self.run(initial[0])
                files = [Path("BepInEx") / name for name in ("config/BepInEx.cfg", "LogOutput.log",
                         "cache/chainloader_typeloader.dat", "cache/harmony_interop_cache.dat")]
                for path in files:
                    put(self.g / path, "运行后 " + str(path))
                observed = {f:digest(self.g / f) for f in files}
                self.run(initial[1])
                # 在两次安装之间显式写入四份非空数据。新版后装者必须保护这批已存在的数据。
                # 这里直接对照独立的预置字节与提示，不修改初始基线，也不使用历史空日志例外。
                if initial[1] == "Znew":
                    require(set(map(str, files)) <= set(read(self.g / Z / "installed.json")["Preserve"]),
                            "新汉化漏记安装前的四份文件")
                last = [self.run(key, "uninstall") for key in remove][-1]
                require(tree(self.g) == self.original | observed, "运行数据不属于安装程序，卸载不能误删")
                if remove[-1] in ("new", "Znew"):
                    require(all(str(f) in last for f in files), "未说明实际保留的配置、日志和缓存")
                self.write(f"{self.scenarios:02d}/previous-data", {str(f):h for f,h in observed.items()})

    def concurrency(self):
        import ctypes
        from ctypes import wintypes
        api = ctypes.WinDLL("kernel32", use_last_error=True)
        api.CreateMutexW.argtypes = [ctypes.c_void_p, wintypes.BOOL, wintypes.LPCWSTR]
        api.CreateMutexW.restype = wintypes.HANDLE
        api.OpenMutexW.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR]
        api.OpenMutexW.restype = wintypes.HANDLE
        api.ReleaseMutex.argtypes = api.CloseHandle.argtypes = [wintypes.HANDLE]
        for key in (["new", "Znew"] if self.zh == "Znew" else ["new"]):
            self.fresh(f"同目录共享锁与未完成事务 {key}")
            name = "Local\\AliceGear.Install." + hashlib.sha256(str(self.g.resolve()).upper().encode()).hexdigest().upper()
            refusal = 4 if key == "new" else 1
            for action in ("install", "uninstall"):
                lock = api.CreateMutexW(None, True, name)
                require(lock and ctypes.get_last_error() != 183, "互斥样本已被占用")
                try:
                    why = self.run(key, action, refusal, game=str(self.g).swapcase()+"\\")
                    require("安装" in why or "操作" in why, "互斥拒绝原因不明 " + why)
                finally:
                    api.ReleaseMutex(lock)
                    api.CloseHandle(lock)
                flags = [Path(".alicegear-zhcn.pending"), Path(".alicegear-zhcn.done")] if key == "new" else [
                    JOURNAL, Z / "installed.json.aga-next"]
                for marker in flags:
                    put(self.g / marker, "对方未完成事务")
                    self.run(key, action, refusal)
                    (self.g / marker).unlink()
                self.run(key, action)
            self.cleared()
        self.fresh("命令行引号吞尾部反斜杠，不得意外写入")
        self.run("new", "install", 64, game=str(self.g)+'"')
        self.run("new", game=str(self.g)+"\\")
        self.run("new", "uninstall")
        self.cleared()
        if self.zh != "Znew":
            return
        # 等助手真实持有安装锁再发起另一方操作。若没发生重叠，不能把串行成功计为互斥。
        self.fresh("助手正在安装时新汉化竞争同一目录，退出后重试")
        name = "Local\\AliceGear.Install." + hashlib.sha256(str(self.g.resolve()).upper().encode()).hexdigest().upper()
        app = self.apps["new"]
        require(digest(app) == self.packages["new"]["exe"], "并发样本被替换")
        before = self.snapshot()
        with subprocess.Popen([app, "--install", "--game", self.g], cwd=self.base, stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW) as child:
            end = time.monotonic()+20
            while child.poll() is None and time.monotonic() < end:
                handle = api.OpenMutexW(0x00100000, False, name)
                if handle:
                    api.CloseHandle(handle)
                    break
                time.sleep(0.003)
            else:
                raise RuntimeError("未捕获真实互斥窗口")
            other = self.apps["Znew"]
            require(digest(other) == self.packages["Znew"]["exe"], "并发汉化被替换")
            collision = subprocess.run([other,"--cli","install",self.g], cwd=self.base, capture_output=True,
                                       creationflags=subprocess.CREATE_NO_WINDOW, timeout=30)
            stdout, stderr = child.communicate(timeout=30)
        a = (stdout+stderr).decode("utf8","replace")
        z = (collision.stdout+collision.stderr).decode("utf8","replace")
        self.write(f"{self.scenarios:02d}/collision", dict(before=before, after=self.snapshot(), assistant=a,
                   zh=z, assistantExit=child.returncode, zhExit=collision.returncode))
        require(child.returncode == 0 and collision.returncode == refusal and ("安装" in z or "操作" in z)
                and not (self.g / Z).exists(), "两安装器没有互斥 " + z)
        self.run("new","check")
        self.run("Znew")
        self.run("Znew","check")
        self.run("Znew","uninstall")
        self.run("new","uninstall")
        self.cleared()

    def record_conflicts(self):
        def reject():
            for action in ("check", "install", "uninstall"):
                self.run("new", action, 4)

        self.fresh("获取同版真实新装清单与真实旧 DLL")
        self.run("A0.1.0-beta.3")
        previous = (self.g / DLL).read_bytes()
        self.run("A0.1.0-beta.3", "uninstall")
        self.run("new")
        fresh = (self.g / RECORD).read_bytes()
        require(len(read(self.g / RECORD)["loader"]) == 22, "缺少整套新装样本")
        self.run("new", "uninstall")
        self.cleared()

        for bad in (RECORD, MIRROR):
            self.fresh("真实 5.4.21 仅错放新装的 " + bad.name)
            with zipfile.ZipFile(self.old_loaders["x64"]) as z:
                for name in z.namelist():
                    if not name.endswith("/"):
                        put(self.g / name, z.read(name))
            self.original = tree(self.g)
            self.run("new")
            require(not read(self.g / RECORD)["loader"], "误领玩家已安装的引导")
            original = (self.g / bad).read_bytes()
            put(self.g / bad, fresh)
            reject()
            put(self.g / bad, original)
            self.run("new", "check")
            self.run("new")
            self.run("new", "uninstall")
            self.cleared()

            self.fresh("手装旧 DLL 截空备份且只改 " + bad.name + " 的摘要")
            put(self.g / DLL, previous)
            before = tree(self.g)
            self.run("new")
            original = (self.g / bad).read_bytes()
            bak = Path(str(self.g / DLL) + ".zhcn-backup")
            put(bak, b"")
            doc = read(self.g / bad)
            doc["previousHash"] = digest(bak).upper()
            put(self.g / bad, json.dumps(doc))
            reject()
            put(bak, previous)
            reject()
            put(self.g / bad, original)
            self.run("new")
            self.run("new", "check")
            self.run("new", "uninstall")
            require(tree(self.g) == before, "旧 DLL 无法恢复")

        z2 = "Z0.1.0-beta.2"
        for first in ("new", z2):
            self.fresh("旧汉化只更新主清单后再次装回，仍按双方归属移交，先卸 " + first)
            self.run(z2)
            self.run("new")
            self.run(z2, "uninstall")
            require(read(self.g / RECORD)["loader"] and not read(self.g / MIRROR)["loader"], "没有形成真实单向移交")
            self.run(z2)
            self.run("new", "check")
            self.run("new")
            self.run(first, "uninstall")
            self.run(z2 if first == "new" else "new", "uninstall")
            self.cleared()

        self.fresh("逐项核对原件身份、旧归属、恢复阶段、插件和版本")
        self.run("new")
        original = (self.g / RECORD).read_bytes()
        for key, value in (
            ("legacyZhLoader", [str(PROXY)]), ("legacyZhBackup", [str(INI)]),
            ("loader", []), ("backup", [str(INI)]), ("originalHashes", {str(INI): "F"*64}),
            ("previousDll", True), ("createdLog", False), ("existingPlugins", ["late.dll"]),
            ("restoring", True), ("version", "0.1.0-beta.3"), ("preserve", None),
            ("installedHashes", {str(DLL): "0"*64}), ("installedHashes", None)):
            doc = read(self.g / RECORD)
            if key == "createdLog":
                value = not doc.get(key, False)
            if value is None:
                del doc[key]
            else:
                doc[key] = value
            put(self.g / RECORD, json.dumps(doc))
            reject()
            put(self.g / RECORD, original)
        self.run("new", "uninstall")
        self.cleared()

        for key in ("Z0.1.0-beta.1", "Z0.1.0-beta.2"):
            self.fresh(key+" 旧交接后配置内容变化，两份另存，核对原件再恢复")
            cfg = Path("BepInEx/config/BepInEx.cfg")
            put(self.g / cfg, "交接前配置")
            before = tree(self.g)
            self.run(key)
            self.run("new")
            self.run("new", "uninstall")
            backup = Path(str(self.g / cfg)+".zhcn-backup")
            require(digest(backup) == before[cfg], "旧交接没有留下原件")
            put(self.g / cfg, "游戏运行后配置")
            latest = digest(self.g / cfg)
            message = self.run("new", "install", 4)
            require(str(cfg) in message and "两份都已保存" in message and "复制回当前文件" in message,
                    "未指明差异文件和可执行的继续步骤")
            # 仅有外部校验依据时才可手动选回原件。保留新配置和旧备份各一份。
            saved = self.base / "目录外另存"
            saved.mkdir()
            shutil.copyfile(self.g / cfg, saved / "当前")
            shutil.copyfile(backup, saved / "原件")
            require(digest(saved / "原件") == before[cfg], "原件证据不足")
            shutil.copyfile(saved / "原件", self.g / cfg)
            self.run("new")
            self.run(key, "uninstall")
            self.run("new", "uninstall")
            require(tree(self.g) == before and digest(saved / "当前") == latest, "配置两份未保全")
            self.write(f"{self.scenarios:02d}/outside", {f.name:digest(f) for f in saved.iterdir()})

            runtime = [LOG, Path("BepInEx/cache/chainloader_typeloader.dat"),
                       Path("BepInEx/cache/harmony_interop_cache.dat")]
            for managed in (False, True):
                for first in (key, "new"):
                    self.fresh(f"{key} 游戏改写日志缓存，旧备份 {managed} 先卸 {first}")
                    self.run(key)
                    for f in runtime:
                        put(self.g / f, "运行前 "+str(f))
                    prior = {f:digest(self.g / f) for f in runtime}
                    self.run("new")
                    if managed:
                        self.run("new", "uninstall")
                    for f in runtime:
                        put(self.g / f, "游戏启动后 "+str(f))
                    latest = {f:digest(self.g / f) for f in runtime}
                    if managed:
                        self.run("new")
                        self.run("new", "check")
                        self.run("new")
                    expected = self.original | latest
                    if managed and first == "new":
                        saved = {saved_name(self.g,str(f)+".aga-saved-",h):h for f,h in latest.items()}
                        expected = self.original | prior | saved
                        collision = self.g / next(iter(saved))
                        put(collision, "保留异名占位")
                        self.run("new", "uninstall", 4)
                        collision.unlink()
                        # 中断重试，已经成功复制的一份不能被重复改写。
                        shutil.copyfile(self.g / LOG, collision)
                    elif managed:
                        saved = {Path(str(f)+".zhcn-backup"):h for f,h in prior.items()}
                        expected.update(saved)
                    else:
                        saved = {}
                    second = key if first == "new" else "new"
                    out = self.run(first, "uninstall") + self.run(second, "uninstall")
                    require(all(str(f) in out for f in [*runtime, *saved]), "未列明运行文件和保留路径")
                    require(tree(self.g) == expected, "运行文件或旧备份丢失")
                    self.write(f"{self.scenarios:02d}/retained-data", {
                        "latest": {str(f):h for f,h in latest.items()},
                        "prior": {str(f):h for f,h in prior.items()},
                        "expected": {str(f):h for f,h in expected.items()}})

    def recover_copy(self):
        for damage in (None, b"", b"{", b"{}", b"\0"*8):
            for action in ("install", "uninstall"):
                self.fresh(f"恢复副本缺失或损坏 {damage}，由主记录恢复 {action}")
                self.run("new")
                baseline = tree(self.g)
                if damage is None:
                    (self.g/MIRROR).unlink()
                else:
                    put(self.g/MIRROR,damage)
                self.run("new","check",4)
                self.run("new",action)
                if action == "install":
                    require(tree(self.g)==baseline, "恢复副本未同步")
                    self.run("new","uninstall")
                self.cleared()
        for path in (RECORD,MIRROR):
            self.fresh(f"截断恰在 {path.name} 内层右括号，另一份完整")
            self.run("new")
            baseline = tree(self.g)
            actual = (self.g/path).read_bytes()
            damaged = actual[:actual.index(b"}")+1]
            require(len(damaged)<len(actual) and damaged.endswith(b"}"), "未形成真实内层截断")
            for entry in (damaged,b"{ }",b"\xff\xfe\x00\x00",b'{"version":broken}'):
                put(self.g/path,entry)
                self.run("new","check",4)
                self.run("new")
                require(tree(self.g)==baseline,"无法修复单份记录损坏")
            self.run("new","uninstall")
            self.cleared()
        self.fresh("主副记录同时截断不能静默认领")
        self.run("new")
        for path in (RECORD,MIRROR):
            put(self.g/path,b"{")
        for action in ("check","install","uninstall"):
            self.run("new",action,4)

    def retained_locations(self):
        # 确认实际被测 EXE 内嵌了新提示，不能只看当前工作区或已过期的测试程序集。
        binary = self.apps["new"].read_bytes()
        required = ("你的设置和运行记录会留下", "由助手安装的 BepInEx", "隔离区或保护历史记录",
                    "确认安装包是从可靠的地方下载的", "如果修复后又被移除，请先停下来", "请不要删除原来的文件和备份")
        forbidden = ("把游戏文件夹加进信任区", "会从游戏里删掉插件和它的运行记录", "关闭杀毒软件")
        for text in required:
            require(text.encode("utf-16le") in binary, "候选启动器提示缺失 " + text)
        for text in forbidden:
            require(text.encode("utf-16le") not in binary, "候选启动器仍然含有旧提示 " + text)
        self.write("notice-checks", dict(exe=digest(self.apps["new"]), present=required, absent=forbidden))
        for key in ("new", "A0.1.0-beta.3"):
            self.fresh(key + " 启动器设置和运行历史、游戏内任务结果与缓存，卸载重装两轮")
            self.run(key)
            keep = {}
            status = []
            old_settings = read(self.local / "settings.json")
            for i in (1, 2):
                # 游戏写入的任务结果和日志同时覆盖历史文件、新增下一轮记录。
                result = A / f"runtime/results/20261227-{i:02d}.json"
                files = {result:json.dumps({"results":[{"id":"auto_battle", "status":"failed", "summary":"试验记录"+str(i)}]},ensure_ascii=False),
                         LOG:f"[Info] 隔离日志 {i}\n", Path("BepInEx/config/BepInEx.cfg"):f"[Logging]\nUnityLogListening = false\n# {i}\n",
                         Path("BepInEx/cache/chainloader_typeloader.dat"):bytes([0,1,i]),
                         Path("BepInEx/cache/harmony_interop_cache.dat"):bytes([2,0,i]),
                         Path("BepInEx/config/我的词库.tsv"):"用户保留内容\t"+str(i)}
                for p, value in files.items():
                    put(self.g / p, value)
                    keep[p] = digest(self.g / p)
                self.run("new")
                self.run("new", "check")
                self.same(keep)
                before = self.snapshot()
                reply = self.run("new", "uninstall")
                after = self.snapshot()
                require(tree(self.g) == self.original | keep, "运行历史、设置、日志或缓存丢失或有多余文件")
                require(after["local"] == before["local"] and old_settings == read(self.local / "settings.json"),
                        "启动器历史、设置或任务选项发生变化")
                require(all(str(p) in reply for p in (A/"runtime", LOG, Path("BepInEx/config/BepInEx.cfg"))) and
                        "已移除助手安装的引导" in reply, "卸载结果没有说明保留位置或误报全清 " + reply)
                status.append(dict(round=i, before=before, after=after, output=reply,
                                   expected={str(p):h for p,h in keep.items()}))
                if i == 1:
                    self.run("new")
                    self.same(keep)
            self.write(f"{self.scenarios:02d}/paths-proof", dict(userRoot="工具/local", gameRoot="alicegearaegisexe", rounds=status))

    def user_changes(self):
        cfg = Path("BepInEx/config/BepInEx.cfg")
        old_cfg = b"[Logging.Console]\r\nEnabled = false\r\n# Original"
        newer = b"[Logging.Console]\r\nEnabled = true\r\n# Custom"
        for owner in ("Z0.1.0-beta.1", "Z0.1.0-beta.2"):
            for first in (owner, "new"):
                for repair in (False, True):
                    self.fresh(f"{owner} 已登记原件后玩家调整 BepInEx.cfg，重装 {repair} 先卸 {first}")
                    put(self.g / cfg, old_cfg)
                    self.run(owner)
                    self.run("new")
                    self.run("new", "uninstall")
                    self.run("new")
                    backup = Path(str(cfg) + ".zhcn-backup")
                    before = digest(self.g / backup)
                    require(before == hashlib.sha256(old_cfg).hexdigest(), "交接前原件不同")
                    for path in (RECORD, MIRROR):
                        require(read(self.g / path)["originalHashes"][str(cfg)] == before.upper(), "没有登记配置原件")
                    put(self.g / cfg, newer)
                    now = digest(self.g / cfg)
                    if repair:
                        self.run("new")
                        self.run("new", "check")
                        require(digest(self.g / cfg) == now and digest(self.g / backup) == before, "重装覆盖了自定义设置")
                    second = owner if first == "new" else "new"
                    out = self.run(first, "uninstall") + self.run(second, "uninstall")
                    if first == "new":
                        copy = saved_name(self.g,str(cfg)+".aga-saved-",now)
                        expected = {cfg:before, copy:now}
                    else:
                        copy = backup
                        expected = {cfg:now, backup:before}
                    require(str(copy) in out and str(cfg) in out, "没有说明新旧设置的位置")
                    require(tree(self.g) == self.original | expected, "卸载丢失用户修改的设置")
                    self.write(f"{self.scenarios:02d}/settings-proof", {str(p):v for p,v in expected.items()})

        self.fresh("提取手工助手 DLL 样本")
        self.run("A0.1.0-beta.3")
        prior = (self.g / DLL).read_bytes()
        self.run("A0.1.0-beta.3", "uninstall")
        self.cleared()
        for action in ("install", "uninstall"):
            for previous in (False, True):
                self.fresh(f"手动调整 DLL、引导与启动配置，已有原件 {previous} 操作 {action}")
                if previous:
                    put(self.g / DLL, prior)
                    put(self.g / INI, "[General]\nenabled=false\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\n")
                before = tree(self.g)
                self.run("new")
                doc = read(self.g / RECORD)
                for path in [DLL, INI, CORE, PROXY]:
                    require(doc["installedHashes"][str(path)] == digest(self.g/path).upper(), "缺少安装内容摘要")
                history = A / "runtime/results/20261226-11.json"
                custom = Path("BepInEx/config/用语.tsv")
                for path in (cfg, LOG, history, custom):
                    put(self.g / path, "自定义 "+str(path))
                    before[path] = digest(self.g / path)
                for path in [DLL, CORE, PROXY, INI]:
                    put(self.g/path, (self.g/path).read_bytes()+b"\r\n# Personal settings")
                expected = {}
                for path in [DLL, CORE, PROXY, INI]:
                    h = digest(self.g / path)
                    expected[saved_file(self.g,path,h)] = h
                target = next(iter(expected))
                put(self.g / target, "其他文件")
                self.run("new", action, 4)
                (self.g / target).unlink()
                if action == "install":
                    out = self.run("new")
                    self.run("new", "check")
                    done = tree(self.g)
                    self.run("new")
                    require(done == tree(self.g), "重装修复产生重复副本")
                else:
                    out = ""
                out += "\n" + self.run("new", "uninstall")
                require("已另外保存一份" in out and all(out.splitlines().count(str(p)) == 1 for p in expected),
                        "没有逐行列出准确的另存路径 " + out)
                require(tree(self.g) == before | expected, "遗漏修改内容或留有失效插件")
                self.write(f"{self.scenarios:02d}/modified-proof", {str(p):v for p,v in expected.items()})

        if self.zh == "Znew":
            for field in ("existingPlugins", "legacyZhLoader", "restoring", "installedHashes", "preserve"):
                self.fresh("跨方身份不一致，汉化和助手同时拒写 " + field)
                self.run("Znew")
                self.run("new")
                saved = (self.g/RECORD).read_bytes()
                doc = read(self.g/RECORD)
                if field == "existingPlugins":
                    doc[field] = ["Other.dll|unrelated"]
                elif field == "legacyZhLoader":
                    doc[field] = []
                elif field == "restoring":
                    doc[field] = True
                else:
                    del doc[field]
                put(self.g/RECORD, json.dumps(doc))
                self.run("new", "check", 4)
                self.run("Znew", "uninstall", 1)
                put(self.g/RECORD, saved)
                self.run("Znew", "uninstall")
                self.run("new", "uninstall")
                self.cleared()

    def retention_edges(self):
        self.fresh("用户在插件目录留下词库、配置与历史，不能当成在用的插件")
        self.run("new")
        for path in [Z / "自定义词表.tsv", Z / "配置.json", Z / "zh.pack", A / "runtime/玩家记录.txt",
                     Path("BepInEx/plugins/Past/Helper.dll.saved")]:
            put(self.g/path, "用户的内容")
            self.original[path] = digest(self.g/path)
        self.run("new", "uninstall")
        self.cleared()

        for ext in (A / "工具/Other.dll", Z / "Other.dll", Path("BepInEx/patchers/Other.DLL")):
            self.fresh("后装在子目录的其他插件保留引导 " + str(ext))
            self.run("new")
            put(self.g/ext, "后装插件")
            expected = tree(self.g)
            self.run("new","uninstall")
            require(tree(self.g) == {k:v for k,v in expected.items() if k not in (DLL,RECORD,MIRROR)},
                    "后装插件或引导被删除，或残留助手")

        self.fresh("重装修复、卸载的保留路径和失败原因可由子进程回传")
        self.run("new")
        token = "b77125e4248a43c1a0e1fd74bbc0d8a7"
        answer = self.base / ("AliceGearAssistant-" + token + ".tmp")
        bad = self.g / "BepInEx/core/BepInEx.Core.dll"
        put(bad,"冲突")
        refused = self.run("new", "install", 4, note=token)
        require("BepInEx 6" in refused and answer.read_text(encoding="utf-8")==refused, "失败原因未回传")
        put(answer,"不属于本次操作的旧回执")
        stale = digest(answer)
        self.run("new", "install", 4, note=token)
        require(digest(answer)==stale, "误覆盖旧回执")
        answer.unlink()
        self.run("new", "install", 4, note=str(self.g/"存档 玩家/save.dat"))
        bad.unlink()
        notes = [refused]
        for action in ("install","uninstall"):
            put(self.g/DLL,(self.g/DLL).read_bytes()+action.encode("ascii"))
            sha = digest(self.g/DLL)
            saved = saved_file(self.g,DLL,sha)
            out = self.run("new", action, note=token)
            reply = answer.read_text(encoding="utf-8")
            require(str(saved) in out and str(saved) in reply, "子进程丢失保留路径")
            notes.append(reply)
            answer.unlink()
            require(digest(self.g/saved)==sha,"没有实际保存")
            self.original[saved]=sha
        self.cleared()
        self.write(f"{self.scenarios:02d}/notice", notes)

        self.fresh("另存遇阻、删除已更改插件前先确认副本完整")
        self.run("new")
        put(self.g/DLL,b"")
        sha = digest(self.g/DLL)
        saved = saved_file(self.g,DLL,sha)
        dest = self.g/saved.parent
        put(dest, "占位")
        for action in ("install","uninstall"):
            self.run("new", action, 4)
        dest.unlink()
        put(self.g/saved, b"")
        said = self.run("new","uninstall")
        require(str(saved) in said, "未指明已有的保留副本")
        self.original[saved]=sha
        self.cleared()

    def joint_changes(self):
        if self.zh != "Znew":
            return
        z_dll = Z / "AliceGearZhCN.dll"
        z_record = Z / "installed.json"
        z_mirror = Z / "installed.json.recovery"
        cfg = Path("BepInEx/config/alicegear.zhcn.cfg")
        pack = Z / "zh.pack"
        words = Path("BepInEx/config/玩家自定义词表.tsv")
        history = A / "runtime/results/20261225-41.json"
        late = Path("BepInEx/plugins/Extra/Other.dll")
        runtime = [Path("BepInEx/config/BepInEx.cfg"), LOG,
                   Path("BepInEx/cache/chainloader_typeloader.dat"), Path("BepInEx/cache/harmony_interop_cache.dat")]
        self.fresh("从真实历史汉化取不同词包，作为玩家后来替换的文件")
        self.run("Z0.1.0-beta.1")
        legacy_pack = (self.g/pack).read_bytes()
        self.run("Z0.1.0-beta.1","uninstall")
        self.cleared()

        def book(key):
            rec, mirror, field = ((RECORD,MIRROR,"installedHashes") if key=="new"
                                  else (z_record,z_mirror,"InstalledHashes"))
            require(digest(self.g/rec)==digest(self.g/mirror),key+" 主副本不同步")
            hashes=read(self.g/rec)[field]
            return {str(Path(k)).lower():v.upper() for k,v in hashes.items()}

        for initial in (["new","Znew"],["Znew","new"]):
            for order in (initial, initial[::-1]):
                self.fresh(f"双方移交安装摘要，后调配置、换词包、生成日志与历史 初装 {initial} 卸载 {order}")
                put(self.g/cfg, "[诊断]\n检查画面上的假名 = false\n# old")
                initial_cfg = digest(self.g/cfg)
                for key in initial:
                    self.run(key)
                source = book(initial[0])
                for f in (PROXY,INI,CORE):
                    require(source.get(str(f).lower())==digest(self.g/f).upper(), "引导安装摘要不匹配 "+str(f))
                for key,dll in (("new",DLL),("Znew",z_dll)):
                    require(book(key).get(str(dll).lower())==digest(self.g/dll).upper(),key+" 插件未登记摘要")
                require((self.g/pack).read_bytes()!=legacy_pack, "必须取不同内容的真实手装词包")
                put(self.g/pack,legacy_pack)
                put(self.g/cfg,"[诊断]\n检查画面上的假名 = true\n# updated")
                put(self.g/words,"# custom")
                put(self.g/history,'{"summary":"玩家历史"}')
                for f in runtime:
                    put(self.g/f,"游戏刚生成的内容 "+str(f))
                originals={p:digest(self.g/p) for p in (cfg,words,history,pack,*runtime)}
                self.run("new")
                self.same(originals)
                result = self.run("Znew")
                after=tree(self.g)
                require(all(h in after.values() for h in originals.values()),"重装丢失玩家最新词包、配置或运行记录")
                result += self.run(order[0],"uninstall")
                self.run(order[1],"check")
                transferred = book(order[1])
                require(all(transferred.get(str(f).lower())==source[str(f).lower()] for f in (PROXY,INI,CORE)),
                        "移交后安装摘要丢失")
                result += self.run(order[1],"uninstall")
                final=tree(self.g)
                require(initial_cfg in final.values() and all(h in final.values() for h in originals.values()),
                        "双卸后原件或玩家最新文件丢失")
                require(all(f not in final for f in (DLL,z_dll,RECORD,MIRROR,z_record,z_mirror,CORE,PROXY)),
                        "残留失效程序或把用户历史误认成其他插件")
                require(not any(str(f).endswith((".aga-next",".aga-transaction",".zhcn-new",".zhcn-old",".part"))
                                for f in final),"联合卸载后仍有未完成的操作")
                self.write(f"{self.scenarios:02d}/after-use",dict(
                    introduced={str(p):h for p,h in originals.items()},previous_cfg=initial_cfg,
                    retained={str(f):h for f,h in final.items() if f not in self.original},messages=result))

                for path in (late, A / "Extra.dll", Z / "Tool.DLL"):
                    self.fresh(f"两款新版另装插件，保留引导 {path} 初装 {initial} 卸载 {order}")
                    for key in initial:
                        self.run(key)
                    put(self.g/path,"玩家另装的插件")
                    keep={p:digest(self.g/p) for p in (path,CORE,PROXY,INI)}
                    self.run(order[0],"uninstall")
                    self.run(order[1],"check")
                    self.run(order[1],"uninstall")
                    self.same(keep)
                    require(not (self.g/DLL).exists() and not (self.g/z_dll).exists(), "多余插件仍被加载")

        for bad in (z_record,z_mirror):
            self.fresh(f"汉化 {bad.name} 安装内容摘要与另一份矛盾，助手不得单向移交")
            self.run("new")
            self.run("Znew")
            old=(self.g/bad).read_bytes()
            doc=read(self.g/bad)
            require("InstalledHashes" in doc, "缺少可核实的安装内容")
            doc["InstalledHashes"]={}
            put(self.g/bad,json.dumps(doc))
            for action in ("check","install","uninstall"):
                self.run("new",action,4)
            put(self.g/bad,old)
            self.run("new","uninstall")
            self.run("Znew","uninstall")
            self.cleared()

    def joint_backups(self):
        if self.zh != "Znew":
            return
        files = [Path("BepInEx") / f for f in ("config/BepInEx.cfg","LogOutput.log",
                  "cache/chainloader_typeloader.dat","cache/harmony_interop_cache.dat")]
        orders = (["new","Znew"],["Znew","new"])
        for old in ("Z0.1.0-beta.1","Z0.1.0-beta.2"):
            for update in orders:
                for remove in orders:
                    self.fresh(f"{old} 已移交的四件原件，双方接管后调整 更新 {update} 卸载 {remove}")
                    for f in files:
                        put(self.g/f,"旧原件 "+str(f))
                    before=tree(self.g)
                    self.run(old)
                    self.run("new")
                    self.run("new","uninstall")
                    for k in update:
                        self.run(k)
                    for f in files:
                        put(self.g/f,"运行后玩家调整 "+str(f))
                    latest={f:digest(self.g/f) for f in files}
                    prior={Path(str(f)+".zhcn-backup"):before[f] for f in files}
                    for k in update:
                        self.run(k)
                        self.same(latest|prior)
                    output=self.run(remove[0],"uninstall")
                    self.run(remove[1],"check")
                    output+=self.run(remove[1],"uninstall")
                    require(tree(self.g)==self.original|latest|prior, "遗漏新旧文件、重复保留或多余引导")
                    require(all(str(p) in output for p in [*latest,*prior]), "未列全现有文件和备份路径")
                    self.write(f"{self.scenarios:02d}/both",{
                        "current":{str(f):v for f,v in latest.items()},
                        "previous":{str(f):v for f,v in prior.items()},"notice":output})

    def release_edges(self):
        if self.current.startswith("0.1.0-beta."):
            self.fresh("历史开发版看似正式版，验证原始构建只允许卸载")
            key="A0.1.0"
            require(key not in self.apps and self.dev.is_file() and digest(self.dev)==DEV_SHA256,"开发版对照程序缺失或被替换")
            self.apps[key]=unpack(self.dev,self.work/"真实历史开发版",False)
            self.packages[key]=dict(source=DEV,sha256=DEV_SHA256,exe=DEV_SHA256)
            self.write("packages",self.packages)
            self.run(key)
            require(digest(self.g / DLL)=="040254180e4b8a9042267d6e20f7c7f087189259baaf386f59730a992aa1916f",
                    "开发版插件身份不符")
            self.run("new","check",4)
            self.run("new","install",4)
            # 即便程序集仍显示同一版本，只要不再是已核实的开发版，就不能沿用卸载例外。
            original=(self.g/DLL).read_bytes()
            put(self.g/DLL,original+b"changed")
            self.run("new","uninstall",4)
            put(self.g/DLL,original)
            self.run("new","uninstall")
            self.cleared()
            self.run("new")
            self.run("new","uninstall")
            self.cleared()

        self.fresh("既有第三方完整引导，汉化仅 Backup 拥有配置，助手不能重复备份")
        official=Path(__file__).resolve().parents[1]/"lib/BepInEx_win_x64_5.4.23.6.zip"
        with zipfile.ZipFile(official) as z:
            for filename in z.namelist():
                if filename.endswith("/"):
                    continue
                content=z.read(filename)
                if Path(filename)==INI:
                    content=content.replace(b"enabled = true",b"enabled = false",1)
                put(self.g/filename,content)
        put(self.g/LOG,"已有引导的运行日志")
        baseline=tree(self.g)
        self.run("Z0.1.0-beta.2")
        zh=read(self.g/Z/"installed.json")
        require(str(INI) in zh["Backup"] and str(INI) not in zh["Loader"],"未构造汉化仅 Backup 归属")
        backup=Path(str(INI)+".zhcn-backup")
        put(self.g/INI,(self.g/backup).read_bytes()+b"\r\n# edited\r\n")
        current=digest(self.g/INI)
        self.run("new")
        require(digest(self.g/backup)==baseline[INI] and str(INI) not in read(self.g/RECORD)["backup"],
                "助手重复认领汉化已备份的启动配置")
        self.run("new","uninstall")
        self.run("Z0.1.0-beta.2","uninstall")
        require(tree(self.g)==baseline|{saved_file(self.g,INI,current):current},"配置、改动或原有引导被误删")

    def interrupted(self):
        # 只操作本次新建的隔离目录，只终止自己创建的离线 CLI 子进程。
        # 单独记录中止/占用，不将它们当成正常命令或“拒写且不变”的样本。
        def capture(app, action, event):
            require(self.g.resolve().is_relative_to(self.work) and self.local.parent.resolve().is_relative_to(self.work),
                    "禁止在隔离目录以外注入中断")
            exe=self.local.parent/"离线安装器.exe"
            shutil.copyfile(self.apps[app],exe)
            require(digest(exe)==self.packages[app]["exe"],"中断程序身份错误")
            initial=self.snapshot()
            proc=subprocess.Popen([exe,"--"+action,"--game",self.g],cwd=self.base,creationflags=subprocess.CREATE_NO_WINDOW,
                                  stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE,
                                  env=dict(os.environ,TMP=str(self.base),TEMP=str(self.base)))
            journal=self.g/JOURNAL
            seen=False
            stage=None
            last=None
            try:
                deadline=time.monotonic()+30
                while proc.poll() is None and time.monotonic()<deadline:
                    if event in ("开始暂存","最后一件","临时占用"):
                        if last is None:
                            if not journal.is_file():
                                continue
                            try:
                                desc=journal.read_text(encoding="utf8").splitlines()
                            except OSError:
                                continue
                            if not desc or not desc[0].startswith("AGA2|"):
                                continue
                            token=desc[0].split("|")[1]
                            require(re.fullmatch("[a-f0-9]{32}",token),"分片标识错误")
                            index=(len(desc)-2 if event=="最后一件" else 0)
                            last=journal.parent/f".aga-{token}.{index}.part"
                        stage=last
                    elif event=="日志已移交":
                        stage=self.g/Path(str(LOG)+".zhcn-backup")
                    elif event=="换入中":
                        stage=self.g/RECORD
                    elif event=="写后移除":
                        if journal.exists():
                            continue
                        stage=self.g/DLL
                    else:
                        stage=journal
                    if not stage.exists():
                        continue
                    if event=="临时占用":
                        try:
                            with stage.open("rb"):
                                seen=True
                                time.sleep(1)
                            break
                        except OSError:
                            continue
                    if event=="写后移除":
                        try:
                            stage.unlink()
                            seen=True
                            break
                        except OSError:
                            continue
                    proc.terminate()
                    seen=True
                    break
                stdout,stderr=proc.communicate(timeout=30)
            finally:
                if proc.poll() is None:
                    proc.terminate()
                    proc.wait(10)
            msg=stderr.decode("utf8","replace").strip()
            after=self.snapshot()
            self.write(f"{self.scenarios:02d}/interruption",dict(kind=event,app=app,exe=digest(exe),action=action,hit=seen,
                path=str(stage.relative_to(self.g)) if stage else None,exit=proc.returncode,stdout=stdout.decode("utf8","replace"),
                stderr=msg,initial=initial,after=after,journal=journal.read_text(encoding="utf8") if journal.exists() else None))
            require(tree(self.local)==self.user,"便携目录被改变")
            if not seen and proc.returncode==0 and event in ("开始暂存","最后一件","临时占用"):
                print("未命中分片窗口，按完成安装复查并另建隔离目录重试",flush=True)
                return False
            require(seen,"未命中预定阶段")
            if event=="写后移除":
                require(proc.returncode==4 and "隔离区或保护历史记录" in msg and "停下来" in msg,
                        "写后文件已消失，仍报安装成功或缺少处置提示")
            elif event=="临时占用":
                require(proc.returncode in (0,4) and (not proc.returncode or "重试" in msg or "再试" in msg),"短暂占用处理不当")
            else:
                require(proc.returncode!=0,"未能在实际写入期间中断")
                if event!="日志已移交":
                    require(journal.exists(),"未留下可恢复的安装记录")
            return True

        for pre in (None,"A0.1.0-beta.3","Z0.1.0-beta.1"):
            for event in ("开始暂存","最后一件","临时占用"):
                for trial in range(1,6):
                    self.fresh(f"真实进程 {pre or '首次安装'} {event} 尝试 {trial}")
                    if pre:
                        self.run(pre)
                    observed=capture("new","install",event)
                    self.run("new")
                    self.run("new","check")
                    self.run("new","uninstall")
                    if pre and pre.startswith("Z"):
                        self.run(pre,"uninstall")
                    self.cleared()
                    if observed:
                        break
                require(observed, "未命中实际分片阶段，不能计为通过")

        self.fresh("提交后插件文件消失，报告失败并重试")
        capture("new","install","写后移除")
        self.run("new")
        self.run("new","check")
        self.run("new","uninstall")
        self.cleared()

        for event in ("日志已移交","换入中","旧包未完"):
            self.fresh("真实进程 "+event+"，原件及改动都要保留")
            if event=="日志已移交":
                files=[LOG,Path("BepInEx/cache/chainloader_typeloader.dat"),Path("BepInEx/cache/harmony_interop_cache.dat")]
                self.run("Z0.1.0-beta.1")
                put(self.g/LOG,"先前日志")
                for i,f in enumerate(files[1:]):
                    put(self.g/f,bytes([i])*3000000)
                prev=digest(self.g/LOG)
                self.run("new")
                capture("new","uninstall",event)
                require((self.g/Z/"installed.json.aga-next").is_file(),"没有命中移交")
                for f in files:
                    put(self.g/f,"游戏后新内容 "+str(f))
                latest={f:digest(self.g/f) for f in files}
                out=self.run("new","uninstall")
                self.same(latest)
                self.run("Z0.1.0-beta.1","uninstall")
                final=tree(self.g)
                require(prev in final.values() and all(h in final.values() for h in latest.values()) and
                        ".aga-saved-" in out and not (self.g/DLL).exists(),"移交续做丢失日志、缓存或未卸完")
                continue
            if event=="换入中":
                put(self.g / DLL,b"manual plugin "*700000)
                manual=tree(self.g)
            capture("new" if event=="换入中" else "A0.1.0-beta.7","install",event)
            trouble=self.g/CORE.with_name("BepInEx.Core.dll")
            put(trouble,"另装的引导")
            self.run("new","install",4)
            trouble.unlink()
            self.run("new")
            self.run("new","check")
            self.run("new","uninstall")
            if event=="换入中":
                require(tree(self.g)==manual,"中断后误删手工安装的旧件")
            else:
                self.cleared()

    def recovery_routes(self):
        import stat
        volatile = [LOG,Path("BepInEx/cache/chainloader_typeloader.dat"),Path("BepInEx/cache/harmony_interop_cache.dat")]
        cfg = Path("BepInEx/config/BepInEx.cfg")
        zrec = Z/"installed.json"
        zdll = Z/"AliceGearZhCN.dll"
        old = "Z0.1.0-beta.1"
        def play(n):
            if not (self.g/cfg).exists():
                put(self.g/cfg,"[Logging]\nUnityLogListening = true\n")
            for f in volatile:
                put(self.g/f, f"运行记录 {n} {f}")
            return {f:digest(self.g/f) for f in [cfg,*volatile]}

        for z in (old,"Z0.1.0-beta.2"):
            self.fresh(z+" 补装代理后卸载，助手不接管重复的配置备份")
            self.run("new")
            play(1)
            self.run(z)
            (self.g/PROXY).unlink()
            self.run(z)
            keep=play(2)
            self.run(z,"uninstall")
            self.run("new","check")
            self.run("new")
            self.run("new","check")
            out=self.run("new","uninstall")
            bak=Path(str(INI)+".zhcn-backup")
            if (self.g/bak).exists():
                require(str(bak) in out, "未提示额外配置")
                keep[bak]=digest(self.g/bak)
            require(tree(self.g)==self.original|keep, "汉化修复后助手有残留")

        for z in (old,"Z0.1.0-beta.2"):
            self.fresh(z+" 只读清单下移交，保留只读属性")
            self.run(z)
            self.run("new")
            target=self.g/zrec
            target.chmod(stat.S_IREAD)
            self.run("new","uninstall")
            require(not target.stat().st_mode & stat.S_IWRITE,"丢失只读属性")
            target.chmod(stat.S_IWRITE)
            self.run(z,"uninstall")
            self.cleared()

        self.fresh("只读的空运行目录不能导致虚报卸载失败")
        self.run("new")
        leaf=self.g/A/"runtime/results"
        leaf.mkdir(parents=True,exist_ok=True)
        leaf.chmod(stat.S_IREAD)
        try:
            self.run("new","uninstall")
            self.cleared()
        finally:
            if leaf.exists():
                leaf.chmod(stat.S_IWRITE)

        self.fresh("汉化缺少 DLL，按提示修复后重试")
        self.run(old)
        self.run("new")
        (self.g/zdll).unlink()
        for action in ("check","install","uninstall"):
            message=self.run("new",action,4)
            if action=="check":
                message=json.loads(message)["loaderProblem"]
            require(all(x in message for x in ("重新安装","更新汉化","安装汉化",zdll.name)), "提示没有指出缺失文件")
        self.run(old)
        self.run("new","check")
        self.run("new","uninstall")
        self.run(old,"uninstall")
        self.cleared()

        self.fresh("旧工具无主临时文件，提示逐项移出，不删唯一原件")
        temp=[Path(str(f)+ext) for f,ext in [(INI,".zhcn-old"),(DLL,".zhcn-new")]]
        for f in temp:
            put(self.g/f,"不能遗失 "+str(f))
        keep=tree(self.g)
        msg=self.run("new","install",4)
        for f in temp:
            require(str(f) in msg and "游戏目录以外" in msg,"遗漏临时文件")
            other=self.base/"临时文件原件"/f
            other.parent.mkdir(exist_ok=True,parents=True)
            (self.g/f).rename(other)
            require(digest(other)==keep[f],"原件丢失")
        self.run("new")
        self.run("new","uninstall")
        self.cleared()

        for z in (old,"Z0.1.0-beta.2"):
            for gone in (volatile[:1],volatile[1:]):
                for order in ([z,"new"],["new",z]):
                    self.fresh(f"{z} 丢失历史备份 {gone}，先更新再卸载 {order}")
                    self.run(z)
                    original=play(1)
                    self.run("new")
                    self.run("new","uninstall")
                    self.run("new")
                    for f in gone:
                        Path(str(self.g/f)+".zhcn-backup").unlink()
                    latest=play(2)
                    receipt=self.run("new")
                    require("现在的文件已经保留" in receipt and all(str(f)+".zhcn-backup" in receipt for f in gone),
                            "未提示历史备份缺失")
                    self.run("new","check")
                    for tool in order:
                        self.run(tool,"uninstall")
                    hashes=tree(self.g).values()
                    require(all(h in hashes for h in latest.values()) and all(h in hashes for f,h in original.items() if f not in gone),
                            "日志或缓存缺失后误删其他文件")
                    require(not (self.g/DLL).exists() and not (self.g/zdll).exists(),"卸载有活动插件残留")

        self.fresh("上轮留下日志副本，旧汉化重装后先卸助手")
        self.run(old)
        latest=play(1)
        orphan=Path(str(LOG)+".zhcn-backup")
        put(self.g/orphan,"上轮留下的历史备份")
        previous=digest(self.g/orphan)
        self.run("new")
        latest=play(2)
        out=self.run("new","uninstall")
        self.same({orphan:previous,**latest})
        require(str(LOG)+".aga-saved-" in out,"未列出额外保留路径")
        self.run(old,"uninstall")
        require(digest(self.g/orphan)==previous and all(h in tree(self.g).values() for h in latest.values()),"上次备份或新日志丢失")

    def staged_writes(self):
        self.fresh("真实旧版插件在已换入主记录后中断，用新版接续再升级")
        self.run("A0.1.0-beta.7")
        old = tree(self.g)
        plan = []
        for f in (RECORD, MIRROR, DLL):
            path = self.g/f
            plan.append(f"{f}|{old[f].upper()}|{old[f].upper()}")
            if f != RECORD:
                shutil.copyfile(path,str(path)+".zhcn-new")
            else:
                shutil.copyfile(path,str(path)+".zhcn-old")
        put(self.g/JOURNAL,"\r\n".join(plan)+"\r\n")
        self.run("new","check",4)
        self.run("new")
        self.run("new","check")
        self.run("new","uninstall")
        self.cleared()

        # 按新版计划格式还原精确落盘位置。另可用真实进程中断核对这些断点，发布门禁不依赖结束进程的时序。
        for step in ("before", "partial", "swapping", "done"):
            for action in ("install", "uninstall"):
                self.fresh(f"新版事务 {step} 后重试 {action}，完整性与占用检查在写入前完成")
                self.run("new")
                good = tree(self.g)
                files = (RECORD, MIRROR, DLL)
                body = "\n".join(f"{f}|{good[f].upper()}|{good[f].upper()}" for f in files)
                token = "39c20fa2883b4ca991192e8dc48e535d"
                stamp = hashlib.sha256((token+"\n"+body).encode("utf8")).hexdigest().upper()
                header = f"AGA2|{token}|{stamp}\n"
                plan = header + body
                parts = [self.g / A / f".aga-{token}.{i}.part" for i in range(3)]
                put(self.g / JOURNAL, plan)
                if step == "partial":
                    put(parts[0], (self.g / RECORD).read_bytes()[:9])
                if step == "swapping":
                    for src,dst in zip(files,parts):
                        shutil.copyfile(self.g/src,dst)
                    (self.g/RECORD).rename(str(self.g/RECORD)+".zhcn-old")
                if step == "done":
                    shutil.copyfile(self.g/MIRROR,str(self.g/MIRROR)+".zhcn-old")
                # 两个目录中的未完成状态不能彼此误认，未知同名文件不得认领。
                foreign = self.g / A / ".aga-abcd.0.part"
                put(foreign,"无归属证据")
                self.original[foreign.relative_to(self.g)] = digest(foreign)
                for conflict in (self.g / CORE.with_name("BepInEx.Core.dll"),
                                 self.g / ".alicegear-zhcn.pending",self.g / (str(INI)+".zhcn-new")):
                    put(conflict,"冲突")
                    self.run("new",action,4)
                    conflict.unlink()
                put(self.g/JOURNAL,plan[:-1])
                self.run("new",action,4)
                put(self.g/JOURNAL,plan)
                with (self.g/JOURNAL).open("rb"):
                    self.run("new",action,4)
                self.run("new","check",4)
                self.run("new",action)
                if action=="install":
                    require(tree(self.g)==good|{foreign.relative_to(self.g):digest(foreign)}, "重试未完成或残留临时文件")
                    self.run("new","check")
                    self.run("new","uninstall")
                self.cleared()

    def combined_failures(self):
        files = [Path("BepInEx") / name for name in ("config/BepInEx.cfg", "LogOutput.log",
                 "cache/chainloader_typeloader.dat", "cache/harmony_interop_cache.dat")]
        for bad in (RECORD,MIRROR):
            self.fresh(f"{bad.name} 中 preserve 是空数组，保留另一侧四份原件")
            for f in files:
                put(self.g/f, "玩家原件 "+str(f))
            self.original=tree(self.g)
            self.run("new")
            doc=read(self.g/bad)
            doc["preserve"]=[]
            put(self.g/bad,json.dumps(doc))
            self.run("new","uninstall")
            self.cleared()

        self.fresh("恢复待提交事务时先检测 BepInEx 6、32 位和其他工具，拒绝不动现场")
        self.run("new")
        expected=tree(self.g)
        plan=[]
        for path in (RECORD,MIRROR,DLL):
            f=self.g/path
            plan.append(f"{path}|{digest(f).upper()}|{digest(f).upper()}")
            put(Path(str(f)+".zhcn-new"),f.read_bytes())
        (self.g/RECORD).rename(Path(str(self.g/RECORD)+".zhcn-old"))
        put(self.g/JOURNAL,"\r\n".join(plan)+"\r\n")
        with zipfile.ZipFile(self.old_loaders["x86"]) as z:
            x86=z.read("winhttp.dll")
        for path,data in ((CORE.with_name("BepInEx.Core.dll"),"6"),(PROXY,x86),(INI,"[General]\ntarget_assembly=Other.dll")):
            f=self.g/path
            old=f.read_bytes() if f.exists() else None
            put(f,data)
            for action in ("install","uninstall"):
                self.run("new",action,4)
            if old is None:
                f.unlink()
            else:
                put(f,old)
        self.run("new")
        require(tree(self.g)==expected,"排除冲突后无法恢复未完成事务")
        self.run("new","uninstall")
        self.cleared()

    def original_hashes(self):
        files = [Path("BepInEx") / name for name in ("config/BepInEx.cfg", "LogOutput.log",
                 "cache/chainloader_typeloader.dat", "cache/harmony_interop_cache.dat")]
        cfg = "[General]\nenabled=false\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\n# 先前原件\n"

        def proof(expected):
            main = read(self.g / RECORD)
            require(digest(self.g / RECORD) == digest(self.g / MIRROR), "两份指纹不同步")
            names = main["backup"] + main.get("legacyZhBackup", [])
            for f,h in expected.items():
                require(str(f) in names and main["originalHashes"][str(f)] == h.upper(), f"没有在首次接管时绑定 {f}")

        def corrupt(f, both=True):
            p = Path(str(self.g / f) + ".zhcn-backup")
            original = p.read_bytes()
            # 日志、缓存丢失可以继续，但已存在的受损备份仍须被拦住；缺件走 recovery_routes。
            damaged = [b"", bytes([original[0]^1])+original[1:]]
            if f not in files[1:]:
                damaged.append(None)
            for bad in damaged:
                if bad is None:
                    p.unlink()
                else:
                    put(p, bad)
                self.run("new", "uninstall", 4)
                if both:
                    self.run("new", "install", 4)
                put(p, original)

        for zh in ("Z0.1.0-beta.1", "Z0.1.0-beta.2"):
            self.fresh(zh+" 四件旧备份首次绑定，先交接再回收，截断、等长损坏、丢失与重试")
            for f in files:
                put(self.g / f, "玩家非空原件 "+str(f))
            before = tree(self.g)
            self.run(zh)
            self.run("new")
            self.run("new","uninstall")
            p = Path(str(self.g / files[0])+".zhcn-backup")
            raw = p.read_bytes()
            put(p,b"")
            self.run("new","install",4)
            put(p,raw)
            self.run("new")
            proof({f:before[f] for f in files})
            corrupt(files[-1],False)
            self.run(zh,"uninstall")
            corrupt(files[0])
            # 两份记录任一份有原件指纹都必须有效。伪造主记录摘要不能取代副本。
            saved = (self.g / RECORD).read_bytes()
            doc = read(self.g / RECORD)
            put(p,b"")
            doc["originalHashes"][str(files[0])] = digest(p).upper()
            put(self.g / RECORD,json.dumps(doc))
            self.run("new","uninstall",4)
            put(self.g / RECORD,saved)
            (self.g / RECORD).unlink()
            self.run("new","uninstall",4)
            put(p,raw)
            self.run("new","uninstall")
            require(tree(self.g)==before, "四件原件或既有目录受损")

        for owner in dict.fromkeys(("A0.1.0-beta.3","Z0.1.0-beta.1","Z0.1.0-beta.2",self.zh)):
            self.fresh(owner+" 已备份禁用配置，升级及移交全程校验")
            put(self.g / INI,cfg)
            before = tree(self.g)
            self.run(owner)
            if owner != "Znew":
                original = self.g/"doorstop_config.ini.zhcn-backup"
                contents = original.read_bytes()
                put(original,b"?"*len(contents))
                self.run("new","install",4)
                put(original,contents)
            self.run("new")
            proof({INI:before[INI]})
            corrupt(INI,False)
            if owner.startswith("Z"):
                self.run(owner,"uninstall")
            corrupt(INI)
            self.run("new")
            proof({INI:before[INI]})
            self.run("new","uninstall")
            if LOG not in before and verified_legacy_log(self.created_log) and (self.g / LOG).is_file():
                self.original=before
                self.cleared()
            else:
                require(tree(self.g)==before, "禁用配置没有复原")

        self.fresh("助手移交禁用配置前复查原件，交接后按双方能力回读")
        put(self.g / INI,cfg)
        before=tree(self.g)
        self.run("new")
        self.run(self.zh)
        corrupt(INI,False)
        self.run("new","uninstall")
        owner=read(self.g / Z / "installed.json")
        require(str(INI) in owner["Backup"], "未接收配置备份")
        if self.zh=="Znew":
            require(owner["Originals"][str(INI)]==before[INI].upper(), "交接时没有传递原始指纹")
            p=self.g/"doorstop_config.ini.zhcn-backup"
            raw=p.read_bytes()
            for bad in (b"", bytes([raw[0]^1])+raw[1:], None):
                if bad is None:
                    p.unlink()
                else:
                    put(p,bad)
                self.run(self.zh,"uninstall",1)
                put(p,raw)
        self.run(self.zh,"uninstall")
        require(tree(self.g)==before,"交接后原件还原失败")

    def integrity(self):
        for zh_owned in (False, True):
            self.fresh(f"无主旧后缀不能覆写或删除，汉化持有引导 {zh_owned}")
            if zh_owned:
                self.run(self.zh)
            else:
                put(self.g / INI, "[General]\nenabled=true\n")
            for suffix in (".zhcn-old", ".zhcn-new", ".zhcn-backup.zhcn-new"):
                put(Path(str(self.g / INI) + suffix), "无主原件 " + suffix)
                self.run("new", "uninstall", 4)
                self.run("new", "install", 4)
            put(Path(str(self.g / RECORD) + ".zhcn-old"), "{}")
            self.run("new", "uninstall", 4)

        self.fresh("主记录损坏，原件同时损坏或被锁，修复前不得落盘")
        put(self.g / INI, "[General]\nenabled=false\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\n")
        before = tree(self.g)
        self.run("new")
        bak = Path(str(self.g / INI) + ".zhcn-backup")
        original = bak.read_bytes()
        put(self.g / RECORD, "{")
        put(bak, "损坏的原件")
        for action in ("install", "uninstall"):
            self.run("new", action, 4)
        put(bak, original)
        with bak.open("rb"):
            for action in ("install", "uninstall"):
                self.run("new", action, 4)
        self.run("new", "uninstall")
        require(tree(self.g) == before, "解锁后原件未复位")

        for proxy in (False, True):
            self.fresh(f"独立 Custom 节不参与 enabled 判断，已有代理 {proxy}")
            text = "[General]\r\nenabled = true\r\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\r\n[Custom]\r\nenabled=false\r\ntarget_assembly=custom.dll"
            put(self.g / INI, text)
            if proxy:
                with zipfile.ZipFile(Path(__file__).resolve().parents[1] / "lib/BepInEx_win_x64_5.4.23.6.zip") as z:
                    put(self.g / PROXY, z.read("winhttp.dll"))
            self.original = tree(self.g)
            self.run("new")
            self.run("new", "check")
            self.run("new", "uninstall")
            self.cleared()

        self.fresh("第三方预加载器错装成同包核心，身份不匹配时拒绝修复")
        with zipfile.ZipFile(Path(__file__).resolve().parents[1] / "lib/BepInEx_win_x64_5.4.23.6.zip") as z:
            for f in z.namelist():
                if not f.endswith("/"):
                    put(self.g / f, z.read(f))
        self.original = tree(self.g)
        self.run("new")
        preloader = CORE.with_name("BepInEx.Preloader.dll")
        content = (self.g / preloader).read_bytes()
        put(self.g / preloader, (self.g / CORE).read_bytes())
        self.original[preloader] = digest(self.g / preloader)
        self.run("new", "check", 4)
        self.run("new", "install", 4)
        put(self.g / preloader, content)
        self.original[preloader] = digest(self.g / preloader)
        shim = CORE.with_name("HarmonyXInterop.dll")
        (self.g / shim).unlink()
        self.original.pop(shim)
        self.run("new", "check", 4)
        self.run("new")
        require((self.g / shim).is_file(), "预加载依赖丢失")
        self.run("new", "uninstall")
        self.cleared()

    def repair(self):
        self.fresh("已发布旧 EXE 仍能误降级，候选报告过旧，重新安装恢复")
        self.run("new")
        baseline = tree(self.g)
        self.run(self.hist[0])
        old = json.loads(self.run("new", "check", 4))
        require(old["plugin"] == "outdated" and old["pluginVersion"] == self.hist[0][1:], "未识别旧安装器导致的降级")
        self.run("new")
        require(tree(self.g) == baseline, "降级后未完整修复")
        self.run("new", "uninstall")
        self.cleared()

        self.fresh("锁住助手 DLL 后更新，拒绝或回滚")
        self.run(self.hist[-1])
        dll = self.g / DLL
        record = self.g / RECORD
        snap = tree(self.g)
        with dll.open("rb"):
            self.run("new", "install", 4)
            require(tree(self.g) == snap, "替换被锁 DLL 失败时未完整回滚")
        self.run("new")
        self.run("new", "uninstall")
        self.cleared()

        self.fresh("锁住助手 DLL 后卸载，未提前删除引导")
        self.run(self.hist[-1])
        self.run("new")
        snap = tree(self.g)
        with (self.g / DLL).open("rb"):
            self.run("new", "uninstall", 4)
            require(tree(self.g) == snap, "助手 DLL 锁定时发生部分卸载")
        self.run("new", "uninstall")
        self.cleared()

        self.fresh("模拟换入前中断后下一次安装修复，缺文件及同版损坏")
        self.run("new")
        expected = tree(self.g)
        plan = []
        for path in [RECORD, MIRROR, DLL]:
            f = self.g / path
            plan.append(f"{path}|{digest(f).upper()}|{digest(f).upper()}")
            put(Path(str(f) + ".zhcn-new"), f.read_bytes())
        (self.g / RECORD).rename(Path(str(self.g / RECORD) + ".zhcn-old"))
        put(self.g / JOURNAL, "\r\n".join(plan) + "\r\n")
        self.run("new", "check", 4)
        temp = Path(str(self.g / DLL) + ".zhcn-new")
        put(temp, "摘要不符")
        self.run("new", "install", 4)
        put(temp, (self.g / DLL).read_bytes())
        self.run("new")
        require(tree(self.g) == expected, "有事务凭证的换入未恢复")
        good = tree(self.g)
        require(not any(str(p).endswith((".zhcn-new", ".zhcn-old")) for p in good), "中断遗留未清理")
        for file, damage in [(DLL, None), (DLL, b"corrupt"), (CORE, b"bad"), (PROXY, None),
                             (Path("BepInEx/core/0Harmony.dll"), b"")]:
            if damage is None:
                (self.g / file).unlink()
            else:
                put(self.g / file, damage)
                value = digest(self.g/file)
                target = saved_file(self.g,file,value)
            self.run("new", "check", 4)
            out = self.run("new")
            if damage is not None:
                require(str(target) in out, "未报告被替换文件去向")
                good[target] = self.original[target] = value
            require(tree(self.g) == good, f"同版修复失败 {file}")
        with (self.g / CORE).open("rb"):
            self.run("new", "uninstall", 4)
            require(tree(self.g) == good, "卸载被锁定时不应半卸载")
        self.run("new", "uninstall")
        self.cleared()

        for damage in (None, b"", b"{", b"{}"):
            for action in ("install", "uninstall"):
                self.fresh(f"助手清单 {damage}，靠安装器副本直接 {action}")
                self.run("new")
                baseline = tree(self.g)
                require(baseline[RECORD] == baseline[MIRROR], "没有同步的助手清单副本")
                if damage is None:
                    (self.g / RECORD).unlink()
                else:
                    put(self.g / RECORD, damage)
                self.run("new", "check", 4)
                self.run("new", action)
                if action == "install":
                    require(tree(self.g) == baseline, "重装没有完整恢复损坏的清单")
                    self.run("new", "uninstall")
                self.cleared()

        self.fresh("汉化已移交引导后主清单丢失，助手仍能凭安装时留存的副本收尾")
        self.run(self.zh)
        self.run("new")
        self.run(self.zh, "uninstall")
        (self.g / RECORD).unlink()
        self.run("new", "uninstall")
        self.cleared()

        self.fresh("A3 旧版截断清单没有副本，修复时只接管助手，不冒领旧引导")
        self.run("A0.1.0-beta.3")
        put(self.g / RECORD, "{")
        keep = {f: h for f, h in tree(self.g).items() if f != RECORD}
        self.run("new", "check", 4)
        self.run("new", "uninstall", 4)
        self.run("new")
        self.run("new", "check")
        require(not read(self.g / RECORD)["loader"], "错误接管无证据的旧引导")
        self.run("new", "uninstall")
        require(tree(self.g) == keep, "未知归属的旧 DLL、引导或用户文件受损")

        self.fresh("旧清单包含无关路径，无副本时不能擅自写入")
        self.run("A0.1.0-beta.3")
        put(self.g / RECORD, '{"version":"1","plugin":["alice_main.exe"],"loader":[],"backup":[]}')
        snap = tree(self.g)
        for action in ("check", "install", "uninstall"):
            self.run("new", action, 4)
            require(tree(self.g) == snap, "无效路径清单触发了写入")

        self.fresh("无清单的真实手动旧 DLL，卸载恢复")
        self.run(self.hist[0])
        prev = (self.g / DLL).read_bytes()
        self.run(self.hist[0], "uninstall")
        put(self.g / DLL, prev)
        self.run("new")
        require((self.g / DLL).read_bytes() != prev, "手动版本未更新")
        self.run("new", "uninstall")
        require((self.g / DLL).read_bytes() == prev, "手动版原件未恢复")
        (self.g / DLL).unlink()
        self.cleared()

        self.fresh("汉化先持有引导并先卸载，保留已有的手动助手插件、历史与备份")
        self.run(self.zh)
        put(self.g / DLL, prev)
        history = A / "runtime/results/20261225-01.json"
        put(self.g / history, '{"summary":"原记录"}')
        for f in (DLL, history):
            self.original[f] = digest(self.g / f)
        old = self.original.pop(DLL)
        self.run("new")
        self.run(self.zh, "uninstall")
        self.run("new", "check")
        self.run("new", "uninstall")
        self.original[DLL] = old
        self.cleared()

        self.fresh("误用 A2 丢失手动原件归属，保留现场并恢复匹配记录")
        put(self.g / DLL, prev)
        self.run("new")
        original_record = (self.g / RECORD).read_bytes()
        self.run("A0.1.0-beta.2")
        bak = Path(str(self.g / DLL) + ".zhcn-backup")
        self.run("new", "check", 4)
        self.run("new")
        require((self.g / RECORD).read_bytes() == original_record, "误降级后未用副本恢复手装归属")
        put(bak, "损坏")
        snap = tree(self.g)
        for action in ("check", "install", "uninstall"):
            self.run("new", action, 4)
            require(tree(self.g) == snap, "错误还原损坏的原件")
        put(bak, prev)
        self.run("new")
        self.run("new", "uninstall")
        require((self.g / DLL).read_bytes() == prev, "恢复匹配记录后丢失原件")

        self.fresh("记录已换入、备份尚未换入时中断")
        put(self.g / DLL, prev)
        self.run("new")
        bak = Path(str(self.g / DLL) + ".zhcn-backup")
        current = (self.g / DLL).read_bytes()
        bak.rename(str(bak) + ".zhcn-new")
        put(self.g / DLL, prev)
        put(Path(str(self.g / DLL) + ".zhcn-new"), current)
        h = digest(self.g / RECORD).upper()
        put(self.g / JOURNAL, "\r\n".join([f"{RECORD}|{h}|{h}", f"{MIRROR}|{h}|{h}",
            f"{DLL}.zhcn-backup|-|{hashlib.sha256(prev).hexdigest().upper()}",
            f"{DLL}|{digest(self.g / DLL).upper()}|{hashlib.sha256(current).hexdigest().upper()}"]))
        self.run("new")
        require(bak.read_bytes() == prev, "原件未从临时备份恢复")
        bak.unlink()
        self.run("new", "check", 4)
        snap = tree(self.g)
        self.run("new", "uninstall", 4)
        require(tree(self.g) == snap, "缺失原件备份时错误卸载")
        put(bak, prev)
        self.run("new", "uninstall")
        require((self.g / DLL).read_bytes() == prev, "接续后未还原原件")

        self.fresh("只修缺失的共享引导，不重复声明归属")
        self.run(self.zh)
        self.run("new")
        (self.g / CORE).unlink()
        self.run("new")
        require(not read(self.g / RECORD)["loader"], "重复认领汉化的引导文件")
        self.run(self.zh, "check")
        put(self.g / CORE, b"broken")
        snap = tree(self.g)
        self.run("new", "install", 4)
        require(tree(self.g) == snap, "不应覆盖非本工具持有的损坏引导")
        self.run(self.zh)
        self.run("new", "check")
        self.run(self.zh, "uninstall")
        self.run("new", "uninstall")
        self.cleared()

        for action in ("install", "uninstall"):
            self.fresh(f"卸载已还原 DLL 与禁用配置、记录尚在，再次 {action}")
            put(self.g / DLL, prev)
            put(self.g / INI, "[UnityDoorstop]\r\nenabled=false\r\ntargetAssembly=BepInEx\\core\\BepInEx.Preloader.dll\r\n")
            before = tree(self.g)
            self.run("new")
            import configparser
            cfg = configparser.ConfigParser()
            cfg.read(self.g / INI, encoding="utf-8-sig")
            target = cfg["General"]["target_assembly"].replace("\\", "/")
            require(cfg.getboolean("General", "enabled") and target == "BepInEx/core/BepInEx.Preloader.dll" and
                    (self.g / target).is_file(), "旧格式配上新代理无法找到 Preloader")
            for path in (INI, DLL):
                Path(str(self.g / path) + ".zhcn-backup").replace(self.g / path)
            self.run("new", action)
            if action == "install":
                self.run("new", "check")
                self.run("new", "uninstall")
            require(tree(self.g) == before, "已恢复的原件在继续装卸时损坏")

        self.fresh("重复备份登记，忽略大小写和路径斜线")
        put(self.g / INI, "[General]\nenabled=false\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\n")
        before = tree(self.g)
        self.run("new")
        doc = read(self.g / RECORD)
        doc["backup"].extend([str(INI), str(INI).upper()])
        path = "BepInEx/config/BepInEx.cfg"
        doc["backup"].extend([path, path.upper().replace("/", "\\")])
        put(self.g / path, "加载时生成的文件")
        put(self.g / (path + ".zhcn-backup"), "原配置")
        before[Path(path)] = digest(self.g / path)
        before[Path(path + ".zhcn-backup")] = hashlib.sha256("原配置".encode()).hexdigest()
        doc["originalHashes"][path] = before[Path(path + ".zhcn-backup")].upper()
        # 两份都登记了同一条归属，仅路径的形式和重复次数不同。
        mirror = dict(doc, backup=[str(INI), str(Path(path))])
        put(self.g / MIRROR, json.dumps(mirror))
        put(self.g / RECORD, json.dumps(doc))
        self.run("new", "uninstall")
        require(tree(self.g) == before, "重复备份没有还原")

        self.fresh("不覆盖来历不明的同名备份")
        put(self.g / INI, "[General]\nenabled=false\n")
        put(Path(str(self.g / INI) + ".zhcn-backup"), b"")
        self.original = tree(self.g)
        self.run("new", "install", 4)
        self.cleared()

        self.fresh("玩家已有空占位文件，逐项恢复")
        for f in (DLL, INI, PROXY, CORE, LOG, Path("BepInEx/config/BepInEx.cfg")):
            put(self.g / f, b"")
        before = tree(self.g)
        self.run("new")
        with zipfile.ZipFile(Path(__file__).resolve().parents[1] / "lib/BepInEx_win_x64_5.4.23.6.zip") as z:
            members = [n for n in z.namelist() if not n.endswith("/")]
            require(len(members) == 22 and all((self.g / n).read_bytes() == z.read(n) for n in members),
                    "空核心修复后未装齐全部引导文件")
        self.run("new")
        self.run("new", "uninstall")
        require(tree(self.g) == before, "原有零字节文件丢失")

        self.fresh("第三方与手动安装的真实汉化 DLL，原配置为禁用")
        self.run(self.zh)
        zh_dll = (self.g / Z / "AliceGearZhCN.dll").read_bytes()
        self.run(self.zh, "uninstall")
        put(self.g / Z / "AliceGearZhCN.dll", zh_dll)
        put(self.g / "BepInEx/plugins/Other.dll", "第三方插件")
        put(self.g / INI, "[General]\nenabled=false\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\n")
        before = tree(self.g)
        self.run("new")
        self.run("new", "uninstall")
        require(tree(self.g) == before, "手工插件或禁用配置没有完整保留")

        self.fresh("助手装好后再手工放入汉化，卸助手保留引导和汉化")
        self.run("new")
        put(self.g / Z / "AliceGearZhCN.dll", zh_dll)
        self.run("new", "uninstall")
        require(not (self.g / DLL).exists() and (self.g / CORE).exists() and
                (self.g / Z / "AliceGearZhCN.dll").read_bytes() == zh_dll, "手工汉化使助手卸载不正确")

        self.fresh("重复 DLL 与未知配置不静默覆盖")
        duplicate = self.g / "BepInEx/plugins/AliceGearAssistant.dll"
        put(duplicate, prev)
        snap = tree(self.g)
        self.run("new", "install", 4)
        require(tree(self.g) == snap, "遇到重复 DLL 不应修改")
        duplicate.unlink()
        put(self.g / INI, "??")
        snap = tree(self.g)
        self.run("new", "install", 4)
        require(tree(self.g) == snap, "损坏配置应保留原件")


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
    parser.add_argument("--evidence", type=Path)
    args = parser.parse_args()
    require(os.name == "nt", "安装器验收需要 Windows")
    with tempfile.TemporaryDirectory(prefix="AGA-upgrade-") as tmp:
        matrix = Matrix(Path(tmp).resolve(), args)
        matrix.upgrade()
        matrix.coexist()
        matrix.third_party()
        matrix.repair()
        matrix.shared_files()
        matrix.reverse_handover()
        matrix.integrity()
        matrix.review()
        matrix.concurrency()
        matrix.original_hashes()
        matrix.combined_failures()
        matrix.record_conflicts()
        matrix.retained_locations()
        matrix.user_changes()
        matrix.retention_edges()
        matrix.joint_changes()
        matrix.joint_backups()
        matrix.release_edges()
        matrix.interrupted()
        matrix.recovery_routes()
        matrix.staged_writes()
        matrix.recover_copy()
        matrix.finish()
        matrix.write("result", dict(groups=matrix.scenarios, commands=matrix.count, refusalsUnchanged=matrix.refusals, dlls=matrix.components))
        print(f"通过 {matrix.scenarios} 组，真实安装器命令 {matrix.count} 次")
        print(json.dumps(matrix.hashes, indent=2))


if __name__ == "__main__":
    main()
