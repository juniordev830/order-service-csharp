"""Reproducible internal source candidate; no dependencies, data or credentials."""
import argparse
import hashlib
import json
import os
import stat
from pathlib import Path
from zipfile import ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
FILES = (
    "README.md", "OrderService.csproj", "Program.cs", "Order.cs",
    "OrderCommandProcessor.cs", "OrderFinancials.cs", "OrderHttpApi.cs",
    "OrderInsights.cs", "OrderRepository.cs", "OrderStatusEvent.cs",
    "OrderWithHistory.cs", "docs/CANDIDATO.md", "docs/ENGENHARIA_REVERSA.md",
    "docs/GUIA_DE_VALIDACAO.md", "docs/specs/campos-textuais-pedido.md",
    "docs/specs/consulta-coerente-do-pedido.md", "docs/specs/recibo-de-transicao.md",
)


def read_source(name):
    source = ROOT / name
    before = source.lstat()
    if (source.resolve(strict=True) != source or not stat.S_ISREG(before.st_mode)
            or before.st_nlink != 1):
        raise ValueError("candidate requires regular source files without aliases")
    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
    flags |= getattr(os, "O_BINARY", 0)
    with os.fdopen(os.open(source, flags), "rb") as stream:
        opened = os.fstat(stream.fileno())
        if (not stat.S_ISREG(opened.st_mode) or opened.st_nlink != 1
                or not os.path.samestat(before, opened)):
            raise ValueError("candidate source changed during opening")
        return stream.read()


def build(destination):
    entries = {name: read_source(name) for name in FILES}
    entries["MANIFEST.json"] = (json.dumps({
        "version": "0.2.0", "status": "internal-educational-source-candidate",
        "sha256": {name: hashlib.sha256(data).hexdigest() for name, data in entries.items()},
    }, sort_keys=True, indent=2) + "\n").encode()
    destination = Path(destination)
    created = None
    try:
        with open(destination, "x+b", opener=lambda name, flags: os.open(name, flags, 0o600)) as stream:
            created = os.fstat(stream.fileno())
            with ZipFile(stream, "w") as archive:
                for name, data in sorted(entries.items()):
                    info = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
                    info.create_system = 3
                    info.external_attr = 0o100644 << 16
                    archive.writestr(info, data)
            # Hash the bytes written to this descriptor, not a replacement path.
            stream.seek(0)
            digest = hashlib.sha256(stream.read()).hexdigest()
            if not os.path.samestat(created, destination.lstat()):
                raise ValueError("candidate destination changed during writing")
        return digest
    except BaseException:
        if created is not None:
            try:
                if os.path.samestat(created, destination.lstat()):
                    destination.unlink()
            except FileNotFoundError:
                pass
        raise


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    print(build(parser.parse_args().destination))
