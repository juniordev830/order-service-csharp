"""Validate clean, offline source extraction and a real loopback process."""
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
from statistics import median
import subprocess
from tempfile import TemporaryDirectory
import time
import unittest
from urllib.error import HTTPError
from urllib.request import Request, urlopen
from zipfile import ZipFile
from package_candidate import FILES, build


class CandidateTest(unittest.TestCase):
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
                                      data=json.dumps(data).encode() if data is not None else None,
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
                    for i in range(10_000):
                        status, _, _ = request("/orders", {"orderId": f"fixture-{i}", "customerName": "Synthetic private", "totalAmount": 2})
                        self.assertEqual(status, 201)
                        count = i + 1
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
                    status, _, _ = request("/orders/fixture-0/status", {"expectedStatus": "PENDING", "nextStatus": "CANCELLED"}, method="PATCH")
                    self.assertEqual(status, 200)
                    self.assertEqual(request("/summary/orders")[1]["cancelledAmount"], 2)
                finally:
                    app.terminate()
                    app.wait(timeout=15)
            print(f"Candidato 2x: {a.stat().st_size} bytes SHA256 {digest}")


if __name__ == "__main__":
    unittest.main()
