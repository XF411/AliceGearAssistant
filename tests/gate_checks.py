"""只验证发布门禁自身，不能计作真实旧包安装。"""
import gzip
import hashlib
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import upgrade as u


class Gates(unittest.TestCase):
    def test_replay_evidence(self):
        group = dict(ok=True, commands=1, index=1, observations=1)
        denied = dict(installer="N", action="install", expected="身份", exit=4, before={}, after={})
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "001.jsonl.gz"
            def save(item):
                with gzip.open(path, "wt", encoding="utf8") as f:
                    for row in (item, dict(action="follow-notice")):
                        print(json.dumps(row), file=f)
            save(denied)
            result = u.evidence_step(path, group)
            self.assertEqual(result["installers"], {"N":1})
            self.assertEqual(result["refusals"], {"身份":1})
            for fields in (dict(commands=2), dict(observations=2), dict(ok=False)):
                self.assertRaises(RuntimeError, u.evidence_step, path, group | fields)
            for fields in (dict(after={"file":"written"}), dict(exit=0)):
                save(denied | fields)
                self.assertRaises(RuntimeError, u.evidence_step, path, group)
            save(denied | dict(after={"file":"changed"},expected="写不进去"))
            self.assertEqual(u.evidence_step(path, group)["interruptedWrites"], [[1, "写不进去"]])

    def test_relative_paths(self):
        src = Path(__file__).resolve().parents[1] / "release/known-files.py"
        spec = importlib.util.spec_from_file_location("known", src)
        known = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(known)
        for valid in ("winhttp.dll", "BepInEx/core/A.dll", "中文 空格/配置.ini"):
            self.assertEqual(known.relative_member(valid), valid)
        for invalid in ("", "../bad", "./bad", "/bad", "a//b", "C:/outside", "b:alias", "a\\b", "a # b",
                        "a./b", "b /a", "b/NUL.txt", "x/CON", "\tfile", "a\r\nb", "a|b"):
            self.assertRaises(ValueError, known.relative_member, invalid)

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
        versions = [f"A0.1.0-beta.{i}" for i in range(1, 10)]
        self.assertEqual(u.released_versions(versions[:-1]), [versions[2]])
        self.assertEqual(u.released_versions(versions), [versions[2],versions[-1]])
        self.assertEqual(u.released_versions(versions[:-1], "0.1.0-beta.3"), [versions[2]])
        self.assertRaises(RuntimeError,u.released_versions,versions,"0.1.0-beta.3")
        self.assertEqual(u.released_versions(versions, "0.1.0-beta.9"), [versions[2],versions[-1]])
        for invalid in ("0.1.0-beta.4", "0.1.0-beta.8", "0.1.0-beta.10"):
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
