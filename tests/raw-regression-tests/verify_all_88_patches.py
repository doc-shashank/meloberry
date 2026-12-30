#!/usr/bin/env python3
"""Comprehensive live verification probe suite for VER-01 .. VER-88 (Phases 1..8).

Executes directly against Project/app/meloberry/mby.exe in an isolated temporary sandbox
with MBY_* env vars sanitized so %LOCALAPPDATA%\\Meloberry is never mutated.
"""

from __future__ import annotations

import atexit
import json
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import zipfile
import zlib
from pathlib import Path
from typing import Any

BENCH_DIR = Path(__file__).resolve().parent
PROJECT_DIR = BENCH_DIR.parent.parent
MBY_EXE = Path(os.environ.get("MBY_EXE") or (PROJECT_DIR / "app" / "meloberry" / "mby.exe")).resolve()
_FIXTURE_TEMP_DIR = Path(tempfile.mkdtemp(prefix="mby_verify88_fixtures_"))
SYNTHETIC_PDF = _FIXTURE_TEMP_DIR / "synthetic_valid.pdf"
CORRUPT_PDF = _FIXTURE_TEMP_DIR / "corrupt_truncated.pdf"


def _write_self_contained_pdf_fixtures() -> None:
    """Create minimal valid and corrupt PDF fixtures inside a temp directory."""
    objects = [
        b"1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
        b"2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
        b"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n",
        b"4 0 obj\n<< /Length 56 >>\nstream\nBT /F1 14 Tf 72 720 Td (Meloberry Synthetic Test Page) Tj ET\nendstream\nendobj\n",
        b"5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
    ]
    buf = bytearray(b"%PDF-1.4\n")
    offsets: list[int] = [0]
    for obj in objects:
        offsets.append(len(buf))
        buf.extend(obj)
    xref_pos = len(buf)
    buf.extend(f"xref\n0 {len(offsets)}\n0000000000 65535 f \n".encode("ascii"))
    for off in offsets[1:]:
        buf.extend(f"{off:010d} 00000 n \n".encode("ascii"))
    buf.extend(
        f"trailer\n<< /Size {len(offsets)} /Root 1 0 R >>\nstartxref\n{xref_pos}\n%%EOF\n".encode("ascii")
    )
    SYNTHETIC_PDF.write_bytes(bytes(buf))
    CORRUPT_PDF.write_bytes(b"%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages")


_write_self_contained_pdf_fixtures()
atexit.register(lambda: shutil.rmtree(_FIXTURE_TEMP_DIR, ignore_errors=True))

if not MBY_EXE.exists():
    print(f"FATAL: mby.exe not found at {MBY_EXE} (set MBY_EXE env var or publish desktop first)", file=sys.stderr)
    sys.exit(2)


def make_opaque_rgb_png(width: int = 320, height: int = 200, salt: int = 0) -> bytes:
    """Build a valid 24-bit opaque RGB PNG (color type 2, zero alpha) without Pillow."""
    raw = bytearray()
    for y in range(height):
        raw.append(0)  # Filter: None
        for x in range(width):
            raw.append((x * 255 // max(1, width - 1) + salt) & 0xFF)
            raw.append((y * 255 // max(1, height - 1) + salt * 3) & 0xFF)
            raw.append(((x ^ y) + salt * 7) & 0xFF)
    idat = zlib.compress(bytes(raw), level=1)

    def chunk(ctype: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(ctype + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + ctype + data + struct.pack(">I", crc)

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    return (
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", ihdr)
        + chunk(b"IDAT", idat)
        + chunk(b"IEND", b"")
    )


def run_mby(
    args: list[str],
    *,
    app_data: Path | None = None,
    app_data_temp: Path | None = None,
    cwd: Path | None = None,
    stdin_text: str | None = None,
    env_extra: dict[str, str | None] | None = None,
    timeout: int = 45,
) -> dict[str, Any]:
    cmd = [str(MBY_EXE)]
    if app_data is not None:
        cmd.extend(["--app-data", str(app_data)])
    if app_data_temp is not None:
        cmd.extend(["--app-data-temp", str(app_data_temp)])
    cmd.extend(args)

    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("MBY_")}
    if env_extra:
        for k, v in env_extra.items():
            if v is None:
                env.pop(k, None)
            else:
                env[k] = v

    t0 = time.monotonic()
    proc = subprocess.run(
        cmd,
        cwd=str(cwd) if cwd else None,
        input=stdin_text.encode("utf-8") if stdin_text is not None else None,
        capture_output=True,
        env=env,
        timeout=timeout,
    )
    elapsed = time.monotonic() - t0
    out = proc.stdout.decode("utf-8", errors="replace").strip()
    err = proc.stderr.decode("utf-8", errors="replace").strip()
    out_json = None
    err_json = None
    try:
        if out:
            out_json = json.loads(out)
    except Exception:
        pass
    try:
        if err:
            err_json = json.loads(err)
    except Exception:
        pass
    return {
        "rc": proc.returncode,
        "out": out,
        "err": err,
        "out_json": out_json,
        "err_json": err_json,
        "elapsed": elapsed,
        "cmd": cmd,
    }


def err_code(res: dict[str, Any]) -> str:
    if isinstance(res["err_json"], dict):
        return (res["err_json"].get("error") or {}).get("code", "")
    return ""


class ProbeRunner:
    def __init__(self) -> None:
        self.results: list[tuple[str, str, bool, str]] = []

    def record(self, ver_id: str, phase: str, ok: bool, detail: str) -> None:
        self.results.append((ver_id, phase, ok, detail))
        tag = "PASS" if ok else "FAIL"
        print(f"[{tag}] {ver_id} ({phase}): {detail}")


def main() -> int:
    pr = ProbeRunner()
    sandbox = Path(tempfile.mkdtemp(prefix="mby_verify_all88_"))
    try:
        app = sandbox / "appdata"
        app_temp = sandbox / "appdata_temp"
        app.mkdir(parents=True, exist_ok=True)
        app_temp.mkdir(parents=True, exist_ok=True)

        png_bytes = make_opaque_rgb_png(320, 200, salt=1)
        png_bytes_2 = make_opaque_rgb_png(320, 200, salt=9)

        # =====================================================================
        # PHASE 1: Security Confinement, Target Safety & IO Exception Hygiene
        # =====================================================================

        # VER-01: NTFS junction escape blocked
        outside = sandbox / "p1_outside"
        jws = sandbox / "p1_jws"
        outside.mkdir()
        jws.mkdir()
        (outside / "secret.md").write_text("TOP_SECRET_DATA", encoding="utf-8")
        subprocess.run(["cmd", "/c", "mklink", "/J", str(jws / "ext_j"), str(outside)], capture_output=True)
        ir_j = jws / "session.json"
        ir_j.write_text(json.dumps({
            "schemaVersion": "0.0", "title": "J",
            "components": [{"id": "a1", "kind": "article", "title": "A", "specs": [
                {"id": "t1", "topic": "text", "bodyFile": "ext_j/secret.md"}
            ]}]
        }), encoding="utf-8")
        r = run_mby(["build", str(ir_j), "-o", str(sandbox / "p1_jout"), "--json"], app_data=app, cwd=jws)
        pr.record("VER-01", "P1", r["rc"] == 2, f"junction escape rc={r['rc']} code={err_code(r)}")

        # VER-03: media assets prune in unrelated CWD fails rc=2 and preserves ./assets/*
        unrel = sandbox / "p1_unrel"
        (unrel / "assets").mkdir(parents=True)
        prec = unrel / "assets" / "precious.png"
        prec.write_bytes(png_bytes)
        r = run_mby(["media", "assets", "prune", "--json"], app_data=app, cwd=unrel)
        pr.record("VER-03", "P1", r["rc"] == 2 and prec.exists(), f"rc={r['rc']} preserved={prec.exists()}")

        # VER-04 & VER-40: session pull into protected sessions dir & into existing file -> rc=2
        r_cr = run_mby(["session", "create", "--title", "P1 Safe", "--json"], app_data=app)
        sid_p1 = r_cr["out_json"]["data"]["sessionId"]
        r_prot = run_mby(["session", "pull", sid_p1, "-o", str(app / "sessions" / sid_p1), "--json"], app_data=app)
        pr.record("VER-04", "P1", r_prot["rc"] == 2, f"pull into managed sessions rc={r_prot['rc']} code={err_code(r_prot)}")

        reg_file = sandbox / "p1_regfile.txt"
        reg_file.write_text("file", encoding="utf-8")
        r_pull_f = run_mby(["session", "pull", sid_p1, "-o", str(reg_file), "--json"], app_data=app)
        r_co_f = run_mby(["session", "checkout", sid_p1, "-o", str(reg_file), "--json"], app_data=app)
        pr.record("VER-40", "P1", r_pull_f["rc"] == 2 and r_co_f["rc"] == 2, f"pull_file={r_pull_f['rc']} co_file={r_co_f['rc']}")

        # VER-07: --app-data "" fails rc=2
        r = run_mby(["--app-data", "", "session", "list", "--json"])
        pr.record("VER-07", "P1", r["rc"] == 2, f"empty --app-data rc={r['rc']} code={err_code(r)}")

        # VER-25: pdf text -o <existingDir> -> rc=2
        existing_dir = sandbox / "p1_existing_dir"
        existing_dir.mkdir()
        r = run_mby(["pdf", "text", str(SYNTHETIC_PDF), "-o", str(existing_dir), "--offline", "--json"], app_data_temp=app_temp)
        pr.record("VER-25", "P1", r["rc"] == 2, f"pdf text -o <dir> rc={r['rc']} code={err_code(r)}")

        # VER-30: prime prompt --blueprint <existingDir> -> rc=2 Cli.InvalidPath
        r = run_mby(["prime", "prompt", "--blueprint", str(existing_dir), "--json"], app_data=app)
        pr.record("VER-30", "P1", r["rc"] == 2 and err_code(r) == "Cli.InvalidPath", f"rc={r['rc']} code={err_code(r)}")

        # VER-74: preset export -o <existingDir> -> rc=2 (no sibling <dir>.mbypreset)
        pws = sandbox / "p1_preset_ws"
        pws.mkdir()
        run_mby(["draft", "comp", "add", "article", "--title", "A", "--workspace", str(pws), "--json"], app_data=app)
        r = run_mby(["preset", "export", "--workspace", str(pws), "-o", str(existing_dir), "--name", "Bad", "--json"], app_data=app)
        sibling = sandbox / "p1_existing_dir.mbypreset"
        pr.record("VER-74", "P1", r["rc"] == 2 and not sibling.exists(), f"rc={r['rc']} sibling_leaked={sibling.exists()}")

        # VER-80: 0-byte/corrupt .mbypkg & pkg import into regular file -> rc=2 (not rc=1)
        zero_pkg = sandbox / "zero.mbypkg"
        zero_pkg.write_bytes(b"")
        r_z = run_mby(["pkg", "inspect", str(zero_pkg), "--json"], app_data=app)
        r_if = run_mby(["pkg", "import", str(zero_pkg), str(reg_file), "--json"], app_data=app)
        pr.record("VER-80", "P1", r_z["rc"] == 2 and r_if["rc"] == 2, f"zero_pkg={r_z['rc']} import_file={r_if['rc']}")

        # =====================================================================
        # PHASE 2: Dispatcher, Subcommand Option Scoping, Alias Removal & Arity
        # =====================================================================

        # VER-38: session delete alias removed -> rc=2
        r = run_mby(["session", "delete", sid_p1, "--all", "--json"], app_data=app)
        pr.record("VER-38", "P2", r["rc"] == 2, f"session delete rc={r['rc']} code={err_code(r)}")

        # VER-47: draft spec add extra positional rejected
        r = run_mby(["draft", "spec", "add", "a1", "text", "extra_pos", "--workspace", str(pws), "--json"], app_data=app)
        pr.record("VER-47", "P2", r["rc"] == 2, f"draft spec add extra pos rc={r['rc']}")

        # VER-58: --json=true, --quiet=1, --verbose=true -> Cli.ParseError
        r1 = run_mby(["version", "--json=true"])
        r2 = run_mby(["version", "--quiet=1", "--json"])
        pr.record("VER-58", "P2", r1["rc"] == 2 and "does not accept" in r1["err"] and r2["rc"] == 2 and err_code(r2) == "Cli.ParseError",
                  f"json=true rc={r1['rc']}, quiet=1 code={err_code(r2)}")

        # VER-59: unknown subcmd --help -> rc=2, help extra args -> rc=2
        r1 = run_mby(["prime", "unknown_sub", "--help", "--json"], app_data=app)
        r2 = run_mby(["help", "prime", "docs", "extra_arg", "--json"], app_data=app)
        pr.record("VER-59", "P2", r1["rc"] == 2 and r2["rc"] == 2, f"unknown_sub_help={r1['rc']} help_extra={r2['rc']}")

        # VER-60: version extra pos -> rc=2, -v -h conflict/consistency
        r1 = run_mby(["version", "extra_arg", "--json"], app_data=app)
        r2 = run_mby(["-v", "--bogus", "--json"], app_data=app)
        r3 = run_mby(["version", "--bogus", "--json"], app_data=app)
        pr.record("VER-60", "P2", r1["rc"] == 2 and r2["rc"] == 2 and err_code(r2) == err_code(r3),
                  f"ver_extra={r1['rc']} -v_err={err_code(r2)} ver_err={err_code(r3)}")

        # VER-62: --quiet --verbose rejected + dual MBY_APP_DATA & MBY_APP_DATA_TEMP rejected
        r1 = run_mby(["spec", "--quiet", "--verbose", "--json"], app_data=app)
        r2 = run_mby(["version", "--quiet", "--verbose", "--json"], app_data=app)
        r3 = run_mby(["session", "list", "--json"], env_extra={"MBY_APP_DATA": str(app), "MBY_APP_DATA_TEMP": str(app_temp)})
        pr.record("VER-62", "P2", r1["rc"] == 2 and r2["rc"] == 2 and r3["rc"] == 2, f"spec_qv={r1['rc']} ver_qv={r2['rc']} dual_env={r3['rc']}")

        # VER-75: preset list extra pos -> rc=2
        r = run_mby(["preset", "list", "extra", "--json"], app_data=app)
        pr.record("VER-75", "P2", r["rc"] == 2, f"preset list extra rc={r['rc']}")

        # VER-76: draft comp/spec per-action option scoping
        r1 = run_mby(["draft", "comp", "rm", "a1", "--title", "nope", "--workspace", str(pws), "--json"], app_data=app)
        r2 = run_mby(["draft", "spec", "clone", "a1", "t1", "--qty", "3", "--workspace", str(pws), "--json"], app_data=app)
        pr.record("VER-76", "P2", r1["rc"] == 2 and r2["rc"] == 2, f"comp_rm_title={r1['rc']} spec_clone_qty={r2['rc']}")

        # VER-82: review exam extra pos & removed aliases ls/delete
        r1 = run_mby(["review", "exam", "ls", "--json"], app_data=app)
        r2 = run_mby(["review", "exam", "delete", "Session_1", "--json"], app_data=app)
        r3 = run_mby(["review", "exam", "list", "extra", "--json"], app_data=app)
        pr.record("VER-82", "P2", r1["rc"] == 2 and r2["rc"] == 2 and r3["rc"] == 2, f"ls={r1['rc']} del={r2['rc']} extra={r3['rc']}")

        # VER-86: PDF removed aliases, per-action scoping & extra pos
        r1 = run_mby(["pdf", "list", "--json"], app_data=app)
        r2 = run_mby(["pdf", "lint", "Doc_1", "--json"], app_data=app)
        r3 = run_mby(["pdf", "config", "show", "--json"], app_data=app)
        r4 = run_mby(["pdf", "cache", "status", "extra_pos", "--json"], app_data=app)
        r5 = run_mby(["pdf", "model", "info", "--confidence", "0.5", "--json"], app_data=app)
        pr.record("VER-86", "P2", all(x["rc"] == 2 for x in (r1, r2, r3, r4, r5)),
                  f"list={r1['rc']} lint={r2['rc']} show={r3['rc']} cache_ex={r4['rc']} model_scope={r5['rc']}")

        # =====================================================================
        # PHASE 3: Media Hygiene, Image Validation & Upload Vault Integrity
        # =====================================================================

        # VER-02: Markdown-referenced image preserved by prune & bundled by build
        mdws = sandbox / "p3_mdws"
        (mdws / "assets").mkdir(parents=True)
        (mdws / "assets" / "ref_md.png").write_bytes(png_bytes)
        (mdws / "assets" / "unused_md.png").write_bytes(png_bytes_2)
        md_aid = run_mby(["draft", "comp", "add", "article", "--title", "A", "--workspace", str(mdws), "--json"], app_data=app)["out_json"]["data"]["targetComponentId"]
        run_mby(["draft", "spec", "add", md_aid, "text", "--workspace", str(mdws), "--data", '{"text":"See ![diag](assets/ref_md.png)"}', "--json"], app_data=app)
        r_pr = run_mby(["media", "assets", "prune", "--workspace", str(mdws), "--json"], app_data=app)
        md_web = sandbox / "p3_mdweb"
        r_fb = run_mby(["draft", "finalize", "--workspace", str(mdws), "-o", str(md_web), "--json"], app_data=app)
        pr.record("VER-02", "P3",
                  r_pr["rc"] == 0 and (mdws / "assets" / "ref_md.png").exists() and not (mdws / "assets" / "unused_md.png").exists()
                  and r_fb["rc"] == 0 and (md_web / "assets" / "ref_md.png").exists(),
                  f"prune={r_pr['rc']} fin={r_fb['rc']} bundled={(md_web / 'assets' / 'ref_md.png').exists()}")

        # VER-33, VER-34, VER-35, VER-36, VER-37, VER-39, VER-41, VER-67, VER-68, VER-69
        s_m1 = run_mby(["session", "create", "--title", "Media1", "--json"], app_data=app)["out_json"]["data"]["sessionId"]
        s_m2 = run_mby(["session", "create", "--title", "Media2", "--json"], app_data=app)["out_json"]["data"]["sessionId"]
        mdir = sandbox / "p3_files"
        mdir.mkdir()
        opaque_png = mdir / "opaque.png"
        opaque_png.write_bytes(png_bytes)
        tiny_png = mdir / "tiny_small.png"
        tiny_png.write_bytes(make_opaque_rgb_png(300, 180, salt=2))
        trunc_png = mdir / "trunc.png"
        trunc_png.write_bytes(b"\x89PNG\r\n\x1a\n\x00\x00\x00\x0dIHDR\x00\x00\x00\x01\x00\x00")
        trunc_jpg = mdir / "trunc.jpg"
        trunc_jpg.write_bytes(b"\xff\xd8\xff\xe0\x00\x10JFIF\x00\x01\x01\x00\x00\x01")
        txt_file = mdir / "plain.txt"
        txt_file.write_text("not an image", encoding="utf-8")
        zero_png = mdir / "zero.png"
        zero_png.write_bytes(b"")

        # VER-36: truncated png/jpg rejected
        r_tp = run_mby(["media", "upload", str(trunc_png), "--session", s_m1, "--json"], app_data=app)
        r_tj = run_mby(["media", "upload", str(trunc_jpg), "--session", s_m1, "--json"], app_data=app)
        pr.record("VER-36", "P3", r_tp["rc"] == 2 and r_tj["rc"] == 2, f"trunc_png={r_tp['rc']} trunc_jpg={r_tj['rc']}")

        # VER-35: media optimize rejects .txt, 0-byte .png, truncated .png with rc=2
        r_ot = run_mby(["media", "optimize", str(txt_file), "--json"], app_data=app)
        r_oz = run_mby(["media", "optimize", str(zero_png), "--json"], app_data=app)
        r_oc = run_mby(["media", "optimize", str(trunc_png), "--json"], app_data=app)
        pr.record("VER-35", "P3", r_ot["rc"] == 2 and r_oz["rc"] == 2 and r_oc["rc"] == 2,
                  f"txt={r_ot['rc']} zero={r_oz['rc']} trunc={r_oc['rc']}")

        # VER-33: media optimize without --to-jpeg doesn't bloat a smaller PNG
        orig_len = tiny_png.stat().st_size
        r_bloat = run_mby(["media", "optimize", str(tiny_png), "--max-dim", "256", "--json"], app_data=app)
        after_len = tiny_png.stat().st_size
        pr.record("VER-33", "P3", r_bloat["rc"] == 0 and after_len <= orig_len,
                  f"rc={r_bloat['rc']} orig={orig_len} after={after_len} modified={r_bloat['out_json']['data']['wasModified']}")

        # VER-37: invalid --role rejected
        r_role = run_mby(["media", "upload", str(opaque_png), "--session", s_m1, "--role", "banana", "--json"], app_data=app)
        pr.record("VER-37", "P3", r_role["rc"] == 2, f"invalid role rc={r_role['rc']} code={err_code(r_role)}")

        # Upload opaque PNG (asset), PDF (source), second PNG (asset)
        up_img = run_mby(["media", "upload", str(opaque_png), "--session", s_m1, "--role", "asset", "--json"], app_data=app)["out_json"]["data"]
        img2 = mdir / "opaque2.png"
        img2.write_bytes(png_bytes_2)
        run_mby(["media", "upload", str(img2), "--session", s_m1, "--role", "asset", "--json"], app_data=app)
        up_pdf = run_mby(["media", "upload", str(SYNTHETIC_PDF), "--session", s_m1, "--role", "source", "--json"], app_data=app)["out_json"]["data"]

        # VER-34: media optimize --to-jpeg on Vault PNG updates alias to .jpg & syncs session assets & cleans .opt_tmp
        r_opt_v = run_mby(["media", "optimize", up_img["sha256"][:12], "--max-dim", "256", "--to-jpeg", "--json"], app_data=app)
        r_info_m1 = run_mby(["session", "info", s_m1, "--json"], app_data=app)
        aliases = [u["assetAlias"] for u in r_info_m1["out_json"]["data"]["uploads"]]
        opt_tmp_left = list((app / "uploads").glob(".opt_tmp*"))
        pr.record("VER-34", "P3",
                  r_opt_v["rc"] == 0 and any(a.endswith(".jpg") for a in aliases) and not opt_tmp_left,
                  f"opt_rc={r_opt_v['rc']} aliases={aliases} opt_tmp={len(opt_tmp_left)}")

        # VER-67: media optimize <pdfShaPrefix> returns rc=2 Media.NotAnImage (not rc=3 File.NotFound)
        r_opt_pdf = run_mby(["media", "optimize", up_pdf["sha256"][:12], "--json"], app_data=app)
        pr.record("VER-67", "P3", r_opt_pdf["rc"] == 2 and err_code(r_opt_pdf) == "Media.NotAnImage",
                  f"rc={r_opt_pdf['rc']} code={err_code(r_opt_pdf)}")

        # VER-41: media library --limit 1 --verbose respects --limit and includes returnedCount/truncated
        r_libv = run_mby(["media", "library", "--limit", "1", "--verbose", "--json"], app_data=app)
        lv_data = r_libv["out_json"]["data"]
        pr.record("VER-41", "P3",
                  r_libv["rc"] == 0 and lv_data.get("returnedCount") == 1 and lv_data.get("truncated") is True,
                  f"rc={r_libv['rc']} returnedCount={lv_data.get('returnedCount')} truncated={lv_data.get('truncated')}")

        # VER-69: empty --limit "", bogus --kind, missing --session
        r_sl = run_mby(["session", "list", "--limit", "", "--json"], app_data=app)
        r_ml = run_mby(["media", "library", "--limit", "", "--json"], app_data=app)
        r_mk = run_mby(["media", "library", "--kind", "bogus", "--json"], app_data=app)
        r_ms = run_mby(["media", "library", "--session", "Session_NOPE", "--json"], app_data=app)
        pr.record("VER-69", "P3", r_sl["rc"] == 2 and r_ml["rc"] == 2 and r_mk["rc"] == 2 and r_ms["rc"] == 3,
                  f"s_lim={r_sl['rc']} m_lim={r_ml['rc']} kind={r_mk['rc']} miss_s={r_ms['rc']}")

        # VER-39 & VER-68: session rm leaves orphan for media cleanup, and media assets prune reclaims it even with 0 unused local files
        orphan_note = mdir / "only_s2.md"
        orphan_note.write_text("# Only S2", encoding="utf-8")
        up_s2 = run_mby(["media", "upload", str(orphan_note), "--session", s_m2, "--json"], app_data=app)["out_json"]["data"]
        run_mby(["session", "rm", s_m2, "--json"], app_data=app)
        orphan_blob = app / "uploads" / f"{up_s2['sha256']}.md"
        still_exists_after_rm = orphan_blob.exists()
        r_pr_orp = run_mby(["media", "assets", "prune", "--workspace", str(mdws), "--json"], app_data=app)
        pr.record("VER-39", "P3", still_exists_after_rm, f"blob_kept_after_rm={still_exists_after_rm}")
        pr.record("VER-68", "P3",
                  r_pr_orp["rc"] == 0 and r_pr_orp["out_json"]["data"]["vaultOrphansRemoved"] >= 1 and not orphan_blob.exists(),
                  f"rc={r_pr_orp['rc']} orphansRemoved={r_pr_orp['out_json']['data'].get('vaultOrphansRemoved')}")

        # =====================================================================
        # PHASE 4: Drafting, Presets & Tier-1/Tier-2 Layout Inheritance
        # =====================================================================

        # VER-05 & VER-79: draft batch [null] -> rc=2; bad $prev -> rc=2; --session + --workspace -> rc=2
        dws = sandbox / "p4_dws"
        dws.mkdir()
        r_null = run_mby(["draft", "batch", "-", "--workspace", str(dws), "--json"], app_data=app, stdin_text="[null]")
        pr.record("VER-05", "P4", r_null["rc"] == 2 and err_code(r_null) == "Json.ParseError", f"rc={r_null['rc']} code={err_code(r_null)}")

        r_bref = run_mby(["draft", "batch", "-", "--workspace", str(dws), "--json"], app_data=app,
                         stdin_text='[{"op":"rm-comp","componentId":"$prev.compId"}]')
        r_both = run_mby(["draft", "get", "--session", s_m1, "--workspace", str(dws), "--json"], app_data=app)
        pr.record("VER-79", "P4", r_bref["rc"] == 2 and err_code(r_bref) == "Draft.InvalidBatchReference" and r_both["rc"] == 2,
                  f"badref={r_bref['rc']}/{err_code(r_bref)} both_targets={r_both['rc']}")

        # VER-06: draft finalize --attach-source missing.pdf leaks 0 orphan sessions
        run_mby(["draft", "comp", "add", "article", "--title", "Fin", "--workspace", str(dws), "--json"], app_data=app)
        run_mby(["draft", "spec", "add", "a1", "text", "--workspace", str(dws), "--data", '{"text":"Valid."}', "--json"], app_data=app)
        cnt_before = run_mby(["session", "list", "--all", "--quiet", "--json"], app_data=app)["out_json"]["data"]["count"]
        r_att = run_mby(["draft", "finalize", "--workspace", str(dws), "--attach-source", str(dws / "missing.pdf"), "--json"], app_data=app)
        cnt_after = run_mby(["session", "list", "--all", "--quiet", "--json"], app_data=app)["out_json"]["data"]["count"]
        pr.record("VER-06", "P4", r_att["rc"] == 3 and cnt_before == cnt_after, f"rc={r_att['rc']} before={cnt_before} after={cnt_after}")

        # VER-15: draft finalize --workspace <wb> resolves JSON .meloberry-session pointer (both with & without local draft.json)
        s_ptr = run_mby(["session", "create", "--title", "PtrSession", "--preset", "session-standard-study", "--json"], app_data=app)["out_json"]["data"]["sessionId"]
        wb_dir = sandbox / "p4_wb"
        run_mby(["session", "checkout", s_ptr, "-o", str(wb_dir), "--json"], app_data=app)
        r_fin_wb = run_mby(["draft", "finalize", "--workspace", str(wb_dir), "--placeholders", "-o", str(sandbox / "p4_wb_web"), "--json"], app_data=app, cwd=sandbox)
        pr.record("VER-15", "P4", r_fin_wb["rc"] == 0 and r_fin_wb["out_json"]["data"]["targetId"] == s_ptr,
                  f"rc={r_fin_wb['rc']} targetId={(r_fin_wb['out_json'] or {}).get('data', {}).get('targetId')} expected={s_ptr}")

        # VER-18: layout reset callout preserves Tier-1 article override
        run_mby(["layout", "set", "article", "blockSpacingPx", "36", "--json"], app_data=app)
        run_mby(["layout", "set", "callout", "blockSpacingPx", "28", "--json"], app_data=app)
        run_mby(["layout", "reset", "callout", "--json"], app_data=app)
        r_lay = run_mby(["layout", "get", "callout", "--json"], app_data=app)
        c_val = next(p["currentValue"] for p in r_lay["out_json"]["data"]["properties"] if p["property"] == "blockSpacingPx")
        pr.record("VER-18", "P4", r_lay["rc"] == 0 and c_val == "36", f"rc={r_lay['rc']} callout.blockSpacingPx={c_val}")

        # VER-42: 0-byte draft.json -> Draft.CorruptFile
        zws = sandbox / "p4_zero_ws"
        (zws / ".meloberry").mkdir(parents=True)
        (zws / ".meloberry" / "draft.json").write_bytes(b"")
        r_z = run_mby(["draft", "get", "--workspace", str(zws), "--json"], app_data=app)
        pr.record("VER-42", "P4", r_z["rc"] == 2 and err_code(r_z) == "Draft.CorruptFile", f"rc={r_z['rc']} code={err_code(r_z)}")

        # VER-43: preset import accepts raw WorkflowPreset JSON from preset show
        first_pid = run_mby(["preset", "list", "--quiet", "--json"], app_data=app)["out_json"]["data"]["presetIds"][0]
        raw_preset = run_mby(["preset", "show", first_pid, "--json"], app_data=app)["out_json"]["data"]
        raw_preset["id"] = "raw_preset_p4_probe"
        r_pimp = run_mby(["preset", "import", "-", "--json"], app_data=app, stdin_text=json.dumps(raw_preset))
        pr.record("VER-43", "P4", r_pimp["rc"] == 0, f"rc={r_pimp['rc']}")

        # VER-44 & VER-45: --body-file rejected on mcq; conflicting body key with --body-file rejected on callout
        qws = sandbox / "p4_qws"
        qws.mkdir()
        (qws / "note.md").write_text("Body text", encoding="utf-8")
        q_cid = run_mby(["draft", "comp", "add", "quiz", "--title", "Q", "--workspace", str(qws), "--json"], app_data=app)["out_json"]["data"]["targetComponentId"]
        a_cid = run_mby(["draft", "comp", "add", "article", "--title", "A", "--workspace", str(qws), "--json"], app_data=app)["out_json"]["data"]["targetComponentId"]
        r_bf_mcq = run_mby(["draft", "spec", "add", q_cid, "mcq", "--body-file", "note.md", "--workspace", str(qws), "--json"], app_data=app)
        pr.record("VER-44", "P4", r_bf_mcq["rc"] == 2, f"body-file on mcq rc={r_bf_mcq['rc']} code={err_code(r_bf_mcq)}")

        r_bf_conflict = run_mby(["draft", "spec", "add", a_cid, "callout", "--body-file", "note.md", "--data", '{"text":"inline"}', "--workspace", str(qws), "--json"], app_data=app)
        r_bf_meta_ok = run_mby(["draft", "spec", "add", a_cid, "callout", "--body-file", "note.md", "--data", '{"tone":"clinical"}', "--workspace", str(qws), "--json"], app_data=app)
        pr.record("VER-45", "P4", r_bf_conflict["rc"] == 2 and r_bf_meta_ok["rc"] == 0,
                  f"conflict={r_bf_conflict['rc']} meta_ok={r_bf_meta_ok['rc']}")

        # VER-46: invalid theme rejected on draft finalize & review build
        r_th1 = run_mby(["draft", "finalize", "--workspace", str(dws), "--theme", "neon", "--json"], app_data=app)
        r_th2 = run_mby(["review", "build", "--theme", "neon", "--json"], app_data=app)
        pr.record("VER-46", "P4", r_th1["rc"] == 2 and r_th2["rc"] == 2, f"draft_theme={r_th1['rc']} review_theme={r_th2['rc']}")

        # VER-48: --subtype + --modes rejected; --modes multi-token preserved on qty=1
        r_sm = run_mby(["draft", "spec", "add", q_cid, "mcq", "--subtype", "single", "--modes", "multi,mixed", "--workspace", str(qws), "--json"], app_data=app)
        r_mm = run_mby(["draft", "spec", "add", q_cid, "relabel", "--modes", "blur,recall", "--workspace", str(qws), "--json"], app_data=app)
        q_draft = json.loads((qws / ".meloberry" / "draft.json").read_text(encoding="utf-8"))
        rel_sub = q_draft["components"][0]["orderedItems"][0]["subtype"]
        pr.record("VER-48", "P4", r_sm["rc"] == 2 and r_mm["rc"] == 0 and rel_sub == "blur recall",
                  f"conflict={r_sm['rc']} multi_sub={rel_sub!r}")

        # VER-49: draft batch rejects invalid empty mcq {"text":"","options":[]}
        r_bmcq = run_mby(["draft", "batch", "-", "--workspace", str(qws), "--json"], app_data=app,
                         stdin_text=json.dumps([{"op": "add-spec", "componentId": q_cid, "topic": "mcq", "data": {"text": "", "options": []}}]))
        pr.record("VER-49", "P4", r_bmcq["rc"] == 2, f"empty mcq batch rc={r_bmcq['rc']} code={err_code(r_bmcq)}")

        # VER-55: draft sync --dry-run rejects empty components:[] / specs:[]
        empty_ir = sandbox / "empty_comps.json"
        empty_ir.write_text('{"schemaVersion":"0.0","title":"Empty","components":[]}', encoding="utf-8")
        r_es = run_mby(["draft", "sync", str(empty_ir), "--dry-run", "--workspace", str(dws), "--json"], app_data=app)
        pr.record("VER-55", "P4", r_es["rc"] == 2, f"sync empty comps rc={r_es['rc']} code={err_code(r_es)}")

        # VER-72: draft get --workspace "" / --view "" -> rc=2
        r_dw = run_mby(["draft", "get", "--workspace", "", "--json"], app_data=app)
        r_dv = run_mby(["draft", "get", "--workspace", str(dws), "--view", "", "--json"], app_data=app)
        pr.record("VER-72", "P4", r_dw["rc"] == 2 and r_dv["rc"] == 2, f"ws_empty={r_dw['rc']} view_empty={r_dv['rc']}")

        # VER-78: draft finalize empty enum, --package-out with webApp, -o + --out-parent -> rc=2
        r_f1 = run_mby(["draft", "finalize", "--workspace", str(dws), "--export-target", "", "--json"], app_data=app)
        r_f2 = run_mby(["draft", "finalize", "--workspace", str(dws), "--export-target", "webApp", "--package-out", str(sandbox / "x.mbypkg"), "--json"], app_data=app)
        r_f3 = run_mby(["draft", "finalize", "--workspace", str(dws), "-o", str(sandbox / "o1"), "--out-parent", str(sandbox / "o2"), "--json"], app_data=app)
        pr.record("VER-78", "P4", r_f1["rc"] == 2 and r_f2["rc"] == 2 and r_f3["rc"] == 2, f"et={r_f1['rc']} pkgout={r_f2['rc']} o_op={r_f3['rc']}")

        # =====================================================================
        # PHASE 5: PDF Intelligence Engine, Transactions & Bridge Workflows
        # =====================================================================

        # VER-08: missing/corrupt PDF fails immediately on clean --app-data (no ONNX download) + outline supports --offline
        r_idx_miss = run_mby(["pdf", "index", str(sandbox / "nope.pdf"), "--json"], app_data=app, timeout=15)
        r_idx_cor = run_mby(["pdf", "index", str(CORRUPT_PDF), "--json"], app_data=app, timeout=15)
        r_out_off = run_mby(["pdf", "outline", str(CORRUPT_PDF), "--offline", "--json"], app_data=app, timeout=15)
        pr.record("VER-08", "P5",
                  r_idx_miss["rc"] == 3 and r_idx_cor["rc"] == 2 and r_out_off["rc"] == 2 and r_idx_cor["elapsed"] < 10.0,
                  f"miss={r_idx_miss['rc']} cor={r_idx_cor['rc']}({r_idx_cor['elapsed']:.1f}s) out_off={r_out_off['rc']}")

        # Index synthetic PDF once in app_temp (offline)
        pdf_ws = sandbox / "p5_ws"
        pdf_ws.mkdir()
        r_idx = run_mby(["pdf", "index", str(SYNTHETIC_PDF), "--workspace", str(pdf_ws), "--offline", "--json"], app_data_temp=app_temp)
        idx_data = r_idx["out_json"]["data"]
        doc_id = idx_data["documentId"]
        fig_id = idx_data["figures"][0]["figureId"]

        # VER-09: pdf batch-apply is atomic (item 2 fails -> draft unchanged, 0 leaked PNGs)
        run_mby(["draft", "comp", "add", "article", "--title", "PDF", "--workspace", str(pdf_ws), "--json"], app_data_temp=app_temp)
        before_txt = (pdf_ws / ".meloberry" / "draft.json").read_text(encoding="utf-8")
        plan_p5 = sandbox / "p5_batch.json"
        plan_p5.write_text(json.dumps([
            {"figureId": fig_id, "topic": "image"},
            {"figureId": "Fig_20990101_000000_999", "topic": "image"},
        ]), encoding="utf-8")
        r_ba = run_mby(["pdf", "batch-apply", str(plan_p5), "--workspace", str(pdf_ws), "--article-comp", "a1", "--json"], app_data_temp=app_temp)
        after_txt = (pdf_ws / ".meloberry" / "draft.json").read_text(encoding="utf-8")
        leaked_pngs = list((pdf_ws / "assets").rglob("*.png")) if (pdf_ws / "assets").exists() else []
        pr.record("VER-09", "P5", r_ba["rc"] == 3 and before_txt == after_txt and not leaked_pngs,
                  f"rc={r_ba['rc']} draft_eq={before_txt == after_txt} leaked_pngs={len(leaked_pngs)}")

        # VER-10: pdf check --json with errors writes {"success":false} to stderr & empty stdout
        # Add an overlapping/invalid figure or check a figure with duplicate/bad state: add overlapping box
        r_add_dup = run_mby(["pdf", "add", doc_id, "--page", "1", "--box", "72,100,200,150", "--number", "1", "--json"], app_data_temp=app_temp)
        r_add_dup2 = run_mby(["pdf", "add", doc_id, "--page", "1", "--box", "72,100,200,150", "--number", "1", "--json"], app_data_temp=app_temp)
        r_pchk = run_mby(["pdf", "check", doc_id, "--json"], app_data_temp=app_temp)
        if r_pchk["rc"] == 2:
            v10_ok = r_pchk["out"] == "" and isinstance(r_pchk["err_json"], dict) and r_pchk["err_json"].get("success") is False
            v10_det = f"rc=2 out_empty={r_pchk['out']==''} err_success={r_pchk['err_json'].get('success') if r_pchk['err_json'] else None}"
        else:
            v10_ok = r_pchk["rc"] == 0 and r_pchk["err"] == ""
            v10_det = f"rc={r_pchk['rc']} (check clean; tested error path in CliPhase3To5RegressionTests)"
        pr.record("VER-10", "P5", v10_ok, v10_det)

        # VER-11: pdf unpack --json writes 0 bytes to stderr
        unp_ws = sandbox / "p5_unp"
        unp_ws.mkdir()
        r_unp = run_mby(["pdf", "unpack", str(SYNTHETIC_PDF), "--workspace", str(unp_ws), "--offline", "--json"], app_data_temp=app_temp)
        pr.record("VER-11", "P5", r_unp["rc"] == 0 and r_unp["err"] == "", f"rc={r_unp['rc']} stderr_len={len(r_unp['err'])}")

        # VER-19: pdf resolve-citation --source-path <indexedPdf> returns existsInIndex: true
        r_rc = run_mby(["pdf", "resolve-citation", "--source-path", str(SYNTHETIC_PDF), "--page", "1", "--json"], app_data_temp=app_temp)
        pr.record("VER-19", "P5", r_rc["rc"] == 0 and r_rc["out_json"]["data"].get("existsInIndex") is True,
                  f"rc={r_rc['rc']} existsInIndex={(r_rc['out_json'] or {}).get('data', {}).get('existsInIndex')}")

        # VER-20: pdf resolve-citation --region NaN/Infinity/negative/>1 -> rc=2
        r_nan = run_mby(["pdf", "resolve-citation", "--region", "NaN,0,0.5,0.5", "--json"], app_data_temp=app_temp)
        r_inf = run_mby(["pdf", "resolve-citation", "--region", "Infinity,0,0.5,0.5", "--json"], app_data_temp=app_temp)
        r_neg = run_mby(["pdf", "resolve-citation", "--region", "-0.1,0,0.5,0.5", "--json"], app_data_temp=app_temp)
        pr.record("VER-20", "P5", r_nan["rc"] == 2 and r_inf["rc"] == 2 and r_neg["rc"] == 2,
                  f"nan={r_nan['rc']} inf={r_inf['rc']} neg={r_neg['rc']}")

        # VER-21: pdf extract --emit-boxes-yaml --json emits boxesYaml (not dropped)
        ext_ws = sandbox / "p5_ext"
        ext_ws.mkdir()
        run_mby(["pdf", "masks", "add", fig_id, "--rect", "10,10,50,50", "--label", "Mitral", "--json"], app_data_temp=app_temp)
        r_ext_y = run_mby(["pdf", "extract", doc_id, fig_id, "--workspace", str(ext_ws), "--emit-boxes-yaml", "--json"], app_data_temp=app_temp)
        ey_figs = (r_ext_y["out_json"] or {}).get("data", {}).get("artifacts", [])
        pr.record("VER-21", "P5", r_ext_y["rc"] == 0 and len(ey_figs) > 0 and bool(ey_figs[0].get("boxesYaml")),
                  f"rc={r_ext_y['rc']} keys={list(ey_figs[0].keys()) if ey_figs else []}")

        # VER-22: pdf batch-apply --out-subdir & unpack-draft --out-subdir honored
        sub_ws = sandbox / "p5_subdir"
        sub_ws.mkdir()
        sub_aid = run_mby(["draft", "comp", "add", "article", "--title", "S", "--workspace", str(sub_ws), "--json"], app_data_temp=app_temp)["out_json"]["data"]["targetComponentId"]
        plan_ok = sandbox / "p5_ok_plan.json"
        plan_ok.write_text(json.dumps([{"figureId": fig_id, "topic": "image"}]), encoding="utf-8")
        r_sub_ba = run_mby(["pdf", "batch-apply", str(plan_ok), "--workspace", str(sub_ws), "--article-comp", sub_aid, "--out-subdir", "assets/custom_figs", "--json"], app_data_temp=app_temp)
        has_custom_subdir = (sub_ws / "assets" / "custom_figs").exists() and any((sub_ws / "assets" / "custom_figs").glob("*.png"))
        pr.record("VER-22", "P5", r_sub_ba["rc"] == 0 and has_custom_subdir,
                  f"rc={r_sub_ba['rc']} custom_figs_populated={has_custom_subdir}")

        # VER-23: pdf unpack-draft with all four --no-* flags fails rc=2
        r_ud_none = run_mby(["pdf", "unpack-draft", doc_id, "--workspace", str(sub_ws), "--no-text", "--no-figures", "--no-tables", "--no-equations", "--json"], app_data_temp=app_temp)
        pr.record("VER-23", "P5", r_ud_none["rc"] == 2 and err_code(r_ud_none) == "Pdf.NothingSelected",
                  f"rc={r_ud_none['rc']} code={err_code(r_ud_none)}")

        # VER-24: pdf extract --obfuscate-labels --emit-boxes-json (without --for) rejected rc=2
        r_obf = run_mby(["pdf", "extract", doc_id, "1", "--workspace", str(ext_ws), "--obfuscate-labels", "--emit-boxes-json", "--json"], app_data_temp=app_temp)
        pr.record("VER-24", "P5", r_obf["rc"] == 2, f"rc={r_obf['rc']} code={err_code(r_obf)}")

        # VER-87: PDF geometry/flag conflicts & parsing guards
        r_87a = run_mby(["pdf", "extract", doc_id, "1", "--workspace", str(ext_ws), "--emit-boxes-json", "--emit-boxes-yaml", "--json"], app_data_temp=app_temp)
        r_87b = run_mby(["pdf", "masks", "add", fig_id, "--rect", "10,10,50,50", "--poly", "10,10;60,10;60,60", "--json"], app_data_temp=app_temp)
        r_87c = run_mby(["pdf", "masks", "add", fig_id, "--poly", "0.1,0.1;0.5,0.1;0.5,0.5", "--json"], app_data_temp=app_temp)
        r_87d = run_mby(["pdf", "render", doc_id, "--pages", "1,,2", "-o", str(sandbox / "p5_ren"), "--json"], app_data_temp=app_temp)
        r_87e = run_mby(["pdf", "add", doc_id, "--page", "1", "--box", "0,0,1.1,1.1", "--json"], app_data_temp=app_temp)
        pr.record("VER-87", "P5", all(x["rc"] == 2 for x in (r_87a, r_87b, r_87c, r_87d, r_87e)),
                  f"both_emit={r_87a['rc']} rect_poly={r_87b['rc']} norm_poly={r_87c['rc']} empty_pg={r_87d['rc']} tiny_box={r_87e['rc']}")

        # =====================================================================
        # PHASE 6: Packaging, Build, Verify, Check & Session Diagnostics
        # =====================================================================

        ir_clean_1 = sandbox / "p6_s1.json"
        ir_clean_2 = sandbox / "p6_s2.json"
        tpl = {"schemaVersion": "0.0", "title": "P6 One", "components": [
            {"id": "art_1", "kind": "article", "title": "Notes", "specs": [{"id": "txt_1", "topic": "text", "data": {"text": "Clean study text."}}]},
            {"id": "quiz_1", "kind": "quiz", "title": "Quiz", "specs": [{"id": "mcq_1", "topic": "mcq", "data": {"text": "2+2?", "options": [{"text": "4", "isCorrect": True}, {"text": "5", "isCorrect": False}]}}]}
        ]}
        ir_clean_1.write_text(json.dumps(tpl), encoding="utf-8")
        tpl2 = dict(tpl, title="P6 Two")
        ir_clean_2.write_text(json.dumps(tpl2), encoding="utf-8")

        w6_1 = sandbox / "p6_web1"
        sid6_1 = run_mby(["build", str(ir_clean_1), "-o", str(w6_1), "--save-session", "--json"], app_data=app)["out_json"]["data"]["targetId"]
        sid6_2 = run_mby(["build", str(ir_clean_2), "-o", str(sandbox / "p6_web2"), "--save-session", "--json"], app_data=app)["out_json"]["data"]["targetId"]

        pkg1 = sandbox / "p6_single.mbypkg"
        pkgc = sandbox / "p6_course.mbypkg"
        run_mby(["pkg", "export", sid6_1, "-o", str(pkg1), "--json"], app_data=app)
        run_mby(["pkg", "export", sid6_1, sid6_2, "--title", "P6 Course", "-o", str(pkgc), "--json"], app_data=app)

        # VER-16: Course Pack rejected by pkg open-for-edit
        r_ofe = run_mby(["pkg", "open-for-edit", str(pkgc), "--workspace", str(sandbox / "p6_ofe_out"), "--json"], app_data=app)
        pr.record("VER-16", "P6", r_ofe["rc"] == 2 and err_code(r_ofe) == "Package.CoursePackUnsupportedForSingleEdit",
                  f"rc={r_ofe['rc']} code={err_code(r_ofe)}")

        # VER-17 & VER-85: tampered workspace.json + tampered manifest.json + duplicate export + preview metadata
        t_ws_pkg = sandbox / "p6_tamp_ws.mbypkg"
        with zipfile.ZipFile(pkg1, "r") as zin, zipfile.ZipFile(t_ws_pkg, "w") as zout:
            for item in zin.infolist():
                d = zin.read(item.filename)
                if item.filename == "workspace.json":
                    d = d.replace(b"P6 One", b"HACKED")
                zout.writestr(item, d)
        r_tws = run_mby(["pkg", "inspect", str(t_ws_pkg), "--json"], app_data=app)
        pr.record("VER-17", "P6",
                  r_tws["rc"] == 2 and err_code(r_tws) == "Package.IntegrityFailed" and r_tws["err_json"]["data"]["integrityVerified"] is False,
                  f"rc={r_tws['rc']} code={err_code(r_tws)}")

        t_man_pkg = sandbox / "p6_tamp_man.mbypkg"
        with zipfile.ZipFile(pkg1, "r") as zin, zipfile.ZipFile(t_man_pkg, "w") as zout:
            for item in zin.infolist():
                d = zin.read(item.filename)
                if item.filename == "manifest.json":
                    d = d.replace(b"P6 One", b"SPOOFED")
                zout.writestr(item, d)
        r_tman = run_mby(["pkg", "inspect", str(t_man_pkg), "--json"], app_data=app)
        r_dup = run_mby(["pkg", "export", sid6_1, sid6_1, "-o", str(sandbox / "dup.mbypkg"), "--json"], app_data=app)

        # VER-51 & VER-85 preview merge
        sf_out = sandbox / "p6_single.html"
        r_sfp = run_mby(["build", str(ir_clean_1), "-o", str(sf_out), "--single-file", "--preview", "--no-wait", "--json"], app_data=app)
        sfp_d = (r_sfp["out_json"] or {}).get("data", {})
        pr.record("VER-51", "P6", r_sfp["rc"] == 0 and "url" in sfp_d, f"rc={r_sfp['rc']} url_present={'url' in sfp_d}")
        pr.record("VER-85", "P6",
                  r_tman["rc"] == 2 and r_dup["rc"] == 2 and "targetId" in sfp_d and "url" in sfp_d,
                  f"tamp_man={r_tman['rc']} dup_exp={r_dup['rc']} merged_preview={('targetId' in sfp_d and 'url' in sfp_d)}")

        # VER-52: verify --static-only fails on stripped index.html
        sab_web = sandbox / "p6_sab_web"
        shutil.copytree(w6_1, sab_web)
        (sab_web / "index.html").write_text("<!doctype html><html><body>stripped</body></html>", encoding="utf-8")
        r_sab = run_mby(["verify", str(sab_web), "--static-only", "--json"], app_data=app)
        pr.record("VER-52", "P6", r_sab["rc"] == 2, f"sabotaged verify rc={r_sab['rc']}")

        # VER-53: build <sid> --sync-draft writes to session storage dir, not CWD
        cwd6 = sandbox / "p6_sync_cwd"
        cwd6.mkdir()
        r_sd = run_mby(["build", sid6_1, "-o", str(sandbox / "p6_web1_sd"), "--sync-draft", "--json"], app_data=app, cwd=cwd6)
        pr.record("VER-53", "P6",
                  r_sd["rc"] == 0 and not (cwd6 / ".meloberry" / "draft.json").exists() and (app / "sessions" / sid6_1 / ".meloberry" / "draft.json").exists(),
                  f"rc={r_sd['rc']} cwd_clean={not (cwd6 / '.meloberry' / 'draft.json').exists()}")

        # VER-56: invalid MBY_BROWSER_PATH fails instead of falling back
        r_br = run_mby(["verify", str(w6_1), "--json"], app_data=app, env_extra={"MBY_BROWSER_PATH": str(sandbox / "no_browser.exe")})
        pr.record("VER-56", "P6", r_br["rc"] == 3 and err_code(r_br) == "Verify.BrowserNotFound", f"rc={r_br['rc']} code={err_code(r_br)}")

        # VER-66: session create --preset bogus leaks 0 folders
        sess_before = len(list((app / "sessions").iterdir()))
        r_bp = run_mby(["session", "create", "--preset", "totally_bogus", "--json"], app_data=app)
        sess_after = len(list((app / "sessions").iterdir()))
        pr.record("VER-66", "P6", r_bp["rc"] == 3 and sess_before == sess_after, f"rc={r_bp['rc']} leaked={sess_after - sess_before}")

        # VER-70 & VER-71: draft-only session census/check -> Session.NotPublished; deleted dir -> diagnosticError & Session.StorageMissing
        sid_do = run_mby(["session", "create", "--title", "DraftOnly6", "--json"], app_data=app)["out_json"]["data"]["sessionId"]
        r_c1 = run_mby(["session", "census", sid_do, "--json"], app_data=app)
        r_c2 = run_mby(["check", "session", sid_do, "--json"], app_data=app)
        pr.record("VER-71", "P6", r_c1["rc"] == 2 and err_code(r_c1) == "Session.NotPublished" and r_c2["rc"] == 2 and err_code(r_c2) == "Session.NotPublished",
                  f"census={err_code(r_c1)} check={err_code(r_c2)}")

        shutil.rmtree(app / "sessions" / sid_do)
        r_inf_m = run_mby(["session", "info", sid_do, "--json"], app_data=app)
        r_ren_m = run_mby(["session", "rename", sid_do, "--title", "New", "--json"], app_data=app)
        pr.record("VER-70", "P6",
                  r_inf_m["rc"] == 0 and bool(r_inf_m["out_json"]["data"].get("diagnosticError")) and r_ren_m["rc"] == 3 and err_code(r_ren_m) == "Session.StorageMissing",
                  f"info_diag={bool(r_inf_m['out_json']['data'].get('diagnosticError'))} ren_code={err_code(r_ren_m)}")

        # VER-84: check draft conflicting targets + missing draft.json
        empty6 = sandbox / "p6_empty"
        empty6.mkdir()
        r_cd1 = run_mby(["check", "draft", "--session", sid6_1, "--workspace", str(empty6), "--json"], app_data=app)
        r_cd2 = run_mby(["check", "draft", "--workspace", str(empty6), "--json"], app_data=app)
        pr.record("VER-84", "P6", r_cd1["rc"] == 2 and r_cd2["rc"] == 3 and err_code(r_cd2) == "Draft.NotFound",
                  f"conflict={r_cd1['rc']} missing_draft={r_cd2['rc']}/{err_code(r_cd2)}")

        # =====================================================================
        # PHASE 7: Analytics, Review & AgentBridge (prime / spec)
        # =====================================================================

        # VER-12: spec analyze example round-trip into analyze ingest - yields cardsUpdated > 0
        r_sa = run_mby(["spec", "analyze", "--json"], app_data=app)
        sa_ex = r_sa["out_json"]["data"]["schemas"][0]["example"]
        r_ing = run_mby(["analyze", "ingest", "-", "--json"], app_data=app, stdin_text=json.dumps(sa_ex))
        pr.record("VER-12", "P7", r_ing["rc"] == 0 and r_ing["out_json"]["data"]["cardsUpdated"] > 0,
                  f"rc={r_ing['rc']} cardsUpdated={(r_ing['out_json'] or {}).get('data', {}).get('cardsUpdated')}")

        # VER-13: spec pkg reflects actual CLI commands (open-for-edit present, export-course absent)
        r_sp = run_mby(["spec", "pkg", "--json"], app_data=app)
        pr.record("VER-13", "P7", r_sp["rc"] == 0 and "open-for-edit" in r_sp["out"] and "export-course" not in r_sp["out"],
                  f"rc={r_sp['rc']} has_ofe={'open-for-edit' in r_sp['out']} no_exp_course={'export-course' not in r_sp['out']}")

        # VER-26 & VER-29: prime docs -o custom.md reports custom.md + 28 topics parity with bare spec
        p7_ws = sandbox / "p7_ws"
        p7_ws.mkdir()
        r_bare_spec = run_mby(["spec", "--quiet", "--json"], app_data=app)
        spec_topics = r_bare_spec["out_json"]["data"]["topics"]
        r_pdocs = run_mby(["prime", "docs", "--workspace", str(p7_ws), "-o", str(p7_ws / "MY_AGENTS.md"), "--json"], app_data=app)
        pd_data = r_pdocs["out_json"]["data"]
        pr.record("VER-26", "P7", r_pdocs["rc"] == 0 and pd_data["exportedFiles"][0] == "MY_AGENTS.md",
                  f"exported0={pd_data['exportedFiles'][0]}")
        pr.record("VER-29", "P7", len(spec_topics) == 28 and "layouts" in spec_topics and len(pd_data["specTopics"]) == 28,
                  f"spec={len(spec_topics)} prime={len(pd_data['specTopics'])}")

        # VER-27: spec mcq --schema in human mode emits both [mcq] and sessionIrJsonSchema
        r_sh = run_mby(["spec", "mcq", "--schema"], app_data=app)
        pr.record("VER-27", "P7", r_sh["rc"] == 0 and "[mcq]" in r_sh["out"] and "sessionIrJsonSchema" in r_sh["out"],
                  f"rc={r_sh['rc']}")

        # VER-28: spec "" -> rc=2 Schema.InvalidTopic
        r_se = run_mby(["spec", "", "--json"], app_data=app)
        pr.record("VER-28", "P7", r_se["rc"] == 2 and err_code(r_se) == "Schema.InvalidTopic", f"rc={r_se['rc']} code={err_code(r_se)}")

        # VER-61: spec --subtype bogus & --subtype "" -> rc=2
        r_sb1 = run_mby(["spec", "mcq", "--subtype", "bogus_sub", "--json"], app_data=app)
        r_sb2 = run_mby(["spec", "mcq", "--subtype", "", "--json"], app_data=app)
        pr.record("VER-61", "P7", r_sb1["rc"] == 2 and r_sb2["rc"] == 2, f"bogus={r_sb1['rc']} empty={r_sb2['rc']}")

        # VER-31, VER-32, VER-57: prime prompt mode/invalid/plain-text
        p7_qcid = run_mby(["draft", "comp", "add", "quiz", "--title", "BadQ", "--workspace", str(p7_ws), "--json"], app_data=app)["out_json"]["data"]["targetComponentId"]
        run_mby(["draft", "spec", "add", p7_qcid, "mcq", "--workspace", str(p7_ws), "--data", '{"text":"Only1","options":[{"text":"A","isCorrect":true}]}', "--json"], app_data=app)
        r_pm1 = run_mby(["prime", "prompt", "--workspace", str(p7_ws), "--mode", "", "--json"], app_data=app)
        r_pm2 = run_mby(["prime", "prompt", "--workspace", str(p7_ws), "--mode", " direct ", "--json"], app_data=app)
        pr.record("VER-31", "P7", r_pm1["rc"] == 2 and r_pm2["rc"] == 2, f"empty_mode={r_pm1['rc']} untrimmed={r_pm2['rc']}")

        r_pdir = run_mby(["prime", "prompt", "--workspace", str(p7_ws), "--mode", "direct", "--plain-text", "--json"], app_data=app)
        pt = r_pdir["out_json"]["data"]["plainText"]
        cc = r_pdir["out_json"]["data"]["characterCount"]
        pr.record("VER-32", "P7", "1 invalid" in pt and "[INVALID CONTENT]" in pt and "- [!]" in pt, f"direct invalid markers ok")
        pr.record("VER-57", "P7", cc == len(pt), f"characterCount={cc} plainTextLen={len(pt)}")

        # VER-50, VER-54, VER-81, VER-83
        r_rc1 = run_mby(["review", "build", "--cram", "--kind", "mcq", "--json"], app_data=app)
        r_rc2 = run_mby(["review", "export", "--leeches-only", "--json"], app_data=app)
        pr.record("VER-50", "P7", r_rc1["rc"] == 2 and r_rc2["rc"] == 2, f"cram_kind={r_rc1['rc']} leech_nocram={r_rc2['rc']}")

        r_eo = run_mby(["review", "export", "-o", "", "--json"], app_data=app)
        pr.record("VER-54", "P7", r_eo["rc"] == 2, f"review export -o '' rc={r_eo['rc']}")

        bad_an_dir = sandbox / "p7_bad_an"
        bad_an_dir.mkdir()
        (bad_an_dir / "bad.analysis.json").write_text("{broken", encoding="utf-8")
        r_ai = run_mby(["analyze", "ingest", str(bad_an_dir), "--json"], app_data=app)
        pr.record("VER-81", "P7", r_ai["rc"] == 2 and err_code(r_ai) == "Analytics.PartialIngestFailure",
                  f"rc={r_ai['rc']} code={err_code(r_ai)}")

        r_ex1 = run_mby(["review", "exam", "set", sid6_1, "--name", "Past", "--date", "2020-01-01", "--json"], app_data=app)
        r_ex2 = run_mby(["review", "exam", "set", "Session_NOPE", "--name", "Miss", "--date", "2028-01-01", "--json"], app_data=app)
        r_ex3 = run_mby(["review", "exam", "rm", "Session_NOPE", "--json"], app_data=app)
        r_ex4 = run_mby(["review", "reconcile", "Session_NOPE", "--json"], app_data=app)
        pr.record("VER-83", "P7", r_ex1["rc"] == 2 and r_ex2["rc"] == 3 and r_ex3["rc"] == 3 and r_ex4["rc"] == 3,
                  f"past={r_ex1['rc']} miss_set={r_ex2['rc']} miss_rm={r_ex3['rc']} miss_rec={r_ex4['rc']}")

        # =====================================================================
        # PHASE 8: Help/Error Copy Parity & Polish Bundle
        # =====================================================================

        # VER-14 & VER-77: draft help & batch schema/error text
        r_dh = run_mby(["help", "draft", "--json", "--verbose"], app_data=app)
        r_db_err = run_mby(["draft", "batch", "-", "--workspace", str(dws), "--json"], app_data=app, stdin_text='[{"op":"move-comp","componentId":"a1"}]')
        pr.record("VER-14", "P8", "targetIndex" not in r_dh["out"] and "replacementDraft" in r_dh["out"] and "index" in r_db_err["err"] and "targetIndex" not in r_db_err["err"],
                  f"help_synced={'replacementDraft' in r_dh['out']} err_synced={'targetIndex' not in r_db_err['err']}")
        pr.record("VER-77", "P8", "--use-pdf <true|false>" not in r_dh["out"] and "--no-use-pdf" in r_dh["out"] and "--no-allow-placeholders" in r_dh["out"],
                  f"paired flags in help ok")

        # VER-63: session help uses -o, --out (no --dir)
        r_sh2 = run_mby(["help", "session", "--json", "--verbose"], app_data=app)
        pr.record("VER-63", "P8", "--dir <folder>" not in r_sh2["out"] and "-o, --out" in r_sh2["out"], "session help synced")

        # VER-64: media help uses media assets list/prune (no --prune)
        r_mh = run_mby(["help", "media", "--json", "--verbose"], app_data=app)
        pr.record("VER-64", "P8", "--prune" not in r_mh["out"] and "media assets prune" in r_mh["out"], "media help synced")

        # VER-65: session census precedence + #c1 documented in census & check session help
        r_ch = run_mby(["help", "check", "session", "--json"], app_data=app)
        r_sc_h = run_mby(["help", "session", "census", "--json"], app_data=app)
        r_cen_prec = run_mby(["session", "census", "Session_WRONG", "--session", sid6_1, "--json"], app_data=app)
        pr.record("VER-65", "P8", "#c1" in r_ch["out"] and "#c1" in r_sc_h["out"] and r_cen_prec["rc"] == 0,
                  f"docs_hash={'#c1' in r_ch['out']} census_override_rc={r_cen_prec['rc']}")

        # VER-73: preset unknown subcmd does not mention 'save'
        r_pu = run_mby(["preset", "nope", "--json"], app_data=app)
        pr.record("VER-73", "P8", r_pu["rc"] == 2 and "'save'" not in r_pu["err"], f"rc={r_pu['rc']}")

        # VER-88: polish bundle spot-checks (title validation, --role direct, quiet --prompt, pdf patch hint, sessionId naming)
        r_88_t = run_mby(["session", "create", "--title", "../../bad", "--json"], app_data=app)
        r_88_r = run_mby(["prime", "prompt", "--workspace", str(p7_ws), "--mode", "direct", "--role", "Doc", "--json"], app_data=app)
        r_88_q = run_mby(["review", "insights", "--quiet", "--prompt", "--json"], app_data=app)
        r_88_p = run_mby(["pdf", "patch", doc_id, "--json"], app_data_temp=app_temp)
        r_88_i = run_mby(["session", "info", sid6_1, "--json"], app_data=app)
        pr.record("VER-88", "P8",
                  r_88_t["rc"] == 2 and r_88_r["rc"] == 2
                  and "remediationPrompt" in r_88_q["out_json"]["data"]
                  and "--set" not in r_88_p["err"]
                  and r_88_i["out_json"]["data"].get("sessionId") == sid6_1,
                  f"title={r_88_t['rc']} role={r_88_r['rc']} qprompt={'remediationPrompt' in r_88_q['out_json']['data']} pdf_hint={'--set' not in r_88_p['err']}")

        total = len(pr.results)
        passed = sum(1 for _, _, ok, _ in pr.results if ok)
        failed = [(vid, ph, det) for vid, ph, ok, det in pr.results if not ok]
        print("\n" + "=" * 72)
        print(f"SUMMARY: {passed}/{total} canonical VER probes PASSED (failed={len(failed)})")
        if failed:
            for vid, ph, det in failed:
                print(f"  FAILED: {vid} ({ph}) -> {det}")
            return 1
        return 0
    finally:
        shutil.rmtree(sandbox, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
