"""只验证发布门禁自身，不能计作真实旧包安装。"""
import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import upgrade as u


class Gates(unittest.TestCase):
    def test_histories(self):
        versions = [f"A0.1.0-beta.{i}" for i in range(1, 5)]
        u.validate_history(versions, "0.1.0-beta.5")
        u.validate_history(versions, "0.1.0-rc.1", versions[-1][1:])
        u.validate_history(versions + ["A0.1.0-rc.1"], "0.1.0", "0.1.0-rc.1")
        for hist, target, previous in (
            (versions[1:], "0.1.0-beta.5", None), (versions[::3], "0.1.0-beta.5", None),
            (versions, "0.1.0-beta.4", None), (versions, "0.1.0-beta.6", None),
            (versions, "0.1.0-rc.1", None), (versions, "0.1.0", None),
            (versions, "0.1.0", "0.1.0-rc.1"), (versions, "0.1.0-rc.2", versions[-1][1:]),
            (versions, "0.2.0-beta.1", None)):
            with self.subTest(target=target), self.assertRaises(RuntimeError):
                u.validate_history(hist, target, previous)

    def test_actual_releases(self):
        versions = [f"A0.1.0-beta.{i}" for i in range(1, 9)]
        self.assertEqual(u.released_versions(versions[:-1]), [versions[2]])
        self.assertEqual(u.released_versions(versions), [versions[2],versions[-1]])
        self.assertEqual(u.released_versions(versions[:-1], "0.1.0-beta.3"), [versions[2]])
        self.assertRaises(RuntimeError,u.released_versions,versions,"0.1.0-beta.3")
        self.assertEqual(u.released_versions(versions, "0.1.0-beta.8"), [versions[2],versions[-1]])
        for invalid in ("0.1.0-beta.4", "0.1.0-beta.7", "0.1.0-beta.9"):
            self.assertRaises(RuntimeError,u.released_versions,versions,invalid)

    def test_zh_routes(self):
        keys = ["Z0.1.0-beta.1", "Z0.1.0-beta.2", "Znew", "new"]
        pairs = u.routes("Znew", keys[1], keys)
        self.assertEqual(set(pairs), {(keys[0], keys[1]), (keys[0], "Znew"), (keys[1], "Znew")})

    def test_origins(self):
        entry = {"createdBy":"A0.1.0-beta.3", "zip":u.HISTORY["AliceGearAssistant-0.1.0-beta.3.zip"],
                 "exe":"430f393aa851991a9168f7bef8b6c55075f3b0ce66e9b3f00d1b31ed0822a355",
                 "hash":hashlib.sha256(b"").hexdigest()}
        self.assertTrue(u.verified_legacy_log(entry))
        for key in ("new", "Znew", "A0.1.0-beta.4", "Z0.1.0-beta.2"):
            self.assertFalse(u.verified_legacy_log(dict(entry, createdBy=key)))
        for key in entry:
            self.assertFalse(u.verified_legacy_log(entry | {key:"x"}))
        self.assertFalse(u.verified_legacy_log(None))

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        m = self.m = u.Matrix.__new__(u.Matrix)
        m.work = Path(tmp.name).resolve()
        m.evidence = m.work/"记录"
        m.scenarios = m.count = m.refusals = 0
        m.apps = {"new": m.work/"门禁夹具.exe"}
        u.put(m.apps["new"], "不可执行")
        m.packages = {"new":{"exe":u.digest(m.apps["new"])}}
        m.fresh(self.id())

    def test_mirror(self):
        m = self.m
        for path in (u.INI, u.DLL, u.RECORD, u.MIRROR):
            u.put(m.g/path, "旧")
        keep = m.used()
        self.assertFalse(set(keep) & {u.DLL, u.RECORD, u.MIRROR})
        self.assertIn(u.INI, keep)
        self.assertIn(u.LOG, keep)

    def test_denial(self):
        m = self.m
        for kind in ("无变化", "游戏文件", "临时", "空目录", "用户配置"):
            m.fresh(kind)

            def run(*args, **kwargs):
                if kind == "游戏文件":
                    u.put(m.g/u.INI, "写入")
                if kind == "临时":
                    u.put(m.g/u.JOURNAL, "写入")
                if kind == "空目录":
                    (m.g/"新增").mkdir()
                if kind == "用户配置":
                    u.put(m.local/"settings.json", "写入")
                return subprocess.CompletedProcess([], 4, b"", b"denied")

            with patch.object(subprocess, "run", run):
                if kind == "无变化":
                    self.assertEqual(m.run("new","uninstall",4), "denied")
                else:
                    self.assertRaises(RuntimeError, m.run, "new", "uninstall", 4)
                evidence = next((m.evidence/f"{m.scenarios:02d}").glob("*-new-uninstall.json"))
                self.assertEqual(u.read(evidence)["unchanged"], kind == "无变化")
        self.assertEqual(m.refusals, 1)


if __name__ == "__main__":
    unittest.main(testRunner=unittest.TextTestRunner(stream=sys.stdout))
