"""Reproducible internal source candidate; no dependencies, data or credentials."""
import argparse
import hashlib
import json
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


def build(destination):
    entries = {}
    for name in FILES:
        source = ROOT / name
        if not source.is_file() or source.resolve() != source:
            raise ValueError("candidate requires regular source files")
        entries[name] = source.read_bytes()
    entries["MANIFEST.json"] = (json.dumps({
        "version": "0.1.1", "status": "internal-educational-source-candidate",
        "sha256": {name: hashlib.sha256(data).hexdigest() for name, data in entries.items()},
    }, sort_keys=True, indent=2) + "\n").encode()
    with ZipFile(destination, "x") as archive:
        for name, data in sorted(entries.items()):
            info = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            archive.writestr(info, data)
    return hashlib.sha256(destination.read_bytes()).hexdigest()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    print(build(parser.parse_args().destination))
