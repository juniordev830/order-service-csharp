"""Validate clean, offline source extraction and a real loopback process."""
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
import stat
from statistics import median
import subprocess
import sys
from tempfile import TemporaryDirectory
import time
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen
from zipfile import ZipFile
import package_candidate
from package_candidate import FILES, build


class CandidateTest(unittest.TestCase):
    def test_rejects_linked_source_without_creating_archive(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            original = root / "private-fixture"
            original.write_bytes(b"fictitious private data")
            os.link(original, root / "README.md")
            with patch.object(package_candidate, "ROOT", root), patch.object(package_candidate, "FILES", ("README.md",)):
                with self.assertRaises(ValueError):
                    build(root / "candidate.zip")
            self.assertFalse((root / "candidate.zip").exists())
            self.assertEqual(original.read_bytes(), b"fictitious private data")

    def test_rejects_changed_source_identity(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "README.md"
            source.write_bytes(b"original")
            replacement = root / "new"
            replacement.write_bytes(b"replacement")
            real_open = os.open
            def replace_before_open(name, flags, *args, **kwargs):
                if Path(name) == source:
                    replacement.replace(source)
                return real_open(name, flags, *args, **kwargs)
            with patch.object(package_candidate, "ROOT", root), patch.object(package_candidate, "FILES", ("README.md",)):
                with patch.object(os, "open", side_effect=replace_before_open):
                    with self.assertRaises(ValueError):
                        build(root / "candidate.zip")
            self.assertFalse((root / "candidate.zip").exists())

    def test_rejects_oversized_source_before_creating_archive(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "README.md"
            source.write_bytes(b"x" * (2 * 1024 * 1024 + 1))
            with patch.object(package_candidate, "ROOT", root), patch.object(package_candidate, "FILES", ("README.md",)):
                with self.assertRaises(ValueError):
                    build(root / "candidate.zip")
            self.assertFalse((root / "candidate.zip").exists())
            self.assertEqual(source.stat().st_size, 2 * 1024 * 1024 + 1)

    def test_rechecks_sources_already_collected(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            first = root / "README.md"
            second = root / "Order.cs"
            first.write_bytes(b"synthetic first revision")
            second.write_bytes(b"synthetic second source")
            real_open = os.open
            def edit_first(name, flags, *args, **kwargs):
                if Path(name) == second:
                    first.write_bytes(b"synthetic revised documentation")
                return real_open(name, flags, *args, **kwargs)
            with patch.object(package_candidate, "ROOT", root), patch.object(package_candidate, "FILES", ("README.md", "Order.cs")):
                with patch.object(os, "open", side_effect=edit_first):
                    with self.assertRaises(ValueError):
                        build(root / "candidate.zip")
            self.assertFalse((root / "candidate.zip").exists())
            self.assertEqual(first.read_bytes(), b"synthetic revised documentation")

    def test_rejects_growth_during_read_and_accepts_exact_limit(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "README.md"
            source.write_bytes(b"x" * (2 * 1024 * 1024))
            with patch.object(package_candidate, "ROOT", root), patch.object(package_candidate, "FILES", ("README.md",)):
                build(root / "exact.zip")
                with ZipFile(root / "exact.zip") as archive:
                    self.assertEqual(archive.getinfo("README.md").file_size, 2 * 1024 * 1024)
                real_stat = os.fstat
                changed = False
                def grow_after_stat(fd):
                    nonlocal changed
                    result = real_stat(fd)
                    if not changed:
                        changed = True
                        with source.open("ab") as writer:
                            writer.write(b"x")
                    return result
                with patch.object(os, "fstat", side_effect=grow_after_stat):
                    with self.assertRaises(ValueError):
                        build(root / "candidate.zip")
            self.assertFalse((root / "candidate.zip").exists())
            self.assertTrue(changed)
            self.assertEqual(source.stat().st_size, 2 * 1024 * 1024 + 1)

    @unittest.skipUnless(os.name == "posix", "POSIX permission bits")
    def test_private_archive_even_with_permissive_umask(self):
        with TemporaryDirectory() as folder:
            output = Path(folder) / "candidate.zip"
            previous = os.umask(0)
            try:
                build(output)
            finally:
                os.umask(previous)
            self.assertEqual(stat.S_IMODE(output.stat().st_mode), 0o600)

    def test_failed_write_removes_incomplete_candidate(self):
        with TemporaryDirectory() as folder:
            output = Path(folder) / "candidate.zip"
            with patch.object(ZipFile, "writestr", side_effect=OSError("synthetic failure")):
                with self.assertRaises(OSError):
                    build(output)
            self.assertFalse(output.exists())

    def test_archive_not_visible_while_staging(self):
        with TemporaryDirectory() as folder:
            output = Path(folder) / "candidate.zip"
            real_write = ZipFile.writestr
            def observe(*args, **kwargs):
                self.assertFalse(output.exists())
                return real_write(*args, **kwargs)
            with patch.object(ZipFile, "writestr", autospec=True, side_effect=observe):
                build(output)
            self.assertTrue(output.is_file())

    def test_rejects_source_changed_during_zip_staging(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "README.md"
            source.write_bytes(b"original")
            destination = root / "candidate.zip"
            real_write = ZipFile.writestr
            def mutate(*args, **kwargs):
                source.write_bytes(b"new contents")
                return real_write(*args, **kwargs)
            with patch.object(package_candidate, "ROOT", root), patch.object(package_candidate, "FILES", ("README.md",)):
                with patch.object(ZipFile, "writestr", autospec=True, side_effect=mutate):
                    with self.assertRaises(ValueError):
                        build(destination)
            self.assertFalse(destination.exists())
            self.assertEqual(set(root.iterdir()), {source})

    @unittest.skipUnless(os.name == "posix", "POSIX permits replacing open files")
    def test_failed_write_preserves_replacement(self):
        with TemporaryDirectory() as folder:
            output = Path(folder) / "candidate.zip"
            def replace_then_fail(*args, **kwargs):
                output.write_bytes(b"new fixture")
                raise OSError("synthetic failure")
            with patch.object(ZipFile, "writestr", side_effect=replace_then_fail):
                with self.assertRaises(OSError):
                    build(output)
            self.assertEqual(output.read_bytes(), b"new fixture")

    def test_package_integrity(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            a, b = root / "a.zip", root / "b.zip"
            digest = build(a)
            self.assertEqual(digest, build(b))
            self.assertEqual(a.read_bytes(), b.read_bytes())
            with self.assertRaises(FileExistsError):
                build(a)
            clean = root / "clean"
            with ZipFile(a) as archive:
                self.assertIsNone(archive.testzip())
                manifest = json.loads(archive.read("MANIFEST.json"))
                self.assertEqual(set(archive.namelist()), set(FILES) | {"MANIFEST.json"})
                self.assertEqual(set(manifest["sha256"]), set(FILES))
                archive.extractall(clean)
            for name, checksum in manifest["sha256"].items():
                self.assertEqual(hashlib.sha256((clean / name).read_bytes()).hexdigest(), checksum)
            with patch.object(package_candidate, "ROOT", clean):
                self.assertEqual(digest, build(root / "rebuild.zip"))
            self.assertEqual(a.read_bytes(), (root / "rebuild.zip").read_bytes())
            self.assertFalse(list(root.glob(".order-candidate-*.tmp")))

    def test_candidate(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            a, b = root / "a.zip", root / "b.zip"
            digest = build(a)
            self.assertEqual(digest, build(b))
            self.assertEqual(a.read_bytes(), b.read_bytes())
            with self.assertRaises(FileExistsError):
                build(a)
            clean = root / "clean"
            with ZipFile(a) as archive:
                self.assertIsNone(archive.testzip())
                manifest = json.loads(archive.read("MANIFEST.json"))
                self.assertEqual(manifest["version"], "0.2.0")
                self.assertEqual(set(archive.namelist()), set(FILES) | {"MANIFEST.json"})
                self.assertEqual(set(manifest["sha256"]), set(FILES))
                for name, checksum in manifest["sha256"].items():
                    self.assertEqual(hashlib.sha256(archive.read(name)).hexdigest(), checksum)
                archive.extractall(clean)
            config = clean / "NuGet.Config"
            config.write_text("<configuration><packageSources><clear /></packageSources></configuration>")
            subprocess.run(["dotnet", "restore", "--configfile", str(config)], cwd=clean, check=True)
            subprocess.run(["dotnet", "build", "--no-restore", "-c", "Release"], cwd=clean, check=True)
            cli = ["dotnet", str(clean / "bin/Release/net8.0/OrderService.dll")]
            sample = json.loads(subprocess.check_output([*cli, "--summary"], cwd=clean))
            self.assertEqual(sample["totalOrders"], 1)
            self.assertEqual(sample["recordedAmount"], 299.99)
            self.assertEqual(sample["countsByStatus"]["DELIVERED"], 1)

            token = secrets.token_hex(32)
            with socket.socket() as sock:
                sock.bind(("127.0.0.1", 0))
                port = sock.getsockname()[1]
            with subprocess.Popen([*cli, "--serve", str(port)], cwd=clean,
                                  env={**os.environ, "ORDER_SERVICE_TOKEN": token},
                                  stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as app:
                try:
                    def request(path, data=None, *, auth=True, method=None):
                        headers = {"Content-Type": "application/json"}
                        if auth:
                            headers["Authorization"] = "Bearer " + token
                        req = Request(f"http://127.0.0.1:{port}" + path,
                                      data=data if isinstance(data, bytes) else json.dumps(data).encode() if data is not None else None,
                                      headers=headers, method=method)
                        try:
                            with urlopen(req, timeout=5) as response:
                                return response.status, json.load(response), response.headers
                        except HTTPError as response:
                            return response.code, json.load(response), response.headers

                    for _ in range(100):
                        try:
                            status, _, _ = request("/summary/orders", auth=False)
                            break
                        except OSError:
                            if app.poll() is not None:
                                raise AssertionError("local process terminated")
                            time.sleep(.05)
                    else:
                        raise AssertionError("local process did not start")
                    self.assertEqual(status, 401)
                    self.assertEqual(request("/summary/orders")[1]["recordedTotal"], 0)
                    self.assertEqual(request("/summary/orders/counts", auth=False)[0], 401)
                    code, counts, headers = request("/summary/orders/counts")
                    self.assertEqual(code, 200)
                    self.assertEqual(set(counts), {"orderCount", "countsByStatus"})
                    self.assertEqual(counts["orderCount"], 0)
                    self.assertEqual(headers["Cache-Control"], "no-store")
                    self.assertEqual(request("/summary/orders/counts?status=PENDING")[0], 400)
                    self.assertEqual(request("/summary/orders?status=PENDING")[0], 400)
                    # Reject malformed text before trimming or making any mutation.
                    bad = {"orderId": "invalid-text", "customerName": "Synthetic\n", "totalAmount": 2}
                    self.assertEqual(request("/orders", bad)[0], 400)
                    self.assertEqual(request("/orders/invalid-text")[0], 404)
                    for malformed in (
                        br'{"orderId":"invalid-unicode","customerName":"Demo","totalAmount":1,"\uD800":0}',
                        b'{"orderId":"invalid-unicode","customerName":"\xff","totalAmount":1}',
                    ):
                        code, body, _ = request("/orders", malformed)
                        self.assertEqual((code, body), (400, {"error": "invalid_request"}))
                    self.assertEqual(request("/orders/invalid-unicode")[0], 404)
                    for i in range(10_000):
                        status, _, _ = request("/orders", {"orderId": f"fixture-{i}", "customerName": "Synthetic private", "totalAmount": 2})
                        self.assertEqual(status, 201)
                        count = i + 1
                        if count == 1:
                            code, historical, headers = request("/summary/orders/counts/as-of?at=9999-12-31T23:59:59Z")
                            self.assertEqual(code, 200)
                            self.assertEqual(set(historical), {"orderCount", "countsByStatus"})
                            self.assertEqual(historical["orderCount"], 1)
                            self.assertEqual(historical["countsByStatus"]["PENDING"], 1)
                            self.assertEqual(headers["Cache-Control"], "no-store")
                            self.assertEqual(request("/summary/orders/counts/as-of?at=0001-01-01T00:00:00Z")[1]["orderCount"], 0)
                            self.assertEqual(request("/summary/orders/counts/as-of?at=2027-01-01")[0], 400)
                            for query in ("state=PENDING", "status=PENDING&STATUS=PENDING",
                                          "page=0&page=1", "status=", "pageSize="):
                                code, body, headers = request("/orders?" + query)
                                self.assertEqual((code, body), (400, {"error": "invalid_filter"}))
                                self.assertEqual(headers["Cache-Control"], "no-store")
                            code, page, _ = request("/orders?STATUS=pending&pageSize=1")
                            self.assertEqual(code, 200)
                            self.assertEqual(page["totalMatching"], 1)
                            self.assertEqual([item["orderId"] for item in page["items"]], ["fixture-0"])
                            code, page, _ = request("/orders?minAmount=2&maxAmount=2")
                            self.assertEqual(code, 200)
                            self.assertEqual(page["totalMatching"], 1)
                            code, page, _ = request("/orders?minAmount=2.01&maxAmount=3")
                            self.assertEqual(code, 200)
                            self.assertEqual(page["totalMatching"], 0)
                            self.assertEqual(request("/orders?minAmount=2")[0], 400)
                        if count in (100, 500, 1000, 10_000):
                            timings = []
                            for repetition in range(6):
                                start = time.perf_counter()
                                code, summary, headers = request("/summary/orders")
                                elapsed = (time.perf_counter() - start) * 1000
                                self.assertEqual(code, 200)
                                self.assertEqual(summary["orderCount"], count)
                                self.assertEqual(summary["recordedTotal"], count * 2)
                                self.assertNotIn("Synthetic private", str(summary))
                                self.assertNotIn("fixture-", str(summary))
                                self.assertEqual(headers["Cache-Control"], "no-store")
                                if repetition:
                                    timings.append(elapsed)
                            print(f"{count} pedidos: mediana {median(timings):.2f} ms HTTP loopback (5 amostras)")

                    extra = {"orderId": "overflow", "customerName": "Synthetic private", "totalAmount": 2}
                    status, body, headers = request("/orders", extra)
                    self.assertEqual((status, body), (507, {"error": "order_catalog_full"}))
                    self.assertEqual(headers["Cache-Control"], "no-store")
                    self.assertEqual(request("/orders/overflow")[0], 404)
                    extra["orderId"] = "fixture-0"
                    self.assertEqual(request("/orders", extra)[0], 409)
                    self.assertEqual(request("/summary/orders")[1]["orderCount"], 10_000)
                    self.assertEqual(request("/orders/fixture-0/status",
                        {"expectedStatus": "PENDING", "nextStatus": "CANCELLED\n"}, method="PATCH")[0], 400)
                    self.assertEqual(request("/summary/orders")[1]["cancelledAmount"], 0)
                    status, _, _ = request("/orders/fixture-0/status", {"expectedStatus": "PENDING", "nextStatus": "CANCELLED"}, method="PATCH")
                    self.assertEqual(status, 200)
                    self.assertEqual(request("/summary/orders")[1]["cancelledAmount"], 2)
                    code, counts, _ = request("/summary/orders/counts")
                    self.assertEqual(code, 200)
                    self.assertEqual(counts["orderCount"], 10_000)
                    self.assertEqual(counts["countsByStatus"]["CANCELLED"], 1)
                    self.assertEqual(counts["countsByStatus"]["PENDING"], 9999)
                finally:
                    app.terminate()
                    app.wait(timeout=15)
            print(f"Candidato 2x: {a.stat().st_size} bytes SHA256 {digest}")


if __name__ == "__main__":
    if "--package-only" in sys.argv:
        sys.argv.remove("--package-only")
        names = [name for name in unittest.defaultTestLoader.getTestCaseNames(CandidateTest)
                 if name != "test_candidate"]
        suite = unittest.TestSuite(CandidateTest(name) for name in names)
        sys.exit(not unittest.TextTestRunner(verbosity=2).run(suite).wasSuccessful())
    unittest.main()
