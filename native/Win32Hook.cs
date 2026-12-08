using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MouseHeatmapApp
{
    public sealed class Win32Hook : IDisposable
    {
        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;
        public const int WM_QUIT = 0x0012;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_MOUSEWHEEL = 0x020A;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_RBUTTONUP = 0x0205;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MBUTTONUP = 0x0208;
        public const int WM_XBUTTONDOWN = 0x020B;
        public const int WM_XBUTTONUP = 0x020C;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private readonly TraceSessionStore _store;
        private readonly ConcurrentQueue<RawMouseEvent> _queue = new ConcurrentQueue<RawMouseEvent>();
        private Thread _hookThread;
        private Thread _writerThread;
        private uint _hookThreadId;
        private IntPtr _hookHandle = IntPtr.Zero;
        private IntPtr _kbHookHandle = IntPtr.Zero;
        private HookProc _procDelegate;
        private HookProc _kbProcDelegate;
        private volatile bool _running;
        private volatile bool _paused;
        private volatile bool _disposed;

        public Win32Hook(TraceSessionStore store)
        {
            _store = store;
        }

        public bool IsRunning { get { return _running && !_paused; } }
        public bool IsPaused { get { return _running && _paused; } }
        public bool IsStopped { get { return !_running; } }

        public static void EnableDpiAwareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return;
            }
            catch { }
            try
            {
                SetProcessDPIAware();
            }
            catch { }
        }

        public static List<MonitorRect> GetMonitors()
        {
            Screen[] screens = Screen.AllScreens;
            List<MonitorRect> list = new List<MonitorRect>(screens.Length);
            for (int i = 0; i < screens.Length; i++)
            {
                Screen s = screens[i];
                list.Add(new MonitorRect
                {
                    Id = i,
                    Name = string.Format("Display {0}{1}", i + 1, s.Primary ? " (Primary)" : ""),
                    X = s.Bounds.X,
                    Y = s.Bounds.Y,
                    Width = s.Bounds.Width,
                    Height = s.Bounds.Height,
                    Primary = s.Primary
                });
            }
            return list;
        }

        public static Rectangle GetVirtualBounds(List<MonitorRect> monitors)
        {
            if (monitors == null || monitors.Count == 0)
            {
                return new Rectangle(0, 0, 1920, 1080);
            }
            int minX = int.MaxValue;
            int minY = int.MaxValue;
            int maxX = int.MinValue;
            int maxY = int.MinValue;
            for (int i = 0; i < monitors.Count; i++)
            {
                MonitorRect m = monitors[i];
                if (m.X < minX) minX = m.X;
                if (m.Y < minY) minY = m.Y;
                if (m.X + m.Width > maxX) maxX = m.X + m.Width;
                if (m.Y + m.Height > maxY) maxY = m.Y + m.Height;
            }
            return new Rectangle(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
        }

        public static Bitmap CaptureVirtualScreen(Rectangle bounds)
        {
            try
            {
                Bitmap bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        public void Start()
        {
            if (_disposed) return;
            _paused = false;
            if (_running) return;

            _running = true;
            _writerThread = new Thread(WriterLoop);
            _writerThread.IsBackground = true;
            _writerThread.Name = "MouseTraceWriter";
            _writerThread.Start();

            _hookThread = new Thread(HookLoop);
            _hookThread.IsBackground = true;
            _hookThread.Name = "MouseTraceHook";
            _hookThread.Start();
        }

        public void Pause()
        {
            if (!_running) return;
            _paused = true;
            _store.ClearActivePresses();
        }

        public void Resume()
        {
            if (!_running)
            {
                Start();
                return;
            }
            _paused = false;
        }

        public void StopAndReset()
        {
            StopInternal();
            _store.ResetAll();
        }

        private void StopInternal()
        {
            if (!_running) return;
            _running = false;
            _paused = false;

            if (_hookThreadId != 0)
            {
                PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            if (_hookThread != null && _hookThread.IsAlive)
            {
                _hookThread.Join(1500);
            }
            if (_writerThread != null && _writerThread.IsAlive)
            {
                _writerThread.Join(1500);
            }
            _hookThreadId = 0;
            RawMouseEvent ignored;
            while (_queue.TryDequeue(out ignored)) { }
        }

        private void HookLoop()
        {
            _hookThreadId = GetCurrentThreadId();
            _procDelegate = new HookProc(LowLevelMouseProc);
            _kbProcDelegate = new HookProc(LowLevelKeyboardProc);
            _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _procDelegate, IntPtr.Zero, 0);
            _kbHookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProcDelegate, IntPtr.Zero, 0);
            if (_hookHandle == IntPtr.Zero)
            {
                if (_kbHookHandle != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_kbHookHandle);
                    _kbHookHandle = IntPtr.Zero;
                }
                return;
            }

            try
            {
                MSG msg;
                while (_running && GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            finally
            {
                if (_hookHandle != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hookHandle);
                    _hookHandle = IntPtr.Zero;
                }
                if (_kbHookHandle != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_kbHookHandle);
                    _kbHookHandle = IntPtr.Zero;
                }
            }
        }

        private IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _running && !_paused && lParam != IntPtr.Zero)
            {
                MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                _queue.Enqueue(new RawMouseEvent
                {
                    MsgId = wParam.ToInt32(),
                    X = info.pt.x,
                    Y = info.pt.y,
                    MouseData = unchecked((int)info.mouseData),
                    TsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
            }
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _running && !_paused && lParam != IntPtr.Zero)
            {
                int msgId = wParam.ToInt32();
                if (msgId == WM_KEYDOWN || msgId == WM_SYSKEYDOWN)
                {
                    KBDLLHOOKSTRUCT kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    if (!IsModifierOrNavIgnoreKey(kb.vkCode))
                    {
                        _queue.Enqueue(new RawMouseEvent
                        {
                            MsgId = msgId,
                            X = 0,
                            Y = 0,
                            MouseData = 0,
                            TsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                        });
                    }
                }
            }
            return CallNextHookEx(_kbHookHandle, nCode, wParam, lParam);
        }

        private static bool IsModifierOrNavIgnoreKey(uint vk)
        {
            // Ignore modifiers, locks, escape, tab and navigation keys so they do not promote a click to typing.
            return vk == 0x09 || vk == 0x10 || vk == 0x11 || vk == 0x12 ||
                   vk == 0x14 || vk == 0x1B || vk == 0x2D || vk == 0x2E ||
                   (vk >= 0x21 && vk <= 0x28) ||
                   vk == 0x5B || vk == 0x5C ||
                   vk == 0xA0 || vk == 0xA1 || vk == 0xA2 || vk == 0xA3 || vk == 0xA4 || vk == 0xA5;
        }

        private void WriterLoop()
        {
            List<RawMouseEvent> batch = new List<RawMouseEvent>(128);
            while (_running)
            {
                FlushQueue(batch);
                Thread.Sleep(80);
            }
            FlushQueue(batch);
        }

        private void FlushQueue(List<RawMouseEvent> batch)
        {
            batch.Clear();
            RawMouseEvent ev;
            while (_queue.TryDequeue(out ev))
            {
                batch.Add(ev);
            }
            if (batch.Count > 0)
            {
                _store.ProcessBatch(batch);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StopAndReset();
        }
    }
}
