"""在独立副本中验证冻结入口。反例绝不执行候选或历史安装器。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("entry_hash")
    parser.add_argument("evidence",type=Path)
    args = parser.parse_args()
    entry = "联合复核.ps1"
    expected = args.entry_hash.lower()
    sha = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
    if sha(args.root/entry) != expected or args.evidence.exists():
        raise RuntimeError("入口哈希不符或证据文件已存在")
    rows = []
    with tempfile.TemporaryDirectory(prefix="aga-negative-") as tmp:
        work = Path(tmp)/"隔离"
        shutil.copytree(args.root,work)

        def test(label, ok, *options):
            if sha(work/entry) != expected:
                raise RuntimeError("隔离入口不匹配")
            cmd = ["powershell.exe","-NoProfile","-ExecutionPolicy","Bypass","-File",work/entry,"-VerifyOnly",*options]
            # 不把 PowerShell 7 私有模块路径传给子进程 Windows PowerShell 5.1。
            env = {k:v for k,v in os.environ.items() if k.upper() != "PSMODULEPATH"}
            result = subprocess.run(cmd,cwd=tmp,capture_output=True,timeout=45,env=env,creationflags=subprocess.CREATE_NO_WINDOW)
            if (result.returncode == 0) != ok:
                raise RuntimeError(label+" 与预期不符 "+repr(result.stderr[:400]))
            print(label,result.returncode,flush=True)
            rows.append(dict(case=label,exit=result.returncode,expectedSuccess=ok,
                             stderr=result.stderr.decode("utf8","replace")[:550]))

        test("只验历史",True,"-HistoryOnly")
        test("未指定范围",False)
        for name in ["manifest.json","frozen.py",*["inputs/"+n for n in json.loads((work/"manifest.json").read_text())["files"]]]:
            path = work/name
            with path.open("ab") as f:
                f.write(b"\n")
            test(name,False,"-HistoryOnly")
            shutil.copyfile(args.root/name,path)
        z = next((work/"inputs/archives").glob("AliceGear-zhCN-*.zip"))
        test("汉化候选缺摘要",False,"-ZhCandidate",z)
        test("摘要错误",False,"-ZhCandidate",z,"-Sha256","0"*64)
        for old in sorted((work/"inputs/archives").glob("AliceGear-zhCN-*")):
            test("旧包不得冒充候选 "+old.name,False,"-ZhCandidate",old,"-Sha256",sha(old))
        test("冲突参数",False,"-HistoryOnly","-ZhCandidate",z,"-Sha256",sha(z))
        for path in ("runner/other.dll", "tests/json.py", "release/extra.py"):
            extra = work/"inputs"/path
            extra.write_bytes(b"")
            test("多出未经核实的依赖 "+path,False,"-HistoryOnly")
            extra.unlink()
        test("恢复全部原件",True,"-HistoryOnly")
    args.evidence.write_text(json.dumps(dict(entry=expected,tests=rows),indent=2,ensure_ascii=False),encoding="utf8")


if __name__ == "__main__":
    main()
