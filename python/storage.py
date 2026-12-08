"""Thread-safe SQLite persistence for mouse clicks, drags, and background moves."""

from __future__ import annotations

import json
import sqlite3
import threading
import time
from pathlib import Path
from typing import Any

from config import DB_PATH, ensure_data_dir


class TraceStorage:
    """Manages SQLite schema, batched event writes, and filtered visualization queries."""

    def __init__(self, db_path: Path = DB_PATH) -> None:
        ensure_data_dir()
        self.db_path = db_path
        self._lock = threading.Lock()
        self._conn = sqlite3.connect(str(self.db_path), check_same_thread=False, timeout=15.0)
        self._conn.row_factory = sqlite3.Row
        self._init_schema()

    def _init_schema(self) -> None:
        with self._lock:
            cur = self._conn.cursor()
            cur.execute("PRAGMA journal_mode=WAL;")
            cur.execute("PRAGMA synchronous=NORMAL;")
            cur.execute(
                """
                CREATE TABLE IF NOT EXISTS clicks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ts_ms INTEGER NOT NULL,
                    button TEXT NOT NULL,
                    x INTEGER NOT NULL,
                    y INTEGER NOT NULL,
                    duration_ms INTEGER NOT NULL DEFAULT 0,
                    is_typing INTEGER NOT NULL DEFAULT 0,
                    key_count INTEGER NOT NULL DEFAULT 0,
                    first_key_delay_ms INTEGER NOT NULL DEFAULT 0
                );
                """
            )
            cols = {row[1] for row in cur.execute("PRAGMA table_info(clicks)").fetchall()}
            if "is_typing" not in cols:
                cur.execute("ALTER TABLE clicks ADD COLUMN is_typing INTEGER NOT NULL DEFAULT 0;")
            if "key_count" not in cols:
                cur.execute("ALTER TABLE clicks ADD COLUMN key_count INTEGER NOT NULL DEFAULT 0;")
            if "first_key_delay_ms" not in cols:
                cur.execute("ALTER TABLE clicks ADD COLUMN first_key_delay_ms INTEGER NOT NULL DEFAULT 0;")
            cur.execute(
                """
                CREATE TABLE IF NOT EXISTS drags (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ts_start_ms INTEGER NOT NULL,
                    ts_end_ms INTEGER NOT NULL,
                    button TEXT NOT NULL,
                    start_x INTEGER NOT NULL,
                    start_y INTEGER NOT NULL,
                    end_x INTEGER NOT NULL,
                    end_y INTEGER NOT NULL,
                    distance_px REAL NOT NULL,
                    path_length_px REAL NOT NULL,
                    path_json TEXT NOT NULL
                );
                """
            )
            cur.execute(
                """
                CREATE TABLE IF NOT EXISTS moves (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ts_ms INTEGER NOT NULL,
                    x INTEGER NOT NULL,
                    y INTEGER NOT NULL
                );
                """
            )
            cur.execute("CREATE INDEX IF NOT EXISTS idx_clicks_ts ON clicks(ts_ms);")
            cur.execute("CREATE INDEX IF NOT EXISTS idx_drags_ts ON drags(ts_start_ms);")
            cur.execute("CREATE TABLE IF NOT EXISTS wheels (id INTEGER PRIMARY KEY AUTOINCREMENT, ts_ms INTEGER NOT NULL, x INTEGER NOT NULL, y INTEGER NOT NULL, delta INTEGER NOT NULL);")
            cur.execute("CREATE INDEX IF NOT EXISTS idx_moves_ts ON moves(ts_ms);")
            cur.execute("CREATE INDEX IF NOT EXISTS idx_wheels_ts ON wheels(ts_ms);")
            self._conn.commit()

    def insert_batch(
        self,
        clicks: list[tuple[Any, ...]],
        drags: list[tuple[int, int, str, int, int, int, int, float, float, str]],
        moves: list[tuple[int, int, int]],
        wheels: list[tuple[int, int, int, int]] | None = None,
    ) -> list[int]:
        """Persist batches of clicks, drags, and moves; return inserted click IDs."""
        wheels = wheels or []
        if not clicks and not drags and not moves and not wheels:
            return []
        inserted_click_ids: list[int] = []
        with self._lock:
            cur = self._conn.cursor()
            if clicks:
                for row in clicks:
                    if len(row) == 5:
                        ts_ms, btn, x, y, dur = row
                        norm_row = (ts_ms, btn, x, y, dur, 0, 0, 0)
                    else:
                        norm_row = row
                    cur.execute(
                        """
                        INSERT INTO clicks (
                            ts_ms, button, x, y, duration_ms,
                            is_typing, key_count, first_key_delay_ms
                        ) VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                        """,
                        norm_row,
                    )
                    inserted_click_ids.append(int(cur.lastrowid))
            if drags:
                cur.executemany(
                    """
                    INSERT INTO drags (
                        ts_start_ms, ts_end_ms, button,
                        start_x, start_y, end_x, end_y,
                        distance_px, path_length_px, path_json
                    ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                    """,
                    drags,
                )
            if moves:
                cur.executemany(
                    "INSERT INTO moves (ts_ms, x, y) VALUES (?, ?, ?)",
                    moves,
                )
            if wheels:
                cur.executemany(
                    "INSERT INTO wheels (ts_ms, x, y, delta) VALUES (?, ?, ?, ?)",
                    wheels,
                )
            self._conn.commit()
        return inserted_click_ids

    def update_click_typing(self, click_id: int, key_count: int, first_key_delay_ms: int) -> None:
        """Promote an existing click to an exclusive click+typing event."""
        with self._lock:
            cur = self._conn.cursor()
            cur.execute(
                "UPDATE clicks SET is_typing = 1, key_count = ?, first_key_delay_ms = ? WHERE id = ?",
                (int(key_count), int(first_key_delay_ms), int(click_id)),
            )
            self._conn.commit()

    def get_counts(self) -> dict[str, Any]:
        """Return overall event counts and database file size."""
        with self._lock:
            cur = self._conn.cursor()
            clicks_n = cur.execute("SELECT COUNT(*) FROM clicks").fetchone()[0]
            drags_n = cur.execute("SELECT COUNT(*) FROM drags").fetchone()[0]
            moves_n = cur.execute("SELECT COUNT(*) FROM moves").fetchone()[0]
            wheels_n = cur.execute("SELECT COUNT(*) FROM wheels").fetchone()[0]
            first_ts = cur.execute(
                """
                SELECT MIN(ts) FROM (
                    SELECT MIN(ts_ms) AS ts FROM clicks
                    UNION ALL SELECT MIN(ts_start_ms) FROM drags
                    UNION ALL SELECT MIN(ts_ms) FROM moves
                    UNION ALL SELECT MIN(ts_ms) FROM wheels
                )
                """
            ).fetchone()[0]
            last_ts = cur.execute(
                """
                SELECT MAX(ts) FROM (
                    SELECT MAX(ts_ms) AS ts FROM clicks
                    UNION ALL SELECT MAX(ts_start_ms) FROM drags
                    UNION ALL SELECT MAX(ts_ms) FROM moves
                    UNION ALL SELECT MAX(ts_ms) FROM wheels
                )
                """
            ).fetchone()[0]
        size_bytes = self.db_path.stat().st_size if self.db_path.exists() else 0
        return {
            "clicks": int(clicks_n),
            "drags": int(drags_n),
            "moves": int(moves_n),
            "wheels": int(wheels_n),
            "first_ts_ms": first_ts,
            "last_ts_ms": last_ts,
            "db_bytes": int(size_bytes),
        }

    def query_events(
        self,
        since_ms: int | None = None,
        until_ms: int | None = None,
        button: str = "all",
        include_moves: bool = False,
        max_moves: int = 12000,
    ) -> dict[str, Any]:
        """Query clicks, drags, and optional sampled background moves with summary stats."""
        btn_filter = button.lower() if button and button.lower() in {"left", "right", "middle", "x1", "x2"} else None

        click_where: list[str] = []
        click_params: list[Any] = []
        if since_ms is not None:
            click_where.append("ts_ms >= ?")
            click_params.append(since_ms)
        if until_ms is not None:
            click_where.append("ts_ms <= ?")
            click_params.append(until_ms)
        if btn_filter:
            click_where.append("button = ?")
            click_params.append(btn_filter)
        click_sql = "SELECT id, ts_ms, button, x, y, duration_ms, is_typing, key_count, first_key_delay_ms FROM clicks"
        if click_where:
            click_sql += " WHERE " + " AND ".join(click_where)
        click_sql += " ORDER BY ts_ms ASC"

        drag_where: list[str] = []
        drag_params: list[Any] = []
        if since_ms is not None:
            drag_where.append("ts_start_ms >= ?")
            drag_params.append(since_ms)
        if until_ms is not None:
            drag_where.append("ts_start_ms <= ?")
            drag_params.append(until_ms)
        if btn_filter:
            drag_where.append("button = ?")
            drag_params.append(btn_filter)
        drag_sql = (
            "SELECT id, ts_start_ms, ts_end_ms, button, start_x, start_y, end_x, end_y, "
            "distance_px, path_length_px, path_json FROM drags"
        )
        if drag_where:
            drag_sql += " WHERE " + " AND ".join(drag_where)
        drag_sql += " ORDER BY ts_start_ms ASC"

        with self._lock:
            cur = self._conn.cursor()
            click_rows = cur.execute(click_sql, click_params).fetchall()
            drag_rows = cur.execute(drag_sql, drag_params).fetchall()

            wheel_sql = "SELECT id, ts_ms, x, y, delta FROM wheels"
            wheel_where: list[str] = []
            wheel_params: list[Any] = []
            if since_ms is not None:
                wheel_where.append("ts_ms >= ?")
                wheel_params.append(since_ms)
            if until_ms is not None:
                wheel_where.append("ts_ms <= ?")
                wheel_params.append(until_ms)
            if wheel_where:
                wheel_sql += " WHERE " + " AND ".join(wheel_where)
            wheel_sql += " ORDER BY ts_ms ASC"
            wheel_rows = [] if btn_filter else cur.execute(wheel_sql, wheel_params).fetchall()

            move_rows: list[sqlite3.Row] = []
            if include_moves:
                move_where: list[str] = []
                move_params: list[Any] = []
                if since_ms is not None:
                    move_where.append("ts_ms >= ?")
                    move_params.append(since_ms)
                if until_ms is not None:
                    move_where.append("ts_ms <= ?")
                    move_params.append(until_ms)
                move_sql = "SELECT ts_ms, x, y FROM moves"
                if move_where:
                    move_sql += " WHERE " + " AND ".join(move_where)
                move_sql += " ORDER BY ts_ms DESC LIMIT ?"
                move_params.append(max_moves)
                move_rows = list(reversed(cur.execute(move_sql, move_params).fetchall()))

        clicks = [
            {
                "id": r["id"],
                "ts": r["ts_ms"],
                "button": r["button"],
                "x": r["x"],
                "y": r["y"],
                "duration": r["duration_ms"],
                "isTyping": bool(r["is_typing"]),
                "keyCount": int(r["key_count"]),
                "firstKeyDelayMs": int(r["first_key_delay_ms"]),
            }
            for r in click_rows
        ]
        drags = [
            {
                "id": r["id"],
                "tsStart": r["ts_start_ms"],
                "tsEnd": r["ts_end_ms"],
                "button": r["button"],
                "startX": r["start_x"],
                "startY": r["start_y"],
                "endX": r["end_x"],
                "endY": r["end_y"],
                "distance": round(float(r["distance_px"]), 1),
                "pathLength": round(float(r["path_length_px"]), 1),
                "path": json.loads(r["path_json"]),
            }
            for r in drag_rows
        ]
        moves = [[r["x"], r["y"], r["ts_ms"]] for r in move_rows]
        wheels = [{"id": r["id"], "ts": r["ts_ms"], "x": r["x"], "y": r["y"], "delta": r["delta"]} for r in wheel_rows]

        button_counts: dict[str, int] = {"left": 0, "right": 0, "middle": 0, "other": 0}
        normal_click_count = 0
        typing_click_count = 0
        for c in clicks:
            k = c["button"] if c["button"] in button_counts else "other"
            button_counts[k] += 1
            if c["isTyping"]:
                typing_click_count += 1
            else:
                normal_click_count += 1
        for d in drags:
            k = d["button"] if d["button"] in button_counts else "other"
            button_counts[k] += 1

        total_drag_px = sum(d["pathLength"] for d in drags)
        avg_drag_px = (total_drag_px / len(drags)) if drags else 0.0

        return {
            "clicks": clicks,
            "drags": drags,
            "moves": moves,
            "wheels": wheels,
            "summary": {
                "clickCount": len(clicks),
                "normalClickCount": normal_click_count,
                "typingClickCount": typing_click_count,
                "dragCount": len(drags),
                "moveCount": len(moves),
                "wheelCount": len(wheels),
                "totalDragPx": round(total_drag_px, 1),
                "avgDragPx": round(avg_drag_px, 1),
                "buttonCounts": button_counts,
                "queriedAtMs": int(time.time() * 1000),
            },
        }

    def clear_all(self) -> None:
        """Delete all recorded clicks, drags, and moves."""
        with self._lock:
            cur = self._conn.cursor()
            cur.execute("DELETE FROM clicks;")
            cur.execute("DELETE FROM drags;")
            cur.execute("DELETE FROM moves;")
            cur.execute("DELETE FROM wheels;")
            self._conn.commit()
            try:
                cur.execute("VACUUM;")
                cur.execute("PRAGMA wal_checkpoint(TRUNCATE);")
            except sqlite3.OperationalError:
                pass

    def export_all(self) -> dict[str, Any]:
        """Export all recorded data as a JSON-serializable dictionary."""
        return self.query_events(include_moves=True, max_moves=100000)

    def close(self) -> None:
        with self._lock:
            self._conn.close()
