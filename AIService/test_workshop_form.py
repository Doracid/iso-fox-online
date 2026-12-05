"""Automated tests for the independent Workshop generation pipeline and web workbench."""
import json
from pathlib import Path
import struct
import tempfile
import threading
import unittest
import urllib.request

import combat_trace
import server
import workshop_form


def _extract_fcmb(png_bytes):
    pos = 8
    while pos <= len(png_bytes) - 12:
        size = struct.unpack(">I", png_bytes[pos:pos + 4])[0]
        tag = png_bytes[pos + 4:pos + 8]
        data = png_bytes[pos + 8:pos + 8 + size]
        if tag == b"fcMb":
            return json.loads(data.decode("utf-8"))
        pos += size + 12
    return None


class WorkshopPipelineTests(unittest.TestCase):
    def test_all_four_routes_in_demo_mode(self):
        expected_routes = {
            "blink-blade": ("melee_only", True, False),
            "boomerang-ranger": ("ranged_only", False, True),
            "astral-witch": ("dual_parallel", True, True),
            "moon-cat": ("appearance_only", False, False),
        }
        for preset in workshop_form.PRESETS:
            route_id, want_melee, want_ranged = expected_routes[preset["id"]]
            with tempfile.TemporaryDirectory() as tmp:
                folder = Path(tmp) / ("a" * 32)
                spec = workshop_form.normalize_workshop_spec(preset["spec"])
                self.assertEqual(spec["route"], route_id)
                trace = combat_trace.Trace(folder, spec["description"], "workshop_demo")
                png = workshop_form.generate(
                    preset["spec"], "", None, None, None, lambda _s: None, trace, server.ServiceError, demo=True
                )
                self.assertTrue(png.startswith(b"\x89PNG\r\n\x1a\n"))
                self.assertLessEqual(len(png), 384 * 1024)
                payload = _extract_fcmb(png)
                self.assertIsNotNone(payload)
                self.assertEqual(payload["version"], 3)
                self.assertEqual(payload["melee"]["enabled"], want_melee)
                self.assertEqual(payload["ranged"]["enabled"], want_ranged)
                if want_melee:
                    self.assertEqual(len(payload["melee"]["anchors"]), 5)
                    self.assertTrue(payload["melee"]["sheet"])
                if want_ranged:
                    self.assertEqual(len(payload["ranged"]["anchors"]), 5)
                    self.assertTrue(payload["ranged"]["sheet"])

    def test_http_endpoints_and_workbench_assets(self):
        httpd = server.GenerationHTTPServer(("127.0.0.1", 0), server.Handler)
        port = httpd.server_address[1]
        thread = threading.Thread(target=httpd.serve_forever, daemon=True)
        thread.start()
        base = f"http://127.0.0.1:{port}"
        try:
            with urllib.request.urlopen(base + "/health") as resp:
                health = json.loads(resp.read().decode("utf-8"))
                self.assertTrue(health["workshop_pipeline"])
                self.assertTrue(health["room_workshop"])

            for path in ("/workshop", "/workshop.css", "/workshop.js"):
                with urllib.request.urlopen(base + path) as resp:
                    self.assertEqual(resp.status, 200)
                    self.assertGreater(len(resp.read()), 200)

            with urllib.request.urlopen(base + "/api/workshop/options") as resp:
                opts = json.loads(resp.read().decode("utf-8"))
                self.assertEqual(len(opts["presets"]), 4)
                self.assertIn("actions", opts["catalog"])

            req = urllib.request.Request(
                base + "/api/workshop/runs",
                data=json.dumps({
                    "mode": "workshop_demo",
                    "workshop": workshop_form.PRESETS[2]["spec"],
                }).encode("utf-8"),
                headers={
                    "Content-Type": "application/json",
                    "Origin": base,
                },
                method="POST",
            )
            with urllib.request.urlopen(req) as resp:
                self.assertEqual(resp.status, 202)
                accepted = json.loads(resp.read().decode("utf-8"))
                job_id = accepted["job_id"]
                self.assertEqual(accepted["route"], "dual_parallel")

            # Wait briefly for offline demo job to finish
            for _ in range(40):
                with urllib.request.urlopen(f"{base}/v1/workshop/jobs/{job_id}") as resp:
                    status = json.loads(resp.read().decode("utf-8"))
                    if status["status"] in ("ready", "failed"):
                        break
                threading.Event().wait(0.1)
            self.assertEqual(status["status"], "ready")
            self.assertTrue(status.get("png_base64"))

            with urllib.request.urlopen(f"{base}/api/workshop/runs/{job_id}") as resp:
                record = json.loads(resp.read().decode("utf-8"))
                self.assertEqual(record["status"], "ready")
                self.assertEqual(record["route"], "dual_parallel")

            # Cleanup demo test folder under workshop_generated
            created_folder = server.WORKSHOP_DIR / job_id
            if created_folder.exists():
                for child in created_folder.iterdir():
                    child.unlink()
                created_folder.rmdir()
        finally:
            httpd.shutdown()
            httpd.server_close()


if __name__ == "__main__":
    unittest.main()
