#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Cross-platform builder for CopyPathForAI (一键复制文件地址) macOS Universal package.
Builds darwin/amd64 + darwin/arm64 native binaries via Go, fuses a 16KB-aligned
Universal Mach-O Fat Binary (0xCAFEBABE), generates AppIcon.icns, bundles:
  - 一键复制文件地址.app (Universal Apple Silicon + Intel)
  - 复制完整路径.workflow (macOS Finder Quick Action)
  - 一键安装右键菜单.command / 一键卸载右键菜单.command
and creates a macOS-ready .zip preserving Unix 0755 executable permissions.
"""

import math
import os
import shutil
import struct
import subprocess
import sys
import zipfile
import zlib
from pathlib import Path

APP_NAME = "一键复制文件地址.app"
BIN_NAME = "CopyPathForAI"
WORKFLOW_NAME = "复制完整路径.workflow"
VERSION = "1.0.0"


def make_png_icon(size: int) -> bytes:
    """Pure-Python anti-aliased RGBA PNG renderer (zero third-party dependencies)."""
    rows = []
    pad = size * 0.07
    rect_min = pad
    rect_max = size - pad
    radius = size * 0.23

    # Line segments for '>' and '/' symbol in normalized [0, 1] coords
    segs = [
        (0.26, 0.34, 0.44, 0.50),
        (0.44, 0.50, 0.26, 0.66),
        (0.53, 0.68, 0.73, 0.32),
    ]
    half_stroke = max(1.2, size * 0.048)

    def dist_to_seg(px: float, py: float, x1: float, y1: float, x2: float, y2: float) -> float:
        vx, vy = x2 - x1, y2 - y1
        wx, wy = px - x1, py - y1
        l2 = vx * vx + vy * vy
        t = max(0.0, min(1.0, (wx * vx + wy * vy) / l2)) if l2 > 0 else 0.0
        dx = px - (x1 + t * vx)
        dy = py - (y1 + t * vy)
        return math.hypot(dx, dy)

    def rounded_rect_sdf(px: float, py: float) -> float:
        cx = (rect_min + rect_max) * 0.5
        cy = (rect_min + rect_max) * 0.5
        hx = (rect_max - rect_min) * 0.5 - radius
        hy = (rect_max - rect_min) * 0.5 - radius
        qx = abs(px - cx) - hx
        qy = abs(py - cy) - hy
        ox = max(qx, 0.0)
        oy = max(qy, 0.0)
        return math.hypot(ox, oy) + min(max(qx, qy), 0.0) - radius

    scaled_segs = [(a * size, b * size, c * size, d * size) for (a, b, c, d) in segs]

    for y in range(size):
        row = bytearray([0])  # PNG filter type 0 (None)
        py = y + 0.5
        for x in range(size):
            px = x + 0.5
            sdf = rounded_rect_sdf(px, py)
            bg_alpha = max(0.0, min(1.0, 0.5 - sdf))
            if bg_alpha <= 0.0:
                row.extend((0, 0, 0, 0))
                continue

            # Diagonal blue gradient (#2563EB -> #1D4ED8)
            g_t = (px + py) / (2.0 * size)
            br = int(37 * (1.0 - g_t) + 29 * g_t)
            bg = int(99 * (1.0 - g_t) + 78 * g_t)
            bb = int(235 * (1.0 - g_t) + 216 * g_t)

            # White vector glyph
            d_glyph = min(dist_to_seg(px, py, x1, y1, x2, y2) for (x1, y1, x2, y2) in scaled_segs)
            fg_alpha = max(0.0, min(1.0, (half_stroke + 0.6) - d_glyph))

            r = int(br * (1.0 - fg_alpha) + 255 * fg_alpha)
            g = int(bg * (1.0 - fg_alpha) + 255 * fg_alpha)
            b = int(bb * (1.0 - fg_alpha) + 255 * fg_alpha)
            a = int(bg_alpha * 255)
            row.extend((r, g, b, a))
        rows.append(bytes(row))

    raw_data = b"".join(rows)

    def png_chunk(tag: bytes, payload: bytes) -> bytes:
        crc = zlib.crc32(tag + payload) & 0xFFFFFFFF
        return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", crc)

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    idat = zlib.compress(raw_data, 9)
    return b"\x89PNG\r\n\x1a\n" + png_chunk(b"IHDR", ihdr) + png_chunk(b"IDAT", idat) + png_chunk(b"IEND", b"")


def build_icns(out_path: Path) -> None:
    entries = [
        (b"ic07", make_png_icon(128)),
        (b"ic08", make_png_icon(256)),
        (b"ic09", make_png_icon(512)),
    ]
    body = bytearray()
    for tag, png_bytes in entries:
        body.extend(tag)
        body.extend(struct.pack(">I", 8 + len(png_bytes)))
        body.extend(png_bytes)
    total_len = 8 + len(body)
    out_path.write_bytes(b"icns" + struct.pack(">I", total_len) + bytes(body))


def verify_macho_64(data: bytes, arch_label: str, require_codesig: bool = False) -> None:
    magic, cputype, cpusubtype, filetype, ncmds, sizeofcmds, flags, reserved = struct.unpack("<IIIIIIII", data[:32])
    if magic != 0xFEEDFACF:
        raise RuntimeError(f"{arch_label}: unexpected Mach-O magic {hex(magic)}")
    pos = 32
    has_codesig = False
    for _ in range(ncmds):
        cmd, cmdsize = struct.unpack("<II", data[pos : pos + 8])
        if cmd == 0x1D:  # LC_CODE_SIGNATURE
            has_codesig = True
        pos += cmdsize
    if require_codesig and not has_codesig:
        raise RuntimeError(f"{arch_label}: missing LC_CODE_SIGNATURE required by Apple Silicon")
    print(f"  [OK] Verified Mach-O {arch_label}: size={len(data)} bytes, LC_CODE_SIGNATURE={has_codesig}")


def align_up(val: int, align_bytes: int) -> int:
    rem = val % align_bytes
    return val if rem == 0 else val + (align_bytes - rem)


def create_universal_macho(amd64_bytes: bytes, arm64_bytes: bytes, out_path: Path) -> None:
    """Create 16KB-aligned Universal Mach-O Fat Binary (0xCAFEBABE)."""
    align_pow = 14  # 2^14 = 16384 (16 KB required for Apple Silicon arm64)
    page_size = 1 << align_pow

    off_amd64 = page_size
    size_amd64 = len(amd64_bytes)

    off_arm64 = align_up(off_amd64 + size_amd64, page_size)
    size_arm64 = len(arm64_bytes)

    # fat_header + 2 * fat_arch (big-endian!)
    header = bytearray()
    header.extend(struct.pack(">II", 0xCAFEBABE, 2))
    # CPU_TYPE_X86_64 = 0x01000007, CPU_SUBTYPE_X86_64_ALL = 3
    header.extend(struct.pack(">IIIII", 0x01000007, 0x00000003, off_amd64, size_amd64, align_pow))
    # CPU_TYPE_ARM64 = 0x0100000C, CPU_SUBTYPE_ARM64_ALL = 0
    header.extend(struct.pack(">IIIII", 0x0100000C, 0x00000000, off_arm64, size_arm64, align_pow))

    blob = bytearray(off_arm64 + size_arm64)
    blob[: len(header)] = header
    blob[off_amd64 : off_amd64 + size_amd64] = amd64_bytes
    blob[off_arm64 : off_arm64 + size_arm64] = arm64_bytes
    out_path.write_bytes(bytes(blob))
    print(f"  [OK] Created Universal Mach-O binary: {out_path} ({len(blob)} bytes)")


def write_lf(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(text.replace("\r\n", "\n").encode("utf-8"))


def build() -> None:
    macos_src = Path(__file__).resolve().parent
    repo_root = macos_src.parent
    out_root = repo_root / "dist" / "macos"
    if out_root.exists():
        shutil.rmtree(out_root)
    out_root.mkdir(parents=True, exist_ok=True)

    tmp_dir = repo_root / "dist" / "_tmp_darwin"
    if tmp_dir.exists():
        shutil.rmtree(tmp_dir)
    tmp_dir.mkdir(parents=True, exist_ok=True)

    amd64_bin = tmp_dir / "CopyPathForAI-amd64"
    arm64_bin = tmp_dir / "CopyPathForAI-arm64"

    for goarch, target in [("amd64", amd64_bin), ("arm64", arm64_bin)]:
        env = os.environ.copy()
        env["GOOS"] = "darwin"
        env["GOARCH"] = goarch
        env["CGO_ENABLED"] = "0"
        print(f"Building darwin/{goarch}...")
        subprocess.run(
            ["go", "build", "-trimpath", "-ldflags=-s -w", "-o", str(target), "."],
            cwd=str(macos_src),
            env=env,
            check=True,
        )

    amd64_bytes = amd64_bin.read_bytes()
    arm64_bytes = arm64_bin.read_bytes()
    verify_macho_64(amd64_bytes, "darwin/amd64", require_codesig=False)
    verify_macho_64(arm64_bytes, "darwin/arm64", require_codesig=True)

    # 1. Assemble 一键复制文件地址.app
    app_dir = out_root / APP_NAME
    contents_dir = app_dir / "Contents"
    macos_bin_dir = contents_dir / "MacOS"
    res_dir = contents_dir / "Resources"
    macos_bin_dir.mkdir(parents=True, exist_ok=True)
    res_dir.mkdir(parents=True, exist_ok=True)

    universal_bin = macos_bin_dir / BIN_NAME
    create_universal_macho(amd64_bytes, arm64_bytes, universal_bin)
    build_icns(res_dir / "AppIcon.icns")
    write_lf(contents_dir / "PkgInfo", "APPL????")

    app_info_plist = f"""<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleDevelopmentRegion</key>
	<string>zh_CN</string>
	<key>CFBundleDisplayName</key>
	<string>一键复制文件地址</string>
	<key>CFBundleExecutable</key>
	<string>{BIN_NAME}</string>
	<key>CFBundleIconFile</key>
	<string>AppIcon</string>
	<key>CFBundleIdentifier</key>
	<string>com.jamesjav.copypathforai</string>
	<key>CFBundleInfoDictionaryVersion</key>
	<string>6.0</string>
	<key>CFBundleName</key>
	<string>一键复制文件地址</string>
	<key>CFBundlePackageType</key>
	<string>APPL</string>
	<key>CFBundleShortVersionString</key>
	<string>{VERSION}</string>
	<key>CFBundleVersion</key>
	<string>1</string>
	<key>LSMinimumSystemVersion</key>
	<string>10.15</string>
	<key>NSHighResolutionCapable</key>
	<true/>
</dict>
</plist>
"""
    write_lf(contents_dir / "Info.plist", app_info_plist)

    # If building natively on macOS, re-sign bundle cleanly with codesign
    if sys.platform == "darwin" and shutil.which("codesign"):
        subprocess.run(["codesign", "--force", "--deep", "--sign", "-", str(app_dir)], check=True)

    # 2. Assemble standalone Finder Quick Action 复制完整路径.workflow
    wf_contents = out_root / WORKFLOW_NAME / "Contents"
    wf_contents.mkdir(parents=True, exist_ok=True)

    wf_info_plist = """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>NSServices</key>
	<array>
		<dict>
			<key>NSBackgroundColorName</key>
			<string>background</string>
			<key>NSIconName</key>
			<string>NSActionTemplate</string>
			<key>NSMenuItem</key>
			<dict>
				<key>default</key>
				<string>复制完整路径</string>
			</dict>
			<key>NSMessage</key>
			<string>runWorkflowAsService</string>
			<key>NSRequiredContext</key>
			<dict>
				<key>NSApplicationIdentifier</key>
				<string>com.apple.finder</string>
			</dict>
			<key>NSSendFileTypes</key>
			<array>
				<string>public.item</string>
			</array>
		</dict>
	</array>
</dict>
</plist>
"""
    write_lf(wf_contents / "Info.plist", wf_info_plist)

    wf_doc = """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>AMApplicationBuild</key>
	<string>523</string>
	<key>AMApplicationVersion</key>
	<string>2.10</string>
	<key>AMDocumentVersion</key>
	<string>2</string>
	<key>actions</key>
	<array>
		<dict>
			<key>action</key>
			<dict>
				<key>AMAccepts</key>
				<dict>
					<key>Container</key>
					<string>List</string>
					<key>Optional</key>
					<true/>
					<key>Types</key>
					<array>
						<string>com.apple.cocoa.string</string>
					</array>
				</dict>
				<key>AMActionVersion</key>
				<string>2.0.3</string>
				<key>AMApplication</key>
				<array>
					<string>Automator</string>
				</array>
				<key>AMParameterProperties</key>
				<dict>
					<key>COMMAND_STRING</key>
					<dict/>
					<key>CheckedForUserDefaultShell</key>
					<dict/>
					<key>inputMethod</key>
					<dict/>
					<key>shell</key>
					<dict/>
					<key>source</key>
					<dict/>
				</dict>
				<key>AMProvides</key>
				<dict>
					<key>Container</key>
					<string>List</string>
					<key>Types</key>
					<array>
						<string>com.apple.cocoa.string</string>
					</array>
				</dict>
				<key>ActionBundlePath</key>
				<string>/System/Library/Automator/Run Shell Script.action</string>
				<key>ActionName</key>
				<string>Run Shell Script</string>
				<key>ActionParameters</key>
				<dict>
					<key>COMMAND_STRING</key>
					<string>export LANG="en_US.UTF-8"
export LC_ALL="en_US.UTF-8"
export LC_CTYPE="UTF-8"

for BIN in "$HOME/Applications/一键复制文件地址.app/Contents/MacOS/CopyPathForAI" "/Applications/一键复制文件地址.app/Contents/MacOS/CopyPathForAI" "$HOME/.local/bin/CopyPathForAI"; do
  if [ -x "$BIN" ]; then
    exec "$BIN" --copy "$@"
  fi
done

if [ $# -gt 0 ]; then
  printf "%s" "$1" &gt; /tmp/.copypathforai_clip
  shift
  for p in "$@"; do
    printf "\n%s" "$p" &gt;&gt; /tmp/.copypathforai_clip
  done
  /usr/bin/pbcopy &lt; /tmp/.copypathforai_clip
  rm -f /tmp/.copypathforai_clip
fi</string>
					<key>CheckedForUserDefaultShell</key>
					<true/>
					<key>inputMethod</key>
					<integer>1</integer>
					<key>shell</key>
					<string>/bin/zsh</string>
					<key>source</key>
					<string></string>
				</dict>
				<key>BundleIdentifier</key>
				<string>com.apple.RunShellScript</string>
				<key>CFBundleVersion</key>
				<string>2.0.3</string>
				<key>CanShowSelectedItemsWhenRun</key>
				<false/>
				<key>CanShowWhenRun</key>
				<true/>
				<key>Category</key>
				<array>
					<string>AMCategoryUtilities</string>
				</array>
				<key>Class Name</key>
				<string>RunShellScriptAction</string>
				<key>InputUUID</key>
				<string>6A9B7E10-2C41-4A1E-9B2A-11E2D3C4B5A6</string>
				<key>Keywords</key>
				<array>
					<string>Shell</string>
					<string>Script</string>
				</array>
				<key>OutputUUID</key>
				<string>8F3C2D11-5B62-4E8F-8A1C-22F3E4D5C6B7</string>
				<key>UUID</key>
				<string>4D1E8A22-9C73-4D2A-B7E1-33A4B5C6D7E8</string>
				<key>UnlocalizedApplications</key>
				<array>
					<string>Automator</string>
				</array>
			</dict>
		</dict>
	</array>
	<key>connectors</key>
	<dict/>
	<key>workflowMetaData</key>
	<dict>
		<key>applicationBundleID</key>
		<string>com.apple.finder</string>
		<key>applicationBundleIDsByPath</key>
		<dict>
			<key>/System/Library/CoreServices/Finder.app</key>
			<string>com.apple.finder</string>
		</dict>
		<key>applicationPath</key>
		<string>/System/Library/CoreServices/Finder.app</string>
		<key>applicationPaths</key>
		<array>
			<string>/System/Library/CoreServices/Finder.app</string>
		</array>
		<key>inputTypeIdentifier</key>
		<string>com.apple.Automator.fileSystemObject</string>
		<key>outputTypeIdentifier</key>
		<string>com.apple.Automator.nothing</string>
		<key>presentationMode</key>
		<integer>15</integer>
		<key>processesInput</key>
		<false/>
		<key>serviceApplicationBundleID</key>
		<string>com.apple.finder</string>
		<key>serviceApplicationPath</key>
		<string>/System/Library/CoreServices/Finder.app</string>
		<key>serviceInputTypeIdentifier</key>
		<string>com.apple.Automator.fileSystemObject</string>
		<key>serviceOutputTypeIdentifier</key>
		<string>com.apple.Automator.nothing</string>
		<key>serviceProcessesInput</key>
		<false/>
		<key>systemImageName</key>
		<string>NSActionTemplate</string>
		<key>useAutomaticInputType</key>
		<false/>
		<key>workflowTypeIdentifier</key>
		<string>com.apple.Automator.servicesMenu</string>
	</dict>
</dict>
</plist>
"""
    write_lf(wf_contents / "document.wflow", wf_doc)

    # 3. Helper .command one-click install / uninstall scripts
    install_cmd = """#!/bin/zsh
set -e
DIR="$(cd "$(dirname "$0")" && pwd)"
APP_SRC="$DIR/一键复制文件地址.app"
APP_DST="$HOME/Applications/一键复制文件地址.app"

echo "正在安装「一键复制文件地址」..."
mkdir -p "$HOME/Applications" "$HOME/Library/Services"
rm -rf "$APP_DST"
cp -R "$APP_SRC" "$APP_DST"
xattr -cr "$APP_DST" 2>/dev/null || true
chmod +x "$APP_DST/Contents/MacOS/CopyPathForAI"

"$APP_DST/Contents/MacOS/CopyPathForAI" --install
echo ""
echo "🎉 安装完成！"
echo "1) 在访达 (Finder) 中右键文件或文件夹 →「快速操作」→「复制完整路径」即可一键复制。"
echo "2) 打开 ~/Applications/一键复制文件地址.app 可随时切换复制路径格式。"
"""
    uninstall_cmd = """#!/bin/zsh
set -e
rm -rf "$HOME/Library/Services/复制完整路径.workflow"
rm -rf "$HOME/Applications/一键复制文件地址.app"
rm -rf "$HOME/.config/copypathforai"
/System/Library/CoreServices/pbs -flush 2>/dev/null || true
/System/Library/CoreServices/pbs -update 2>/dev/null || true
echo "✅ 已从 macOS 清理卸载「一键复制文件地址」。"
"""
    macos_readme = """# 一键复制文件地址 (macOS 通用版 — Apple Silicon & Intel)

## 两种安装方式（任选其一）

### 方式一：最简免终端安装（推荐）
1. 直接双击 **`复制完整路径.workflow`**，在系统弹窗中点击 **「安装」** 即可立即添加到访达（Finder）右键 **「快速操作 → 复制完整路径」**。
2. 如需切换路径格式（纯路径 / `~` 简写 / Markdown 反引号 / `@` 前缀 / 双引号），将 **`一键复制文件地址.app`** 拖入 `应用程序 (Applications)` 后打开即可（若首次打开提示未签名，可在终端运行一次 `xattr -cr /Applications/一键复制文件地址.app` 或直接使用方式二脚本）。

### 方式二：一键脚本自动配置
在终端执行（或右键 → 打开）：
```zsh
zsh ./一键安装右键菜单.command
```
脚本会自动移除隔离属性、复制 App 到 `~/Applications` 并启用 Finder 右键快速操作。
"""
    write_lf(out_root / "一键安装右键菜单.command", install_cmd)
    write_lf(out_root / "一键卸载右键菜单.command", uninstall_cmd)
    write_lf(out_root / "使用说明-macOS.md", macos_readme)

    # 4. Create ZIP preserving Unix 0755 permissions!
    zip_path = repo_root / "dist" / f"CopyPathForAI-macOS-Universal-v{VERSION}.zip"
    if zip_path.exists():
        zip_path.unlink()

    exec_names = {BIN_NAME, "一键安装右键菜单.command", "一键卸载右键菜单.command"}

    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for item in sorted(out_root.rglob("*")):
            rel = item.relative_to(out_root).as_posix()
            if item.is_dir():
                zi = zipfile.ZipInfo(rel + "/")
                zi.create_system = 3  # Unix
                zi.external_attr = (0o040755 << 16) | 0x10
                zf.writestr(zi, b"")
            else:
                zi = zipfile.ZipInfo(rel)
                zi.create_system = 3  # Unix
                zi.compress_type = zipfile.ZIP_DEFLATED
                mode = 0o100755 if item.name in exec_names else 0o100644
                zi.external_attr = mode << 16
                zf.writestr(zi, item.read_bytes())

    shutil.rmtree(tmp_dir, ignore_errors=True)
    print(f"macOS Universal ZIP ready: {zip_path} ({zip_path.stat().st_size} bytes)")


if __name__ == "__main__":
    build()
