import argparse
import hashlib
import json
import plistlib
import re
import zipfile
from pathlib import Path


APP = "Payload/StreamHub.app/"


def version(value):
    if not re.fullmatch(r"[0-9]{1,9}(\.[0-9]{1,9}){1,2}", value):
        raise ValueError("Se requiere una versión numérica de iOS.")
    parts = tuple(map(int, value.split(".")))
    return parts + (0,) * (3 - len(parts))


def inspect(ipa, edition, expected_version, build, minimum, notes):
    if not notes.strip() or len(notes) > 20000 or not 1 <= build <= 2147483647:
        raise ValueError("Metadatos de distribución inválidos.")
    if version(minimum) > version(expected_version):
        raise ValueError("La versión mínima es posterior a esta publicación.")
    with zipfile.ZipFile(ipa) as archive:
        entries = archive.namelist()
        if len(set(entries)) != len(entries):
            raise ValueError("El IPA contiene entradas duplicadas.")
        if any(re.search(r"(?:\.(?:seed|streamhub|pfx|p12|db(?:-wal|-shm|-journal)?)$|^streamhub\.(?:settings|sync)\.json$)",
                         Path(name).name, re.IGNORECASE) for name in entries):
            raise ValueError("El IPA de distribución contiene datos o credenciales.")
        plist = plistlib.loads(archive.read(APP + "Info.plist"))
        executable = plist.get("CFBundleExecutable", "")
        if (plist.get("CFBundleIdentifier") != "app.streamhub.mobile" or
                plist.get("CFBundleShortVersionString") != expected_version or
                plist.get("CFBundleVersion") != str(build) or not executable or
                APP + executable not in entries):
            raise ValueError("El identificador, la versión o el binario del IPA no coincide.")
    with ipa.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    return {
        "platform": "ios", "architecture": "arm64", "edition": edition, "channel": "stable",
        "version": expected_version, "build": build, "notes": notes, "bytes": ipa.stat().st_size,
        "sha256": digest, "minimumVersion": minimum,
        "instructions": "Instala el IPA con Sideloadly usando el mismo Apple ID e identificador "
                        "de aplicación que en la instalación anterior para conservar tus datos.",
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("ipa", type=Path)
    parser.add_argument("edition", choices=["friends", "personal"])
    parser.add_argument("version")
    parser.add_argument("build", type=int)
    parser.add_argument("minimum")
    parser.add_argument("notes")
    args = parser.parse_args()
    metadata = inspect(args.ipa, args.edition, args.version, args.build, args.minimum, args.notes)
    args.ipa.with_suffix(".ipa.json").write_text(json.dumps(metadata, ensure_ascii=False) + "\n", encoding="utf-8")
