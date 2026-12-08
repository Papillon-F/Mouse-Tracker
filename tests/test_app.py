"""Automated unit and integration tests for storage, drag/click classification, and HTTP API."""

from __future__ import annotations

import json
from pathlib import Path
import sys
import tempfile
import unittest
from urllib.request import Request, urlopen

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "python"))

from hook import MouseTracer, WM_KEYDOWN, WM_LBUTTONDOWN, WM_LBUTTONUP, WM_MOUSEMOVE, WM_MOUSEWHEEL, WM_RBUTTONDOWN, WM_RBUTTONUP, is_ignored_vk
from server import LocalHeatmapServer
from storage import TraceStorage


class MouseHeatmapTests(unittest.TestCase):
    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory()
        self.db_path = Path(self._tmp.name) / "test.db"
        self.storage = TraceStorage(self.db_path)
        self.tracer = MouseTracer(self.storage)

    def tearDown(self) -> None:
        self.storage.close()
        self._tmp.cleanup()

    def test_click_and_drag_classification(self) -> None:
        # Simulate a short left click (movement < 6px)
        self.tracer._raw_queue.extend(
            [
                (WM_LBUTTONDOWN, 100, 200, 0, 1000),
                (WM_MOUSEMOVE, 102, 201, 0, 1020),
                (WM_LBUTTONUP, 102, 201, 0, 1060),
                # Simulate a right drag (movement > 6px)
                (WM_RBUTTONDOWN, 300, 400, 0, 2000),
                (WM_MOUSEMOVE, 340, 420, 0, 2050),
                (WM_MOUSEMOVE, 410, 460, 0, 2100),
                (WM_RBUTTONUP, 450, 480, 0, 2140),
                # Simulate background move
                (WM_MOUSEMOVE, 600, 600, 0, 3000),
                (WM_MOUSEWHEEL, 600, 600, 120 << 16, 3050),
            ]
        )
        self.tracer._flush_once()

        res = self.storage.query_events(include_moves=True)
        self.assertEqual(len(res["clicks"]), 1)
        self.assertEqual(res["clicks"][0]["button"], "left")
        self.assertEqual(res["clicks"][0]["x"], 100)
        self.assertEqual(res["clicks"][0]["y"], 200)
        self.assertEqual(res["clicks"][0]["duration"], 60)

        self.assertEqual(len(res["drags"]), 1)
        drag = res["drags"][0]
        self.assertEqual(drag["button"], "right")
        self.assertEqual((drag["startX"], drag["startY"]), (300, 400))
        self.assertEqual((drag["endX"], drag["endY"]), (450, 480))
        self.assertGreater(drag["distance"], 150.0)
        self.assertGreaterEqual(len(drag["path"]), 3)

        self.assertEqual(len(res["moves"]), 1)
        self.assertEqual(len(res["wheels"]), 1)
        self.assertEqual(res["wheels"][0]["delta"], 120)
        self.assertEqual(res["summary"]["wheelCount"], 1)

    def test_navigation_key_predicate(self) -> None:
        for vk in (0x09, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E):
            self.assertTrue(is_ignored_vk(vk))
        for vk in (0x08, 0x0D, 0x20, 0x41):
            self.assertFalse(is_ignored_vk(vk))

    def test_click_plus_typing_exclusivity(self) -> None:
        # Click 1: normal click (typing occurs after 5000ms window or superseded)
        self.tracer._raw_queue.extend(
            [
                (WM_LBUTTONDOWN, 50, 60, 0, 1000),
                (WM_LBUTTONUP, 50, 60, 0, 1040),
                # Click 2: flushed in batch 1, then typing arrives in batch 2 within 5s
                (WM_LBUTTONDOWN, 220, 320, 0, 8000),
                (WM_LBUTTONUP, 220, 320, 0, 8040),
            ]
        )
        self.tracer._flush_once()

        # Batch 2: 2 typing keystrokes within 5000ms of Click 2
        self.tracer._raw_queue.extend(
            [
                (WM_KEYDOWN, 0, 0, 0, 8500),
                (WM_KEYDOWN, 0, 0, 0, 8650),
            ]
        )
        self.tracer._flush_once()

        res = self.storage.query_events()
        self.assertEqual(len(res["clicks"]), 2)
        self.assertEqual(res["summary"]["normalClickCount"], 1)
        self.assertEqual(res["summary"]["typingClickCount"], 1)
        self.assertFalse(res["clicks"][0]["isTyping"])
        self.assertTrue(res["clicks"][1]["isTyping"])
        self.assertEqual(res["clicks"][1]["keyCount"], 2)
        self.assertEqual(res["clicks"][1]["firstKeyDelayMs"], 500)

    def test_http_server_endpoints(self) -> None:
        self.storage.insert_batch(
            clicks=[(5000, "left", 250, 350, 45)],
            drags=[(6000, 6200, "left", 100, 100, 240, 180, 161.2, 165.0, "[[100,100,0],[240,180,200]]")],
            moves=[(7000, 500, 500)],
        )
        quit_called = []
        server = LocalHeatmapServer(
            storage=self.storage,
            tracer=self.tracer,
            port=0,
            on_quit=lambda: quit_called.append(True),
        )
        port = server.start()
        try:
            with urlopen(f"http://127.0.0.1:{port}/api/status") as r:
                status = json.loads(r.read().decode("utf-8"))
                self.assertTrue(status["ok"])
                self.assertFalse(status["paused"])
                self.assertEqual(status["counts"]["clicks"], 1)
                self.assertEqual(status["counts"]["drags"], 1)

            with urlopen(f"http://127.0.0.1:{port}/api/data?range=all&include_moves=1") as r:
                data = json.loads(r.read().decode("utf-8"))
                self.assertEqual(data["summary"]["clickCount"], 1)
                self.assertEqual(data["summary"]["dragCount"], 1)
                self.assertEqual(data["summary"]["moveCount"], 1)

            with urlopen(f"http://127.0.0.1:{port}/") as r:
                html = r.read().decode("utf-8")
                self.assertIn("Mouse Heatmap", html)

            req = Request(f"http://127.0.0.1:{port}/api/toggle-pause", method="POST", data=b"")
            with urlopen(req) as r:
                toggled = json.loads(r.read().decode("utf-8"))
                self.assertTrue(toggled["paused"])

            req_clear = Request(f"http://127.0.0.1:{port}/api/clear", method="POST", data=b"")
            with urlopen(req_clear) as r:
                cleared = json.loads(r.read().decode("utf-8"))
                self.assertTrue(cleared["ok"])
            self.assertEqual(self.storage.get_counts()["clicks"], 0)

            req_shutdown = Request(f"http://127.0.0.1:{port}/api/shutdown", method="POST", data=b"")
            with urlopen(req_shutdown) as r:
                shut = json.loads(r.read().decode("utf-8"))
                self.assertTrue(shut["ok"])
                self.assertTrue(shut["willResetDataset"])
            import time
            time.sleep(0.25)
            self.assertEqual(quit_called, [True])
        finally:
            server.stop()


if __name__ == "__main__":
    unittest.main()
