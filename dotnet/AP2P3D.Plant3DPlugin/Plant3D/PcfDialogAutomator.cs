using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AP2P3D.Plant3DPlugin.Plant3D
{
    /// <summary>
    /// Background automation helper that automatically detects, fills, and dismisses
    /// Plant 3D's "PCF to Pipe" dialog and file selection popups with zero user intervention.
    /// </summary>
    public static class PcfDialogAutomator
    {
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private const uint WM_SETTEXT = 0x000C;
        private const uint BM_CLICK = 0x00F5;
        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const int VK_RETURN = 0x0D;
        private static readonly object _ctsLock = new object();
        private static CancellationTokenSource? _activeCts;

        public static void StopAutoDismiss()
        {
            lock (_ctsLock)
            {
                try
                {
                    _activeCts?.Cancel();
                    _activeCts?.Dispose();
                }
                catch { }
                _activeCts = null;
            }
        }

        public static void StartAutoDismiss(string pcfFilePath, int timeoutMs = 180000)
        {
            if (string.IsNullOrEmpty(pcfFilePath)) return;
            StartAutoDismiss(new[] { pcfFilePath }, timeoutMs);
        }

        public static void StartAutoDismiss(IEnumerable<string> pcfFilePaths, int timeoutMs = 180000)
        {
            if (pcfFilePaths == null) return;

            var files = new List<string>();
            foreach (string path in pcfFilePaths)
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    files.Add(path);
                }
            }

            if (files.Count == 0) return;

            CancellationToken token;
            lock (_ctsLock)
            {
                try
                {
                    _activeCts?.Cancel();
                    _activeCts?.Dispose();
                }
                catch { }
                _activeCts = new CancellationTokenSource();
                token = _activeCts.Token;
            }

            Task.Run(async () =>
            {
                var stopwatch = Stopwatch.StartNew();
                int fileIndex = 0;
                int pcfDialogsHandled = 0;
                IntPtr lastFileDialogHwnd = IntPtr.Zero;
                IntPtr lastPcfDialogHwnd = IntPtr.Zero;

                while (!token.IsCancellationRequested && stopwatch.ElapsedMilliseconds < timeoutMs && pcfDialogsHandled < files.Count)
                {
                    try
                    {
                        await Task.Delay(120, token);
                    }
                    catch (TaskCanceledException)
                    {
                        break;
                    }

                    if (token.IsCancellationRequested) break;

                    EnumWindows((hwnd, lParam) =>
                    {
                        var sbTitle = new StringBuilder(512);
                        GetWindowText(hwnd, sbTitle, 512);
                        string title = sbTitle.ToString().Trim();

                        var sbClass = new StringBuilder(256);
                        GetClassName(hwnd, sbClass, 256);
                        string className = sbClass.ToString().Trim();

                        // 1. Detect and auto-fill File Open / Select PCF Dialog (if Plant 3D opens one)
                        if (fileIndex < files.Count && hwnd != lastFileDialogHwnd && className == "#32770" &&
                            (title.IndexOf("PCF", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             title.IndexOf("Open", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             title.IndexOf("Select", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            IntPtr editHwnd = IntPtr.Zero;
                            IntPtr btnOpen = IntPtr.Zero;

                            EnumChildWindows(hwnd, (child, p) =>
                            {
                                var cClass = new StringBuilder(256);
                                GetClassName(child, cClass, 256);
                                string cls = cClass.ToString();

                                var cText = new StringBuilder(256);
                                GetWindowText(child, cText, 256);
                                string txt = cText.ToString().Replace("&", "").Trim();

                                if (cls.Equals("Edit", StringComparison.OrdinalIgnoreCase) && editHwnd == IntPtr.Zero)
                                {
                                    editHwnd = child;
                                }
                                if (cls.Equals("Button", StringComparison.OrdinalIgnoreCase) &&
                                    (txt.Equals("Open", StringComparison.OrdinalIgnoreCase) || txt.Equals("OK", StringComparison.OrdinalIgnoreCase)))
                                {
                                    btnOpen = child;
                                }
                                return true;
                            }, IntPtr.Zero);

                            if (editHwnd != IntPtr.Zero)
                            {
                                SendMessage(editHwnd, WM_SETTEXT, IntPtr.Zero, files[fileIndex]);
                                Task.Delay(80).Wait();

                                if (btnOpen != IntPtr.Zero)
                                {
                                    PostMessage(btnOpen, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                                }
                                else
                                {
                                    PostMessage(hwnd, WM_KEYDOWN, (IntPtr)VK_RETURN, IntPtr.Zero);
                                    PostMessage(hwnd, WM_KEYUP, (IntPtr)VK_RETURN, IntPtr.Zero);
                                }
                                lastFileDialogHwnd = hwnd;
                                fileIndex++;
                            }
                        }

                        // 2. Detect "PCF to Pipe" main dialog window
                        if (hwnd != lastPcfDialogHwnd && title.IndexOf("PCF to Pipe", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            IntPtr btnCreate = IntPtr.Zero;

                            EnumChildWindows(hwnd, (child, p) =>
                            {
                                var cText = new StringBuilder(256);
                                GetWindowText(child, cText, 256);
                                string txt = cText.ToString().Replace("&", "").Trim();

                                if (txt.IndexOf("Create Piping", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    txt.Equals("Create", StringComparison.OrdinalIgnoreCase) ||
                                    txt.Equals("OK", StringComparison.OrdinalIgnoreCase) ||
                                    txt.Equals("Import", StringComparison.OrdinalIgnoreCase))
                                {
                                    btnCreate = child;
                                    return false; // Found
                                }
                                return true;
                            }, IntPtr.Zero);

                            SetForegroundWindow(hwnd);
                            Task.Delay(150).Wait();

                            if (btnCreate != IntPtr.Zero)
                            {
                                PostMessage(btnCreate, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                            }
                            else
                            {
                                // Send Enter / Alt+C fallback for WPF or custom controls
                                try
                                {
                                    SendKeys.SendWait("{ENTER}");
                                }
                                catch
                                {
                                    PostMessage(hwnd, WM_KEYDOWN, (IntPtr)VK_RETURN, IntPtr.Zero);
                                    PostMessage(hwnd, WM_KEYUP, (IntPtr)VK_RETURN, IntPtr.Zero);
                                }
                            }

                            lastPcfDialogHwnd = hwnd;
                            pcfDialogsHandled++;
                            return false;
                        }

                        return true;
                    }, IntPtr.Zero);
                }
            });
        }
    }
}
