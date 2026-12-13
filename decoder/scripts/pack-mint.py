"""Zip the published linux-x64 folder with Unix paths.

PowerShell Compress-Archive writes backslash entry names. Linux unzip then
keeps those as single filenames, so Tools/JTDX/jtdxjt9 never appears and the
app falls through to /usr/bin/jt9.
"""
import os
import sys
import zipfile

EXECUTABLES = {
    "SignalDx",
    "jtdxjt9",
    "ft8code",
    "ft4code",
    "wsprd",
    "rigctl",
    "rigctld",
    "run-on-mint.sh",
}


def main() -> int:
    root = os.path.abspath(sys.argv[1])
    dest = os.path.abspath(sys.argv[2])
    if not os.path.isdir(root):
        print("missing publish folder:", root)
        return 1

    tmp = dest + ".partial"
    if os.path.exists(tmp):
        os.remove(tmp)

    count = 0
    with zipfile.ZipFile(tmp, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for dirpath, _, files in os.walk(root):
            for name in files:
                full = os.path.join(dirpath, name)
                rel = os.path.relpath(full, root).replace("\\", "/")
                info = zipfile.ZipInfo(rel)
                info.compress_type = zipfile.ZIP_DEFLATED
                info.create_system = 3
                mode = 0o755 if name in EXECUTABLES or name.endswith(".sh") else 0o644
                info.external_attr = mode << 16
                with open(full, "rb") as handle:
                    archive.writestr(info, handle.read())
                count += 1

    os.replace(tmp, dest)
    print(f"{count} files -> {dest}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
