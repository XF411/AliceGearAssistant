"""简化安装器的验收：用真实历史包在自己造的假游戏目录里来回装卸，不启动游戏、不开窗口、不联网。

每个用例统一只认三条：
  1. 操作成功；没成功只能是说好的那几种拒绝，而且目录一点没变（占用、杀毒、权限三种例外，松开后重做必须成功）。
  2. 玩家自己的每份内容，结束时都能在游戏目录里找到。
  3. 全卸完以后没有剩下引导；剩了什么，都在提示里说过。

用法见 docs/upgrade.md。用 --only 筛选的结果只供排查，不算发布验收。
"""
import argparse, atexit, concurrent.futures, ctypes, ctypes.wintypes as wt, functools, hashlib, itertools, json, os, random, re, shutil, stat, subprocess, sys, tempfile, threading, time, traceback, zipfile
from pathlib import Path

import gzip
import importlib.util

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tests"))
from upgrade import HISTORY, DEV, DEV_SHA256, OLD_LOADERS

SRC, OLD = {}, {}
HAS_ZN = "--zn" in sys.argv
PARTNERS = ("Z1", "Z2") + (("Zn",) if HAS_ZN else ())
trace = threading.local()
TABLE = ROOT / "src/Launcher/known-files.txt"
A, Z, KEPT = "BepInEx/plugins/AliceGearAssistant/", "BepInEx/plugins/AliceGearZhCN/", "AliceGear-保留"
DLL, REC, INI, PROXY, CORE, CFG, LOG = A + "AliceGearAssistant.dll", A + "installed.json", "doorstop_config.ini", "winhttp.dll", "BepInEx/core/BepInEx.dll", "BepInEx/config/BepInEx.cfg", "BepInEx/LogOutput.log"
CACHE = ["BepInEx/cache/chainloader_typeloader.dat", "BepInEx/cache/harmony_interop_cache.dat"]
RUN = A + "runtime/results/20261227-01.json"
OFF = b"# mine\r\n[General]\r\nenabled=false\r\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\r\n"
OFF_OLD = b"[UnityDoorstop]\r\nenabled=false\r\ntargetAssembly=BepInEx\\core\\BepInEx.Preloader.dll\r\n"
# 允许的拒绝：每种都要写清下一步
REFUSE = {"错放组件": "另一个组件.*移到游戏目录外.*安装", "游戏开着": "游戏还开着。先关掉", "权限": "没有写入权限", "BepInEx 6": "请先卸掉 BepInEx 6", "别的工具": "别的 mod 工具.*卸掉它",
          "写不进去": "(正被别的程序占着|写不进去|磁盘满了|读不了).*再", "杀毒": "不见了.*隔离区.*修复", "汉化未完成": "汉化上次没有完成.*没有改动任何文件.*重试", "链接": "是链接.*换回.*再试一次"}
CASES, TAGS, NEWZH = {}, {}, set()
work = apps = None


def case(name, *tags):
    """登记一个用例。tags 是它对应的复审条目，比如 八-1 指 beta.8 那份报告的第 1 条。"""
    def add(f):
        assert name not in CASES, name
        CASES[name] = f
        for t in tags:
            TAGS.setdefault(t, []).append(name)
        return f
    return add


class Wrong(Exception):
    pass


def need(ok, why):
    if not ok:
        raise Wrong(why)


def sha(data):
    return hashlib.sha256(data).hexdigest()


@functools.lru_cache(None)
def loader(which="new"):
    """官方 BepInEx 包里的文件。"""
    src = OLD.get(which) or ROOT / "lib/BepInEx_win_x64_5.4.23.6.zip"
    with zipfile.ZipFile(src) as z:
        return {n: z.read(n) for n in z.namelist() if not n.endswith("/")}


@functools.lru_cache(None)
def tools():
    """工具放的文件：表里的，加上这次要测的插件、它写给旧 BepInEx 的配置，还有表里没有的汉化新版。"""
    entries = {(l[65:].split(" # ")[0].replace("\\", "/").lower(), l[:64])
               for l in TABLE.read_text("utf-8").splitlines() if l and l[0] != "#"}
    return entries | {(INI.lower(), sha(OFF_OLD.replace(b"false", b"true")))} | NEWZH


def good_zh(g):
    installed = {n.lower():h for n,h in g.tree().items()}
    members = [(n,h) for n,h in NEWZH if n.startswith(Z.lower()) and n.endswith((".pack", ".dll"))]
    return any(n.endswith("/alicegearzhcn.dll") for n,h in members) and all(installed.get(n) == h for n,h in members)


def switched(config):
    return re.sub(rb"(?i)(enabled[ \t]*=[ \t]*)false", rb"\1true", config or b"")


def pe(machine, extra=b""):
    """只有文件头和一个空节的 DLL，冒充别家的代理。不会被加载。"""
    b = bytearray(0x200)
    b[:2], b[0x3C], b[0x40:0x44] = b"MZ", 0x40, b"PE\0\0"
    b[0x44:0x46], b[0x46], b[0x54] = machine.to_bytes(2, "little"), 1, 0xF0
    return bytes(b) + extra


def junction(path):
    # 不跟随联接。Python 3.10 还没有 os.path.isjunction。
    try:
        return os.lstat(path).st_reparse_tag == stat.IO_REPARSE_TAG_MOUNT_POINT
    except FileNotFoundError:
        return False


class Game:
    missing = ()  # 工具补上的组件，“补上的文件”那句的汇总行只能计入这些
    count = itertools.count()
    plugin = None      # 这次要测的插件的哈希

    def __init__(self, folder="游戏 目录 & (1)", root=None):
        self.box = work / f"g{next(self.count)}"
        self.digests, self.placed, self.downloads = {}, set(), {}
        self.generated, self.reported, self.outside = {}, {}, {}
        self.g = root or self.box / folder / "alicegearaegisexe"
        self.mine, self.said, self.log, self.n, self.touched = {}, [], [], 0, False
        for name, data in {"alice_main.exe": b"game", "alice_main_Data/globalgamemanagers": b"game data", "存档/save.dat": b"\1\2\3"}.items():
            self.own(name, data)
        self.base = set(self.tree())

    # ── 目录 ──
    def path(self, name):
        full = str(self.g / name)
        return Path("\\\\?\\" + full) if len(full) > 235 else Path(full)

    def has(self, name):
        return self.path(name).is_file()

    def read(self, name):
        return self.path(name).read_bytes() if self.has(name) else None

    def put(self, name, data):
        p = self.path(name)
        p.parent.mkdir(parents=True, exist_ok=True)
        if p.exists():
            os.chmod(p, stat.S_IWRITE)
        p.write_bytes(data if isinstance(data, bytes) else data.encode())

    def drop(self, *names):
        for n in names:
            if self.has(n):
                self.path(n).unlink()

    def tree(self):
        root = "\\\\?\\" + str(self.g)      # 前缀让长路径也走得通
        out = {}
        for d, dirs, fs in os.walk(root):
            dirs[:] = [n for n in dirs if not junction(os.path.join(d, n))]
            for f in fs:
                p = os.path.join(d, f)
                for i in range(50):
                    try:
                        info = os.stat(p)
                        stamp = (info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns)
                        if p not in self.digests or self.digests[p][0] != stamp:
                            with open(p, "rb") as stream:
                                digest = hashlib.sha256()
                                for block in iter(lambda: stream.read(256 * 1024), b""):
                                    digest.update(block)
                                self.digests[p] = stamp, digest.hexdigest()
                        out[p[len(root) + 1:].replace("\\", "/")] = self.digests[p][1]
                        break
                    except PermissionError:
                        if i == 49:
                            raise
                        time.sleep(0.05)
        return out

    # ── 玩家 ──
    def own(self, name, data):
        """玩家放的文件。他自己盖掉的旧内容不算丢。"""
        data = data if isinstance(data, bytes) else data.encode()
        old = self.read(name)
        if old is not None and self.mine.get(sha(old)) == name:
            del self.mine[sha(old)]
        self.put(name, data)
        self.mine[sha(data)] = name

    def bepinex(self, which="new", *without):
        """玩家自己装的 BepInEx。"""
        for n, d in loader(which).items():
            if n not in without:
                self.own(n, d)

    def play(self, daily=False, change=False):
        """开过一次游戏：引导齐了才会写日志、缓存、设置；日常会留下运行记录。"""
        self.n += 1
        if not self.has(PROXY) or not self.has(CORE):
            return
        for f in (LOG, *CACHE):      # BepInEx 每次启动自己重写，玩家原来那份不算工具弄丢的
            if (old := self.read(f)) is not None and self.mine.get(sha(old)) == f:
                del self.mine[sha(old)]
            self.put(f, f"{f} 第 {self.n} 次启动\r\n")
            self.generated[f] = sha(self.read(f))
        if not self.has(CFG):
            self.put(CFG, "[Logging.Console]\r\nEnabled = false\r\n")
            self.generated[CFG] = sha(self.read(CFG))
        if change:
            self.own(CFG, f"[Logging.Console]\r\nEnabled = true\r\n# 玩家改的 {self.n}\r\n")
        if self.has(DLL):
            self.put(A + "runtime/session.json", '{"port":1,"token":"x"}')
            if daily:
                self.own(A + f"runtime/results/20261227-{self.n:02}.json", json.dumps({"round": self.n}))

    def precious(self):
        """不管是谁放的，凡是不认识的内容都算玩家的；认识的，只要是玩家自己放的也算。新安装器每动一次手，前后都要核对一份不少。"""
        out, names = {}, self.tree()
        for f, h in names.items():
            scrap = f.startswith((REC, Z + "installed.json")) or f.endswith(("session.json", ".tmp", ".zhcn-new", ".aga-new", ".partial")) or ".aga-" in f or f.startswith(".alicegear-zhcn.")
            if f in (INI, INI + ".zhcn-restore") and not scrap:      # 只是把玩家的开关打开了，原件在旁边或者另存里
                scrap = any(b != f and INI in b and self.read(b) != self.read(f) and switched(self.read(b)) == switched(self.read(f)) for b in names)
            # 旧汉化修复代理时会把已由助手创建的默认配置另存。只有本组亲眼见过的同路径工具原件可以去重。
            if f.endswith(".zhcn-backup") and (f[:-12], h) in self.placed and h not in self.mine:
                continue
            if not scrap and ((f.lower(), h) not in tools() or self.mine.get(h) == f):
                out[h] = f
        return out

    def intact(self, before, what):
        now = set(self.tree().values())
        plugin = self.plugin
        lost = [f for h, f in before.items() if h not in now and not (f == DLL and h == plugin)]
        need(not lost, f"{what}弄丢了 {lost}")

    # ── 安装器 ──
    def command(self, key, act, game=None):
        need(self.g.resolve().is_relative_to(work) and act in ("install", "check", "uninstall"), "目录或动作越界")
        need(not game or Path(game).resolve() == self.g.resolve(), "游戏路径不能指向夹具以外")
        exe = apps / key / ("setup.exe" if key[0] == "Z" else "AliceGearAssistant.exe")
        exe = self.downloads.get(key, exe)
        return [str(exe), "--cli", "status" if act == "check" else act, str(self.g)] if key[0] == "Z" else [str(exe), "--" + act, "--game", game or str(self.g)]

    def downloaded(self, key):
        """只给本组的副本加浏览器下载标记。和其他并行用例、原始安装器隔开。"""
        source = Path(self.command(key, "install")[0])
        exe = self.box / "浏览器下载" / source.name
        (exe.parent / "local").mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, exe)
        need(sha(exe.read_bytes()) == sha(source.read_bytes()), "下载样本与实际候选不同")
        Path(str(exe) + ":Zone.Identifier").write_bytes(ZONE)
        self.downloads[key] = exe

    def start(self, key, act, game=None):
        tmp = self.box / "tmp"
        tmp.mkdir(parents=True, exist_ok=True)
        if key in ("N", "Zn"):
            self.touched = True
        trace.launched += 1
        return subprocess.Popen(self.command(key, act, game), cwd=self.box, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                creationflags=subprocess.CREATE_NO_WINDOW, env=dict(os.environ, TEMP=str(tmp), TMP=str(tmp)))

    def run(self, key, act="install", refuse=None, game=None):
        """refuse 是预期的拒绝，不写就必须成功。旧工具不判成败，只记下来。"""
        before = self.tree()
        directories = sorted(str(p.relative_to(self.g)) for p in self.g.rglob("*") if p.is_dir()) if refuse else []
        mine = self.precious() if key in ("N", "Zn") else None
        if key in self.downloads:
            need(Path(str(self.downloads[key]) + ":Zone.Identifier").read_bytes() == ZONE, "运行前缺少下载标记")
        p = self.start(key, act, game)
        out, err = (x.decode("utf-8-sig", "replace").strip() for x in p.communicate(timeout=55))
        text = err if key[0] != "Z" else out + err
        after = self.tree()
        origin = {}
        # 核心已经在的时候，装的几件就是补上的，旧汉化先补的也算。卸载时那句“补上的文件”只数这些
        if act == "install" and p.returncode == 0 and CORE in before:
            self.missing = sorted({f for f, h in after.items() if f.startswith("BepInEx/core/") and before.get(f) != h}.union(self.missing))
        if key in self.downloads:
            exe = self.downloads[key]
            need(Path(str(exe) + ":Zone.Identifier").read_bytes() == ZONE, "下载标记丢失")
            origin = dict(zone=3, executable=sha(exe.read_bytes()))
        if self.missing:
            origin["missing"] = list(self.missing)
        event(self, key, act, p.returncode, before, after, text, expected=refuse, **origin)
        if key in ("N", "Zn") and p.returncode == 0:
            notice_paths(self, text, before, after)
        if act == "check":
            need(before == after, "检查修改了目录")
        self.said.append(text)
        self.log.append(f"[{key} {act}] {p.returncode} {text[:600]}" + (" " + re.sub(r"\\u([0-9a-f]{4})", lambda m: chr(int(m[1], 16)), out)[:300] if key == "N" and act != "uninstall" else ""))
        if key == "Zn":
            if refuse:
                need(p.returncode == 1 and re.search(refuse, text), f"汉化应拒绝并说明{refuse}，实际 {p.returncode} {text}")
                need(before == after and directories == sorted(str(p.relative_to(self.g)) for p in self.g.rglob("*") if p.is_dir()),
                     "汉化拒绝后更改了目录")
                return p.returncode
            need(p.returncode == 0, f"新版汉化操作失败：{self.log[-1]}")
            self.intact(mine, f"[Zn {act}] ")
            if act == "uninstall" and "设置和运行记录已保留" in text:
                # 汉化合并报告运行产物。只确认本组实际生成、卸前卸后及最终均原位原字节的这几项。
                for f, h in self.generated.items():
                    if before.get(f) == h:
                        need(after.get(f) == h, "声称保留但运行产物已改变 " + f)
                        self.reported[f] = h
            if act == "install":
                need(good_zh(self), "游戏中汉化 DLL 与本次候选不符")
            return p.returncode
        if key != "N":
            if not self.touched or key[0] == "A" and act == "uninstall":      # 新安装器还没碰过，或者旧助手卸载时连运行记录一起删，不算新的丢
                now = set(self.tree().values())
                self.mine = {h: n for h, n in self.mine.items() if h in now}
            return p.returncode
        if act == "install" and p.returncode == 0:
            need(sha(self.read(DLL)) == Game.plugin, "装进游戏的 DLL 并非待验收的版本")
            need(json.loads(out)["ok"], "安装报告失败")
            self.placed.update((f, h) for f, h in after.items() if f not in before and (f.lower(), h) in tools())
        self.intact(mine, f"[N {act}] ")
        if refuse:
            need(p.returncode == 4 and re.search(REFUSE[refuse], text, re.S), f"应该因为{refuse}拒绝，实际 {p.returncode} {text}")
            if refuse not in ("写不进去", "杀毒", "权限"):
                need(after == before and directories == sorted(str(p.relative_to(self.g)) for p in self.g.rglob("*") if p.is_dir()), "拒绝了却动了文件")
        else:
            need(p.returncode == 0, f"{act} 没成功 {p.returncode} {text} {out}")
            need(not self.scraps(), f"留下临时文件 {self.scraps()}")
            if act == "install":
                self.bootable()
        return text

    def zh_retry(self, act, name):
        """只处理测试主动放入的两个冲突样本。拒绝时目录须未变，移到夹具外层再重试原操作。"""
        sample, reason = {INI: (b"what is this", r"doorstop_config\.ini"), PROXY: (b"x" * 99, r"winhttp\.dll")}[name]
        need(self.read(name) == sample, "冲突不是本组主动放入的样本 " + name)
        self.run("Zn", act, refuse=reason)
        before = self.tree()
        saved = self.box / f"冲突件-{len(self.outside)}-{name}"
        need(not saved.exists(), "冲突件会被覆盖")
        self.path(name).rename(saved)
        self.outside[saved] = (name, sample)
        if self.mine.get(sha(sample)) == name:
            del self.mine[sha(sample)]
        need(saved.read_bytes() == sample, "移开时损坏了样本")
        event(self, "player", "follow-notice", 0, before, self.tree(), "按提示在目录外单独保存冲突样本后重试 " + name,
              outside={name:sha(saved.read_bytes())})
        self.run("Zn", act)
        self.check_outside()

    def check_outside(self):
        for saved, (name, sample) in self.outside.items():
            need(saved.read_bytes() == sample, "重试后移开的原件已经改变 " + name)
            now = self.tree()
            event(self, "player", "follow-notice", 0, now, now, "复核目录外原件 " + name, outside={name:sha(saved.read_bytes())})

    def scraps(self):
        return [f for f in self.tree() if not f.startswith(KEPT + "/") and f.endswith(".aga-new")]

    def bootable(self, plugin=DLL):
        """引导真能把插件带起来：winhttp.dll、配置、预加载器是同一代，配置开着，插件是新的。"""
        proxy, config = self.read(PROXY) or b"", (self.read(INI) or b"").decode("latin1")
        old = b"Doorstop" not in (self.read("BepInEx/core/BepInEx.Preloader.dll") or b"Doorstop")
        section, key = ("UnityDoorstop", "targetAssembly") if old else ("General", "target_assembly")
        need(key.encode("utf-16-le") in proxy, f"winhttp.dll 和预加载器不是一代（{'旧' if old else '新'}）")
        values, now = {}, None
        for line in config.lstrip("\xef\xbb\xbf").splitlines():
            if m := re.match(r"\s*\[(.+?)\]", line):
                now = m[1]
            elif now == section and (m := re.match(r"\s*(\w+)\s*=\s*(.*?)\s*$", line)):
                values.setdefault(m[1].lower(), m[2])
        need(values.get(key.lower(), "").strip('"').replace("\\", "/").lower().removeprefix("./") == "bepinex/core/bepinex.preloader.dll" and values.get("enabled", "true").lower() == "true", f"配置没打开或指错了 {config}")
        need(all(self.read("BepInEx/core/" + n) for n in ("0Harmony.dll", "BepInEx.dll", "BepInEx.Preloader.dll", "Mono.Cecil.dll", "MonoMod.Utils.dll", "HarmonyXInterop.dll")), "引导缺文件")
        need(self.has(plugin), "插件没装上 " + plugin)
        need(all(self.read(n) for n in loader() if n.endswith(".dll")), "引导组件不完整")

    # ── 结论 ──
    def kept(self):
        """玩家的内容一份不少。"""
        now = set(self.tree().values())
        lost = [n for h, n in self.mine.items() if h not in now]
        need(not lost, f"玩家的内容不见了：{lost}")

    def done(self, clean=True):
        """两款都卸完：引导不剩（玩家自己的除外），剩下的都说过。"""
        self.kept()
        now, said = self.tree(), "\n".join(self.said).replace("\\", "/")
        left = [f for f, h in now.items() if f not in self.base and self.mine.get(h) != f]
        if clean:
            need(not any(f in (PROXY, CORE) for f in left), f"引导还在 {left}")
        stays = "留着没动" in said and not clean      # 引导还有人用，或者是玩家自己的
        used_elsewhere = any(t in said for t in ("还有其他插件在使用 BepInEx，已保留引导", "还有别的插件在用 BepInEx，已保留引导")) and not clean and any(
            p.lower().endswith(".dll") and p.startswith("BepInEx/plugins/") and self.mine.get(h) == p
            for p, h in now.items())
        def told(f):
            return self.reported.get(f) == now[f] or used_elsewhere and f in loader() or f in said or f.rpartition("/")[0] + "（" in said or f.endswith(".zhcn-backup") and ".zhcn-backup" in said and told(f[:-12])
        silent = [f for f in left if not (f.startswith(KEPT) and KEPT in said or told(f) or stays and (f.startswith("BepInEx/") or f in loader()))]
        need(not silent, f"剩了没说的 {silent}")
        need(not self.scraps(), f"留下临时文件 {self.scraps()}")
        return left

    def back(self, *names):
        """玩家原来的文件都回到原位。"""
        for h, n in self.mine.items():
            if (not names or n in names) and not n.startswith((A, "BepInEx/config", "BepInEx/cache", LOG)):
                need(self.has(n) and sha(self.read(n)) == h, f"没放回原位 {n}")


# ── 占用文件 ──
k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.CreateFileW.restype, k32.CreateFileW.argtypes = wt.HANDLE, [wt.LPCWSTR, wt.DWORD, wt.DWORD, ctypes.c_void_p, wt.DWORD, wt.DWORD, wt.HANDLE]
k32.CloseHandle.argtypes = [wt.HANDLE]
BAD = wt.HANDLE(-1).value


class Hold:
    """占住一个文件；还没有就等它出现。share：0 谁也不许碰，1 只许读。"""
    def __init__(self, path, share=1, secs=None):
        self.path, self.share, self.secs, self.h, self.stop = str(path), share, secs, None, False
        self.t = threading.Thread(target=self.go, daemon=True)
        self.t.start()

    def go(self):
        while not self.stop:
            h = k32.CreateFileW(self.path, 0x80000000, self.share, None, 3, 0, None)
            if h not in (None, BAD):
                self.h, end = h, time.time() + (self.secs or 1e9)
                while not self.stop and time.time() < end:
                    time.sleep(0.01)
                k32.CloseHandle(h)
                return

    def end(self):
        self.stop = True
        self.t.join()
        return self.h is not None


def kill(g, key, act, rnd, when=None):
    """动手以后随机一刻结束进程，返回是不是真停在半路。when 是盯着出现或消失的文件。"""
    old_files = g.tree()
    before = snapshot(g)
    mine = g.precious() if key in ("N", "Zn") else {}
    p = g.start(key, act)
    hit = False
    delay = rnd.random() ** 2 * 0.45 if rnd else 0
    deadline = time.monotonic() + 85
    while p.poll() is None:
        if time.monotonic() > deadline:
            p.kill(), p.wait()
            raise Wrong("中断用例超时")
        try:
            now = when(g) if when else snapshot(g) != before
        except PermissionError:      # 正好在换
            continue
        if now:
            time.sleep(delay if not when else 0)
            hit = p.poll() is None
            p.kill()
            break
    p.wait()
    p.stdout.close(), p.stderr.close()
    event(g, key, act, p.returncode, old_files, g.tree(), "强制结束" if hit else "提前做完", forced=hit)
    g.intact(mine, f"[{key} {act}] 中断")
    g.log.append(f"[{key} {act}] 动手 {delay * 1000:.0f} 毫秒后结束，{'停在半路' if hit else '已经做完'}")
    return hit


def snapshot(g):
    """便宜的变化探测：几个文件夹里有哪些名字。"""
    out = []
    for d in ("", "BepInEx", "BepInEx/core", A, Z, KEPT):
        try:
            out.append(sorted(os.listdir(g.g / d)))
        except OSError:
            out.append(None)
    return out


# ───────────── 用例 ─────────────

@case("全新 装卸")
def _():
    g = Game()
    g.run("N"), g.run("N"), g.run("N", "check"), g.run("N", "uninstall")
    need(not g.done() and not (g.g / "BepInEx").exists(), f"没开过游戏应该一点不剩 {g.done()}")
    g.run("N", "uninstall")
    g.run("N"), g.play(), g.run("N", "uninstall"), g.done()


@case("全新 玩过再卸", "四-一般5", "八-13")
def _():
    g = Game()
    g.run("N"), g.play(True), g.play(True, True), g.run("N"), g.play(True)
    text = g.run("N", "uninstall")
    left = g.done()
    need(set(left) <= {LOG, *CACHE, CFG} | {f for f in left if f.startswith(KEPT)}, left)
    need(all(f.replace("/", "\\") in text for f in (LOG, CFG)), "没说清留下了什么")
    need(g.has(CFG) and "玩家改的" in g.read(CFG).decode(), "设置应该留着玩家现在这份")
    g.run("N"), need("玩家改的" in g.read(CFG).decode(), "重装后设置没接上")
    g.run("N", "uninstall"), g.done()


@case("路径 很长、带空格和中文", "八-0长路径")
def _():
    for n in (120, 150, 185, 220):
        g = Game("长" * (n - len(str(work)) - 40) + " 空格")
        g.own(INI, OFF)
        g.run("N"), g.run("N", "check"), g.play(True, True), g.run("N"), g.run("N", "uninstall"), g.done(), g.back()


@case("路径 尾部反斜杠", "四-一般2")
def _():
    g = Game()
    g.run("N", game=str(g.g) + "\\"), g.run("N", "uninstall", game=str(g.g) + "/")
    need(not g.done(), "没卸干净")


for a in [f"A{i}" for i in range(1, 9)] + ["Adev"]:
    @case(f"升级 {a}", *(["四-一般9", "七-17"] if a == "Adev" else []))
    def _(a=a):
        for own, direct in itertools.product((None, OFF, OFF_OLD), (False, True)):
            g = Game()
            if own:
                g.own(INI, own)
            g.run(a), g.play(True, True), g.play(True)
            if not direct:
                g.run("N"), g.play(True, True)
            g.run("N", "uninstall"), g.done(), need("说不准" not in "".join(g.said), "正常升级不该说分不清")
            if own:
                g.back(INI)


def own_none(g): pass
def own_off(g): g.own(INI, OFF)
def own_four(g): [g.own(f, f"玩家原来的 {f}") for f in (CFG, LOG, *CACHE)]


for z, own in itertools.product(PARTNERS, (own_none, own_off, own_four)):
    name = {own_none: "干净", own_off: "有自己的配置", own_four: "原来就有设置和日志"}[own]
    @case(f"和汉化 {z} {name}", "八-3", *(["四-阻塞1"] if own is own_four and z != "Zn" else []), *(["四-一般8"] if own is own_off else []))
    def _(z=z, own=own):
        for a, zfirst, afirst_out, still in itertools.product((None, "A3", "A8"), (True, False), (True, False), (False, True) if own is own_four else (False,)):
            g = Game()
            own(g)
            if still:      # 从头到尾没开过游戏，原来的四份都得在
                g.play = lambda *a, **k: None
            order = [z, a or "N"] if zfirst else [a or "N", z]
            for k in order:
                g.run(k), g.play(True, True)
            if a:
                g.run("N"), g.play(True)
            four = {g.read(f) for f in (CFG,) if g.has(f)}
            if afirst_out:
                g.run("N", "uninstall")
                need(g.has(PROXY) and g.has(CORE), "汉化还在用，引导却没了")
                g.play(change=True) if z == "Zn" else g.play()      # beta.1、beta.2 会删设置，玩家之后再改的它自己负责
                need(g.run(z, "uninstall") == 0, g.log[-1])
            else:
                rc = g.run(z, "uninstall")
                need(rc == 0, g.log[-1])
                g.play(True, True), g.run("N", "uninstall")
            try:
                g.done(), need("说不准" not in "".join(g.said), "正常装卸不该说分不清")
                if own is own_off:
                    g.back(INI)
                need(own is own_four or not g.has(PROXY), "引导没收走")
            except Wrong as e:
                raise Wrong(f"先装{order[0]} 从{a}升级 先卸{'助手' if afirst_out else '汉化'}：{e}\n" + "\n".join(g.log))
            finally:
                shutil.rmtree(g.box, True)


@case("和汉化 中途升级汉化", "四-严重3")
def _():
    for path, first in itertools.product((("Z1", "N", "Z2"), ("Z1", "A3", "Z2", "N"), ("Z1", "A3", "Z1-", "Z2", "N"), ("Z1", "N", "Z1-", "Z2", "N"), ("Z1", "N", "Z1-", "Zn"), ("N", "Z1", "Z2", "Zn"), ("A3", "Z1", "N", "Zn")), ("N", "Z")):
        if "Zn" in path and not HAS_ZN:
            continue
        g = Game()
        for step in path:
            rc = g.run(step.rstrip("-"), "uninstall" if step.endswith("-") else "install")
            need(rc == 0 or not isinstance(rc, int), f"{path} {g.log[-1]}")
            g.play(True)
        z = [s for s in path if s[0] == "Z" and not s.endswith("-")][-1]
        for k in ("N", z) if first == "N" else (z, "N"):
            rc = g.run(k, "uninstall")
            need(rc == 0 or not isinstance(rc, int), f"{path} {first} {g.log[-1]}")
            g.play()
        try:
            # A3 装在汉化后面时没记引导是谁装的，汉化先走了就分不出来，只能留着并说明
            g.done(clean="A3" not in path or "Z1-" not in path)
        except Wrong as e:
            raise Wrong(f"{path} 先卸{first}：{e}\n" + "\n".join(g.log))


@case("和汉化 Z2 修过引导", "七-4", "八-9")
def _():
    for z, first in itertools.product(PARTNERS, ("N", "Z")):
        g = Game()
        g.run("N"), g.play(), g.run(z), g.play(), g.drop(PROXY)
        rc = g.run(z)
        if rc:      # 汉化 beta.3 让玩家先修助手，照做
            g.run("N"), need(g.run(z) == 0, g.log[-1])
        g.own(INI, (g.read(INI) or b"") + b"\r\n# note\r\n"), g.play()
        for k in ("N", z) if first == "N" else (z, "N"):
            rc = g.run(k, "uninstall")
            need(rc == 0 or not isinstance(rc, int), g.log[-1])
            if k != "N":
                g.run("N") if first != "N" else None
        g.done()


@case("误用旧安装器", "八-9", "四-存疑1")
def _():
    g = Game()
    g.run("N"), g.play(True), g.run("A3"), g.drop(DLL)
    g.run("N"), g.run("A3"), g.run("N", "uninstall"), g.done()
    g = Game()
    g.run("N"), g.play(True), g.run("A3", "uninstall"), g.run("N"), g.play(True), g.run("N", "uninstall"), g.done()
    g = Game()
    g.run("Z1"), g.run("N"), g.play(True), g.run("A3", "uninstall"), g.play(), g.run("N"), g.run("N", "uninstall"), need(g.run("Z1", "uninstall") == 0, g.log[-1]), g.done()


@case("旧版卸到一半，插件被占着", "七-5", "四-严重2")
def _():
    for a, own, act in itertools.product(("A1", "A2", "A3"), (None, OFF, OFF_OLD), ("install", "uninstall")):
        g = Game()
        if own:
            g.own(INI, own)
        g.run(a), g.play(True)
        h = Hold(g.path(DLL))
        time.sleep(0.05)
        need(g.run(a, "uninstall") != 0, "没停在半路"), h.end()
        g.run("N"), g.play(True) if act == "install" else None
        text = g.run("N", "uninstall")
        g.done()
        if own:
            g.back(INI), need("没放回去" not in text, f"明明在原位 {text}")


@case("汉化备份过配置，玩家又关掉", "四-一般7", "七-17")
def _():
    for z, first in itertools.product(PARTNERS, ("N", "Z")):
        g = Game()
        g.own(INI, OFF), g.run(z), g.play(), g.put(INI, OFF)
        g.run("N"), g.play(True)
        for k in ("N", z) if first == "N" else (z, "N"):
            rc = g.run(k, "uninstall")
            need(rc == 0 or not isinstance(rc, int), g.log[-1])
        g.done(), g.back(INI)


@case("和汉化 坏了一样再处理", "七-10", "七-9", "八-8", "四-一般6")
def _():
    for z in PARTNERS:
        g = Game()      # 汉化 DLL 被删
        g.run(z), g.play(), g.run("N"), g.play(True), g.drop(Z + "AliceGearZhCN.dll")
        g.run("N"), g.run("N", "uninstall"), g.kept()
        need(g.run(z) == 0 and g.run(z, "uninstall") == 0, g.log[-1])
        g.done()
        for f, data in (("BepInEx/core/0Harmony20.dll", b""), ("changelog.txt", b"player's"), (PROXY, b"MZ"), (CORE, b"broken")):
            g = Game()      # 汉化先装，卸掉以后引导坏了一个
            g.run(z), g.play(), g.run("N"), g.play(), need(g.run(z, "uninstall") == 0, g.log[-1]), g.own(f, data)
            g.run("N"), g.play(True), g.run("N", "uninstall")
            left = g.done()
            need(not g.has(PROXY) and not g.has(CORE), left)


@case("汉化的日志备份、设置备份留着", "七-8", "七-9", "七-11", "八-7", "七-3")
def _():
    for z in ("Z1", "Z2"):
        for extra in ([CFG], [LOG, *CACHE], [CFG, LOG, *CACHE]):
            g = Game()
            for f in extra:
                g.own(f + ".zhcn-backup", f"更早留下的 {f}")
            g.run(z), g.play(change=True), g.run("N"), g.play(True, True), g.run("N"), g.run("N", "uninstall")
            g.play(), need(g.run(z, "uninstall") == 0, g.log[-1]), g.done()
        g = Game()      # beta.8 走过一轮留下的
        g.run(z), g.play(), g.run("A8"), g.play(True), g.run("A8", "uninstall"), g.play(change=True), g.run("A8"), g.play(True)
        g.drop(LOG + ".zhcn-backup", CACHE[0] + ".zhcn-backup")
        g.run("N"), g.play(True, True), g.run("N", "uninstall"), need(g.run(z, "uninstall") == 0, g.log[-1]), g.done()


@case("改过设置后重装", "七-11", "七-15", "八-13")
def _():
    g = Game()
    g.run("Z1"), g.play()
    for i in range(3):
        g.run("N"), g.play(True, i == 1), g.run("N", "uninstall"), g.play(change=i == 0)
    need(g.run("Z1", "uninstall") == 0, g.log[-1])
    need("玩家改的" in "".join(g.read(f).decode("utf-8", "replace") for f in g.tree() if f.endswith("BepInEx.cfg")), "设置没留下")


# ── 玩家自己的 BepInEx ──
SETUPS = {
    "5.4.21 能用": lambda g: g.bepinex("x64"),
    "5.4.21 关着": lambda g: (g.bepinex("x64"), g.own(INI, loader("x64")[INI].replace(b"enabled=true", b"enabled=false"))),
    "5.4.21 缺配置": lambda g: g.bepinex("x64", INI),
    "5.4.21 配置是空的": lambda g: (g.bepinex("x64", INI), g.own(INI, b"")),
    "5.4.21 配置是新写法": lambda g: (g.bepinex("x64"), g.own(INI, OFF)),
    "5.4.21 缺 winhttp": lambda g: g.bepinex("x64", PROXY),
    "5.4.21 缺一个组件": lambda g: g.bepinex("x64", "BepInEx/core/MonoMod.Utils.dll"),
    "5.4.21 只剩根目录两个": lambda g: [g.own(f, loader("x64")[f]) for f in (INI, PROXY)],
    "5.4.23.6 能用": lambda g: g.bepinex(),
    "5.4.23.6 关着": lambda g: (g.bepinex(), g.own(INI, OFF)),
    "5.4.23.6 缺 winhttp、旧配置": lambda g: (g.bepinex("new", PROXY), g.own(INI, OFF_OLD)),
    "5.4.23.6 换过组件": lambda g: (g.bepinex(), g.own("BepInEx/core/0Harmony.dll", loader()["BepInEx/core/0Harmony.dll"] + b"newer")),
    "只有关着的配置": lambda g: g.own(INI, OFF),
    "只有旧写法的配置": lambda g: g.own(INI, OFF_OLD),
    "配置带 BOM 和别的节": lambda g: (g.bepinex(), g.own(INI, b"\xef\xbb\xbf[General]\r\ntarget_assembly = BepInEx/core/BepInEx.Preloader.dll\r\nenabled = false\r\n[Mine]\r\nenabled = false\r\n# \xd6\xd0\xce\xc4\r\n")),
    "配置没写 enabled": lambda g: (g.bepinex(), g.own(INI, b"[General]\r\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\r\n# mine")),
    "配置写坏了": lambda g: (g.bepinex(), g.own(INI, b"what is this")),
}
for title, prepare in SETUPS.items():
    @case(f"玩家的 BepInEx：{title}", *{"5.4.21 缺配置": ["四-严重5"], "5.4.21 配置是空的": ["四-严重5"], "配置没写 enabled": ["四-严重4"], "配置写坏了": ["四-严重4"], "5.4.23.6 换过组件": ["七-12"], "5.4.21 能用": ["七-12"]}.get(title, []))
    def _(prepare=prepare, title=title):
        for other, via in itertools.product((False, True), (None, "A3", "A8", *PARTNERS)):
            g = Game()
            prepare(g)
            if other:
                g.own("BepInEx/plugins/Other/other.dll", "别的插件")
            original = {f: h for f, h in g.tree().items() if g.mine.get(h) == f}
            if via == "Zn" and title == "配置写坏了":
                g.run(via, refuse=r"doorstop_config\.ini")
                # 按提示移开冲突件，单独保留并逐字节检查原件，再用同一候选重试。
                saved = g.box / "原门配置"
                before = g.tree()
                shutil.move(g.path(INI), saved)
                event(g, "player", "follow-notice", 0, before, g.tree(), "按提示把损坏的启动配置留到游戏目录外，再重试同一操作",
                      outside={INI: sha(saved.read_bytes())})
                need(sha(saved.read_bytes()) == original.pop(INI), "移走前配置已变")
                g.mine.pop(sha(saved.read_bytes()))
            if via and g.run(via):
                shutil.rmtree(g.box, True)
                continue      # 旧工具自己不肯装，这条路走不到
            from_a3 = title == "配置带 BOM 和别的节" and via == "A3"
            if from_a3:
                # 旧版去掉 BOM，按 UTF-8 读写整份并改动了别的节。固定旧版实际输出，不能用任意修改冒充。
                need(original[INI] == "b46e9f1e5406b21448cf233c5658270b322460be30373a39f0616cc506ec34f2" and sha(g.read(INI)) == "442a598019a111ff612804d2f114280a20ee37df26a875c65be71e0e275efea6",
                     "未复现原 beta.3 写入的配置")
                written = g.read(INI)
            # 已发布的 beta.3 自己先吞掉空配置，按旧操作前后树单独存证。没有这个实物证据就不能减免。
            if via == "A3" and original.get(INI) == sha(b"") and sha(b"") not in g.tree().values():
                need(g.has(INI) and g.read(INI) != b"" and not g.has(INI + ".zhcn-backup"), "旧版丢件现场不符")
                event(g, via, "legacy-loss", 0, original, g.tree(), "旧助手接手空启动配置时已覆盖，发生在新版首次运行之前", path=INI)
                del original[INI]
            g.play()
            g.run("N")
            if not via and "能用" in title:
                need(all(g.tree().get(f) == h for f, h in original.items()), "能用的 BepInEx 被动了")
            g.play(True), g.run("N"), g.run("N", "uninstall")
            need(via or "能用" not in title or "保留了现在的" not in g.said[-1], "没动过的 BepInEx 不用提它的配置 " + g.said[-1])
            if via and via[0] == "Z":
                need(g.run(via, "uninstall") == 0, g.log[-1])
            try:
                if other and via in ("Z1", "Z2"):      # 别的插件还在时，旧汉化自己就不放回备份、也不说
                    g.base |= {INI + ".zhcn-backup", PROXY + ".zhcn-backup"}
                g.done(clean=False)
                now = g.tree()
                if via == "Zn" and title == "配置写坏了":
                    need(saved.read_bytes() == b"what is this", "移开的原件变了")
                    event(g, "player", "follow-notice", 0, now, now, "重试后核对目录外原件", outside={INI: sha(saved.read_bytes())})
                # 能确认归属时恢复原件。无法区分换代或旧版改写时，按两条提示分别核对现件和原件。
                moved = [f for f, h in original.items() if now.get(f) != h]
                if (from_a3 or via in (None, "A3") and title in ("5.4.23.6 缺 winhttp、旧配置", "配置写坏了")):
                    wanted = written if from_a3 else loader()[INI]
                    need(moved == [INI] and g.read(INI) == wanted and reported_backup(g, g.said[-1])
                         and sha(g.read(INI + ".zhcn-backup")) == original[INI], "未按提示分别保留现件和原配置")
                elif other and moved:
                    need(all(f in (INI, PROXY) or f.startswith("BepInEx/core") for f in moved) and (via or all(sha(g.read(f + ".zhcn-backup") or b"") == original[f] for f in moved) and ".zhcn-backup" in g.said[-1]), f"没放回也没说 {moved}")
                elif not via or via == "A3":
                    need(not moved, f"没放回原位 {moved}")
            except Wrong as e:
                raise Wrong(f"别的插件 {other} 经过 {via}：{e}\n" + "\n".join(g.log))
            finally:
                shutil.rmtree(g.box, True)


@case("手装的插件", "七-5手装", "八-4手装")
def _():
    t = Game()
    t.run("A2")
    released = t.read(DLL)
    for name, data in (("发布过的", released), ("自己编译的", released + b"mine")):
        for flat in (False, True):
            g = Game()
            g.bepinex("x64")
            where = "BepInEx/plugins/AliceGearAssistant.dll" if flat else DLL
            g.put(where, data) if data == released else g.own(where, data)
            g.run("N"), need(not flat or not g.has(where), "散落的那份还在抢着加载"), g.play(True), g.run("N", "uninstall"), g.done(clean=False), g.back(PROXY, INI, CORE)
    g = Game()      # beta.8 替手装插件留过备份，备份又丢了
    g.bepinex("x64"), g.put(DLL, released), g.run("A8"), g.play(), g.drop(DLL + ".zhcn-backup")
    g.run("N"), g.run("N", "uninstall"), g.done(clean=False), g.back(PROXY, INI, CORE)
    g = Game()
    g.bepinex("x64"), g.own(DLL, released + b"mine"), g.run("A8"), g.play(), g.run("N"), g.run("N", "uninstall"), g.done(clean=False)
    need(not any(f.startswith(A) for f in g.tree()), "插件文件夹没清空")


@case("别的插件", "八-6", "四-一般4")
def _():
    other = "BepInEx/plugins/Other/other.dll"
    for place in (other, "BepInEx/patchers/patch.dll", A + "someone.dll"):
        for route in ("N+ o N-", "o N+ N-", "Z1 o N+ Z1- N-", "Zn o N+ Zn- N-", "Z1 N+ o N- Z1-", "Z2 N+ o Z2- N-", "A3 o N+ N-"):
            if "Zn" in route and not HAS_ZN:
                continue
            g = Game()
            for step in route.split():
                if step == "o":
                    g.own(place, "别的插件")
                else:
                    rc = g.run(step.rstrip("+-"), "uninstall" if step.endswith("-") else "install")
                    need(rc == 0 or not isinstance(rc, int), f"{route} {g.log[-1]}")
                g.play(True)
            need(g.has(place) and g.has(PROXY) and g.has(CORE) and g.has(INI), f"{route} 别的插件失去了引导\n" + "\n".join(g.log))
            g.kept()
    g = Game()      # 原来关着，装助手后又加了别的插件
    g.own(INI, OFF_OLD), g.run("N"), g.play(), g.own(other, "x")
    text = g.run("N", "uninstall")
    need(INI in text and ".zhcn-backup" in text and g.read(INI + ".zhcn-backup") == OFF_OLD and other.replace("/", "\\") in text, text)
    g.kept()


# ── 记录 ──
BREAK = {"丢失": lambda b: None, "为空": lambda b: b"", "全零": lambda b: b"\0" * len(b), "截断": lambda b: b[:len(b) // 2], "空对象": lambda b: b"{}"}
for how, change in BREAK.items():
    @case(f"安装记录{how}", "八-5", "七-6", "四-严重2", "四-一般3")
    def _(change=change):
        for start, act, which, own in itertools.product(("A1", "A3", "A8", "N"), ("install", "uninstall"), ("主", "副", "都"), (False, True)):
            if start in ("A1", "A3") and which != "主":
                continue
            g = Game()
            if own:
                g.own(INI, OFF)
            g.run(start), g.play(True, True)
            for n in {"主": [REC], "副": [REC + ".recovery"], "都": [REC, REC + ".recovery"]}[which]:
                b = change(g.read(n))
                g.drop(n) if b is None else g.put(n, b)
            for _ in range(2 if act == "install" else 1):
                g.run("N") if act == "install" else None
            g.play(True)
            text = g.run("N", "uninstall")
            try:
                unknown = which != "副" and (which == "都" or start in ("A1", "A3"))
                g.done(clean=not unknown)
                need(not g.has(PROXY) or "留着没动" in text, text)
                if own:
                    need(g.read(INI) == OFF or g.read(INI + ".zhcn-backup") == OFF and INI + ".zhcn-backup" in text
                         or any(f.startswith(KEPT) and g.read(f) == OFF for f in g.tree()), "找不到原配置")
            except Wrong as e:
                raise Wrong(f"{start} {act} {which} 自己的配置 {own}：{e}\n" + "\n".join(g.log))
            finally:
                shutil.rmtree(g.box, True)


@case("安装记录来自别处", "八-5")
def _():
    def record(prepare, key):
        t = Game()
        prepare(t), t.run(key), t.play()
        return {n: t.read(n) for n in (REC, REC + ".recovery")}
    variants = {"干净": own_none, "有配置": own_off, "玩家的 5.4.21": SETUPS["5.4.21 能用"], "玩家的 5.4.21 关着": SETUPS["5.4.21 关着"], "玩家的 5.4.23.6": SETUPS["5.4.23.6 能用"]}
    records = {(n, k): record(p, k) for n, p in variants.items() for k in ("A3", "N")}
    for (theirs, key), rec in records.items():
        for here, prepare in variants.items():
            for again in (True, False):
                g = Game()
                prepare(g), g.run("N"), g.play(True)
                for n, b in rec.items():
                    g.drop(n) if b is None else g.put(n, b)
                g.run("N") if again else None
                g.run("N", "uninstall")
                try:
                    g.done(clean=False)
                    if here == "有配置" or "5.4." in here:
                        g.back()
                except Wrong as e:
                    raise Wrong(f"记录来自{theirs}/{key}，这里{here}，重装 {again}：{e}\n" + "\n".join(g.log))
                finally:
                    shutil.rmtree(g.box, True)


@case("汉化的记录坏了", "八-9")
def _():
    for z, change, which in itertools.product(PARTNERS, BREAK.values(), ("主", "都")):
        g = Game()
        g.run(z), g.play(), g.run("N"), g.play(True)
        for n in (Z + "installed.json",) + ((Z + "installed.json.recovery",) if which == "都" else ()):
            if g.has(n):
                b = change(g.read(n))
                g.drop(n) if b is None else g.put(n, b)
        g.run("N"), g.run("N", "uninstall"), g.kept(), need(g.has(PROXY), "汉化还在用")


# ── 备份 ──
for title, p in {"关着的配置": own_off, "旧写法的配置": lambda g: g.own(INI, OFF_OLD), "5.4.21 配置是空的": SETUPS["5.4.21 配置是空的"], "5.4.21 缺 winhttp": SETUPS["5.4.21 缺 winhttp"], "只剩根目录两个": SETUPS["5.4.21 只剩根目录两个"]}.items():
    @case(f"备份丢失或被盖 {title}", "八-4", "四-一般7", "四-一般8")
    def _(title=title, p=p):
        for start, how, again in itertools.product(("A1", "A3", "A8", "N"), ("删", "空", "别的内容"), (True, False)):
            g = Game()
            p(g), g.run(start), g.play(True, True)
            if start != "N":      # 旧版没有另存，新版接手时会补上
                g.run("N")
            baks = [f for f in g.tree() if f.endswith(".zhcn-backup")]
            for b in baks:
                g.drop(b) if how == "删" else g.put(b, b"" if how == "空" else b"[General]\r\nwhat=1\r\n")
            g.run("N") if again else None
            text = g.run("N", "uninstall")
            try:
                g.kept()
                if how == "删" and baks and not again and start == "N":
                    need(any(b[:-12] in text.replace("\\", "/") for b in baks) or not [h for h, n in g.mine.items() if n + ".zhcn-backup" in baks and sha(g.read(n) or b"") != h], "备份没了，既没从另存补回来也没说")
                need(not any(f in (PROXY, CORE) and g.mine.get(h) != f for f, h in g.tree().items()) or "5.4.21" in title, "引导没删")
            except Wrong as e:
                raise Wrong(f"{title} {start} {how} 重装 {again}：{e}\n" + "\n".join(g.log))
            finally:
                shutil.rmtree(g.box, True)


@case("备份 被旧汉化盖掉", "八-4")
def _():
    for start, z in itertools.product(("N", "A3", "A8"), ("Z1", "Z2")):
        g = Game()
        g.own(INI, OFF), g.run(start), g.play(), g.run("N"), g.drop(PROXY), need(g.run(z) == 0, g.log[-1]), g.play()
        g.run("N"), g.play(True), need(g.run(z, "uninstall") == 0, g.log[-1]), g.run("N", "uninstall")
        g.done()


@case("重装游戏只搬 BepInEx 文件夹", "八-4", "八-10")
def _():
    for own, start in itertools.product((False, True), ("A3", "A8", "N")):
        g = Game()
        if own:
            g.own(INI, OFF)
        g.run(start), g.play(True, True)
        h = Game()
        shutil.copytree(g.g / "BepInEx", h.g / "BepInEx")
        def finish(h, again):
            initial = {f: h.read(f) for f in loader() if h.has(f)}
            if again:
                h.run("N"), h.play(True)
            notice = h.run("N", "uninstall")
            if start == "N":
                need("留着没动" in notice and all(h.read(f) == data for f, data in initial.items()), "异地清单认领或改写了原有引导")
                need(not h.has(PROXY) and not h.has(INI), "补过的启动文件没收回")
            h.done(clean=start != "N")
        finish(h, False)
        h = Game()
        shutil.copytree(g.g / "BepInEx", h.g / "BepInEx")
        finish(h, True)
        shutil.rmtree(g.g / "BepInEx")      # 反过来：手删 BepInEx，根目录四个还在
        g.mine = {k: v for k, v in g.mine.items() if not v.startswith("BepInEx")}
        g.run("N"), g.play(True), g.run("N", "uninstall"), g.done()
        need(not g.has(PROXY) and not g.has("changelog.txt") and not g.has(".doorstop_version"), "根目录没清干净")


def notice_groups(g, line, text, before, after, shown):
    """按整夹或同一层列出的数量读回每个位置。归组不能掩盖目录外文件或原件被换掉。"""
    history = re.fullmatch(r"原来的运行记录（(\d+) 份）另存到了 (.+)", line)
    regular = re.fullmatch(r"(?:原来的 (.+) 另存到了 |保留了现在的 |放回了安装前的 )?(.+)（(\d+) 个文件）", line)
    if not history and not regular:
        return False
    if history:
        count, path, source = int(history[1]), Path(history[2]), A+"runtime/results"
    else:
        count, path = int(regular[3]), Path(regular[2])
        source = regular[1].replace("\\", "/") if regular[1] else None
        need(count > 5, "五件以内必须逐一提示 " + line)
    need(path.is_absolute() and path.is_relative_to(g.g) and ".." not in path.parts, "提示的文件夹不在游戏目录 " + line)
    folder = path.relative_to(g.g).as_posix()
    # 屏幕上是普通盘符路径。和游戏目录的文件回读一样，长路径校验使用系统原生前缀。
    actual = g.path(folder)
    need(actual.is_dir() and not junction(actual), "提示的文件夹不存在或是联接 " + line)
    if source:
        need(folder.startswith(KEPT+"/") and folder.split("/", 2)[-1] == source
             and not source.startswith(KEPT+"/"), "另存文件夹没有保留原相对路径 " + line)
    matched, older = [], []
    for name, h in after.items():
        if not name.startswith(folder+"/"):
            continue
        # 同一个文件夹里，这次放回的和本来就在的各数各的
        restored = name+".zhcn-backup" in before or before.get(name) != h
        if not source and f"放回了安装前的 {path}（" in text and restored != line.startswith("放回了安装前的 "):
            continue
        if g.missing and name not in g.missing and "不影响使用：\n" + line in text:
            continue
        leaf = name[len(folder)+1:]
        if not history and "/" in leaf:
            continue
        old = source + "/" + leaf if source else name
        separate = old in (CORE, DLL, INI, PROXY, Z+"AliceGearZhCN.dll") or ".zhcn-backup" in old.lower()
        if not history and (separate or name == A+"runtime/resident.json" or any(
                s.endswith(" " + str(g.g / name)) for s in text.splitlines())):
            continue
        if source and name in before:
            need(before[name] == h, "目录合并覆盖旧副本 " + name)
            older.append(name)
            continue
        need(name not in shown and sha(g.read(name)) == h, "合并清单有重复或内容不同 " + name)
        if source:
            need(before.get(old) == h or before.get(old+".zhcn-backup") == h, "合并清单丢失原件来源 " + name)
        if history:
            need(old not in after, "运行记录并未整夹移出 " + name)
        shown.add(name)
        matched.append(name)
    # 以前已经存过同样的，新版汉化说的是那几份在哪
    need(count == len(matched) > 0 or not matched and count == len(older), f"提示数量和原件数量不符 {line} 实有 {len(matched)}")
    return True


def notice_paths(g, text, before, after):
    """逐条读回显示的路径。保留清单按操作后核对，另存、放回或明确说没动的还要能追溯原件。"""
    shown = set()
    for line in text.splitlines():
        if notice_groups(g, line, text, before, after, shown):
            continue
        action, _, value = line.partition(" ")
        source = None
        if action == "原来的" and " 另存到了 " in value:
            source, value = value.split(" 另存到了 ", 1)
            source = source.replace("\\", "/")
        elif action == "以前另存过的文件在":
            folder = value.removesuffix("，确认用不到再删")
            need(Path(folder) == g.g / KEPT and any(p.startswith(KEPT + "/") for p in after), f"提示的保留目录无文件 {line}")
            continue
        elif action not in ("保留了现在的", "安装前的那份在", "未能核对的备份在", "放回了安装前的", "最小化静音设置留在"):
            # 其余路径包括共用引导的保留清单和汉化设置。另一工具的清单可能刚完成移交。
            start = line.find(str(g.g) + os.sep)
            if start < 0:
                continue
            action, value = None, line[start:]
        path = Path(value)
        need(path.is_absolute() and path.is_relative_to(g.g) and ".." not in path.parts, f"提示位置不在本游戏目录 {line}")
        name = path.relative_to(g.g).as_posix()
        need(name not in shown, f"同一文件提示了两次 {line}")
        shown.add(name)
        if not action and line.startswith("助手已卸载。还有别的插件在用 BepInEx，留着没动：") and junction(path):
            # 这里列的是别的插件使用的目录联接。单独核对联接和目标内容，不把目录当文件读取。
            need(name.startswith("BepInEx/plugins/") and name not in after, "提示不是第三方插件联接 " + name)
            continue
        data = g.read(name)
        need(data is not None and sha(data) == after.get(name), f"提示文件找不到或内容不符 {line}")
        if not action:
            continue
        if source:
            need(name.startswith(KEPT + "/") and name.split("/", 2)[-1] == source and not source.startswith(KEPT + "/")
                 and (name not in before or before[name] == after[name]), f"原相对路径不符或盖了原有副本 {line}")
            originals = (source, source + ".zhcn-backup")
        elif action == "放回了安装前的":
            originals = (name + ".zhcn-backup", name)
        else:
            originals = (name,)
        h = after[name]
        need(any(before.get(n) == h for n in originals)
             or any(p.startswith(KEPT + "/") and p.endswith("/" + originals[-1]) and v == h for p, v in before.items()),
             f"提示的内容与操作前不一致 {line}")


def put_back(g, text, name):
    """提示里说放回了这个文件：单独一行，或者算在它的文件夹那一行里。"""
    lines, folder = text.splitlines(), str((g.g / name).parent)
    return "放回了安装前的 " + str(g.g / name) in lines or any(l.startswith("放回了安装前的 " + folder + "（") for l in lines)


def reported_backup(g, text):
    """现件和安装前原件都应按提示中的完整路径读得出来，并由各自用例核对字节。"""
    lines = text.splitlines()
    return all(lines.count(prefix + str(g.g / name)) == 1 and g.has(name) for prefix, name in (
        ("保留了现在的 ", INI), ("安装前的那份在 ", INI + ".zhcn-backup")))


@case("玩家换掉或改过装好的文件", "七-2", "八-8")
def _():
    other = pe(0x8664, "别家的代理".encode())
    foreign = b"[General]\r\nenabled=true\r\ntarget_assembly=Other\\Loader.dll\r\n"
    for z in ((None, "Z1", "Zn") if HAS_ZN else (None, "Z1")):
        g = Game()      # 代理和配置都换成别的工具的
        g.run(z) if z else None
        g.run("N"), g.play(), g.own(PROXY, other), g.own(INI, foreign)
        g.run("N", refuse="别的工具"), g.run("N", "uninstall"), g.kept()
        need(g.read(PROXY) == other and g.read(INI) == foreign, "别的工具的文件被动了")
        if z == "Zn":
            g.run(z, "uninstall", refuse=r"winhttp\.dll")
            # 模拟按提示移开另一工具，重试同一卸载，两份原件逐件验回。
            before = g.tree()
            for f in (PROXY, INI):
                shutil.move(g.path(f), g.box / f)
            moved = {f:sha((g.box / f).read_bytes()) for f in (PROXY, INI)}
            event(g, "player", "follow-notice", 0, before, g.tree(), "按提示移开冲突工具的代理和配置", outside=moved)
            g.run(z, "uninstall")
            before = g.tree()
            for f, data in ((PROXY, other), (INI, foreign)):
                need((g.box / f).read_bytes() == data and not g.has(f), "另一工具原件未正确保留 " + f)
                shutil.move(g.box / f, g.path(f))
            event(g, "player", "follow-notice", 0, before, g.tree(), "重试后逐个核对并将原件移回", outside=moved)
            g.kept()
        elif z:
            g.run(z, "uninstall"), g.kept()
        g = Game()      # 只换代理
        g.run("N"), g.play(), g.own(PROXY, other), g.run("N", refuse="别的工具"), g.run("N", "uninstall"), need(g.read(PROXY) == other, "代理被动了"), g.kept()
        g = Game()      # 原来的配置被打开后又加了内容
        g.own(INI, OFF), g.run(z) if z else None
        g.run("N"), g.play(), g.own(INI, g.read(INI) + b"# added\r\n"), g.mine.setdefault(sha(OFF), INI)
        edited = g.read(INI)
        g.run("N"), g.run("N", "uninstall"), g.kept()
        if z:
            need(g.run(z, "uninstall") == 0, g.log[-1])
        g.done()
        if z == "Z1":
            need(g.read(INI) == OFF, "旧版没换回原配置")
        else:
            need(g.read(INI) == edited and g.read(INI+".zhcn-backup") == OFF, "安装后修改的配置和原件没有同时保留")
            need(reported_backup(g, g.said[-1]), "缺少旁件提示")
        g = Game()      # 自己装的配置改了几行，改了一个组件
        g.run("N"), g.own(INI, g.read(INI) + b"# added\r\n"), g.own("BepInEx/core/0Harmony20.dll", b"changed"), g.own("changelog.txt", b"my changelog")
        g.run("N"), g.kept(), g.run("N", "uninstall"), g.done()


# ── 占用、只读、杀毒、权限 ──
for start, act in itertools.product(("A3", "N"), ("install", "uninstall")):
    @case(f"文件被占用 {start} {act}", "七-1", "八-1", "四-严重2")
    def _(start=start, act=act):
        targets = [DLL, REC, INI, PROXY, CORE, "BepInEx/core/0Harmony.dll"]
        for f, share in itertools.product(targets, (0, 1)):
            g = Game()
            g.own(INI, OFF), g.run(start), g.play(True)
            if act == "install" and start == "N":
                g.put(f, b"") if f != INI else g.own(INI, OFF)
            before = g.tree()
            h = Hold(g.path(f), share)
            limit = time.monotonic() + 6
            while h.h is None and time.monotonic() < limit:
                time.sleep(0.01)
            need(h.h is not None, "未能占住 " + f)
            p = g.start("N", act)
            out, err = (x.decode("utf-8", "replace") for x in p.communicate(timeout=50))
            h.end()
            event(g,"N",act,p.returncode,before,g.tree(),err, fault="锁定", path=f, sharing=share)
            g.log.append(f"占着 {f}/{share} [N {act}] {p.returncode} {err}")
            if p.returncode:
                need(re.search(REFUSE["写不进去"], err, re.S) and f.replace("/", "\\") in err, f"没说清被占的是哪个 {f}：{err}")
            g.kept()
            g.play()      # 没成也能开游戏
            g.run("N") if act == "install" else None
            g.run("N", "uninstall"), g.done(), g.back(INI)
            shutil.rmtree(g.box, True)


for start in (None, "A1", "A3"):
    @case(f"临时文件被占用 {start or '全新'}", "七-1", "八-1", "七-8")
    def _(start=start):
        caught = 0
        for f, secs in itertools.product((DLL, REC, CORE, PROXY), (1.2, 4)):
            g = Game()
            if start:
                g.run(start), g.play(True)
            before = g.tree()
            h = Hold(g.path(f + ".aga-new"), 1, secs)
            p = g.start("N", "install")
            err = p.communicate(timeout=50)[1].decode("utf-8", "replace")
            g.log.append(f"占着 {f} 的临时文件 {secs} 秒 {p.returncode} {err}")
            need(p.returncode == 0 or re.search(REFUSE["写不进去"], err, re.S), g.log[-1])
            locked = h.end()
            caught += locked
            event(g,"N","install",p.returncode,before,g.tree(),err, fault="临时文件锁定", path=f, held=locked)
            g.run("Z1") if secs == 4 else None
            g.run("N"), g.play(True), g.run("N", "uninstall")
            g.run("Z1", "uninstall") if secs == 4 else None
            try:
                g.done()
            except Wrong as e:
                raise Wrong(f"{start} {f} {secs}：{e}\n" + "\n".join(g.log))
        need(caught or start, "一次都没占到")
        return f"8 次里占到 {caught} 次"


@case("移交时汉化的记录被占用或只读", "七-13", "七-8")
def _():
    for z in PARTNERS:
        for f in [Z + "installed.json"] + ([Z + "installed.json.recovery"] if z == "Zn" else []):
            g = Game()
            g.run(z), g.play(), g.run("N"), g.play(True)
            if not g.has(f) and f.endswith(".recovery"):
                # 新版可以不创建副本，但也不能在移交时凭空生成副本。
                g.run("N","uninstall"), need(not g.has(f), "助手给没有副本的汉化创建了旧副本")
                need(g.run(z,"uninstall")==0, g.log[-1]), g.done()
                continue
            h = Hold(g.path(f), 1)
            time.sleep(0.1)
            g.run("N", "uninstall", refuse="写不进去"), h.end(), g.play()
            os.chmod(g.path(f), stat.S_IREAD)
            g.run("N", "uninstall"), need(g.run(z, "uninstall") == 0, g.log[-1]), g.done()


@case("只读", "四-一般1", "七-13", "七-14")
def _():
    for start in ("N", "A3", "A8"):
        g = Game()
        g.own(INI, OFF), g.run(start), g.play(True, True)
        for f in g.tree():
            os.chmod(g.path(f), stat.S_IREAD)
        subprocess.run(["attrib", "+r", str(g.g / A / "runtime/results")], creationflags=subprocess.CREATE_NO_WINDOW)
        g.run("N") if start != "A8" else None
        g.run("N", "uninstall"), g.done(), g.back(INI)
    g = Game()      # 有程序停在插件文件夹里
    g.run("N"), g.play(True)
    p = subprocess.Popen(["ping", "-n", "30", "127.0.0.1"], cwd=g.g / A / "runtime/results", stdout=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        g.run("N", "uninstall"), g.done()
        g.run("N", "uninstall")
    finally:
        p.kill(), p.wait()


@case("杀毒软件删文件", "八-1", "七-10杀毒")
def _():
    for f in (PROXY, DLL, CORE + ".aga-new"):
        g = Game()
        stop = []
        def watch():
            while not stop:
                try:
                    g.path(f).unlink()
                except OSError:
                    time.sleep(0.005)
        t = threading.Thread(target=watch, daemon=True)
        t.start()
        if f in (PROXY, DLL):
            g.run("N", refuse="杀毒")
        else:      # 临时文件一写好就被删，赶不赶得上看运气；赶上了要说得对
            before = g.tree()
            p = g.start("N", "install")
            err = p.communicate(timeout=50)[1].decode("utf-8", "replace")
            need(p.returncode == 0 or re.search(REFUSE["杀毒"], err, re.S) or re.search(REFUSE["写不进去"], err, re.S), err)
        stop.append(1), t.join()
        if f not in (PROXY, DLL):
            event(g,"N","install",p.returncode,before,g.tree(),err,fault="临时文件被移除",path=f)
        g.run("N"), g.play(True), g.drop(f), g.run("N"), g.drop(f), g.run("N", "uninstall"), g.done()


@case("没有写权限", "四-存疑权限")
def _():
    for start in (None, "A3"):
        g = Game()
        if start:
            g.run(start)
        me = subprocess.run(["whoami", "/user", "/fo", "csv", "/nh"], capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW).stdout
        me = re.search(rb"S-1-[\d-]+", me)[0].decode()
        def acl(*a):
            need(subprocess.run(["icacls", str(g.g), *a, "/q"], capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW).returncode == 0, "icacls")
        acl("/deny", f"*{me}:(OI)(CI)(WD,AD,DC,DE)")
        try:
            before = g.tree()
            g.run("N", refuse="权限")
            need(g.tree() == before, "没权限却动了文件")
            if start:
                g.run("N", "uninstall", refuse="权限")
        finally:
            acl("/remove:d", f"*{me}")
        g.run("N"), g.run("N", "uninstall"), g.done()


@case("另存的位置写不进去", "八-14")
def _():
    g = Game()
    g.own(INI, OFF), g.own(KEPT, "玩家有个同名文件")
    before = g.tree()
    g.run("N", refuse="写不进去")
    need(g.tree() == before, "另存没成却动了文件")
    os.rename(g.g / KEPT, g.g / "挪开了"), g.base.add("挪开了")
    g.run("N"), g.run("N", "uninstall"), g.done(), g.back(INI)


@case("该拒绝的几种", "四-严重1")
def _():
    t = Game()
    t.run("A2")
    dll = t.read(DLL)
    conflicts = {
        "BepInEx 6": lambda g: g.own("BepInEx/core/BepInEx.Core.dll", "6"),
        "别的工具": lambda g: (g.own(PROXY, pe(0x8664, b"other")), g.own(INI, b"[General]\r\ntarget_assembly = UnityModManager\\UnityModManager.dll\r\n")),
    }
    for (why, prepare), extra in itertools.product(conflicts.items(), (None, "DLL", "A3", "A8")):
        g = Game()
        if extra in ("A3", "A8"):
            g.run(extra)
        prepare(g)
        if extra == "DLL":
            g.put(DLL, dll)
        g.run("N", refuse=why)
        mine = dict(g.mine)
        g.run("N", "uninstall") if extra else None
        g.kept(), need(g.mine == mine, "")
    g = Game()
    g.own(PROXY, pe(0x8664, b"other")), g.run("N", refuse="别的工具")
    g = Game()      # 游戏开着：用一个改了名的小程序冒充，不是游戏
    g.run("N")
    g.put("alice_main.exe", (Path(os.environ["SystemRoot"]) / "System32/PING.EXE").read_bytes())
    p = subprocess.Popen([g.g / "alice_main.exe", "-n", "40", "127.0.0.1"], stdout=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        time.sleep(0.5)
        g.run("N", refuse="游戏开着"), g.run("N", "uninstall", refuse="游戏开着")
    finally:
        p.kill(), p.wait()


@case("两个安装器同时跑", "七-19")
def _():
    for i in range(6):
        g = Game()
        g.own(INI, OFF)
        before = g.tree()
        ps = [g.start("N", "install") for _ in range(3)]
        g.said += [p.communicate(timeout=50)[1].decode("utf-8", "replace") for p in ps]
        for p,detail in zip(ps,g.said[-3:]):
            event(g,"N","install",p.returncode,before,g.tree(),detail,concurrent="三方共用前后树")
        need([p.returncode for p in ps] == [0, 0, 0], g.said)
        g.bootable()
        before = g.tree()
        a, b = g.start("N", "install"), g.start("N", "uninstall")
        g.said += [p.communicate(timeout=50)[1].decode("utf-8", "replace") for p in (a, b)]
        for p,act,detail in zip((a,b),("install","uninstall"),g.said[-2:]):
            event(g,"N",act,p.returncode,before,g.tree(),detail,concurrent="装卸共用前后树")
        need(b.returncode == 0, g.said)      # 刚装好就被卸掉的话，装的那个自检会报没装上，不算错
        g.run("N", "uninstall"), g.done(), g.back(INI)


# ── 第二轮：两位没参与制作的人实测后提出的。甲、乙是两份意见，数字是条目 ──
def owned(g, *without):
    """玩家自己装的官方 5.4.23.6，和随包的一模一样；还有一个停用的插件。"""
    g.bepinex("new", *without), g.own("BepInEx/plugins/Mine/mine.dll.disabled", "停用的插件")


def moved(g):
    """给游戏文件夹改个名。"""
    new = g.box / "挪到这里"
    os.rename(g.g.parent, new)
    g.g = new / g.g.name


@functools.lru_cache(None)
def released(key="A2"):
    t = Game()
    t.run(key)
    return t.read(DLL)


def hand_zh(g):
    t = Game()
    t.run("Z1")
    [g.put(f, t.read(f)) for f in t.tree() if f.startswith(Z) and "installed" not in f]


OWN_ROUTES = {
    "正常装卸": lambda g: g.run("N"),
    "手动放过助手，没有记录": lambda g: (g.put(DLL, released()), g.run("N")),
    "手动放过助手，直接卸": lambda g: g.put(DLL, released()),
    "手动放过汉化": lambda g: (hand_zh(g), g.run("N"), shutil.rmtree(g.g / Z)),
    "挪了文件夹再卸": lambda g: (g.run("N"), g.play(True), moved(g)),
    "挪了文件夹再装再卸": lambda g: (g.run("N"), g.play(True), moved(g), g.run("N")),
    "主记录空了": lambda g: (g.run("N"), g.put(REC, b"")),
    "主记录丢了": lambda g: (g.run("N"), g.drop(REC)),
    "两份记录都丢了": lambda g: (g.run("N"), g.drop(REC, REC + ".recovery")),
    "beta.3 的记录丢了": lambda g: (g.run("A3"), g.drop(REC), g.run("N")),
    "记录截断": lambda g: (g.run("N"), g.put(REC, b'{"ver'), g.put(REC + ".recovery", b'{"ver')),
    "beta.3 的记录截断": lambda g: (g.run("A3"), g.put(REC, b'{"ver'), g.run("N")),
}
for title, route in OWN_ROUTES.items():
    @case(f"玩家自己装的官方 BepInEx：{title}", "甲-1", "乙-2")
    def _(title=title, route=route):
        for off in (False, True):
            g = Game()
            owned(g), g.own(INI, OFF) if off else None
            route(g)
            text = g.run("N", "uninstall")
            g.done(clean=False)
            g.back(), need("留着没动" in text, text)


@case("助手装的 BepInEx，挪了文件夹再卸", "甲-1", "乙-2")
def _():
    for again in (False, True):
        g = Game()
        g.own(INI, OFF), g.run("N"), g.play(True), moved(g), g.run("N") if again else None
        g.run("N", "uninstall"), g.done(clean=False), g.back(INI)


@case("识别汉化未完成操作并按提示重试", "甲-2", "乙-1")
def _():
    for suffix, act in itertools.product(("pending", "done"), ("install", "uninstall")):
        g = Game()
        g.run("N")
        flag = ".alicegear-zhcn." + suffix
        g.put(flag, "未验证的其他工具清单")
        g.run("N", act, refuse="汉化未完成")
        g.drop(flag)
        g.run("N", act)
        if act == "install":
            g.run("N", "uninstall")
        g.done()


@case("改过配置后装助手，汉化登记的备份不换", "甲-3")
def _():
    for z, first in itertools.product(PARTNERS, ("N", "Z")):
        g = Game()
        g.own(INI, OFF), g.run(z), g.play(), g.own(INI, OFF + b"# note\r\n"), g.mine.setdefault(sha(OFF), INI)
        g.run("N"), g.play(True), need(g.read(INI + ".zhcn-backup") == OFF, "汉化登记的备份被换了"), need(g.run(z) == 0, g.log[-1])
        for k in ("N", z) if first == "N" else (z, "N"):
            rc = g.run(k, "uninstall")
            need(rc == 0 or not isinstance(rc, int), g.log[-1])
        g.done()
        if first == "N" and z in ("Z1","Z2"):
            need(g.read(INI) == OFF, "旧汉化没放回原件")
        else:
            need(g.read(INI) == OFF.replace(b"false", b"true") + b"# note\r\n" and g.read(INI+".zhcn-backup") == OFF
                 and reported_backup(g, g.said[-1]), f"玩家修改过的配置或原件有误 {z} {first}\n" + "\n".join(g.log))


@case("5.4.21 整套换新后，分两次卸助手", "甲-4", "甲-8")
def _():
    other = "BepInEx/plugins/Mine/mine.dll"
    for again in (False, True):
        g = Game()
        g.bepinex("x64", PROXY), g.own("winhttp.dll.off", loader("x64")[PROXY]), g.own(other, "别的插件")
        g.run("N"), g.play(True), g.run("N", "uninstall"), need(g.has(PROXY), "别的插件还要用")
        g.drop(other), g.mine.pop(sha("别的插件".encode()))
        for _ in range(1 + again):
            g.run("N"), g.play(True)
            restored = {n: g.read(n + ".zhcn-backup") for n in loader("x64") if g.has(n + ".zhcn-backup")}
            text = g.run("N", "uninstall")
            need(not g.has(PROXY) and CORE in restored and "BepInEx/core/BepInEx.Preloader.dll" in restored, text)
            for n, raw in restored.items():
                need(raw == g.read(n) and put_back(g, text, n), f"整套恢复缺少原件或路径 {n}")
        need("说不准" not in "".join(g.said), g.said), g.back(), g.done(clean=False)


for d in ("plugins", "config", "cache", "core", "patchers"):
  @case(f"文件夹是目录联接 {d}", "甲-5", "乙-3")
  def _(d=d):
    for inside, start in itertools.product((False, True), ("N", "A3")):
        g = Game()
        out = g.box / "外面" / d
        out.mkdir(parents=True), (g.g / "BepInEx").mkdir()
        if start == "A3":
            need(g.run("A3") == 0, "旧助手没装上")
        link = g.g / "BepInEx" / d
        if link.exists():
            shutil.copytree(link, out, dirs_exist_ok=True)
            shutil.rmtree(link)
        if inside:
            (out / "Other").mkdir(), (out / "Other/other.dll").write_bytes(b"other")
        # 夹具仅建立到同一个临时盒子内的联接。解除联接后按提示重试。
        need(link.absolute().is_relative_to(work) and out.resolve().is_relative_to(work), "联接越界")
        subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(out)], capture_output=True, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
        def outside():
            return {str(f.relative_to(out)):sha(f.read_bytes()) for f in out.rglob("*") if f.is_file()}
        initial = outside()
        for a in ("install", "uninstall"):
            g.run("N", a, refuse="链接")
            need(link.resolve() == out.resolve() and outside() == initial, "拒绝时改动了目录联接或它的目标")
        os.rmdir(link)
        shutil.copytree(out, link)
        g.run("N"), g.run("N", "uninstall")
        need(outside() == initial, "重试时越过了游戏目录")
        need(not inside or (link / "Other/other.dll").read_bytes() == b"other", "其他插件丢失")
        need(not (inside and d in ("plugins", "patchers")) or g.has(PROXY), "别的插件还要用引导")


@case("保留目录刚建完就中断", "recover")
def _():
    g = Game()
    empty = g.path(KEPT + "/20261228-000000/" + A + "runtime")
    empty.mkdir(parents=True)
    for act in ("install", "uninstall"):
        need("以前另存过的文件在" not in g.run("N", act), "空目录被提示有备份")
    existing = KEPT + "/20261228-000000/" + RUN
    g.own(existing, b'{"kept":1}')
    for act in ("install", "uninstall"):
        text = g.run("N", act)
        need("以前另存过的文件在 " + str(g.g / KEPT) in text, "已有保存内容却没告诉玩家位置")
        need(g.read(existing) == b'{"kept":1}', "改动了旧保留目录里的文件")
    g.kept()


@case("手动删掉助手文件夹", "甲-6", "甲-8", "乙-10")
def _():
    for again in (False, True):
        g = Game()
        g.run("N"), g.play(), shutil.rmtree(g.g / A)
        g.run("N") if again else None
        text = g.run("N", "uninstall")
        # 没有归属证据时保留现状。只提示移开代理，不能让玩家一并移走自己的配置。
        need(("助手已卸载" if again else "不用卸") in text and "先移出 winhttp.dll。" in text, text)
        # 配置可以出现在原位保留清单里，但不能列入需要移走的文件。
        need(all(INI not in line or line == "保留了现在的 " + str(g.g / INI) for line in text.splitlines()), text)
        need(all(g.read(f) == loader()[f] for f in (PROXY, INI, CORE)), "移走或改了未确认归属的引导")
        g.done(clean=False)


@case("旧汉化把助手的配置当成玩家的留了备份", "甲-7")
def _():
    for z, first in itertools.product(("Z1", "Z2"), ("Z", "N", "Z 再装")):
        g = Game()
        g.run("N"), g.play(), g.run(z), g.drop(PROXY), need(g.run(z) == 0, g.log[-1])
        for k in (z, "N") if first != "N" else ("N", z):
            rc = g.run(k, "uninstall")
            need(rc == 0 or not isinstance(rc, int), g.log[-1])
            g.run("N") if k == z and first == "Z 再装" else None
        g.done(), need(not g.has(INI) and not any(f.endswith(INI) for f in g.tree()), f"多剩了工具自己的配置 {list(g.tree())}")


@case("提示和做的一致", "甲-8", "乙-10")
def _():
    flat = "BepInEx/plugins/AliceGearAssistant.dll"
    for data in (released(), released() + b"mine"):
        g = Game()      # 平放在 plugins 里的助手插件，直接点卸载
        g.bepinex("x64"), g.put(flat, data) if data == released() else g.own(flat, data)
        text = g.run("N", "uninstall")
        need(not g.has(flat) and "助手已卸载" in text and "不用卸" not in text, text), g.done(clean=False), g.back(PROXY, INI, CORE)
        g.run("N", "uninstall"), need("不用卸" in g.said[-1], g.said[-1])
    g = Game()      # 汉化还在用时，不能让人手动删引导
    g.run("Z1"), g.run("N", "uninstall"), need("手动删" not in g.said[-1], g.said[-1])


@case("助手装着，又解压了 BepInEx 6", "乙-4")
def _():
    for start, z in itertools.product(("N", "A3"), (None, "Z1")):
        g = Game()
        g.run(start), g.run(z) if z else None, g.play(True)
        for n in ("0Harmony.dll", "Mono.Cecil.dll", "Mono.Cecil.Mdb.dll", "Mono.Cecil.Pdb.dll", "Mono.Cecil.Rocks.dll", "MonoMod.RuntimeDetour.dll", "MonoMod.Utils.dll", "BepInEx.Core.dll", "BepInEx.Unity.Mono.dll", "BepInEx.Unity.Mono.Preloader.dll"):
            g.own("BepInEx/core/" + n, f"BepInEx 6 的 {n}")
        g.own(PROXY, pe(0x8664, "target_assembly".encode("utf-16-le"))), g.own(INI, b"[General]\r\nenabled=true\r\ntarget_assembly=BepInEx\\core\\BepInEx.Unity.Mono.Preloader.dll\r\n")
        g.run("N", refuse="BepInEx 6"), g.run("N", "uninstall"), g.back(), need(not g.has(DLL), "插件没卸掉")


for f, act in itertools.product((PROXY, CORE), ("install", "uninstall")):
  @case(f"文件被反复短暂占用 {f.rpartition('/')[2]} {act}", "乙-5")
  def _(f=f, act=act):
    ctypes.WinDLL("winmm").timeBeginPeriod(1)
    count = {}
    for i in range(8):
        g = Game()
        g.own(INI, OFF), g.run("N"), g.play(True)
        if act == "install":
            g.put(f, b"")
        stop = []
        def flicker(path=str(g.path(f))):
            r = random.Random(i)
            while not stop:
                h = k32.CreateFileW(path, 0x80000000, 1, None, 3, 0, None)
                if h not in (None, BAD):
                    time.sleep(0.006 * r.random()), k32.CloseHandle(h)
                time.sleep(0.012 * r.random())
        before = g.tree()
        t = threading.Thread(target=flicker, daemon=True)
        t.start()
        p = g.start("N", act)
        out, err = (x.decode("utf-8", "replace") for x in p.communicate(timeout=50))
        stop.append(1), t.join(), g.said.append(err)
        event(g,"N",act,p.returncode,before,g.tree(),err, fault="反复短暂占用", path=f)
        count[p.returncode] = count.get(p.returncode, 0) + 1
        need(p.returncode == 0 or "正被别的程序占着" in err, f"原因说错了：{act} {f} {p.returncode} {err} {out}")
        g.run("N", "uninstall"), g.done(), g.back(INI)
    need(count.get(0, 0) >= 7, count)
    return f"8 次，成功 {count.get(0, 0)} 次"


@case("beta.8 替手动放的插件留的备份", "乙-6")
def _():
    for zfirst, mine in itertools.product((False, True), (False, True)):
        g = Game()
        g.run("Zn") if zfirst and HAS_ZN else None
        g.own(DLL, released() + b"mine") if mine else g.put(DLL, released())
        g.run("A8"), need(g.has(DLL + ".zhcn-backup"), "没造出现场")
        g.run("N"), g.play(True)
        for a in (("install", "uninstall") if HAS_ZN else ()):
            need(g.run("Zn", a) == 0, "\n".join(g.log))
        g.run("N", "uninstall"), g.done()


@case("误用旧启动器装回旧插件", "乙-8")
def _():
    g = Game()
    g.run("Adev"), g.run("N"), need("比本程序新" in g.said[-1] and "更新的启动器" in g.said[-1], g.said[-1])
    g.run("N"), need("比本程序新" not in g.said[-1], g.said[-1]), g.run("N", "uninstall"), g.done()


@case("旁边有更早留下的备份", "乙-9")
def _():
    other = "BepInEx/plugins/Other/other.dll"
    for own in (OFF, OFF_OLD):
        g = Game()
        g.own(INI, own), g.run("N"), g.play(), g.own(other, "别的插件"), g.run("N", "uninstall"), g.drop(other), g.mine.pop(sha("别的插件".encode()))
        g.bepinex(), g.mine.setdefault(sha(own), INI)      # 玩家自己重新解压了官方包
        g.run("N"), g.play(True)
        text = g.run("N", "uninstall")
        need(g.read(INI) == loader()[INI] and INI + ".zhcn-backup" in text, f"悄悄换掉了玩家的配置 {text}"), g.done(clean=False), g.back(PROXY, CORE)


@case("卸到只剩一个空文件夹时断了", "自查-1")
def _():
    for own, other in itertools.product((None, OFF), (False, True)):
        g = Game()
        g.own(INI, own) if own else None
        g.run("N"), g.play(), g.own("BepInEx/plugins/Other/other.dll", "别的插件") if other else None
        g.run("N", "uninstall")
        before = g.tree()
        (g.g / A / "runtime").mkdir(parents=True)
        g.run("N", "uninstall"), need(g.tree() == before and not (g.g / A).exists(), "已经卸完了，不该再动别的"), g.back(*([] if not other else ["BepInEx/plugins/Other/other.dll"]))


@case("BepInEx.dll 没了，别的组件还在", "自查-2")
def _():
    for which, how, before in itertools.product(("x64", "new"), (None, b"", b"broken"), (False, True)):
        g = Game()
        owned(g) if which == "new" else g.bepinex("x64")
        g.run("N") if before else None
        g.drop(CORE) if how is None else g.put(CORE, how)
        g.mine = {h: n for h, n in g.mine.items() if n != CORE}
        if not before:
            g.run("N"), g.play(True)
        g.run("N", "uninstall"), g.kept(), need(not g.has(DLL), "插件没卸掉")


for z in PARTNERS:
    @case(f"汉化插件没了，记录还在 {z}", "自查-4")
    def _(z=z):
        for own, first, then in itertools.product((None, OFF, OFF_OLD), ("N", "Z"), (("uninstall",), ("install", "uninstall"))):
            g = Game()
            g.own(INI, own) if own else None
            for k in (("N", z) if first == "N" else (z, "N")):
                g.run(k), g.play()
            g.drop(Z + "AliceGearZhCN.dll"), g.run("N", "uninstall"), g.back()
            for a in then:
                need(g.run(z, a) == 0, "\n".join(g.log))
            g.done()
            try:
                g.back(INI) if own else None
            except Wrong as e:
                raise Wrong(f"{own} 先装{first} {then}：{e}\n" + "\n".join(g.log))


@case("被 beta.3 卸掉以后自己装 BepInEx", "自查-3")
def _():
    for again in (False, True):
        g = Game()
        g.run("N"), g.play(), g.run("A3", "uninstall"), need(g.has(REC + ".recovery"), "没造出现场")
        owned(g), g.run("N") if again else None
        g.run("N", "uninstall"), g.back(), g.done(clean=False)


@case("二百份运行记录只报一个文件夹", "edited")
def _():
    g = Game()
    g.run("N")
    g.play()
    for i in range(200):
        g.own(A + f"runtime/results/20261228-{i:03}.json", json.dumps({"round":i}))
    text = g.run("N", "uninstall")
    need(len(text.splitlines()) <= 15 and text.count("原来的运行记录（200 份）另存到了 ") == 1
         and "20261228-000.json" not in text, "运行记录的提示太长或数量不对 " + text[:400])
    g.done()
    g = Game()      # 有一份被占着，分两次才移完，两处都要说到
    g.run("N")
    for i in range(20):
        g.own(A + f"runtime/results/20261228-{i:03}.json", json.dumps({"round":i}))
    blocked(g, A + "runtime/results/20261228-010.json", "uninstall")
    time.sleep(1.1)
    text = g.run("N", "uninstall")
    need("原来的运行记录（" in text and "以前另存过的文件在 " + str(g.g / KEPT) in text, "只说了后一批在哪 " + text)
    g.done()


@case("保留和另存各五件六件", "edited")
def _():
    for count in (5, 6):
        g = Game()
        g.run("N")
        for i in range(count):
            g.own(f"BepInEx/config/plugin{i}.ini", f"配置 {i}")
            g.own(A + f".aga-{i:032x}.tmp", f"暂存 {i}")
        g.own("BepInEx/config/原件.zhcn-backup", b"original")
        text = g.run("N", "uninstall")
        need(str(g.g / "BepInEx/config/原件.zhcn-backup") in text, "备份不能藏在汇总行")
        if count == 5:
            need(all(f"plugin{i}.ini" in text and f".aga-{i:032x}.tmp" in text for i in range(count)), "五件没逐个列出")
        else:
            need(text.count("（6 个文件）") == 2 and "plugin0.ini" not in text and ".aga-" not in text,
                 "六件没有分别按另存、保留汇总 " + text)
        g.done()


@case("运行记录很多", "甲-9", "乙-11")
def _():
    used = []
    for held in (False, True):
        g = Game()
        g.run("N"), g.play(True)
        for i in range(700):
            g.put(f := A + f"runtime/results/202601{i:04}-01.json", json.dumps({"i": i, "x": "y" * 3000}))
            os.utime(g.path(f), (1.6e9 + i, 1.6e9 + i))
        h = Hold(g.path(A + "runtime/results/2026010007-01.json"), 7, 3) if held else None      # 有程序开着其中一份，整个文件夹挪不动
        time.sleep(0.1)
        t = time.time()
        g.run("N", "uninstall")
        used.append(f"{time.time() - t:.1f}")
        h.end() if h else None
        kept = {f: os.stat(g.path(f)).st_mtime for f in g.tree() if f.startswith(KEPT) and "/results/202601" in f}
        need(len(kept) == 700 and all(abs(m - 1.6e9 - int(f[-12:-8])) < 2 for f, m in kept.items()), f"少了或者时间变了 {len(kept)}"), g.done()
    return f"700 份，用时 {used[0]} 秒；其中一份被别的程序开着时 {used[1]} 秒"


def legacy_config(g, expected):
    """旧汉化对玩家自装的引导不恢复开关。只有它明确留件且助手提前给了正确路径才走提示。"""
    if g.read(INI) == expected:
        return
    bak = INI + ".zhcn-backup"
    need("不是汉化装的" in g.said[-1] and any("不会自动放回" in t and bak in t for t in g.said), "没有说明旧版不会恢复配置")
    need(g.read(bak)==expected and g.has(INI) and g.has(CORE) and g.has(PROXY), "旧引导或要放回的原件不完整")
    initial = g.tree()
    current = g.read(INI)
    g.path(INI).rename(g.path("保留现用配置.ini"))
    g.path(bak).rename(g.path(INI))
    need(g.read(INI)==expected and g.read("保留现用配置.ini")==current, "按提示无法恢复两份配置")
    event(g, "player", "follow-notice", 0, initial, g.tree(), "按助手提前给出的旧汉化原件路径恢复，并保留现用版本")


@case("旧汉化识别了仅有静音开关的目录", "edited", "older")
def _():
    mute = A + "runtime/resident.json"
    for z, preinstalled in itertools.product(("Z1","Z2"),(True,False)):
        g = Game()
        if preinstalled:
            owned(g)
        g.own(INI, OFF)
        need(g.run(z)==0, g.log[-1])
        g.run("N"), g.play(True)
        g.own(mute, b'{"mute":false}')
        text = g.run("N","uninstall")
        need("resident.json" in text and KEPT in text and not g.has(mute), "旧版会把静音开关误当作正在使用的插件")
        need(g.run(z,"uninstall")==0, g.log[-1])
        need(g.has(CORE)==preinstalled and g.has(PROXY)==preinstalled, "误收或多留了引导")
        if preinstalled:
            legacy_config(g, OFF)
        g.back(INI), g.kept()
        g.run("N"), need(g.read(mute)==b'{"mute":false}',"没有找回旧开关")
        g.run("N","uninstall"),g.back(INI),g.kept()


@case("旧助手只写到临时清单就退出", "incomplete", "recover")
def _():
    for key, suffix in itertools.product(("A1", "A3"), (".zhcn-new", ".zhcn-old")):
        # 历史安装器真实清单，重建仅写好临时清单、还没有其余引导和插件的时间点。
        source, g = Game(), Game()
        need(source.run(key) == 0, source.log[-1])
        old = source.read(REC)
        g.own(REC + suffix, old)
        leftovers = [A + ".aga-" + "e" * 32 + ending for ending in (".tmp", ".0.part", ".part")]
        for temp in leftovers:
            g.own(temp, "已写入的临时内容 " + temp)
        need(g.run("Z1") == 0, g.log[-1])
        g.own(INI + suffix, b"outside")
        g.run("N"), g.play(True)
        notice = g.run("N", "uninstall")
        need(KEPT in notice and any(p.startswith(KEPT + "/") and p.endswith("/" + REC + suffix) and g.read(p) == old
             for p in g.tree()), "旧助手临时清单未按相对路径另存")
        need(g.read(INI + suffix) == b"outside", "动了其他目录的同后缀原件")
        need(all(not g.has(f) and any(p.startswith(KEPT + "/") and p.endswith("/" + f)
             and g.read(p) == ("已写入的临时内容 " + f).encode() for p in g.tree()) for f in leftovers),
             "旧版中止时的其他临时件没有移到原相对路径")
        g.kept()
        need(g.run("Z1", "uninstall") == 0, g.log[-1])
        need(not g.has(PROXY) and not g.has(CORE), "仅有临时清单导致旧汉化误认为助手还在用引导")
        need(sha(old) in g.tree().values(), "旧汉化最后卸载后找不到另存文件")


# 从真实旧安装中断记录复原。旧清单已写入，但插件仍在暂存名下，不能据此认领现有整套引导。
def staged_config(g):
    return (g.has(REC) and not g.has(DLL) and g.has(DLL+".zhcn-new")
            and g.read(CORE) == loader()[CORE] and g.read(PROXY) == loader()[PROXY]
            and g.read(INI) == loader()[INI] and g.read(INI+".zhcn-backup") == OFF)


def own_loader_notice(text):
    """安装中断后可能补了缺失组件。这时应显示补件位置，不能又提示归属未知。"""
    if "安装时补上的文件也留着" not in text:
        return "没有记录能确认 BepInEx" in text
    return ("没有记录能确认" not in text and "BepInEx 是你自己装的，留着没动" in text
            and re.search(r"\\BepInEx\\core(?:\\[^\\\r\n]+\.dll|（\d+ 个文件）)", text, re.I))


def recover_staged_config(g):
    """旧版覆盖玩家的自定义配置后中断。确认两件原位保留、提示准确，再照说明放回。"""
    notice = g.said[-1]
    kept = INI + ".zhcn-backup"
    need(own_loader_notice(notice) and reported_backup(g, notice), "缺少归属说明或两份配置路径")
    need(g.read(INI) == loader()[INI] and g.read(kept) == OFF and not g.has(DLL), "现件、备份或卸载不符")
    need(g.read(PROXY) == loader()[PROXY] and g.read(CORE) == loader()[CORE], "归属不明的引导被删除")
    before = g.tree()
    saved = g.box / "保留现用配置.ini"
    g.path(INI).rename(saved)
    g.path(kept).rename(g.path(INI))
    need(g.read(INI) == OFF and saved.read_bytes() == loader()[INI], "按说明移出当前配置、放回原件失败")
    event(g, "player", "follow-notice", 0, before, g.tree(), "旧助手换入 DLL 前被打断，照提示保留现件并放回自定义配置",
          outside={INI:sha(saved.read_bytes())})


@case("旧助手已写清单但尚未换入插件", "recover", "older")
def _():
    g = Game()
    g.own(INI, OFF)
    g.run("A1")
    # 保持旧 EXE、DLL、清单及组件原字节，仅把尚未完成的改名步骤放回中断点。
    g.path(DLL).rename(g.path(DLL+".zhcn-new"))
    for name in ("Mono.Cecil.Rocks.dll", "MonoMod.RuntimeDetour.dll", "MonoMod.RuntimeDetour.xml", "MonoMod.Utils.dll", "MonoMod.Utils.xml"):
        part = "BepInEx/core/" + name
        g.path(part).rename(g.path(part + ".zhcn-new"))
    g.put(INI+".zhcn-old", OFF)
    need(staged_config(g), "旧助手中断现场不符")
    g.run("N"), g.play(True), g.run("N", "uninstall")
    recover_staged_config(g)
    check_mended(g, ["BepInEx/core/" + n + ".dll" for n in ("Mono.Cecil.Rocks", "MonoMod.RuntimeDetour", "MonoMod.Utils")], loader())
    g.kept()


# ── 旧版自己中断过 ──
for key, act in itertools.product(("A1", "A3", "A8", "Z1"), ("install", "uninstall")):
    @case(f"旧版中断过再换新版 {key} {act}", "七-1残留", "七-5", "七-7", "四-严重2", "八-1", "八-11")
    def _(key=key, act=act):
        rnd = random.Random(f"{key}{act}{SEED}")
        hits = 0
        for own, i in itertools.product((False, True), range(6)):
            g = Game()
            if own:
                g.own(INI, OFF)
            if act == "uninstall":
                g.run(key), g.play(True)
            hits += kill(g, key, act, rnd)
            staged = own and key in ("A1", "A3") and act == "install" and staged_config(g)
            now = set(g.tree().values())
            g.mine = {h: n for h, n in g.mine.items() if h in now}
            if i % 3 == 1:
                g.run("Z1"), g.play()
            g.run("N"), g.play(True)
            g.run("N", "uninstall")
            if g.has(Z + "installed.json") or g.has(Z + "AliceGearZhCN.dll"):
                need(g.run("Z1", "uninstall") == 0, g.log[-1])
            try:
                g.kept()
                if g.has(PROXY) or g.has(CORE):
                    need("留着没动" in g.said[-1] and (own_loader_notice(g.said[-1]) or "不是汉化装的" in g.said[-1]), "引导没收走也没说")
                    need(g.has(CORE) and not g.has(DLL) and not g.has(Z + "AliceGearZhCN.dll"), "只留残缺引导或还有工具在加载")
                if own:
                    if "不是汉化装的" in g.said[-1]:
                        legacy_config(g, OFF)
                    elif staged and g.read(INI) != OFF:
                        recover_staged_config(g)
                    g.back(INI)
            except Wrong as e:
                raise Wrong(f"{key} {act} {own}：{e}\n" + "\n".join(g.log))
            finally:
                shutil.rmtree(g.box, True)
        return f"结束 12 次，{hits} 次停在半路"


@case("beta.8 移交到一半", "八-2", "七-3")
def _():
    rnd = random.Random(8)
    for z, i in itertools.product(PARTNERS, range(4)):
        g = Game()
        g.run(z), g.run("A8"), g.play(True)
        kill(g, "A8", "uninstall", rnd, lambda g: g.has(Z + "installed.json.aga-next"))
        if i == 1 and g.has(Z + "installed.json.aga-next"):      # 甲：清单正好不见
            g.drop(Z + "installed.json")
        pending = Z + "installed.json.aga-next"
        previous = g.read(pending)
        g.play(change=True), g.run("N"), g.play(True)
        archived = [f for f in g.tree() if f.startswith(KEPT + "/") and f.endswith("/" + pending) and g.read(f) == previous]
        need(not g.has(pending) and (previous is None or archived and KEPT in g.said[-1]), "未完整另存旧移交记录")
        for k in ("N", z) if i % 2 else (z, "N"):
            rc = g.run(k, "uninstall")
            need(rc == 0 or not isinstance(rc, int), "\n".join(g.log))
        if g.has(PROXY) or g.has(CORE):
            need(i == 1 and archived and any("汉化的安装记录读不出来" in t for t in g.said)
                 and not g.has(DLL) and not g.has(Z + "AliceGearZhCN.dll"), "\n".join(g.log))
        g.kept()


@case("移交时停在换清单那一刻", "八-2", "七-3")
def _():
    rec, copy = Z + "installed.json", Z + "installed.json.recovery"
    points = {"清单的临时文件刚写": lambda g: g.has(rec + ".aga-new"), "清单刚换上": lambda g: b"BepInEx.Preloader.dll" in (g.read(rec) or b""), "副本刚删": lambda g: not g.has(copy), "汉化清单不在": lambda g: not g.has(rec)}
    hits = dict.fromkeys(points, 0)
    for (name, when), z, then in itertools.product(points.items(), PARTNERS, ("直接", "开游戏", "改设置", "先卸汉化", "重装汉化")):
        if name == "副本刚删":
            continue
        g = Game()
        g.run("N"), g.run(z), g.play(True)      # 助手先装，移交时清单才会变
        hit = kill(g, "N", "uninstall", None, when)
        hits[name] += hit
        need(g.has(rec), "汉化的清单不见了") if hit else None      # 换清单是原子的，任何时刻都在
        g.play(True, True) if then == "改设置" and g.has(REC) else g.play() if then in ("开游戏", "改设置") else None
        if then == "重装汉化":
            need(g.run(z) == 0, g.log[-1])
        if then == "先卸汉化":
            need(g.run(z, "uninstall") == 0, "\n".join(g.log)), g.run("N", "uninstall")
        else:
            g.run("N", "uninstall"), need(g.run(z, "uninstall") == 0, "\n".join(g.log))
        try:
            g.done()
        except Wrong as e:
            raise Wrong(f"{name} {z} {then}：{e}\n" + "\n".join(g.log))
        finally:
            shutil.rmtree(g.box, True)
    need(hits["汉化清单不在"] == 0 and hits["清单刚换上"], hits)
    return "停在：" + "、".join(f"{k} {v} 次" for k, v in hits.items())


# ── 新安装器随机中断 ──
def after(g, kind):
    """中断以后现场又变了。"""
    if kind == "开游戏":
        # 助手已经走了的话，之后再改的设置归旧汉化负责，它卸载时会删
        g.play(True, g.has(REC))
    elif kind == "装汉化":
        g.run("Z1"), g.play()
    elif kind == "删 winhttp":
        g.drop(PROXY)
    elif kind == "用 A3 装":
        g.run("A3")
    elif kind == "丢记录":
        g.drop(REC, REC + ".recovery")


AFTER = ("直接重试", "开游戏", "装汉化", "删 winhttp", "用 A3 装", "丢记录")
KILLS = {}
for what, start, act in (("安装", None, "install"), ("安装 有配置", "own", "install"), ("升级 A3", "A3", "install"), ("升级 A8", "A8", "install"), ("卸载", "N", "uninstall"), ("卸载 有配置", "ownN", "uninstall"),
                         ("卸载 换过整套", "whole", "uninstall"), ("卸载 移交 Z1", "Z1", "uninstall"), ("卸载 移交 Z2", "Z2", "uninstall"), ("卸载 移交 Zn", "Zn", "uninstall")):
    if start == "Zn" and not HAS_ZN:
        continue
    for part in range(4):
        @case(f"随机中断 {what} {part + 1}", "八-1", "七-1", "八-11", *(["八-2", "七-3"] if "移交" in what else []), *(["七-7"] if act == "install" else []), *(["八-4"] if "有配置" in what else []))
        def _(what=what, start=start, act=act, part=part):
            rnd = random.Random(f"{what}{part}{SEED}")
            hits = 0
            for i in range(ROUNDS):
                g = Game()
                own = start in ("own", "ownN", "whole") or i % 2 and start in ("A3", "A8")
                if start == "whole":
                    g.bepinex("x64", PROXY)
                elif own:
                    g.own(INI, OFF)
                if start and start[0] == "Z":
                    g.run(start), g.play(), g.run("N"), g.play(True, True)
                elif start in ("A3", "A8", "N"):
                    g.run(start), g.play(True, True)
                elif start in ("ownN", "whole"):
                    g.run("N"), g.play(True, True)
                hit = kill(g, "N", act, rnd)
                again = 0
                while hit and again < 2 and rnd.random() < 0.3:      # 重试时又断
                    kill(g, "N", act, rnd)
                    again += 1
                hits += hit
                kind = AFTER[(i + part) % len(AFTER)]
                if kind == "丢记录" and own:
                    kind = "直接重试"
                if not g.has(REC) and (start in ("Z1", "Z2") or kind == "装汉化"):      # 助手已经走了，旧汉化自己会删设置
                    g.mine = {h: n for h, n in g.mine.items() if n != CFG}
                g.log.append("之后 " + kind)
                try:
                    g.kept()
                    after(g, kind)
                    if act == "install" or i % 3 == 0:
                        g.run("N"), g.play(True)
                    g.run("N", "uninstall")
                    for z in {start if start and start[0] == "Z" else None, "Z1" if kind == "装汉化" and not (start or "").startswith("Z") else None} - {None}:
                        if g.has(Z + "AliceGearZhCN.dll"):
                            rc = g.run(z if not kind == "装汉化" else "Z1", "uninstall")
                            need(rc == 0, g.log[-1])
                    g.kept()
                    need(start == "whole" or kind == "装汉化" and start == "Zn" or kind == "丢记录" and "留着没动" in g.said[-1] or not g.has(PROXY) and not g.has(CORE) or "留着没动" in g.said[-1] and own_loader_notice(g.said[-1]), "引导没收走")
                    if own and kind != "用 A3 装":      # A3 会盖掉已经放回去的，内容在另存里
                        g.back(*([INI] if start != "whole" else ()))
                    need(not g.scraps(), g.scraps())
                except Wrong as e:
                    raise Wrong(f"第 {i} 次：{e}\n" + "\n".join(g.log))
                finally:
                    shutil.rmtree(g.box, True)
            KILLS.setdefault(what, []).append((ROUNDS, hits))
            return f"结束 {ROUNDS} 次，{hits} 次停在半路"


for part in range(6):
    @case(f"随机操作 {part + 1}", "八-14")
    def _(part=part):
        rnd = random.Random(f"ops{part}{SEED}")
        for i in range(ROUNDS):
            g = Game()
            rnd.choice([own_none, own_off, own_four, *SETUPS.values()])(g)
            try:
                for _ in range(9):
                    op = rnd.choice(["N+"] * 5 + ["N-"] * 3 + ["Z1+", "Z2+", "Zn+", "Z1-", "Zn-", "A3+", "A3-", "A8+", "A8-", "玩", "玩", "改设置", "改配置", "删", "弄坏", "加插件", "丢记录", "断"])
                    if op.startswith("Zn") and not HAS_ZN:
                        op = "Z2" + op[-1]
                    g.log.append("── " + op)
                    if op[-1] in "+-" and op != "断":
                        act = "install" if op[-1] == "+" else "uninstall"
                        if op == "Zn+" and g.read(INI) == b"what is this":
                            g.zh_retry(act, INI)
                        elif op.startswith("Zn") and g.read(PROXY) == b"x" * 99:
                            g.zh_retry(act, PROXY)
                        else:
                            g.run(op[:-1], act)
                    elif op in ("玩", "改设置"):
                        g.play(True, op == "改设置")
                    elif op == "改配置" and g.has(INI):
                        g.put(INI, g.read(INI) + f"# {i} {rnd.random()}\r\n".encode())
                    elif op in ("删", "弄坏"):
                        f = rnd.choice([PROXY, INI, CORE, DLL, INI + ".zhcn-backup", "BepInEx/core/0Harmony20.dll"])
                        g.mine = {h: n for h, n in g.mine.items() if n != f}      # 玩家自己弄没的
                        g.drop(f) if op == "删" else g.has(f) and g.put(f, rnd.choice([b"", b"x" * 99]))
                        g.log.append(f)
                    elif op == "加插件":
                        g.put("BepInEx/plugins/Other/other.dll", "别的插件")
                    elif op == "丢记录":
                        g.drop(REC, REC + ".recovery")
                    elif op == "断":
                        kill(g, "N", rnd.choice(["install", "uninstall"]), rnd)
                g.drop("BepInEx/plugins/Other/other.dll")
                final(g)
                g.check_outside()
            except Wrong as e:
                raise Wrong(f"第 {i} 串：{e}\n" + "\n".join(g.log))
            finally:
                shutil.rmtree(g.box, True)


def final(g):
    """乱来一通以后，照着提示都能装好、都能卸掉。"""
    if g.has(PROXY) and g.read(PROXY) == b"x" * 99:
        g.drop(PROXY)
    g.run("N"), g.play(True), g.run("N", "uninstall")
    need(not any(f.startswith(A) and not f.endswith(".dll") for f in g.tree()), "插件文件夹没清空")


@case("保留同目录用户设置与常驻静音偏好", "edited")
def _():
    for with_other in (False, True):
        g = Game()
        g.run("N"), g.play(True, True)
        files = {A + "runtime/resident.json": b'{"mute":true}', A + "本人设置.ini": b"", A + "MyAddon/options.ini": b"config",
                 A + "词包/玩家.tsv": "选择\t自定\n".encode(), "BepInEx/config/玩家.cfg": b"unchanged"}
        if with_other:
            files[A + "MyAddon/addon.dll"] = b"player"
        for f, data in files.items():
            g.own(f, data)
        for again in range(2):
            g.run("N")
            text = g.run("N","uninstall")
            need(all(g.read(f) == data for f, data in files.items()), "静音、配置或其他插件被挪走")
            need("resident.json" in text and not g.has(A + "runtime/session.json"), text)
            need(not g.has(RUN) and sum(f.endswith("/" + RUN) for f in g.tree()) == 1, "历史记录位置或去重异常")
            need(g.has(PROXY) == with_other, "对第三方插件的判断错误")
            g.kept()


@case("预置引导不因错误或异地清单被认领", "ledger")
def _():
    t = Game()
    t.run("N")
    for change, again in itertools.product(("主记录", "副本", "异地", "两份异地", "无目录"), (False, True)):
        g = Game()
        owned(g), g.run("N")
        for name in ([REC, REC + ".recovery"] if change == "两份异地" else [REC + ".recovery" if change == "副本" else REC]):
            row = json.loads(t.read(REC))
            if change in ("主记录", "副本"):
                row["gameDir"] = str(g.g)
            if change == "无目录":
                del row["gameDir"]
            g.put(name,json.dumps(row))
        if again:
            g.run("N")
        notice = g.run("N", "uninstall")
        need("留着没动" in notice, notice), g.back(), g.done(clean=False)


@case("预置同版官方引导仅剩根目录原件", "preinstalled", "placed")
def _():
    # 不以别的目录恰好也有同内容的文件当成已保护，四件分别核对。
    variants = json.loads((ROOT/"tests/partial-roots.json").read_text(encoding="utf8"))
    need(sha((ROOT/"lib"/variants["loader"]).read_bytes()) == variants["sha256"], "共用残件归档不符")
    need(variants["actions"] == ["install", "install", "uninstall"] and len(variants["sets"]) == 7, "残件用例缺失")
    for parts in variants["sets"]:
        need(all(sha(loader()[name]) == variants["files"][name] for name in parts), "残件本体与共同样本不同")
        partial_bootstrap(parts)


def partial_bootstrap(parts):
    g = Game()
    for name in parts:
        g.own(name, loader()[name])
    original = g.tree()
    first = g.run("N")
    g.run("N"), g.run("N", "uninstall"), g.kept()
    end = g.tree()
    for name in parts:
        copies = [p for p, h in end.items() if p.startswith(KEPT + "/") and p.endswith("/" + name) and h == original[name]]
        need(len(copies) <= 1 and (end.get(name) == original[name] or copies and KEPT in first), "根目录原件未保留或未提示 " + name)


@case("备份暂存后尚未写清单就卸载", "staging")
def _():
    for installed, payload in itertools.product((False, True), (b"", OFF[:8], OFF)):
        g = Game()
        if installed:
            g.bepinex()
        g.own(INI, OFF)
        for path in (INI + ".zhcn-old", INI + ".zhcn-new", "BepInEx/plugins/other.dll", "BepInEx/data.aga-new.txt"):
            g.own(path, "玩家原件 " + path)
        # 写旁侧备份前已经完成了一次另存，真实中断可发生在创建、部分写或刷新之后。
        g.put(KEPT + "/20261228-105318/" + INI, OFF)
        root = g.tree()
        tmp = INI + ".zhcn-backup.aga-new"
        g.put(tmp, payload)
        text = g.run("N", "uninstall")
        after = g.tree()
        saved = [path for path in after if path.startswith(KEPT + "/") and path.endswith("/" + tmp)]
        need(not g.scraps() and len(saved) == 1 and g.read(saved[0]) == payload and saved[0] in text.replace(chr(92), "/"),
             "中断后暂存没有原样另存并告知 " + text)
        need({k: v for k, v in after.items() if k not in saved} == root, "清理临时件时动了其他文件")
        g.run("N", "uninstall")
        need(after == g.tree(), "重试又动了文件")
        g.run("N"), g.bootable()
        kept = g.run("N", "uninstall")
        need("other.dll" in kept and ".zhcn-backup" in kept and g.read(INI + ".zhcn-backup") == OFF
             and g.has(PROXY) and g.has(CORE), "别的插件还在时应继续可用并告知原件位置")
        need(all(g.tree().get(path) == value for path, value in after.items() if path != INI), "影响了其他插件或原件")
        other = "BepInEx/plugins/other.dll"
        moved = g.box / "other.dll"
        g.path(other).rename(moved)
        g.run("N"), g.bootable(), g.run("N", "uninstall")
        g.path(other).parent.mkdir(parents=True, exist_ok=True)
        moved.rename(g.path(other))
        g.kept(), g.back(INI)
        final = g.tree()
        need(not g.scraps() and all(final.get(path) == value for path, value in after.items()), "插件移出后再次装卸影响了已有原件")
    g = Game()
    g.own(INI, OFF)
    g.own(INI + ".zhcn-backup", b"unknown original")
    before = g.tree()
    g.run("N", "uninstall")
    need(g.tree() == before, "无清单时把旁侧备份当成临时件了")


@case("相同字节放在不同位置与多份空原件", "placed")
def _():
    for empty in (True, False):
        g = Game()
        pre = {INI:b"" if empty else loader()[CORE], DLL:b"" if empty else loader()[PROXY], CFG:b"", LOG:b"",
               CORE + ".aga-new":b"" if empty else loader()[INI], INI + ".zhcn-old":b"old", INI + ".zhcn-new":b"new",
               INI + ".zhcn-backup.aga-new":b"player temp", REC + ".aga-new":b"notes", DLL + ".aga-new":b"user backup"}
        for path, data in pre.items():
            g.put(path, data)
        text = g.run("N")
        need(KEPT in text, text)
        g.run("N"), g.run("N","uninstall")
        for path,data in pre.items():
            stored = [f for f in g.tree() if f.startswith(KEPT + "/") and f.endswith("/" + path) and g.read(f) == data]
            need(g.read(path) == data or stored, "没按原位置保留 " + path)
            need(all(f.split("/", 2)[-1] == path for f in stored), "保留目录嵌套，原相对路径有误 " + path)
            if path in (DLL, DLL + ".aga-new"):
                need(len(stored) == 1 and f"原来的 {Path(path)} 另存到了 {g.g / stored[0]}" in text.splitlines(),
                     "同名临时件与插件须分别另存、各给出真实位置 " + path)
        need(g.read(INI) == pre[INI] and g.read(LOG) == b"" and g.read(CFG) == b"", "空原件原位还原不全")


@case("带引号的目标和同名非目标开关", "config")
def _():
    for missing, active in itertools.product((False, True), (False,True)):
        g = Game()
        g.bepinex("new", *((PROXY,) if missing else ()))
        val = b"true" if active else b"false"
        data = b'[General]\r\nenabled=' + val + b'\r\ntarget_assembly=".\\BepInEx\\core\\BepInEx.Preloader.dll"\r\n[Custom]\r\nenabled=false\r\ntarget_assembly="custom"\r\n'
        g.own(INI,data),g.run("N")
        need(g.read(INI) == data.replace(b"enabled=false", b"enabled=true", 1) if not active else g.read(INI)==data, "改了其他节")
        g.run("N","uninstall"), g.back()


@case("旧汉化卸载前的设置和手改词包", "edited", "older")
def _():
    cfg = "BepInEx/config/alicegear.zhcn.cfg"
    for z, first in itertools.product(("Z1", "Z2artbase", "Z2penbase", "Z2"), (False, True)):
        g = Game()
        need(g.run(z) == 0, g.log[-1])
        originals = {cfg:b"mine", Z+"zh.pack":b"custom text", "BepInEx/config/玩家词典.tsv":b"my words"}
        for path, data in originals.items():
            g.own(path, data)
        g.run("N"), g.run("N")
        for key in (("N",z) if first else (z,"N")):
            result = g.run(key,"uninstall")
            need(key=="N" or not result, g.log[-1])
        g.kept()
        for path,data in originals.items():
            if g.read(path) == data:
                continue
            saved = [p for p in g.tree() if p.startswith(KEPT+"/") and p.endswith("/"+path) and g.read(p)==data]
            need(len(saved)==1 and KEPT in "".join(g.said), "未按原相对路径另存旧汉化可能删除的用户文件 " + path)




# 同一份短旧配置，最初写给旧引导或写给新引导，最后可能完全无法从当前文件区分。
# 只有开关被改、写入工具短模板、工具自身安装了核心时，才能按各自已知写法复原。
for title, version, ini, missing_proxy, cover in (
    ("旧套新配置", "x64", OFF, False, False),
    ("新套旧配置缺代理", "new", OFF_OLD, True, False),
    ("新套旧配置", "new", OFF_OLD, False, False),
    ("旧套短配置后换成新套", "x64", OFF_OLD, False, True),
    ("旧套缺目标行", "x64", b"[UnityDoorstop]\r\nenabled=false\r\n", False, False),
    ("新套缺目标行", "new", b"[General]\nenabled=false\n", False, False),
):
    @case("配置归属 " + title, "preinstalled")
    def _(version=version, ini=ini, missing_proxy=missing_proxy, cover=cover):
        g = Game()
        old = loader(version).copy()
        if missing_proxy:
            old.pop(PROXY)
        old[INI] = ini
        for p,b in old.items():
            g.own(p,b)
        for _ in range(2):
            g.run("N")
            g.bootable()
        if cover:
            for p,b in loader().items():
                g.own(p,b)
        notice = g.run("N","uninstall")
        expected = loader() if cover else old
        if version == "new" or cover:
            expected = {**expected, INI:loader()[INI]}
            need(g.read(INI+".zhcn-backup") == ini and reported_backup(g, notice), "没有保留原件或说明原件位置")
        else:
            need(not g.has(INI+".zhcn-backup"), "配置已放回，不能再留多余的旁件")
        need(g.has(PROXY) != missing_proxy, "没有按原归属处理缺失的启动代理")
        need(not g.has(DLL), "卸载后还有助手插件")
        g.kept()
        need(all(g.read(p) == b for p,b in expected.items()), "现用配置或引导与预期不符")


def preinstalled_order(version, issue, order, remove):
    g = Game()
    original = loader(version).copy()
    if issue == "补齐":
        original.pop("BepInEx/core/MonoMod.Utils.dll")
    else:
        off, count = re.subn(rb"(?im)^([ \t]*enabled[ \t]*=[ \t]*)true\b", rb"\g<1>false", original[INI])
        need(count == 1 and off != original[INI], "夹具中未找到唯一的启用开关")
        original[INI] = off
    for p,b in original.items():
        g.own(p,b)
    for tool in order:
        g.run(tool)
        g.bootable(Z+"AliceGearZhCN.dll" if tool=="Zn" else DLL)
        need(issue == "补齐" or g.read(CORE) == original[CORE], "换掉了玩家原本完整的核心")
    # 旧核心若必须成套换代，仍须恢复原有缺件状态。只补 DLL 时用户的核心没换，补件应保留。
    single = issue == "补齐" and g.read(CORE) == original[CORE]
    if issue == "补齐":
        if single:
            need(not g.has(CORE+".zhcn-backup"), "仅补组件却多出核心旁备")
        else:
            need(version == "x64" and g.read(CORE) == loader()[CORE]
                 and g.read(CORE+".zhcn-backup") == original[CORE], "没有证实安装时整套换代")
    expected = loader(version) if single else original
    if issue == "换代":
        expected = loader("new" if version == "x64" else "x64")
        for p,b in expected.items():
            g.own(p,b)
    for i,tool in enumerate(remove):
        g.run(tool,"uninstall")
        if issue == "换代":
            need(all(g.read(p) == b for p,b in expected.items()), "卸载动了玩家后来覆盖的整套引导")
        if i+1 < len(remove):
            peer = remove[i+1]
            need(good_zh(g) if peer=="Zn" else g.has(DLL) and sha(g.read(DLL)) == Game.plugin, "保留方载荷有变化")
            g.bootable(Z+"AliceGearZhCN.dll" if peer=="Zn" else DLL)
    result = g.tree()
    changed = [p for p,b in expected.items() if result.get(p) != sha(b)]
    if single:
        check_mended(g, ["BepInEx/core/MonoMod.Utils.dll"], expected)
    extra = []
    if issue == "换代":
        need(g.read(INI+".zhcn-backup") == original[INI] and reported_backup(g, g.said[-1]), "换代后缺原件或原件位置提示")
    for p,h in result.items():
        if p in expected or p in g.base:
            continue
        if issue == "换代" and (p == INI+".zhcn-backup" or p in original and h == sha(original[p])):
            continue
        # 另存原件必须确有告知，且相对路径和文件摘要均对应安装前的那一件。
        parts = p.split("/",2)
        if len(parts) == 3 and parts[0] == KEPT and KEPT in "\n".join(g.said) and parts[2] in original and sha(original[parts[2]]) == h:
            continue
        extra.append(p)
    need(not changed and not extra, f"原件变化 {changed}，残留 {extra}")
    g.kept()


orders = [(("N",), ("N",))]
if HAS_ZN:
    orders.append((("Zn",), ("Zn",)))
    orders.extend(itertools.product(itertools.permutations(("N","Zn")), repeat=2))

for issue,version,(order,remove) in itertools.product(("停用","补齐","换代"), ("x64","new"), orders):
    title = issue + ("5.4.21" if version == "x64" else "5.4.23.6")
    @case(f"预装 {title} {'-'.join(order)} 卸 {'-'.join(remove)}", "preinstalled")
    def _(version=version, issue=issue, order=order, remove=remove):
        preinstalled_order(version, issue, order, remove)


def beside(g):
    """旁边的安装前备份。"""
    return {p: h for p, h in g.tree().items() if p.endswith(".zhcn-backup")}


for installer in (("N", "Zn") if HAS_ZN else ("N",)):
    @case("整套盖回后旧备份收进保留目录 " + installer, "preinstalled")
    def _(installer=installer):
        for edited in (False, True):
            g = Game()
            g.bepinex("x64", PROXY)
            g.own(CFG+".zhcn-backup", "更早留下的设置")
            g.run(installer)
            original = loader("x64")
            saved = beside(g)
            need(len(saved) > 5 and g.read(CORE) == loader()[CORE], "没有形成整套临时替换")
            g.bepinex("x64")
            if edited:
                g.own(INI, original[INI] + b"# mine\r\n")
            now = {p: g.read(p) for p in original}
            g.run(installer, "uninstall")
            text = g.said[-1]
            # 重新解压的和安装前一模一样时，分不出换没换过，两句都对。汉化只比核心一件
            need("游戏里的 BepInEx 已经换过，没有动它" in text or (not edited or installer == "Zn") and "BepInEx 是你自己装的，留着没动" in text, "没说清 BepInEx 留着 " + text)
            need(not beside(g) and ".zhcn-backup" not in text and str(g.g / KEPT) in text, "旧备份还在旁边，或没说收到哪里 " + text)
            need(all(any(p.startswith(KEPT+"/") and p.endswith("/"+n[:-12]) and v == h for p, v in g.tree().items()) for n, h in saved.items()), "旧备份没有全部收进保留目录")
            need(all(g.read(p) == b for p, b in now.items()), "卸载动了玩家盖上去的整套")
            need(not g.has(DLL) and not g.has(Z+"AliceGearZhCN.dll"), "还有可加载的工具插件")
            g.kept()

SHORT = OFF_OLD.replace(b"false", b"true")
PRELOAD = "BepInEx/core/BepInEx.Preloader.dll"
SHARED = ("BepInEx/core/MonoMod.Utils.dll", "BepInEx/core/Mono.Cecil.dll")


def verify_user_loader(g, original):
    """原件必须仍在原处，或已提示另存到同一相对路径，文件内容不变。"""
    for name, data in original.items():
        if g.read(name) != data:
            copies = [n for n, h in g.tree().items() if n.startswith(KEPT+"/") and n.endswith("/"+name) and h == sha(data)]
            need(copies and KEPT in "\n".join(g.said), "原件不在原位也没有可靠副本 " + name)
    need(not g.has(DLL) and not g.has(Z+"AliceGearZhCN.dll"), "卸载后还有活动插件")
    g.kept()


# 旧代理读短模板，新代理读整模板。归属、代理和备份三者要一起看。
for mode in ("缺配置", "同字节已有", "原有旧配置后换短", "新写法原件", "自定义变更", "换成另一代", "短模板旁有备份"):
    for order, remove in orders:
        @case(f"短配置 {mode} {'-'.join(order)} 卸 {'-'.join(remove)}", "preinstalled")
        def _(mode=mode, order=order, remove=remove):
            g = Game()
            before = loader("x64").copy()
            old_config = before.pop(INI)
            original = {"同字节已有": SHORT, "原有旧配置后换短": old_config,
                        "新写法原件": OFF, "短模板旁有备份": OFF_OLD}.get(mode)
            if original is not None:
                before[INI] = original
            for name, data in before.items():
                g.own(name, data)
            for tool in order:
                g.run(tool)
                g.bootable(DLL if tool == "N" else Z+"AliceGearZhCN.dll")
            if mode == "自定义变更":
                g.own(INI, g.read(INI) + b"# custom\r\n")
            elif mode == "换成另一代":
                g.own(INI, loader()[INI] if g.read(INI) == SHORT else SHORT)
            elif mode == "原有旧配置后换短":
                g.own(INI, SHORT)
            if mode in ("自定义变更", "换成另一代", "原有旧配置后换短"):
                before[INI] = g.read(INI)
            for tool in remove:
                g.run(tool, "uninstall")
            need(g.read(INI) == before.get(INI), "配置未按原归属处理 " + str((mode, order, remove)))
            need(not g.has(INI+".zhcn-backup"), "多余配置旁件")
            need(all(g.read(p) == b for p, b in before.items()), "原件未还原")
            verify_user_loader(g, before)


for issue, (order, remove) in itertools.product(("全零", "截断"), orders):
    @case(f"预加载器{issue} {'-'.join(order)} 卸 {'-'.join(remove)}", "preinstalled")
    def _(issue=issue, order=order, remove=remove):
        g = Game()
        first = loader().copy()
        raw = first[PRELOAD]
        first[PRELOAD] = bytes(len(raw)) if issue == "全零" else raw[:len(raw)//2]
        for n, data in first.items():
            g.own(n, data)
        for tool in order:
            g.run(tool)
            g.bootable(DLL if tool == "N" else Z+"AliceGearZhCN.dll")
            need(g.read(PRELOAD) == raw, "现代预加载器没有补好")
        for tool in remove:
            g.run(tool, "uninstall")
        verify_user_loader(g, first)
        need(all(g.read(n) == data for n, data in first.items() if n != PRELOAD), "处理一个损坏件却改动了其他原件")


def check_mended(g, components, expected):
    """对照实际补件目录。只统计工具补过的文件，不把原来就有的其他组件算进去。"""
    need(all(g.read(n) == expected[n] for n in components), "补好的组件被删掉或被坏件盖回")
    lines = [text for text in g.said if "补上" in text or "补好" in text or "补齐" in text]
    need(lines, "没有说明会留下补好的组件")
    if len(components) <= 5:
        need(any(all(str(g.path(n)) in text for n in components) for text in lines), "提示未逐个列出补好的组件")
    else:
        need(any(str(g.path("BepInEx/core")) + f"（{len(components)} 个文件）" in text for text in lines), "补件未汇总或数量不符")


for tool in (("N", "Zn") if HAS_ZN else ("N",)):
    @case("补件提示和代理 " + tool, "preinstalled")
    def _(tool=tool):
        extras = ["BepInEx/core/" + n + ".dll" for n in ("MonoMod.Utils", "Mono.Cecil", "Mono.Cecil.Mdb",
                                                         "Mono.Cecil.Pdb", "Mono.Cecil.Rocks", "MonoMod.RuntimeDetour")]
        for count in (0, 5, 6):
            g = Game()
            g.missing = extras[:count]
            g.bepinex("new", PROXY, *g.missing)
            g.run(tool)
            g.run(tool)
            g.bootable(Z+"AliceGearZhCN.dll" if tool == "Zn" else DLL)
            g.run(tool, "uninstall")
            text = g.said[-1]
            need(not g.has(PROXY) and "移出 winhttp.dll" not in text, "不应让玩家移走已撤回的代理 " + text)
            if count:
                check_mended(g, g.missing, loader())
                need("没有记录能确认" not in text, "补件后不应提示不确定归属")
            need(all(g.read(n) == b for n,b in loader().items() if n != PROXY), "修补后动了玩家自己的引导")
            need(not g.has(DLL) and not g.has(Z+"AliceGearZhCN.dll"), "卸载后还有活动插件")
            g.kept()


# 玩家核心没有被工具换掉。组件被补好后玩家可能覆盖同版或另一代，同字节也不代表能删除。
for bad, name, (order, remove) in itertools.product((False, True), SHARED, orders):
    issue = "全零" if bad else "缺件"
    @case(f"补单后覆盖 {issue} {name.split('/')[-1]} {'-'.join(order)} 卸 {'-'.join(remove)}", "preinstalled")
    def _(bad=bad, name=name, order=order, remove=remove):
        installed, older = loader(), loader("x64")
        need(older[name] == installed[name] and all(older[n] != installed[n] for n in (CORE, PROXY, PRELOAD)), "补单换代样本不正确")
        for overlay, again in ((False, False), (True, False), (True, True)):
            g = Game()
            g.bepinex("new", name)
            damage = bytes(len(installed[name]))
            if bad:
                g.own(name, damage)
            def exact(expected):
                changed = [n for n, data in expected.items() if g.read(n) != data]
                need(not changed, f"玩家引导变动 {name} 后盖 {overlay} 重装 {again} 差异 {changed}")
            for tool in order:
                g.run(tool)
                exact(installed)
            if overlay:
                g.bepinex("x64")
            wanted = older if overlay else installed
            if again:
                g.run(order[0])
                exact(wanted)
            for i, tool in enumerate(remove):
                g.run(tool, "uninstall")
                exact(wanted)
                if i+1 < len(remove):
                    peer = remove[i+1]
                    need(good_zh(g) if peer == "Zn" else g.has(DLL) and sha(g.read(DLL)) == Game.plugin, "补单后另一方插件变化")
                    g.bootable(Z+"AliceGearZhCN.dll" if peer == "Zn" else DLL)
            check_mended(g, [name], wanted)
            if bad:
                need(any((f == name+".zhcn-backup" or f.startswith(KEPT+"/") and f.endswith("/"+name))
                         and h == sha(damage) for f,h in g.tree().items()), "被替换的坏件原件不见了")
            need(not g.has(DLL) and not g.has(Z+"AliceGearZhCN.dll"), "卸载后还有活动插件")
            g.kept()


for broken, (order, remove) in itertools.product(SHARED, orders):
    @case(f"坏件后盖 {broken.split('/')[-1]} {'-'.join(order)} 卸 {'-'.join(remove)}", "preinstalled")
    def _(broken=broken, order=order, remove=remove):
        old = loader("x64")
        need(old[broken] == loader()[broken], "必须用两代同字节的组件")
        for again in (False, True):
            g = Game()
            g.bepinex("x64")
            bad = bytes(len(old[broken]))
            g.own(broken, bad)
            for tool in order:
                g.run(tool)
            need(g.read(broken) == old[broken] and g.read(CORE) == loader()[CORE], "未形成整套替换现场")
            g.bepinex("x64")
            if again:
                g.run(order[0])
            for tool in remove:
                g.run(tool, "uninstall")
                need(all(g.read(n) == data for n, data in old.items()), f"把后来装好的组件换回了损坏件 {broken} 重装 {again}")
            verify_user_loader(g, {**old, broken:bad})


def blocked(g, path, act, times=1):
    """占住一个文件点几次，每次都该说清是哪个被占着。"""
    for _ in range(times):
        lock = Hold(g.path(path), share=1)
        try:
            text = g.run("N", act, refuse="写不进去")
        finally:
            held = lock.end()
        need(held and path.replace("/", "\\") in text, "未占住或没说清 " + path)


def closed(which):
    """官方那套，只是把开关关了。"""
    files = loader(which).copy()
    files[INI], n = re.subn(rb"(?im)^([ \t]*enabled[ \t]*=[ \t]*)true\b", rb"\g<1>false", files[INI])
    need(n == 1, "夹具中未找到唯一的启用开关")
    return files


def untouched(g, files, why):
    changed = [n for n, b in files.items() if g.read(n) != b]
    need(not changed, f"{why}，变了 {changed}\n" + "\n".join(g.log))


@case("换过整套卸完，以后再装再卸", "preinstalled", "recover")
def _():
    # 旧备份留在旁边的话，第二轮卸载会把最早那套残缺的换回来
    for swapped in (True, False):
        g = Game()
        g.bepinex("x64", PROXY)
        if swapped:
            g.run("N"), g.bepinex("x64"), g.run("N", "uninstall")
        else:
            blocked(g, CORE, "install"), g.run("N", "uninstall")
        g.bepinex()
        for _ in range(2):
            g.run("N"), g.play(), g.run("N", "uninstall")
            untouched(g, loader(), f"后来换上的整套被动了，之前换过 {swapped}")
        need(not beside(g), "还有旧备份在旁边")
        g.kept()


@case("旧汉化还在时盖过整套再卸助手", "older")
def _():
    # 旧汉化卸载时按清单全删，玩家盖上去的整套和改过的设置要先有副本
    for z, zfirst in itertools.product(("Z1", "Z2"), (True, False)):
        g = Game()
        for k in ((z, "N") if zfirst else ("N", z)):
            g.run(k), g.play()
        g.bepinex("x64"), g.own(CFG, f"# 我改的设置 {z}")
        g.run("N", "uninstall"), need(g.run(z, "uninstall") == 0, g.log[-1]), g.kept()


@case("装好以后 BepInEx.dll 坏了或不见了", "preinstalled", "recover")
def _():
    good = loader()[CORE]
    zero = bytes(len(good))
    rows = [(CORE, whole, False, bad) for whole in (False, True) for bad in (None, b"", zero, good[:len(good) // 2])]
    rows += [(CORE, whole, True, bad) for whole in (False, True) for bad in (None, zero)] + [(SHARED[0], True, False, zero)]
    for path, whole, held, bad in rows:
        g = Game()
        before = loader("x64").copy() if whole else {INI: OFF}
        before.pop(PROXY, None)
        for n, b in before.items():
            g.own(n, b)
        g.run("N"), g.play(), g.drop(path)
        if bad is not None:
            g.own(path, bad)
        blocked(g, INI, "uninstall") if held else None
        text = g.run("N", "uninstall")
        untouched(g, before, f"原件没放回，原来就有整套 {whole}，占过配置 {held}")
        need(not [n for n in loader() if n not in before and g.has(n)] and not beside(g), "工具放的没收走 " + text)
        need("已经换过" not in text and "你自己装的" not in text, "坏件不算玩家换的 " + text)
        need(bad is None or held or f"原来的 {Path(path)} 另存到了 " in text, "没说坏件在哪 " + text)
        g.kept()


@case("玩家自己的 BepInEx.dll 后来不见了", "preinstalled")
def _():
    for which in ("x64", "new"):
        g = Game()
        g.bepinex(which), g.run("N"), g.drop(CORE)
        g.mine = {h: n for h, n in g.mine.items() if n != CORE}
        text = g.run("N", "uninstall")
        untouched(g, {n: b for n, b in loader(which).items() if n != CORE}, "别的组件是玩家的")
        need("也删掉了" not in text and "留着没动" in text, text), g.kept()


@case("玩家的 BepInEx 关着又缺代理，卸载时占住配置", "recover")
def _():
    for count in (0, 1, 2):
        g = Game()
        before = closed("new")
        del before[PROXY]
        for n, b in before.items():
            g.own(n, b)
        g.run("N"), blocked(g, INI, "uninstall", count)
        text = g.run("N", "uninstall")
        untouched(g, before, f"占住 {count} 次后没还原")
        need(not g.has(PROXY) and not beside(g) and "安装时补上的 winhttp.dll 已经收走，这套 BepInEx 现在不会启动" in text, text), g.kept()
    g = Game()
    g.bepinex("x64", INI), g.run("N")
    text = g.run("N", "uninstall")
    need(not g.has(INI) and "安装时补上的 doorstop_config.ini 已经收走" in text, text), g.back(), g.kept()


@case("卸载提示不刷屏", "edited")
def _():
    other = "BepInEx/plugins/Other/other.dll"
    for plugin, cover in itertools.product((False, True), repeat=2):
        g = Game()
        g.bepinex("x64", PROXY), g.run("N"), g.play()
        g.own(other, "别的插件") if plugin else None
        if cover:
            g.bepinex("x64"), g.own(INI, loader("x64")[INI] + b"# mine\r\n")
        text = g.run("N", "uninstall")
        need(len(text.splitlines()) <= 13, f"{len(text.splitlines())} 行 " + text)
        need(bool(beside(g)) == plugin and ("等 " in text) == plugin, "别的插件还在用才留在旁边，只列前 5 个 " + text)
        need(plugin or cover or put_back(g, text, "BepInEx/core/0Harmony.dll") and put_back(g, text, CORE), text)
        g.kept()
    if not HAS_ZN:
        return
    g = Game()      # 汉化先换下的六份坏组件，由助手收尾
    names = ["BepInEx/core/" + n + ".dll" for n in ("MonoMod.Utils", "Mono.Cecil", "Mono.Cecil.Mdb", "Mono.Cecil.Pdb", "Mono.Cecil.Rocks", "MonoMod.RuntimeDetour")]
    g.bepinex("new", *names)
    for n in names:
        g.own(n, bytes(99))
    g.run("Zn"), g.run("N"), g.run("Zn", "uninstall")
    left, text = beside(g), g.run("N", "uninstall")
    need(len(left) <= 5 or f"等 {len(left)} 个" in text and sum(str(g.g / n) in text.splitlines() for n in left) == 5, text), g.kept()


def bad_proxies():
    good = loader()[PROXY]
    return {"空的": b"", "一个字节": b"\0", "全零": bytes(len(good)), "一半": good[:len(good) // 2], "七成": good[:len(good) * 7 // 10],
            "少一个字节": good[:-1], "32 位": loader("x86")[PROXY]}


def bad_saved(g, text, bad):
    """坏的 winhttp.dll 不在游戏目录里，按提示的路径读得到。"""
    shown = re.findall(r"(?m)^原来的 winhttp\.dll 另存到了 (.+)$", text)
    need(PROXY + ".zhcn-backup" not in g.tree() and any(g.read(Path(f).relative_to(g.g).as_posix()) == bad for f in shown), "没说坏的 winhttp.dll 在哪 " + text)


for which in (None, "x64", "new"):
    @case("坏的 winhttp.dll " + {None: "空目录", "x64": "5.4.21", "new": "5.4.23.6"}[which], "config", "recover")
    def _(which=which):
        own = loader(which) if which else {}
        rest = {n: b for n, b in own.items() if n != PROXY}
        for (title, bad), later in itertools.product(bad_proxies().items(), (False, True)):
            g = Game()
            for n, b in own.items():
                g.own(n, b)
            if later:
                g.run("N"), g.own(PROXY, bad)
            else:
                g.own(PROXY, bad), bad_saved(g, g.run("N"), bad)
            text = g.run("N", "uninstall")
            need(not g.has(PROXY), f"{title}，装好以后才坏 {later}：游戏目录里还有 winhttp.dll")
            bad_saved(g, text, bad) if later else None
            untouched(g, rest, f"{title}，装好以后才坏 {later}")
            need(which or not g.has(CORE), "引导没收走"), g.kept()


@case("坏的 winhttp.dll 旧版留在旁边", "config", "older")
def _():
    # beta.8 会把空的当原件留在旁边，后来的汉化也会接着登记
    for z, again in itertools.product((None, "Z1", "Z2"), (False, True)):
        g = Game()
        g.own(PROXY, b""), g.run("A8"), need(g.read(PROXY + ".zhcn-backup") == b"", "没造出旧备份")
        need(z is None or g.run(z) == 0, g.log[-1])
        text = (g.run("N") if again else "") + "\n" + g.run("N", "uninstall")
        bad_saved(g, text, b""), need("备份不见了" not in text, text)
        need(z is None or g.run(z, "uninstall") == 0, g.log[-1])
        need(not g.has(PROXY) and not g.has(CORE), "坏件被放回，或引导没收走"), g.kept()


for held in (CORE, "BepInEx/core/HarmonyXInterop.dll", PROXY):
    @case("整套替换中途卸载 " + held.split("/")[-1], "recover")
    def _(held=held):
        g = Game()
        original = loader("x64").copy()
        original[SHARED[0]] = bytes(len(original[SHARED[0]]))
        for n, data in original.items():
            g.own(n, data)
        lock = Hold(g.path(held), share=1)
        try:
            g.run("N", refuse="写不进去")
        finally:
            locked = lock.end()
        need(locked, "未真正占到指定文件")
        if held == CORE:
            need(all(g.read(n) == data for n, data in original.items()), "换入核心之前已改动原件")
        if held == PROXY:
            need(g.read(CORE) == loader()[CORE] and g.read(INI) == loader()[INI] and g.read(PROXY) == original[PROXY],
                 "未停在代理替换前")
        text = g.run("N", "uninstall")
        need(("BepInEx 是你自己装的，留着没动" in text) == (held == CORE) and "已经换过" not in text and not beside(g), "没换成就卸，不该说换过或留下备份 " + text)
        need(all(g.read(n) == data for n, data in original.items()), "取消安装后没能放回全部原件")
        need(not [p for p in loader() if p not in original and g.has(p)], "卸载留下了新组件")
        verify_user_loader(g, original)
        # 装全了再卸，占住最后放回的核心和插件。先放回的原件里有坏的，重试时不能当成装上去的坏件又收走
        g.run("N"), blocked(g, CORE, "uninstall"), blocked(g, DLL, "uninstall")
        text = g.run("N", "uninstall")
        untouched(g, original, "重试以后原件不全"), need("安装前的 BepInEx 已经放回去了" in text and not beside(g), text)
        verify_user_loader(g, original)


for original_proxy, count in itertools.product((False, True), (1, 2)):
    phase = "还原" if original_proxy else "移除"
    @case(f"卸完代理再占配置 {phase} {count}次", "recover")
    def _(original_proxy=original_proxy, count=count):
        g = Game()
        if original_proxy:
            old = loader("x64").copy()
            old[SHARED[0]] = bytes(len(old[SHARED[0]]))
        else:
            old = {INI: OFF}
        for path, data in old.items():
            g.own(path, data)
        g.run("N")
        need(g.read(PROXY) == loader()[PROXY] and g.read(INI) != old[INI], "没有换入启动代理和配置")
        for _ in range(count):
            lock = Hold(g.path(INI), share=1)
            try:
                g.run("N", "uninstall", refuse="写不进去")
            finally:
                locked = lock.end()
            need(locked and g.read(PROXY) == old.get(PROXY) and g.read(INI+".zhcn-backup") == old[INI],
                 "没有停在代理已处理、配置尚未还原的中间状态")
        g.run("N", "uninstall")
        need(all(g.read(p) == b for p, b in old.items()) and not g.has(INI+".zhcn-backup"), "重试卸载后原件没有归位")
        verify_user_loader(g, old)


# 不能把和另一代模板完全相同的原件当作自己写的配置。
for gen, (order, remove) in itertools.product(("旧套整模板", "新套短模板"), orders):
    @case(f"换掉前先备份 {gen} {'-'.join(order)} 卸 {'-'.join(remove)}", "preinstalled")
    def _(gen=gen, order=order, remove=remove):
        g = Game()
        orig = loader("x64" if gen == "旧套整模板" else "new").copy()
        orig[INI] = loader()[INI] if gen == "旧套整模板" else SHORT
        for n, b in orig.items():
            g.own(n, b)
        for tool in order:
            g.run(tool)
            need(g.read(INI+".zhcn-backup") == orig[INI], "未保留原模板 " + tool)
            g.bootable(DLL if tool == "N" else Z+"AliceGearZhCN.dll")
        for tool in remove:
            g.run(tool, "uninstall")
        if gen == "旧套整模板":
            need(g.read(INI) == orig[INI] and not g.has(INI+".zhcn-backup"), "没有按原样放回整模板")
        else:
            need(g.read(INI) == loader()[INI] and g.read(INI+".zhcn-backup") == SHORT
                 and reported_backup(g, g.said[-1]), "未保留现有整模板与原短模板，或缺位置提示")
        verify_user_loader(g, orig)


# 有的旧版只把配置列进 backup，未在 loader 中重复登记。直接卸、升后再卸两种路径都要恢复开关。
for owner, (tpl, version) in itertools.product(("A1", "A3", "A4", "A8", "Adev"), (("整", "new"), ("短", "x64"), ("官方", "x64"))):
    @case("同版预置关 " + owner + " " + tpl, "older")
    def _(a=owner, tpl=tpl, version=version):
        for direct in (True, False):
            g = Game()
            original = loader(version).copy()
            if tpl == "短":
                original[INI] = OFF_OLD
            else:
                original[INI], n = re.subn(rb"(?im)^([ \t]*enabled[ \t]*=[ \t]*)true\b", rb"\g<1>false", original[INI])
                need(n == 1, "夹具中未找到唯一的启用开关")
            for p, b in original.items():
                g.own(p, b)
            g.run(a)
            if not direct:
                g.run("N")
            g.run("N", "uninstall")
            changed = [p for p, b in original.items() if g.read(p) != b]
            need(not changed, f"{a} 直接卸载 {direct} 还原后变化 {changed}")
            verify_user_loader(g, original)


ZONE = b"[ZoneTransfer]\r\nZoneId=3\r\n"
for tool, version in itertools.product(("N", "Zn") if HAS_ZN else ("N",), ("x64", "new")):
    @case("浏览器下载后使用 " + tool + " " + version, "preinstalled")
    def _(tool=tool, version=version):
        g = Game()
        g.bepinex(version)
        g.downloaded(tool)
        for action in ("install", "check", "install"):
            g.run(tool, action)
            g.bootable(DLL if tool == "N" else Z+"AliceGearZhCN.dll")
            need(all(g.read(n) == data for n, data in loader(version).items()), "操作中替换了原件")
        g.run(tool, "uninstall")
        need(all(g.read(n) == data for n, data in loader(version).items()), "动了玩家预装的引导")
        need(not g.has(DLL) and not g.has(Z+"AliceGearZhCN.dll"), "没有卸掉插件")
        g.kept()


def overlay_order(order, remove):
    g = Game()
    for tool in order:
        g.run(tool)
        g.play(True)
    g.bepinex("x64")
    original = loader("x64")
    for i,tool in enumerate(remove):
        g.run(tool, "uninstall")
        changed = [p for p,b in original.items() if g.read(p) != b]
        need(not changed, f"{order} 卸 {tool} 后改动玩家后装的完整 5.4.21 {changed}")
        if i+1 < len(remove):
            peer = remove[i+1]
            need(good_zh(g) if peer == "Zn" else g.has(DLL) and sha(g.read(DLL)) == Game.plugin, "共装时保留方载荷有变化")
            g.bootable(Z+"AliceGearZhCN.dll" if peer == "Zn" else DLL)
    need(not g.has(DLL) and not g.has(Z+"AliceGearZhCN.dll"), "双卸后还有活动插件")
    g.kept()


@case("安装后玩家改装完整旧引导 仅助手", "preinstalled")
def _():
    overlay_order(("N",), ("N",))


@case("第三方组件可用或损坏", "preinstalled", "recover")
def _():
    # 模拟同名、不同小版本的依赖，仅在内存改夹具中的元数据，不把它当成历史包或更早版本的真实安装。
    g = Game()
    g.bepinex("x64")
    name = "BepInEx/core/0Harmony.dll"
    data = bytearray(g.read(name))
    marker = bytes.fromhex("048000000200090000000000")
    need(data.count(marker) == 1, "模拟用版本位置不唯一")
    data[data.index(marker)+6] = 7
    g.own(name, bytes(data))
    g.own("BepInEx/plugins/Other/Other.dll", b"MZother")
    need(g.run("A3") == 0 and g.read(name) == data, "旧助手无法保留模拟组件")
    g.play(True)
    g.run("N"), g.run("N","check"), g.run("N","uninstall")
    g.back()
    need(g.read(name) == data and g.has(PROXY), "可读取的同名依赖被替换")
    for change, sample in itertools.product(("丢记录", "移动目录"), ("全零", "截短")):
        g = Game()
        g.run("N"), g.play(True)
        if change == "丢记录":
            g.drop(REC, REC+".recovery")
        else:
            dest = g.box / "新位置" / "alicegearaegisexe"
            dest.parent.mkdir()
            need(dest.resolve().is_relative_to(work) and g.g.resolve().is_relative_to(work), "移动范围不对")
            g.g.rename(dest)
            g.g = dest
        name = "BepInEx/core/MonoMod.Utils.dll"
        old = g.read(name)
        damaged = bytes(len(old)) if sample == "全零" else old[:128]
        g.own(name, damaged)
        text = g.run("N")
        need(KEPT in text and g.read(name) == old, f"{change} {sample} 没补好组件或没说放哪了")
        g.run("N","check"), g.run("N"), g.run("N","uninstall")
        keep = [n for n,h in g.tree().items() if n.startswith(KEPT+"/") and n.endswith("/"+name) and h == sha(damaged)]
        need(len(keep) == 1, f"{change} {sample} 未留原件或重复另存 {keep}")
        g.kept()


@case("按提示移开错放的程序集再补装", "conflict")
def _():
    g = Game()
    g.bepinex()
    path = "BepInEx/core/BepInEx.Preloader.dll"
    g.own(path, g.read(CORE))
    g.run("N", "install", refuse="错放组件")
    saved = g.box / "错放文件"
    before = g.tree()
    g.path(path).rename(saved)
    need(saved.read_bytes() == loader()[CORE], "拒绝时动了错放的程序集")
    event(g, "player", "follow-notice", 0, before, g.tree(), "按提示移出错放的有效程序集", outside={path:sha(saved.read_bytes())})
    g.run("N"), g.run("N", "check")
    need(g.read(path) == loader()[path], "未补正确的预加载器")
    g.run("N", "uninstall")
    now = g.tree()
    need(saved.read_bytes() == loader()[CORE] and all(g.read(n) == b for n,b in loader().items() if n != path), "用户原件不符")
    event(g, "player", "follow-notice", 0, now, now, "核对目录外错放的程序集和原引导", outside={path:sha(saved.read_bytes())})


@case("其他插件的联接不进入", "conflict")
def _():
    for path in ("BepInEx/plugins/Other", "BepInEx/plugins/Other/data"):
        g = Game()
        need(g.run("A3") == 0, "旧助手没装上")
        out = g.box / "另一块盘"
        out.mkdir()
        link = g.path(path)
        link.parent.mkdir(parents=True, exist_ok=True)
        need(link.parent.resolve().is_relative_to(work) and out.resolve().is_relative_to(work), "联接越界")
        (out / "AliceGearAssistant.dll").write_bytes(b"MZmine")
        (out / "外部文件").write_bytes(b"outside")
        subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(out)], capture_output=True, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            for act in ("install","check","uninstall"):
                g.run("N",act)
                need(junction(link) and link.resolve() == out.resolve() and {p.name:p.read_bytes() for p in out.iterdir()} ==
                     {"AliceGearAssistant.dll":b"MZmine","外部文件":b"outside"}, "越过第三方联接 " + path)
                need(not any(n.startswith(path + "/") for n in g.tree()), "快照越过了第三方联接")
            need("留着没动：" + str(link) in g.said[-1], "未说明保留引导的具体原因和联接路径")
            need(not g.has(DLL) and g.has(PROXY) and g.has(CORE), "应卸掉助手，保留供其他插件使用的引导")
        finally:
            need(link.parent.resolve().is_relative_to(work) and link.resolve() == out.resolve(), "联接位置异常")
            os.rmdir(link)


@case("核实临时件来源再清理", "incomplete")
def _():
    g = Game()
    g.run("N")
    g.put(CORE+".aga-new", loader()[CORE])
    g.put(DLL+".aga-new", g.read(DLL))
    g.put(INI+".zhcn-backup.aga-new", b"player config")
    g.put("BepInEx/core/0Harmony.dll.aga-new", b"notes")
    g.run("N")
    saved = {p:h for p,h in g.tree().items() if p.startswith(KEPT+"/")}
    need(len(saved)==2 and any(p.endswith("/"+INI+".zhcn-backup.aga-new") and h==sha(b"player config") for p,h in saved.items())
         and any(p.endswith("/BepInEx/core/0Harmony.dll.aga-new") and h==sha(b"notes") for p,h in saved.items()),
         "自己写完的待替换件不应另存，未知临时件和备份必须保留")
    g.run("N","uninstall")
    need(all(g.tree().get(p)==h for p,h in saved.items()), "卸载动了已保留的临时文件")


if HAS_ZN:
    @case("安装后玩家改装完整旧引导 仅汉化", "preinstalled")
    def _():
        overlay_order(("Zn",), ("Zn",))

    for start, first in itertools.product(("N", "Zn"), repeat=2):
        @case(f"安装后玩家改装完整旧引导 先装{start}先卸{first}", "preinstalled")
        def _(start=start, first=first):
            overlay_order((start, "N" if start == "Zn" else "Zn"), (first, "N" if first == "Zn" else "Zn"))

    @case("两新版完整或残缺旧引导交接", "preinstalled")
    def _():
        interop = "BepInEx/core/HarmonyXInterop.dll"
        old = loader("x64")
        for damaged, start, first in itertools.product((None, PROXY, INI, "BepInEx/core/BepInEx.Preloader.dll", interop),
                                                      ("Zn", "N"), ("Zn", "N")):
            g = Game()
            keep = {p:b for p,b in old.items() if p != damaged}
            if damaged == interop:
                keep[interop] = old[interop][:128]
            for p,b in keep.items():
                g.own(p, b)
            other = "Zn" if start == "N" else "N"
            last = "Zn" if first == "N" else "N"
            context = f"{damaged} 先装 {start} 先卸 {first}"
            for tool, action in ((start, "install"), (other, "install"), (first, "uninstall"), (last, "uninstall")):
                g.run(tool, action)
                if action == "install" or tool == first:
                    alive = tool if action == "install" else last
                    if alive == "N":
                        need(g.has(DLL) and sha(g.read(DLL)) == Game.plugin, context + " 助手没有保留")
                        g.bootable()
                    else:
                        need(good_zh(g), context + " 汉化没有保留")
                        g.bootable(Z + "AliceGearZhCN.dll")
                    if action == "install" and tool == other:
                        need(good_zh(g) and g.has(DLL) and sha(g.read(DLL)) == Game.plugin, context + " 共装后载荷不齐")
                if damaged is None:
                    g.back()
            tree = g.tree()
            for p,b in keep.items():
                # 新旧两套里字节相同的文件也按原路径逐件核对，避免用同哈希的别处文件代替。
                copies = [n for n,h in tree.items() if n.startswith(KEPT+"/") and n.endswith("/"+p) and h == sha(b)]
                need(g.read(p) == b or copies and KEPT in "\n".join(g.said), context + " 原件未保留或未说明 " + p)
            need(not g.has(DLL) and not g.has(Z+"AliceGearZhCN.dll"), context + " 双卸仍有活动插件")

    @case("汉化拒绝损坏配置或代理后按提示重试", "recover")
    def _():
        g = Game()
        SETUPS["配置写坏了"](g)
        g.run("N"), g.run("N", "uninstall")
        need(g.read(INI) == loader()[INI] and g.read(INI+".zhcn-backup") == b"what is this"
             and reported_backup(g, g.said[-1]), "已修好配置和损坏原件没有分别保留")
        g.done(clean=False)
        # 让汉化独立遇到损坏的原件，不能把另一路留在原位的可用配置当成故障。
        g = Game()
        SETUPS["配置写坏了"](g)
        g.zh_retry("install", INI)
        g.bootable(Z+"AliceGearZhCN.dll")
        g.run("Zn", "uninstall")
        g.back()
        g.check_outside()

        g = Game()
        SETUPS["5.4.23.6 缺 winhttp、旧配置"](g)
        need(g.run("A3") == 0 and g.read(PROXY) == loader()[PROXY], "未装入历史代理")
        g.put(PROXY, b"x" * 99)
        notice = g.run("N", "uninstall")
        need(reported_backup(g, notice) and g.read(INI) == loader()[INI] and g.read(INI + ".zhcn-backup") == OFF_OLD,
             "旧启动配置和当前可用配置没有按提示分别保留")
        bad_saved(g, notice, b"x" * 99), need(not g.has(PROXY), "助手没有移走坏的代理")
        # 助手移走以后又坏了，汉化自己遇到时拒绝，由玩家移走再重试
        g.put(PROXY, b"x" * 99)
        g.zh_retry("uninstall", PROXY)
        g.back(*(n for n in g.mine.values() if n != INI))
        need(g.read(INI) == loader()[INI] and g.read(INI + ".zhcn-backup") == OFF_OLD, "重试动了配置或原件")
        g.check_outside()

    for action, first in itertools.product(("install", "uninstall"), ("N", "Zn")):
        @case(f"双新包中断 {action} 先卸 {first}", "recover", "edited", "incomplete")
        def _(action=action, first=first):
            # 实测写入期间终止对应新版汉化，守住玩家文件并由被中断的程序自行完成重试。
            hits = 0
            for _ in range(3):
                g = Game()
                g.own(INI, OFF)
                g.run("N")
                if action == "uninstall":
                    g.run("Zn")
                g.play(True, True)
                originals = {n:g.read(n) for n in (LOG, CFG, *CACHE)}
                originals["BepInEx/config/玩家词典.tsv"] = b"my words"
                originals["BepInEx/config/alicegear.zhcn.cfg"] = b"# custom text"
                for path, data in originals.items():
                    g.own(path, data)
                stopped = kill(g, "Zn", action, None)
                hits += int(stopped)
                g.run("Zn", action)
                if action == "uninstall":
                    need(not g.has(Z+"AliceGearZhCN.dll"), "重试汉化卸载后仍有插件")
                    g.run("Zn")
                g.run("N","check"), g.run("Zn","check")
                g.run(first,"uninstall")
                last = "Zn" if first == "N" else "N"
                g.run(last,"check"), g.run(last,"uninstall")
                g.kept(), g.back(INI)
                need(all(g.read(p) == data for p, data in originals.items()), "联合重试后用户设置或日志缓存没有原位保留")
                need(not any(g.has(p) for p in (DLL, Z+"AliceGearZhCN.dll", PROXY, CORE)), "重试后未卸净")
                if stopped:
                    break
            need(hits, "进程已正常退出，没有命中真实中断")
            return f"汉化实际中断 {hits} 次"

    @case("两新版正常交接 不重复另存设置和运行日志", "edited")
    def _():
        for order, first in itertools.product((("N", "Zn"), ("Zn", "N")), ("N", "Zn")):
            g = Game()
            for key in order:
                g.run(key)
            g.play(True, True)
            keep = {f:g.read(f) for f in (CFG, LOG, *CACHE)}
            keep["BepInEx/config/alicegear.zhcn.cfg"] = b"# a personal preference"
            for f, data in keep.items():
                g.own(f, data)
            for key in (first, "Zn" if first == "N" else "N"):
                g.run(key, "uninstall")
                now = g.tree()
                for f, data in keep.items():
                    need(g.read(f) == data, "联合卸载改变了现用文件 " + f)
                    need(not any(p.startswith(KEPT + "/") and h == sha(data) for p,h in now.items()),
                         f"{key} 误把新版当成旧版，重复另存 " + f)
            need(not any(g.has(p) for p in (DLL, Z+"AliceGearZhCN.dll", PROXY, CORE)), "联合正常卸载后仍有插件或引导")
            g.kept()

    @case("两新版轮换重装 已修改词库和其他插件", "placed", "edited")
    def _():
        for lead, first in itertools.product(("N", "Zn"), repeat=2):
            g = Game()
            second = "Zn" if lead == "N" else "N"
            last = "Zn" if first == "N" else "N"
            g.run(lead), g.run(second), g.play(True, True)
            keep = {p:g.read(p) for p in (CFG, LOG, *CACHE)}
            keep.update({"BepInEx/config/玩家词典.tsv":b"user dictionary", "BepInEx/config/alicegear.zhcn.cfg":b"# preferences",
                         "BepInEx/plugins/其他工具/User.dll":b"third-party", A+"local.ini":b"other settings", Z+"mine.tsv":b"user terms"})
            for p, data in keep.items():
                g.own(p, data)
            changed = b"my words in old pack"
            g.own(Z+"zh.pack", changed)
            g.run(second), g.run(lead)
            need(any(p.startswith(KEPT+"/") and p.endswith("/"+Z+"zh.pack") and g.read(p)==changed for p in g.tree()),
                 "变更的词包未按原相对路径另存")
            g.run(first,"uninstall"), g.run(last,"check"), g.run(last,"uninstall")
            need(all(g.read(p) == data for p, data in keep.items()), "玩家自己的文件被删或移走")
            need(g.has(PROXY) and g.has(CORE) and not g.has(DLL) and not g.has(Z+"AliceGearZhCN.dll"),
                 "另有插件时仍应只卸两款工具并保留引导")
            g.kept()


# ───────────── 入口 ─────────────

def event(g, key, act, code, before, after, text, **extra):
    if act in ("legacy-loss", "follow-notice"):
        trace.notes += 1
    else:
        trace.count += 1
    if getattr(trace, "file", None):
        row = dict(scenario=trace.scenario, game=g.box.name, installer=key, action=act, exit=code, before=before, after=after,
                   detail=text.replace(str(work), "临时目录"), **extra)
        trace.file.write(json.dumps(row, ensure_ascii=False, separators=(",", ":")) + "\n")


def check_inputs(args):
    # 部署历史包前先逐个校验再运行。只读 EXE 的资源，不靠首次安装的结果证明装对了。
    for name, expected in {**HISTORY, DEV: DEV_SHA256, **OLD_LOADERS}.items():
        src = (args.zh_history if name.startswith("AliceGear-zhCN-") else args.history) / name
        need(sha(src.read_bytes()) == expected, "历史包内容不符 " + name)
        if name in OLD_LOADERS:
            OLD[name.split("_")[1]] = src
        elif name == DEV:
            SRC["Adev"] = src
        elif m := re.fullmatch(r"AliceGear(Assistant|-zhCN)-0.1.0-beta\.(\d+)(?:-(artbase|penbase))?\.(zip|exe)", name):
            SRC[("A" if m[1] == "Assistant" else "Z") + m[2] + (m[3] or "")] = src
    spec = importlib.util.spec_from_file_location("known", ROOT / "release/known-files.py")
    known = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(known)
    need(sha(args.exe.read_bytes()) == args.sha256.lower(), "候选摘要不符")
    if args.zn:
        need(args.zn_sha and sha(args.zn.read_bytes()) == args.zn_sha.lower(), "汉化候选摘要不符")
        SRC["Zn"] = args.zn
    need(sha((ROOT / "lib/BepInEx_win_x64_5.4.23.6.zip").read_bytes()) == "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755", "内嵌引导不符")
    for k, data in known.files(args.exe.read_bytes()):
        if k == DLL:
            Game.plugin = sha(data)
    need(Game.plugin, "没有找到助手插件")
    if args.zn:
        src = SRC["Zn"]
        new = payload(src)
        need(all(sha(new) != sha(payload(src)) for key, src in SRC.items() if key.startswith("Z") and key != "Zn"), "不能以旧汉化包充当新候选")
        NEWZH.update((k.lower(), sha(data)) for k, data in known.files(new))
        need(any(k == (Z + "AliceGearZhCN.dll").lower() for k, h in NEWZH), "没有找到新汉化插件")


def payload(src):
    if src.suffix.lower() == ".exe":
        return src.read_bytes()
    with zipfile.ZipFile(src) as z:
        exe, = [n for n in z.namelist() if n.lower().endswith(".exe")]
        return z.read(exe)


def unpack():
    for k, src in SRC.items():
        d = apps / k
        (d / "local").mkdir(parents=True)      # 便携模式，不读本机设置
        data = payload(src)
        (d / ("setup.exe" if k[0] == "Z" else "AliceGearAssistant.exe")).write_bytes(data)


def main():
    global work, apps, SEED, ROUNDS
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    ap = argparse.ArgumentParser()
    ap.add_argument("--exe", type=Path, required=True)
    ap.add_argument("--history", type=Path, required=True)
    ap.add_argument("--zh-history", type=Path, required=True)
    ap.add_argument("--sha256", required=True)
    ap.add_argument("--zn-sha")
    ap.add_argument("--evidence", type=Path)
    ap.add_argument("--zn", type=Path, help="汉化新版的安装器，成品出来后换成它重跑")
    ap.add_argument("--work", type=Path, default=Path(tempfile.gettempdir()))
    ap.add_argument("--only", default="")
    ap.add_argument("--jobs", type=int, default=8)
    ap.add_argument("--rounds", type=int, default=8, help="每个中断用例结束几次进程")
    ap.add_argument("--seed", type=int, default=1)
    ap.add_argument("--report", type=Path)
    ap.add_argument("--list", action="store_true")
    args = ap.parse_args()
    SEED, ROUNDS = args.seed, args.rounds
    if args.list:
        for t, names in sorted(TAGS.items()):
            print(t, "|", "、".join(names))
        return 0
    work = Path(tempfile.mkdtemp(prefix="s-", dir=args.work)).resolve()
    atexit.register(lambda: shutil.rmtree("\\\\?\\" + str(work), onerror=lambda f, p, _: (os.chmod(p, stat.S_IWRITE), f(p)) if os.path.exists(p) else None))
    apps = work / "apps"
    check_inputs(args)
    unpack()
    if args.evidence:
        args.evidence.mkdir(exist_ok=False, parents=True)
    (apps / "N/local").mkdir(parents=True)
    shutil.copyfile(args.exe, apps / "N/AliceGearAssistant.exe")
    picked = {n: f for n, f in CASES.items() if any(o in n for o in args.only.split("|"))}
    need(picked and ROUNDS > 0 and args.jobs > 0, "没有选中测试或轮数无效")
    results, lock, began = {}, threading.Lock(), time.time()

    def one(name):
        t = time.time()
        index = list(CASES).index(name) + 1
        trace.scenario = name
        trace.count = trace.notes = trace.launched = 0
        trace.file = gzip.open(args.evidence / f"{index:03}.jsonl.gz", "wt", encoding="utf8", compresslevel=1) if args.evidence else None
        try:
            note, ok = picked[name]() or "", True
            need(trace.count == trace.launched, f"执行 {trace.launched} 次，仅存证 {trace.count} 次")
        except Wrong as e:
            note, ok = str(e), False
        except Exception:
            note, ok = traceback.format_exc(), False
        finally:
            if trace.file:
                trace.file.close()
        with lock:
            results[name] = {"ok": ok, "index": index, "commands": trace.count, "observations": trace.notes, "seconds": round(time.time() - t, 1), "note": note}
            print(("通过 " if ok else "不对 ") + name, f"{time.time() - t:.0f} 秒", note if not ok or note else "", flush=True)

    with concurrent.futures.ThreadPoolExecutor(args.jobs) as pool:
        list(pool.map(one, picked))
    bad = [n for n, r in results.items() if not r["ok"]]
    print(f"\n{len(results)} 组，通过 {len(results) - len(bad)}，不对 {len(bad)}，{time.time() - began:.0f} 秒", bad)
    for what, runs in KILLS.items():
        print("随机中断", what, "共", sum(a for a, _ in runs), "次，停在半路", sum(b for _, b in runs))
    if args.report:
        for r in results.values():
            r["note"] = r["note"].replace(str(work), "临时目录").replace(str(work).replace("\\", "\\\\"), "临时目录")
        args.report.write_text(json.dumps({"exe": sha(args.exe.read_bytes()), "zn": sha(args.zn.read_bytes()) if args.zn else None, "plugin": Game.plugin, "seed": SEED, "rounds": ROUNDS, "filter": args.only, "results": results, "kills": {k: [sum(x) for x in zip(*v)] for k, v in KILLS.items()}, "tags": TAGS}, ensure_ascii=False, indent=1), "utf-8")
    return bool(bad)


if __name__ == "__main__":
    sys.exit(main())
