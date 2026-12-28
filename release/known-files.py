"""从真实历史包重建两款安装器共享的内容表。不执行安装器，不读取游戏目录。
python release/known-files.py 归档目录 --out src/Launcher/known-files.txt
只接受两种安装器的历史包。新版本的私有载荷由各自构建自带，下次发布再收入历史。
"""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path, PureWindowsPath
import struct
import zipfile

ASSISTANT, CHINESE = "BepInEx/plugins/AliceGearAssistant/", "BepInEx/plugins/AliceGearZhCN/"


def resources(exe):
    """.NET 程序里嵌的资源：每份前面有 4 字节长度，这里只要 zip 和 dll 两种。"""
    for magic in (b"PK\x03\x04", b"MZ"):
        at = exe.find(magic, 4)
        while at > 0:
            size = struct.unpack_from("<I", exe, at - 4)[0]
            if 4096 < size <= len(exe) - at:
                yield exe[at:at + size]
            at = exe.find(magic, at + 1)


def files(exe):
    """装到哪里 → 内容。"""
    for data in resources(exe):
        if data[:2] == b"MZ":
            if "AliceGearAssistant.dll".encode("utf-16-le") in data:
                yield ASSISTANT + "AliceGearAssistant.dll", data
            continue
        try:
            z = zipfile.ZipFile(io.BytesIO(data))
        except zipfile.BadZipFile:
            continue
        for name in z.namelist():
            if not name.endswith("/"):
                yield name.removeprefix("loader/").replace("plugin/", CHINESE, 1) if name.startswith(("loader/", "plugin/")) else name, z.read(name)


def relative_member(path):
    """只接受单一的、无别名的归档相对路径。落盘时统一用反斜杠。"""
    if any(c in path for c in ':\\#<>|"*?') or any(ord(c) < 32 for c in path):
        raise ValueError("包中路径无效 " + path)
    parts = path.split("/")
    reserved = getattr(os.path, "isreserved", lambda k: PureWindowsPath(k).is_reserved())
    if any(not k or k in (".", "..") or k.endswith((".", " ")) or reserved(k) for k in parts):
        raise ValueError("包中路径无效 " + path)
    return path


def generate(archives):
    known, sources = {}, {}
    for p in sorted(archives, key=lambda q: q.name):
        if p.suffix.lower() not in (".zip", ".exe") or not p.name.startswith(("AliceGearAssistant-", "AliceGear-zhCN-")):
            continue
        raw = p.read_bytes()
        if p.suffix.lower() == ".zip":
            with zipfile.ZipFile(io.BytesIO(raw)) as z:
                entry, = [n for n in z.namelist() if n.lower().endswith(".exe")]
                exe = z.read(entry)
        else:
            exe = raw
        found, spellings = {}, {}
        for path, data in files(exe):
            key = relative_member(path).casefold()
            if spellings.setdefault(key, path) != path or path in found and found[path] != data:
                raise ValueError("包内同路径存在不同内容或多种写法 " + path)
            found[path] = data
        prefix = ASSISTANT if p.name.startswith("AliceGearAssistant-") else CHINESE
        if not all(v in found for v in ("winhttp.dll", "BepInEx/core/BepInEx.dll", "doorstop_config.ini", prefix + prefix.split("/")[-2] + ".dll")):
            raise ValueError(p.name + " 里没找到完整安装载荷")
        if p.name in sources:
            raise ValueError("请为同名不同修订指定不同文件名 " + p.name)
        entries = {}
        for name, data in found.items():
            path = name.replace("/", "\\")
            digest = hashlib.sha256(data).hexdigest()
            if not data:
                raise ValueError("空文件不能用于认领 " + path)
            known.setdefault((path, digest), []).append(p.stem)
            entries[path] = digest
        sources[p.name] = dict(archive=hashlib.sha256(raw).hexdigest(), exe=hashlib.sha256(exe).hexdigest(), files=entries)
    if not sources:
        raise ValueError("请提供旧安装包")
    lines = ["# 由 release/known-files.py 从历次安装包生成。SHA-256 与相对路径必须同时匹配。"]
    lines.extend(f"{h} {p} # {'、'.join(v)}" for (p, h), v in sorted(known.items()))
    return ("\n".join(lines) + "\n").encode("utf-8"), sources


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="+", type=Path)
    dest = parser.add_mutually_exclusive_group(required=True)
    dest.add_argument("--out", type=Path)
    dest.add_argument("--check", type=Path)
    parser.add_argument("--inventory", type=Path)
    args = parser.parse_args()
    packages = [f for p in args.paths for f in (p.glob("AliceGear*") if p.is_dir() else [p])]
    body, sources = generate(packages)
    if args.out:
        args.out.write_bytes(body)
    elif args.check.read_bytes() != body:
        raise ValueError("内容表与历史包不符，请核对旧包清单并重新生成。")
    if args.inventory:
        args.inventory.write_text(json.dumps(sources, ensure_ascii=False, indent=2, sort_keys=True), encoding="utf-8")
    print(len(sources), "包", body.count(b"\n") - 1, "项", hashlib.sha256(body).hexdigest())


if __name__ == "__main__":
    main()
