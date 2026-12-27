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
    "AliceGear-zhCN-0.1.0-beta.1.zip": "9c9397b387d98388d8fffb3e5e445ddb0ce570036acf84e06dd6e83526898c55",
    "AliceGear-zhCN-0.1.0-beta.2.zip": "266046a24a3ff26b4d5cf42de12c3a3f42e57fb6b0a285bdaf3e2f94ff8ada13",
}
A = Path("BepInEx/plugins/AliceGearAssistant")
Z = A.with_name("AliceGearZhCN")
DLL = A / "AliceGearAssistant.dll"
RECORD = A / "installed.json"
MIRROR = A / "installed.json.recovery"
LOG = Path("BepInEx/LogOutput.log")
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
        self.current = args.version
        self.hist = [k for k in self.apps if k.startswith("A")]

        beta = re.fullmatch(r"(.*-beta\.)(\d+)", self.current)
        if beta and int(beta[2]) > 1:
            require(self.hist[-1] == f"A{beta[1]}{int(beta[2])-1}", "缺少紧邻上一版助手，请按发行顺序补入历史清单")
        if args.zh_candidate:
            require(digest(self.apps[self.zh]) != digest(self.apps[self.last_zh]), "汉化候选和上一版是同一 EXE")
        self.write("packages", {k: {"source": src.name, "sha256": digest(src), "exe": digest(self.apps[k])}
                                for k, src in self.sources.items()})

    def write(self, name, value):
        if self.evidence:
            put(self.evidence / (name + ".json"), json.dumps(value, indent=2, ensure_ascii=False))

    def snapshot(self):
        result = {"files": {str(f): h for f, h in tree(self.g).items()},
                  "local": {str(f): h for f, h in tree(self.local).items()}}
        for name, path in (("assistant", RECORD), ("zh", Z / "installed.json")):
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

    def run(self, key, action="install", expect=0):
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
        before = self.snapshot()
        proc = subprocess.run(cmd, cwd=self.base, stdin=subprocess.DEVNULL, capture_output=True,
                              creationflags=subprocess.CREATE_NO_WINDOW, timeout=45)
        self.count += 1
        output = (proc.stdout + proc.stderr).decode("utf-8-sig", "replace").strip()
        after = self.snapshot()
        if str(LOG) not in before["files"] and str(LOG) in after["files"] and action == "install":
            self.created_log = (key, after["files"][str(LOG)])
        diffs = {f: [before["files"].get(f), after["files"].get(f)] for f in sorted(before["files"].keys() | after["files"].keys())
                 if before["files"].get(f) != after["files"].get(f)}
        self.write(f"{self.scenarios:02d}/{self.count:03d}-{key}-{action}", dict(
            title=self.title, app=key, action=action, expected=expect, exit=proc.returncode, output=output,
            diff=diffs, unchanged=before == after, before=before, after=after))
        require(proc.returncode == expect, f"{key} {action} 退出码 {proc.returncode}，预期 {expect}。{output[:350]}")
        require(tree(self.local) == self.user, "设置或用户历史被改写")
        require(all((self.g / f).is_file() and digest(self.g / f) == h for f, h in self.original.items()), "原有文件改变")
        if expect:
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

    def used(self):
        put(self.g / A / "runtime/results/20261225-01.json", '{"summary":"历史"}')
        put(self.g / "BepInEx/LogOutput.log", "先前日志")
        put(self.g / "BepInEx/config/BepInEx.cfg", "[Logging]\nUnityLogListening = false")
        put(self.g / INI, (self.g / INI).read_bytes() + b"\r\n# keep these preferences\r\n")
        return {f: h for f, h in tree(self.g).items() if f not in (DLL, RECORD)}

    def same(self, before):
        after = tree(self.g)
        diff = [str(f) for f, h in before.items() if after.get(f) != h]
        require(not diff, f"不应更改的文件 {diff}")

    def cleared(self):
        result = tree(self.g)
        # 仅核准这一种无法倒推的旧记录：测试亲眼看到旧安装程序提权生成了日志，
        # 而接手的安装程序没见过初装，不能猜它是否来自用户。逐项留证，绝不放行其它差异。
        if LOG not in self.original and self.created_log and result.get(LOG) == self.created_log[1] and self.created_log[0] != "new":
            self.write(f"{self.scenarios:02d}/legacy-log", {"createdBy": self.created_log[0], "hash": result.pop(LOG)})
        require(result == self.original, f"卸载后存在残留 {set(result) ^ set(self.original)}")

    def upgrade(self):
        for route in [self.hist, [self.hist[0], self.hist[2]], *[[k] for k in self.hist]]:
            self.fresh(" → ".join(route + ["候选"]))
            for i, key in enumerate(route):
                self.run(key)
                if i == 0:
                    keep = self.used()
                self.same(keep)
            prior_record = read(self.g / RECORD)
            previous = self.base / "上版.dll"
            shutil.copyfile(self.g / DLL, previous)
            old = json.loads(self.run("new", "check", 4))
            require(old["plugin"] == "outdated" and old["pluginVersion"] == route[-1][1:], "未识别旧插件")
            self.run("new")
            self.same(keep)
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
            self.run("new", "uninstall")
            # 老清单无法证明这些文件原本归谁，升级后主动保留。
            for f in (Path("BepInEx/config/BepInEx.cfg"), Path("BepInEx/LogOutput.log")):
                if "preserve" not in prior_record or str(f) in prior_record["preserve"]:
                    self.original[f] = keep[f]
            self.cleared()
        require(len(set(self.hashes.values())) == len(self.hashes), "历史包未使用不同的真实插件")

    def coexist(self):
        old, z1, z2 = self.hist[-1], "Z0.1.0-beta.1", self.zh
        # 原始问题必须连续卸载，不在两次卸载间重装，否则会掩盖 Z1 没有移交清单的缺陷。
        self.fresh("Z1 → A3 → 候选助手 → 先卸 Z1 → 再卸候选助手")
        self.run(z1)
        old_pack = (self.g / Z / "zh.pack").read_bytes()
        owned = read(self.g / Z / "installed.json")["Loader"]
        self.run("A0.1.0-beta.3")
        self.run("new")
        require(len(owned) == 22 and read(self.g / RECORD)["legacyZhLoader"] == owned, "未记录汉化原归属")
        self.run(z1, "uninstall")
        self.run("new", "check")
        self.run("new", "uninstall")
        self.cleared()

        for start, target in [(z1, "Z0.1.0-beta.2"), (self.last_zh, z2)]:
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
                        self.run(remove[0], "uninstall")
                        self.run(remove[1], "check")
                        self.run(remove[1], "uninstall")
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
        self.run("new")
        with path.open("rb"):
            snap = tree(self.g)
            self.run("new", "uninstall", 4)
            require(snap == tree(self.g), "交接被锁定时不应删掉任何一方")
        self.run("new", "uninstall")
        updated = read(path)
        require(all(updated[k] == v for k, v in doc.items() if k not in ("Loader", "Backup")), "交接丢失汉化字段")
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
            for initial in ([self.hist[-1], self.last_zh], [self.last_zh, self.hist[-1]]):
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
        self.run(self.hist[-1])
        dll, record = self.g / DLL, self.g / RECORD
        for f in [dll, record]:
            f.rename(str(f) + ".zhcn-old")
            put(Path(str(f) + ".zhcn-new"), b"incomplete")
        self.run("new", "check", 4)
        self.run("new")
        good = tree(self.g)
        require(not any(str(p).endswith((".zhcn-new", ".zhcn-old")) for p in good), "中断遗留未清理")
        for file, damage in [(DLL, None), (DLL, b"corrupt"), (CORE, b"bad"), (PROXY, None),
                             (Path("BepInEx/core/0Harmony.dll"), b"")]:
            if damage is None:
                (self.g / file).unlink()
            else:
                put(self.g / file, damage)
            self.run("new", "check", 4)
            self.run("new")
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
        bak.rename(str(bak) + ".zhcn-new")
        put(self.g / DLL, prev)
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
        matrix.finish()
        matrix.write("result", dict(groups=matrix.scenarios, commands=matrix.count, dlls=matrix.components))
        print(f"通过 {matrix.scenarios} 组，真实安装器命令 {matrix.count} 次")
        print(json.dumps(matrix.hashes, indent=2))


if __name__ == "__main__":
    main()
