using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DeathRecapPoster
{
    internal static class GameWindow
    {
        public static IntPtr Find(Settings s)
        {
            string cls = string.IsNullOrEmpty(s.WindowClass) ? null : s.WindowClass;
            string title = string.IsNullOrEmpty(s.WindowTitle) ? null : s.WindowTitle;
            if (cls == null && title == null) return IntPtr.Zero;
            return Native.FindWindow(cls, title);
        }

        /// <summary>
        /// Every game window, the top one first (the one Find returns), at most 8: two Path of
        /// Exile 2 clients can run at once, or Path of Exile 1 (same window class) beside it.
        /// </summary>
        public static List<IntPtr> FindAll(Settings s)
        {
            var all = new List<IntPtr>();
            string cls = string.IsNullOrEmpty(s.WindowClass) ? null : s.WindowClass;
            string title = string.IsNullOrEmpty(s.WindowTitle) ? null : s.WindowTitle;
            if (cls == null && title == null) return all;
            IntPtr h = IntPtr.Zero;
            while (all.Count < 8 && (h = Native.FindWindowEx(IntPtr.Zero, h, cls, title)) != IntPtr.Zero) all.Add(h);
            return all;
        }

        public static bool IsForeground(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && Native.GetForegroundWindow() == hwnd;
        }

        /// <summary>The window's client area in screen pixels.</summary>
        public static Rectangle ClientRect(IntPtr hwnd)
        {
            Native.RECT r;
            if (!Native.GetClientRect(hwnd, out r)) return Rectangle.Empty;
            var p = new Native.POINT();
            if (!Native.ClientToScreen(hwnd, ref p)) return Rectangle.Empty;
            return new Rectangle(p.X, p.Y, r.Right - r.Left, r.Bottom - r.Top);
        }

        public static Point CursorPos()
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            return new Point(p.X, p.Y);
        }

        /// <summary>The window's title, or "" if it can't be read.</summary>
        public static string Title(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            var buf = new StringBuilder(256);
            return Native.GetWindowText(hwnd, buf, buf.Capacity) > 0 ? buf.ToString() : "";
        }

        public static string ProcessExe(IntPtr hwnd)
        {
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return null;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var buf = new StringBuilder(1024);
                uint size = (uint)buf.Capacity;
                return Native.QueryFullProcessImageName(h, 0, buf, ref size) ? buf.ToString() : null;
            }
            finally
            {
                Native.CloseHandle(h);
            }
        }
    }

    internal static class ScreenCapture
    {
        /// <summary>Copies one rectangle of the screen, scaled down to maxWidth if it's wider (maxWidth 0: full size).</summary>
        public static Bitmap Capture(Rectangle r, int maxWidth)
        {
            if (r.Width <= 0 || r.Height <= 0) throw new ArgumentException("empty capture area");
            var full = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
            try
            {
                using (Graphics g = Graphics.FromImage(full))
                {
                    g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size, CopyPixelOperation.SourceCopy);
                }
            }
            catch
            {
                full.Dispose();
                throw;
            }
            return ScaleDown(full, maxWidth);
        }

        /// <summary>
        /// bmp itself if it's at most maxWidth wide (or maxWidth is 0), else a smaller copy, and
        /// bmp is disposed.
        /// </summary>
        public static Bitmap ScaleDown(Bitmap bmp, int maxWidth)
        {
            if (maxWidth <= 0 || bmp.Width <= maxWidth) return bmp;
            try
            {
                int h = Math.Max(1, (int)Math.Round(bmp.Height * (double)maxWidth / bmp.Width));
                var small = new Bitmap(maxWidth, h, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(small))
                using (var attrs = new ImageAttributes())
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    attrs.SetWrapMode(WrapMode.TileFlipXY); // no dark seams at the edges
                    g.DrawImage(bmp, new Rectangle(0, 0, maxWidth, h), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, attrs);
                }
                return small;
            }
            finally
            {
                bmp.Dispose();
            }
        }

        /// <summary>A copy of part of bmp (part in bmp's pixels, inside it).</summary>
        public static Bitmap Crop(Bitmap bmp, Rectangle part)
        {
            return bmp.Clone(part, PixelFormat.Format24bppRgb);
        }

        public static byte[] Png(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }
    }

    /// <summary>
    /// A low-level mouse hook that is only installed while the app watches your death screen
    /// for the Death Summary. The callback only notes left clicks and returns at once; nothing is ever blocked
    /// or sent to the game. Must be used from the UI thread.
    /// A click is reported when the button is released, with the window that was in front when
    /// it was pressed. A release whose press came before the hook was installed (a button held
    /// down when you died) isn't a click and isn't reported.
    /// </summary>
    internal sealed class MouseHook : IDisposable
    {
        readonly Native.LowLevelMouseProc proc; // kept in a field so it isn't garbage-collected
        readonly Control ui;
        readonly Action<int, int, bool, IntPtr> onClick;
        IntPtr handle = IntPtr.Zero;
        bool down;
        bool downInjected;
        IntPtr downForeground;

        public MouseHook(Control ui, Action<int, int, bool, IntPtr> onClick)
        {
            this.ui = ui;
            this.onClick = onClick;
            proc = Callback;
        }

        public bool Installed
        {
            get { return handle != IntPtr.Zero; }
        }

        public bool Install()
        {
            if (handle != IntPtr.Zero) return true;
            down = false;
            handle = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, proc, Native.GetModuleHandle(null), 0);
            if (handle == IntPtr.Zero) AppLog.Write("Couldn't watch mouse clicks (error " + Marshal.GetLastWin32Error() + ").");
            return handle != IntPtr.Zero;
        }

        public void Uninstall()
        {
            if (handle == IntPtr.Zero) return;
            Native.UnhookWindowsHookEx(handle);
            handle = IntPtr.Zero;
        }

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            long msg = wParam.ToInt64();
            if (nCode >= 0 && (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_LBUTTONUP))
            {
                var info = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                bool injected = (info.flags & (Native.LLMHF_INJECTED | Native.LLMHF_LOWER_IL_INJECTED)) != 0;
                if (msg == Native.WM_LBUTTONDOWN)
                {
                    // Before the press reaches any window, so this is the window that was in front.
                    down = true;
                    downInjected = injected;
                    downForeground = Native.GetForegroundWindow();
                }
                else if (down)
                {
                    down = false;
                    int x = info.pt.X, y = info.pt.Y;
                    bool fake = injected || downInjected;
                    IntPtr front = downForeground;
                    try
                    {
                        ui.BeginInvoke(new Action(() => onClick(x, y, fake, front)));
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }
            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            Uninstall();
        }
    }
}
