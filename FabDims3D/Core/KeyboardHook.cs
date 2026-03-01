using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FabDims3D.Core
{
    /// <summary>
    /// Low-level keyboard hook for intercepting spacebar during Revit's modal PickObject loops.
    ///
    /// FD-02: Spacebar → accept reference plane (simulates Escape via PostMessage).
    /// FD-03: GetAsyncKeyState(VK_CONTROL) for Ctrl+click modifier detection.
    ///
    /// Hook is installed once in App.OnStartup and removed in App.OnShutdown.
    /// Only active when IsListening is true (set by DimensionModeCommand during pick loops).
    /// </summary>
    public static class KeyboardHook
    {
        // ── P/Invoke ─────────────────────────────────────────────────────────────

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int VK_SPACE = 0x20;
        private const int VK_ESCAPE = 0x1B;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12; // Alt key
        private const int WM_KEYDOWN_POST = 0x0100;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        // ── State ────────────────────────────────────────────────────────────────

        private static IntPtr _hookId = IntPtr.Zero;
        private static LowLevelKeyboardProc _proc;
        private static uint _revitProcessId;

        /// <summary>
        /// When true, the hook actively intercepts spacebar presses.
        /// Set by DimensionModeCommand when entering/exiting pick loops.
        /// </summary>
        public static bool IsListening { get; set; }

        /// <summary>
        /// Set to true when spacebar was pressed and Escape was posted.
        /// DimensionModeCommand checks this in the OperationCanceledException catch block
        /// to distinguish spacebar-accept from real Escape.
        /// Reset by the consumer after reading.
        /// </summary>
        public static bool SpacebarAccepted { get; set; }

        // ── Lifecycle ────────────────────────────────────────────────────────────

        /// <summary>
        /// Installs the low-level keyboard hook. Call once from App.OnStartup.
        /// </summary>
        public static void Install()
        {
            if (_hookId != IntPtr.Zero) return; // double-install guard

            // Must keep a reference to the delegate to prevent GC collection
            _proc = HookCallback;
            using (var curProcess = Process.GetCurrentProcess())
            {
                _revitProcessId = (uint)curProcess.Id;
                using (var curModule = curProcess.MainModule)
                {
                    _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc,
                        GetModuleHandle(curModule.ModuleName), 0);
                }
            }
        }

        /// <summary>
        /// Removes the keyboard hook. Call from App.OnShutdown.
        /// </summary>
        public static void Uninstall()
        {
            if (_hookId != IntPtr.Zero)
            {
                if (!UnhookWindowsHookEx(_hookId))
                    System.Diagnostics.Debug.WriteLine(
                        $"[KeyboardHook] UnhookWindowsHookEx failed: {Marshal.GetLastWin32Error()}");
                _hookId = IntPtr.Zero;
            }
            _proc = null;
        }

        // ── Modifier key queries (FD-03) ─────────────────────────────────────────

        /// <summary>
        /// Returns true if the Ctrl key is currently held down.
        /// Uses GetAsyncKeyState which reads physical hardware state — reliable
        /// even during modal Revit pick loops.
        /// </summary>
        public static bool IsCtrlDown()
        {
            // High bit set = key is currently down
            return (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        }

        /// <summary>
        /// Returns true if the Alt key is currently held down.
        /// Alt+click activates the 3rd (atypical) reference plane direction.
        /// </summary>
        public static bool IsAltDown()
        {
            return (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        }

        // ── Hook callback ────────────────────────────────────────────────────────

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && IsListening && (int)wParam == WM_KEYDOWN)
            {
                int vkCode = Marshal.ReadInt32(lParam);
                if (vkCode == VK_SPACE)
                {
                    // Only intercept if Revit is the foreground window
                    IntPtr foreground = GetForegroundWindow();
                    GetWindowThreadProcessId(foreground, out uint foregroundPid);

                    if (foregroundPid == _revitProcessId)
                    {
                        SpacebarAccepted = true;

                        // Post Escape to Revit's window to cancel the active PickObject
                        PostMessage(foreground, WM_KEYDOWN_POST, (IntPtr)VK_ESCAPE, IntPtr.Zero);

                        // Swallow the spacebar so it doesn't reach Revit
                        return (IntPtr)1;
                    }
                }
            }

            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }
    }
}
