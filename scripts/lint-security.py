#!/usr/bin/env python3
"""BonxieMux Security & Replicability Invariants Linter.

Checks static security invariants across all Skua.* C# projects and Skua.WaylandHost Rust sources.
"""

from __future__ import annotations

import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SKIP_DIRS = {"bin", "obj", "target", ".git", "Build", "packages", "TestResults"}


def iter_source_files(*exts: str) -> list[Path]:
    files: list[Path] = []
    for proj in sorted(ROOT.glob("Skua.*")):
        if not proj.is_dir():
            continue
        for ext in exts:
            for p in proj.rglob(f"*{ext}"):
                if any(part in SKIP_DIRS for part in p.parts):
                    continue
                files.append(p)
    return sorted(files)


def rel(p: Path) -> str:
    return str(p.relative_to(ROOT))


def strip_line_comment(line: str) -> str:
    in_string = False
    escape = False
    for i, ch in enumerate(line):
        if escape:
            escape = False
            continue
        if ch == "\\" and in_string:
            escape = True
            continue
        if ch == '"':
            in_string = not in_string
            continue
        if not in_string and ch == "/" and i + 1 < len(line) and line[i + 1] == "/":
            return line[:i]
    return line


def check_no_cmdline_passwords(cs_files: list[Path]) -> list[str]:
    pat = re.compile(r'\.ArgumentList\.Add\(\s*"(?:-p|--password)"\s*\)')
    violations: list[str] = []
    for p in cs_files:
        for i, line in enumerate(p.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            if pat.search(strip_line_comment(line)):
                violations.append(f"{rel(p)}:{i}: plaintext password flag passed via ArgumentList")
    return violations


def check_no_insecure_deserialization(cs_files: list[Path]) -> list[str]:
    pat = re.compile(r'\bBinaryFormatter\b|TypeNameHandling\.(?:All|Auto|Objects|Arrays)\b')
    violations: list[str] = []
    for p in cs_files:
        for i, line in enumerate(p.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            if pat.search(strip_line_comment(line)):
                violations.append(f"{rel(p)}:{i}: insecure deserialization pattern")
    return violations


def check_no_wildcard_listeners(files: list[Path]) -> list[str]:
    pat = re.compile(r'\bIPAddress\.(?:Any|IPv6Any)\b|"0\.0\.0\.0"')
    violations: list[str] = []
    for p in files:
        if "Skua.Tests" in p.parts:
            continue
        for i, line in enumerate(p.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            if pat.search(strip_line_comment(line)):
                violations.append(f"{rel(p)}:{i}: wildcard bind address (must use AF_UNIX or loopback)")
    return violations


def check_no_tls_cert_bypass(cs_files: list[Path]) -> list[str]:
    pat = re.compile(r'DangerousAcceptAnyServerCertificateValidator|ServerCertificateCustomValidationCallback\s*=\s*.*=>\s*true')
    violations: list[str] = []
    for p in cs_files:
        for i, line in enumerate(p.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            if pat.search(strip_line_comment(line)):
                violations.append(f"{rel(p)}:{i}: TLS certificate validation bypass")
    return violations


def check_flash_bridge_peercred() -> list[str]:
    flash_util = ROOT / "Skua.Backend" / "Flash" / "FlashUtil.cs"
    if not flash_util.exists():
        return [f"{rel(flash_util)}: missing FlashUtil.cs"]
    text = flash_util.read_text(encoding="utf-8", errors="ignore")
    if "SO_PEERCRED" not in text and "getsockopt" not in text:
        return [f"{rel(flash_util)}: missing SO_PEERCRED peer-credential verification on AF_UNIX bridge"]
    return []


def check_no_hardcoded_user_paths(files: list[Path]) -> list[str]:
    pat = re.compile(r'"/home/[^"]+"')
    violations: list[str] = []
    for p in files:
        if "Skua.Tests" in p.parts:
            continue
        for i, line in enumerate(p.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            if pat.search(strip_line_comment(line)):
                violations.append(f"{rel(p)}:{i}: hardcoded /home/ path")
    return violations


def main() -> int:
    cs_files = iter_source_files(".cs")
    all_files = iter_source_files(".cs", ".rs")

    checks = [
        ("No plaintext password flags in ProcessStartInfo.ArgumentList", check_no_cmdline_passwords(cs_files)),
        ("No BinaryFormatter or unsafe Newtonsoft TypeNameHandling", check_no_insecure_deserialization(cs_files)),
        ("No wildcard 0.0.0.0 / IPAddress.Any listeners", check_no_wildcard_listeners(all_files)),
        ("No TLS certificate validation bypasses", check_no_tls_cert_bypass(cs_files)),
        ("Flash AF_UNIX bridge enforces SO_PEERCRED", check_flash_bridge_peercred()),
        ("No hardcoded /home/<user> paths in sources", check_no_hardcoded_user_paths(all_files)),
    ]

    total = 0
    for name, issues in checks:
        if issues:
            print(f"[FAIL] {name} ({len(issues)}):")
            for issue in issues:
                print(f"  - {issue}")
            total += len(issues)
        else:
            print(f"[PASS] {name}")

    print()
    if total == 0:
        print("ALL SECURITY CHECKS PASSED (0 violations)")
        return 0
    print(f"FAILED: {total} security violation(s)")
    return 1


if __name__ == "__main__":
    sys.exit(main())
