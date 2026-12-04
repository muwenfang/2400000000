"""升级后资源完整性静态检查（只读）。
检查项：
1. prefab/scene 中 m_Script 引用的 GUID 是否可解析（Missing Script）
2. prefab/scene 中引用的资源 GUID 是否可解析（Missing Asset）
3. 用户脚本 GUID 列表输出，便于交叉核对
"""
import os
import re
import glob
import json
import collections

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GUID_RE = re.compile(r"guid:\s*([0-9a-f]{32})")


def collect_meta_guids(pattern):
    """收集 meta 文件中的 GUID -> 资源路径"""
    result = {}
    for meta in glob.glob(pattern, recursive=True):
        try:
            with open(meta, encoding="utf-8", errors="ignore") as fh:
                head = fh.read(512)
        except OSError:
            continue
        m = GUID_RE.search(head)
        if m:
            result[m.group(1)] = meta[:-5] if meta.endswith(".meta") else meta
    return result


def main():
    os.chdir(ROOT)

    assets = collect_meta_guids(os.path.join("Assets", "**", "*.meta"))
    print(f"[1] Assets 内资源 GUID 数: {len(assets)}")

    pkg = {}
    pkgs = sorted(glob.glob(os.path.join("Library", "PackageCache", "*")))
    for p in pkgs:
        pkg.update(collect_meta_guids(os.path.join(p, "**", "*.meta")))
    print(f"[2] PackageCache 资源 GUID 数: {len(pkg)}  (包数 {len(pkgs)})")

    known = set(assets) | set(pkg)
    print(f"[3] 可解析 GUID 总数: {len(known)}")

    # 构建 Built-in 资源 GUID 白名单（Unity 内置资源以 0000000000000000f000... 等形式出现）
    builtin_prefix = "0000000000000000"

    missing_script = collections.Counter()
    missing_asset = collections.Counter()
    total_refs = 0

    for ext in ("*.prefab", "*.unity", "*.asset", "*.mat", "*.controller"):
        for fp in glob.glob(os.path.join("Assets", "**", ext), recursive=True):
            try:
                with open(fp, encoding="utf-8", errors="ignore") as fh:
                    text = fh.read()
            except OSError:
                continue
            for m in re.finditer(
                r"m_Script:\s*\{fileID:\s*-?\d+,\s*guid:\s*([0-9a-f]{32})", text
            ):
                total_refs += 1
                g = m.group(1)
                if g not in known:
                    missing_script[(os.path.basename(fp), g)] += 1
            for m in re.finditer(r"\{fileID:\s*-?\d+,\s*guid:\s*([0-9a-f]{32})", text):
                g = m.group(1)
                if g in known:
                    continue
                if g.startswith(builtin_prefix):
                    continue
                missing_asset[(os.path.basename(fp), g)] += 1

    print(f"\n[4] m_Script 引用总数: {total_refs}")
    print("=== Missing Script ===")
    if missing_script:
        for (f, g), c in missing_script.most_common(30):
            print(f"    {c}x  {g}  <- {f}")
    else:
        print("    OK 无缺失")

    print("\n=== Missing Asset (非内置) ===")
    if missing_asset:
        for (f, g), c in missing_asset.most_common(30):
            print(f"    {c}x  {g}  <- {f}")
    else:
        print("    OK 无缺失")

    # 用户脚本清单
    user_scripts = {
        g: p for g, p in assets.items() if p.endswith(".cs")
    }
    print(f"\n[5] 用户脚本数: {len(user_scripts)}")
    with open(os.path.join(".workbuddy", "script_guids.json"), "w", encoding="utf-8") as fh:
        json.dump(user_scripts, fh, ensure_ascii=False, indent=1)

    summary = {
        "assets_guids": len(assets),
        "pkg_guids": len(pkg),
        "script_refs": total_refs,
        "missing_script": len(missing_script),
        "missing_asset": len(missing_asset),
        "user_scripts": len(user_scripts),
    }
    print("\n=== 汇总 ===")
    print(json.dumps(summary, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    main()
