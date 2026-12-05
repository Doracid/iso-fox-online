import base64
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import server

class GenerationRecoveryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        self.patch = patch.object(server, "ROOT", self.root)
        self.patch.start()
    def tearDown(self):
        self.patch.stop()
        self.temp.cleanup()
    def record(self, key="a"*32, mode="game", status="ready", image=True):
        folder = self.root / "generated" / key
        folder.mkdir(parents=True)
        (folder / "trace.json").write_text(json.dumps({"id":key,"description":"护盾创造者","mode":mode,"status":status}), encoding="utf-8")
        if image: (folder / "combat-form.png").write_bytes(b"persisted-result")
        return key
    def test_result_survives_empty_in_memory_jobs(self):
        key = self.record()
        with patch.object(server, "JOBS", {}):
            self.assertEqual(server.completed_game_jobs(), [{"job_id":key,"name":"护盾创造者"}])
            self.assertEqual(base64.b64decode(server.durable_game_job(key)["png_base64"]), b"persisted-result")
    def test_incomplete_and_non_game_records_are_not_imported(self):
        self.record("b"*32, status="running")
        self.record("c"*32, status="failed")
        self.record("d"*32, mode="lab")
        self.record("e"*32, image=False)
        self.assertEqual(server.completed_game_jobs(), [])
        for key in "bcde": self.assertIsNone(server.durable_game_job(key*32))
    def test_rejects_path_traversal_and_missing_job(self):
        for key in ("../config.json", "a"*31, "A"*32, "f"*32):
            self.assertIsNone(server.durable_game_job(key))
    def test_room_workshop_result_is_retrievable_but_absent_from_personal_archive(self):
        key = self.record(mode="room_workshop")
        self.assertEqual(server.completed_game_jobs(), [])
        self.assertEqual(base64.b64decode(server.durable_game_job(key)["png_base64"]), b"persisted-result")
    def test_no_archive_yet(self):
        self.assertEqual(server.completed_game_jobs(), [])
