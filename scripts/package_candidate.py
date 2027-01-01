"""Reproducible internal source candidate; no dependencies, data or credentials."""
import argparse
import hashlib
import json
import os
import stat
from pathlib import Path
from tempfile import NamedTemporaryFile
from zipfile import ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
MAX_SOURCE_BYTES = 2 * 1024 * 1024
FILES = (
    "README.md", "OrderService.csproj", "Program.cs", "Order.cs",
    "OrderCommandProcessor.cs", "OrderFinancials.cs", "OrderHttpApi.cs",
    "OrderInsights.cs", "OrderRepository.cs", "OrderStatusEvent.cs",
    "OrderWithHistory.cs", "docs/CANDIDATO.md", "docs/ENGENHARIA_REVERSA.md",
    "docs/GUIA_DE_VALIDACAO.md", "docs/specs/campos-textuais-pedido.md",
    "docs/specs/consulta-coerente-do-pedido.md", "docs/specs/recibo-de-transicao.md",
)


def fingerprint(info, *, mixed=False):
    # Windows path stat and descriptor stat can differ in ctime semantics.
    stamp = getattr(info, "st_birthtime_ns", info.st_ctime_ns) if mixed else info.st_ctime_ns
    return (info.st_dev, info.st_ino, info.st_nlink, info.st_size,
            info.st_mtime_ns, stamp)


def check_source(info):
    if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1
            or getattr(info, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)):
        raise ValueError("candidate requires regular source files without aliases")
    if info.st_size > MAX_SOURCE_BYTES:
        raise ValueError("candidate source exceeds 2 MiB")


def source_stat(source):
    info = source.lstat()
    if source.resolve(strict=True) != source:
        raise ValueError("candidate requires regular source files without aliases")
    check_source(info)
    return info


def read_source(name):
    source = ROOT / name
    before = source_stat(source)
    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
    flags |= getattr(os, "O_BINARY", 0)
    with os.fdopen(os.open(source, flags), "rb") as stream:
        opened = os.fstat(stream.fileno())
        check_source(opened)
        if fingerprint(before, mixed=True) != fingerprint(opened, mixed=True):
            raise ValueError("candidate source changed during opening")
        data = stream.read(min(opened.st_size + 1, MAX_SOURCE_BYTES + 1))
        if len(data) > MAX_SOURCE_BYTES:
            raise ValueError("candidate source exceeds 2 MiB")
        after = os.fstat(stream.fileno())
        current = source_stat(source)
        if (len(data) != opened.st_size
                or fingerprint(opened) != fingerprint(after)
                or fingerprint(before) != fingerprint(current)
                or fingerprint(after, mixed=True) != fingerprint(current, mixed=True)
                or opened.st_mode != after.st_mode or before.st_mode != current.st_mode):
            raise ValueError("candidate source changed during reading")
        return data, before


def recheck_sources(collected):
    for name, before in collected.items():
        current = source_stat(ROOT / name)
        if fingerprint(before) != fingerprint(current) or before.st_mode != current.st_mode:
            raise ValueError("candidate source changed during collection or staging")


def build(destination):
    entries = {}
    collected = {}
    for name in FILES:
        entries[name], collected[name] = read_source(name)
    # Reject changes to earlier inputs while collecting later sources.
    recheck_sources(collected)
    entries["MANIFEST.json"] = (json.dumps({
        "version": "0.2.0", "status": "internal-educational-source-candidate",
        "sha256": {name: hashlib.sha256(data).hexdigest() for name, data in entries.items()},
    }, sort_keys=True, indent=2) + "\n").encode()
    destination = Path(destination)
    temporary = None
    created = None
    try:
        with NamedTemporaryFile(mode="w+b", dir=destination.parent,
                                prefix=".order-candidate-", suffix=".tmp",
                                delete=False) as stream:
            temporary = Path(stream.name)
            created = os.fstat(stream.fileno())
            with ZipFile(stream, "w") as archive:
                for name, data in sorted(entries.items()):
                    info = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
                    info.create_system = 3
                    info.external_attr = 0o100644 << 16
                    archive.writestr(info, data)
            stream.flush()
            os.fsync(stream.fileno())
            stream.seek(0)
            with ZipFile(stream) as archive:
                if archive.namelist() != sorted(entries) or archive.testzip() is not None:
                    raise ValueError("candidate archive validation failed")
            stream.seek(0)
            digest = hashlib.sha256(stream.read()).hexdigest()
        recheck_sources(collected)
        if not os.path.samestat(created, temporary.lstat()):
            raise ValueError("candidate temporary file changed during writing")
        # Link exclusively only after completing and validating the whole archive.
        os.link(temporary, destination)
        return digest
    finally:
        if temporary is not None and created is not None:
            try:
                if os.path.samestat(created, temporary.lstat()):
                    temporary.unlink()
            except FileNotFoundError:
                pass


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    print(build(parser.parse_args().destination))
