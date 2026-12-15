"""Refresh the Credits inventory after dotnet restore MediaEngine.slnx. Use --check in release review."""
import argparse
import json
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
WEB = ROOT / "src/MediaEngine.Web"
STATIC = WEB / "wwwroot"


def packages():
    resolved = {}
    for project in sorted((ROOT / "src").glob("*/*.csproj")):
        assets = json.loads((project.parent / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
        for identity, library in assets["libraries"].items():
            if library["type"] != "package" or identity in resolved:
                continue
            folders = (Path(root) / library["path"] for root in assets["packageFolders"])
            folder = next(path for path in folders if path.is_dir())
            metadata = ElementTree.parse(next(folder.glob("*.nuspec"))).find("{*}metadata")
            license_node = metadata.find("{*}license")
            if license_node is None or not license_node.text:
                raise ValueError(f"Missing license for {identity}")
            license_name = license_node.text
            files = [p for p in folder.glob("*") if p.is_file() and "notice" in p.name.lower()]
            if license_node.get("type") == "file":
                files.append(folder / license_name)
                license_name = "License file"
            name, version = identity.split("/")
            resolved[identity] = ({
                "Name": name, "Version": version,
                "Authors": metadata.findtext("{*}authors"),
                "Copyright": metadata.findtext("{*}copyright") or "",
                "License": license_name,
                "Description": " ".join(metadata.findtext("{*}description", "").split()),
            }, sorted(set(files)))
    return dict(sorted(resolved.items(), key=lambda pair: pair[0].lower()))


def read(path):
    return path.read_text(encoding="utf-8-sig").strip()


def generate():
    inventory = packages()
    notices = [read(ROOT / "THIRD-PARTY-NOTICES.md")]
    documents = {}
    for identity, (entry, files) in inventory.items():
        notices.append("\n".join(filter(None, (identity, entry["Authors"], entry["Copyright"], entry["License"]))))
        for path in files:
            documents.setdefault(read(path), []).append(identity)
    for content, names in documents.items():
        notices.append(", ".join(names) + "\n" + content)
    notices.append(read(STATIC / "lib/cytoscape/cytoscape.min.js").split("*/", 1)[0] + "*/")
    for path in sorted((ROOT / "licenses").glob("*.txt")):
        notices.append(path.stem + "\n" + read(path))
    for pattern in ("fonts/*-OFL.txt", "maps/*NOTICE*", "vendor/*/LICENSE*", "lib/*/LICENSE*"):
        for path in sorted(STATIC.glob(pattern)):
            notices.append(str(path.relative_to(STATIC).as_posix()) + "\n" + read(path))
    entries = [entry for entry, _ in inventory.values()]
    return {
        WEB / "Resources/SoftwareCredits.json": json.dumps(entries, indent=2, ensure_ascii=False) + "\n",
        STATIC / "third-party-notices.txt": "\n\n".join(notices) + "\n",
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    for destination, content in generate().items():
        content = "\n".join(line.rstrip() for line in content.split("\n"))
        if args.check:
            if destination.read_text(encoding="utf-8") != content:
                raise SystemExit(f"Outdated credits in {destination.name}")
        else:
            destination.write_text(content, encoding="utf-8", newline="\n")
