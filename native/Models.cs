using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace MouseHeatmapApp
{
    public sealed class ClickEvent
    {
        public long Id;
        public long TsMs;
        public string Button;
        public int X;
        public int Y;
        public int DurationMs;
        public bool IsTypingClick;
        public int KeyCount;
        public int FirstKeyDelayMs;
    }

    public sealed class DragPoint
    {
        public int X;
        public int Y;
        public int DtMs;
    }

    public sealed class DragEvent
    {
        public long Id;
        public long TsStartMs;
        public long TsEndMs;
        public string Button;
        public int StartX;
        public int StartY;
        public int EndX;
        public int EndY;
        public double DistancePx;
        public double PathLengthPx;
        public List<DragPoint> Path;
    }

    public sealed class MoveEvent
    {
        public long TsMs;
        public int X;
        public int Y;
    }

    public sealed class WheelEvent
    {
        public long Id;
        public long TsMs;
        public int X;
        public int Y;
        public int Delta;
    }

    public sealed class MonitorRect
    {
        public int Id;
        public string Name;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public bool Primary;
    }

    public sealed class QueryResult
    {
        public List<ClickEvent> Clicks;
        public List<DragEvent> Drags;
        public List<MoveEvent> Moves;
        public List<WheelEvent> Wheels;
        public int NormalClickCount;
        public int WheelCount;
        public int TypingClickCount;
        public int LeftCount;
        public int RightCount;
        public int MiddleCount;
        public double TotalDragPx;
    }

    public sealed class RawMouseEvent
    {
        public int MsgId;
        public int X;
        public int Y;
        public int MouseData;
        public long TsMs;
    }

    internal sealed class ActivePress
    {
        public string Button;
        public int StartX;
        public int StartY;
        public long StartMs;
        public List<DragPoint> Points;
        public double PathLength;
        public double MaxDisp;

        public ActivePress(string button, int x, int y, long tsMs)
        {
            Button = button;
            StartX = x;
            StartY = y;
            StartMs = tsMs;
            Points = new List<DragPoint>();
            Points.Add(new DragPoint { X = x, Y = y, DtMs = 0 });
        }

        public void AddMove(int x, int y, long tsMs)
        {
            DragPoint last = Points[Points.Count - 1];
            double seg = Math.Sqrt((double)(x - last.X) * (x - last.X) + (double)(y - last.Y) * (y - last.Y));
            if (seg >= 3.0)
            {
                int dt = (int)Math.Max(0, tsMs - StartMs);
                Points.Add(new DragPoint { X = x, Y = y, DtMs = dt });
                PathLength += seg;
                double disp = Math.Sqrt((double)(x - StartX) * (x - StartX) + (double)(y - StartY) * (y - StartY));
                if (disp > MaxDisp) MaxDisp = disp;
            }
        }
    }

    public sealed class TraceSessionStore
    {
        private const int MaxStoredMoves = 40000;
        private const double DragDistanceThresholdPx = 6.0;
        private const double DragPathThresholdPx = 8.0;
        private const double MoveSampleStepPx = 14.0;
        private const long MoveSampleIntervalMs = 45;
        private const long TypingWindowMs = 5000;

        private readonly object _lock = new object();
        private readonly List<ClickEvent> _clicks = new List<ClickEvent>();
        private readonly List<DragEvent> _drags = new List<DragEvent>();
        private readonly List<MoveEvent> _moves = new List<MoveEvent>();
        private readonly List<WheelEvent> _wheels = new List<WheelEvent>();
        private readonly Dictionary<string, ActivePress> _activePresses = new Dictionary<string, ActivePress>();
        private ClickEvent _pendingTypingClick;
        private long _lastTypingKeyMs;

        private long _nextId = 1;
        private int _lastMoveX;
        private int _lastMoveY;
        private long _lastMoveMs;
        private bool _hasLastMove;
        private long _revision = 1;

        public long Revision
        {
            get { lock (_lock) { return _revision; } }
        }

        public void ClearActivePresses()
        {
            lock (_lock)
            {
                _activePresses.Clear();
                _pendingTypingClick = null;
            }
        }

        public void ResetAll()
        {
            lock (_lock)
            {
                _clicks.Clear();
                _drags.Clear();
                _moves.Clear();
                _wheels.Clear();
                _activePresses.Clear();
                _pendingTypingClick = null;
                _lastTypingKeyMs = 0;
                _hasLastMove = false;
                _nextId = 1;
                _revision++;
            }
        }

        public void ProcessBatch(List<RawMouseEvent> batch)
        {
            if (batch == null || batch.Count == 0) return;

            lock (_lock)
            {
                bool changed = false;
                for (int i = 0; i < batch.Count; i++)
                {
                    RawMouseEvent ev = batch[i];
                    if (ev.MsgId == Win32Hook.WM_KEYDOWN || ev.MsgId == Win32Hook.WM_SYSKEYDOWN)
                    {
                        if (_pendingTypingClick != null)
                        {
                            long sinceClick = ev.TsMs - _pendingTypingClick.TsMs;
                            bool withinInitialWindow = sinceClick >= 0 && sinceClick <= TypingWindowMs;
                            bool continuingBurst = _pendingTypingClick.IsTypingClick && (ev.TsMs - _lastTypingKeyMs) <= TypingWindowMs;
                            if (withinInitialWindow || continuingBurst)
                            {
                                if (!_pendingTypingClick.IsTypingClick)
                                {
                                    _pendingTypingClick.IsTypingClick = true;
                                    _pendingTypingClick.FirstKeyDelayMs = (int)Math.Max(0, sinceClick);
                                }
                                _pendingTypingClick.KeyCount++;
                                _lastTypingKeyMs = ev.TsMs;
                                changed = true;
                            }
                            else
                            {
                                _pendingTypingClick = null;
                            }
                        }
                        continue;
                    }

                    if (ev.MsgId == Win32Hook.WM_MOUSEWHEEL)
                    {
                        int delta = (short)((ev.MouseData >> 16) & 0xFFFF);
                        _wheels.Add(new WheelEvent
                        {
                            Id = _nextId++,
                            TsMs = ev.TsMs,
                            X = ev.X,
                            Y = ev.Y,
                            Delta = delta
                        });
                        changed = true;
                        continue;
                    }

                    if (ev.MsgId == Win32Hook.WM_MOUSEMOVE)
                    {
                        if (_activePresses.Count > 0)
                        {
                            foreach (ActivePress press in _activePresses.Values)
                            {
                                press.AddMove(ev.X, ev.Y, ev.TsMs);
                            }
                        }
                        else
                        {
                            if (!_hasLastMove)
                            {
                                AddMoveLocked(ev.TsMs, ev.X, ev.Y);
                                changed = true;
                            }
                            else
                            {
                                double dist = Math.Sqrt((double)(ev.X - _lastMoveX) * (ev.X - _lastMoveX) + (double)(ev.Y - _lastMoveY) * (ev.Y - _lastMoveY));
                                long dt = ev.TsMs - _lastMoveMs;
                                if (dist >= MoveSampleStepPx || (dt >= MoveSampleIntervalMs && dist >= 3.0))
                                {
                                    AddMoveLocked(ev.TsMs, ev.X, ev.Y);
                                    changed = true;
                                }
                            }
                        }
                        continue;
                    }

                    string btn = ButtonForMessage(ev.MsgId, ev.MouseData);
                    if (btn == null) continue;

                    if (ev.MsgId == Win32Hook.WM_LBUTTONDOWN ||
                        ev.MsgId == Win32Hook.WM_RBUTTONDOWN ||
                        ev.MsgId == Win32Hook.WM_MBUTTONDOWN ||
                        ev.MsgId == Win32Hook.WM_XBUTTONDOWN)
                    {
                        _activePresses[btn] = new ActivePress(btn, ev.X, ev.Y, ev.TsMs);
                        _pendingTypingClick = null;
                    }
                    else if (ev.MsgId == Win32Hook.WM_LBUTTONUP ||
                             ev.MsgId == Win32Hook.WM_RBUTTONUP ||
                             ev.MsgId == Win32Hook.WM_MBUTTONUP ||
                             ev.MsgId == Win32Hook.WM_XBUTTONUP)
                    {
                        ActivePress press;
                        if (!_activePresses.TryGetValue(btn, out press))
                        {
                            ClickEvent orphanClick = new ClickEvent
                            {
                                Id = _nextId++,
                                TsMs = ev.TsMs,
                                Button = btn,
                                X = ev.X,
                                Y = ev.Y,
                                DurationMs = 0
                            };
                            _clicks.Add(orphanClick);
                            _pendingTypingClick = orphanClick;
                            changed = true;
                            continue;
                        }
                        _activePresses.Remove(btn);

                        DragPoint last = press.Points[press.Points.Count - 1];
                        double finalSeg = Math.Sqrt((double)(ev.X - last.X) * (ev.X - last.X) + (double)(ev.Y - last.Y) * (ev.Y - last.Y));
                        if (finalSeg > 0.5)
                        {
                            press.Points.Add(new DragPoint
                            {
                                X = ev.X,
                                Y = ev.Y,
                                DtMs = (int)Math.Max(0, ev.TsMs - press.StartMs)
                            });
                            press.PathLength += finalSeg;
                        }

                        double directDist = Math.Sqrt((double)(ev.X - press.StartX) * (ev.X - press.StartX) + (double)(ev.Y - press.StartY) * (ev.Y - press.StartY));
                        double maxDisp = Math.Max(press.MaxDisp, directDist);

                        if (maxDisp >= DragDistanceThresholdPx || press.PathLength >= DragPathThresholdPx)
                        {
                            _drags.Add(new DragEvent
                            {
                                Id = _nextId++,
                                TsStartMs = press.StartMs,
                                TsEndMs = ev.TsMs,
                                Button = btn,
                                StartX = press.StartX,
                                StartY = press.StartY,
                                EndX = ev.X,
                                EndY = ev.Y,
                                DistancePx = Math.Round(directDist, 1),
                                PathLengthPx = Math.Round(press.PathLength, 1),
                                Path = press.Points
                            });
                            _pendingTypingClick = null;
                        }
                        else
                        {
                            ClickEvent clk = new ClickEvent
                            {
                                Id = _nextId++,
                                TsMs = press.StartMs,
                                Button = btn,
                                X = press.StartX,
                                Y = press.StartY,
                                DurationMs = (int)Math.Max(0, ev.TsMs - press.StartMs)
                            };
                            _clicks.Add(clk);
                            _pendingTypingClick = clk;
                        }
                        changed = true;
                    }
                }

                if (changed) _revision++;
            }
        }

        private void AddMoveLocked(long tsMs, int x, int y)
        {
            _moves.Add(new MoveEvent { TsMs = tsMs, X = x, Y = y });
            if (_moves.Count > MaxStoredMoves)
            {
                _moves.RemoveRange(0, _moves.Count - MaxStoredMoves);
            }
            _lastMoveX = x;
            _lastMoveY = y;
            _lastMoveMs = tsMs;
            _hasLastMove = true;
        }

        public QueryResult Query(long? sinceMs, string buttonFilter, bool includeMoves)
        {
            lock (_lock)
            {
                string btn = string.IsNullOrEmpty(buttonFilter) || buttonFilter == "all" ? null : buttonFilter;
                QueryResult res = new QueryResult
                {
                    Clicks = new List<ClickEvent>(),
                    Drags = new List<DragEvent>(),
                    Moves = new List<MoveEvent>(),
                    Wheels = new List<WheelEvent>()
                };

                for (int i = 0; i < _clicks.Count; i++)
                {
                    ClickEvent c = _clicks[i];
                    if (sinceMs.HasValue && c.TsMs < sinceMs.Value) continue;
                    if (btn != null && c.Button != btn) continue;
                    res.Clicks.Add(c);
                    if (c.IsTypingClick) res.TypingClickCount++;
                    else res.NormalClickCount++;
                    if (c.Button == "left") res.LeftCount++;
                    else if (c.Button == "right") res.RightCount++;
                    else if (c.Button == "middle") res.MiddleCount++;
                }

                for (int i = 0; i < _drags.Count; i++)
                {
                    DragEvent d = _drags[i];
                    if (sinceMs.HasValue && d.TsStartMs < sinceMs.Value) continue;
                    if (btn != null && d.Button != btn) continue;
                    res.Drags.Add(d);
                    res.TotalDragPx += d.PathLengthPx;
                    if (d.Button == "left") res.LeftCount++;
                    else if (d.Button == "right") res.RightCount++;
                    else if (d.Button == "middle") res.MiddleCount++;
                }

                for (int i = 0; i < _wheels.Count; i++)
                {
                    WheelEvent w = _wheels[i];
                    if (btn != null) continue;
                    if (sinceMs.HasValue && w.TsMs < sinceMs.Value) continue;
                    res.Wheels.Add(w);
                    res.WheelCount++;
                }

                if (includeMoves)
                {
                    int start = Math.Max(0, _moves.Count - 12000);
                    for (int i = start; i < _moves.Count; i++)
                    {
                        MoveEvent m = _moves[i];
                        if (sinceMs.HasValue && m.TsMs < sinceMs.Value) continue;
                        res.Moves.Add(m);
                    }
                }

                return res;
            }
        }

        public string ExportJson(List<MonitorRect> monitors)
        {
            QueryResult all = Query(null, "all", true);
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["exportedAtMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            payload["monitors"] = monitors;
            payload["clicks"] = all.Clicks;
            payload["drags"] = all.Drags;
            payload["moves"] = all.Moves;
            payload["wheels"] = all.Wheels;
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 64 * 1024 * 1024;
            return serializer.Serialize(payload);
        }

        private static string ButtonForMessage(int msgId, int mouseData)
        {
            if (msgId == Win32Hook.WM_LBUTTONDOWN || msgId == Win32Hook.WM_LBUTTONUP) return "left";
            if (msgId == Win32Hook.WM_RBUTTONDOWN || msgId == Win32Hook.WM_RBUTTONUP) return "right";
            if (msgId == Win32Hook.WM_MBUTTONDOWN || msgId == Win32Hook.WM_MBUTTONUP) return "middle";
            if (msgId == Win32Hook.WM_XBUTTONDOWN || msgId == Win32Hook.WM_XBUTTONUP)
            {
                int xbtn = (mouseData >> 16) & 0xFFFF;
                return xbtn == 1 ? "x1" : "x2";
            }
            return null;
        }
    }
}
