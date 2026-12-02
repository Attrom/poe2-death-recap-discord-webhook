using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace DeathRecapPoster
{
    /// <summary>
    /// Marks where the Death Recap button and panel are. The user hovers over each corner and
    /// presses Ctrl+Alt+M; only the mouse position is recorded. Nothing is clicked or captured.
    /// </summary>
    internal sealed class Calibrator : NativeWindow, IDisposable
    {
        const int MarkId = 1;
        const int WholeWindowId = 2;

        static readonly string[] Steps =
        {
            "Step 1 of 4: hover over the TOP-LEFT corner of the Death Recap button and press Ctrl+Alt+M.",
            "Step 2 of 4: hover over the BOTTOM-RIGHT corner of the Death Recap button and press Ctrl+Alt+M.",
            "Step 3 of 4: click Death Recap to open it. Hover over the TOP-LEFT corner of the recap panel and press Ctrl+Alt+M.\nOr press Ctrl+Alt+S to always capture the whole game window.",
            "Step 4 of 4: hover over the BOTTOM-RIGHT corner of the recap panel and press Ctrl+Alt+M.",
        };

        /// <summary>The instruction for the current step, or a problem to show.</summary>
        public event Action<string> Prompt;

        /// <summary>Called once at the end: button and capture rects (capture null = whole window), or an error.</summary>
        public event Action<double[], double[], string> Finished;

        readonly Func<IntPtr> findGame;
        readonly List<PointF> points = new List<PointF>();
        bool registered;
        bool wholeWindowKey;
        bool done;

        public Calibrator(Func<IntPtr> findGame)
        {
            this.findGame = findGame;
        }

        public string CurrentStep
        {
            get
            {
                if (points.Count >= Steps.Length) return "";
                string step = Steps[points.Count];
                int cut = step.IndexOf('\n');
                if (!wholeWindowKey && cut >= 0) step = step.Substring(0, cut) + "\n(Ctrl+Alt+S is used by another program, so mark the panel's corners.)";
                return step;
            }
        }

        /// <summary>Returns null if calibration started, else why it couldn't.</summary>
        public string Start()
        {
            if (findGame() == IntPtr.Zero) return "The game window wasn't found. Start Path of Exile 2 first (windowed or borderless windowed).";
            var cp = new CreateParams();
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE: an invisible window that only gets messages
            CreateHandle(cp);
            uint mods = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT;
            if (!Native.RegisterHotKey(Handle, MarkId, mods, (uint)Keys.M))
            {
                DestroyHandle();
                return "Ctrl+Alt+M is already used by another program. Close it and try again.";
            }
            wholeWindowKey = Native.RegisterHotKey(Handle, WholeWindowId, mods, (uint)Keys.S);
            if (!wholeWindowKey) AppLog.Write("Ctrl+Alt+S is used by another program; whole-window capture can't be chosen during setup.");
            registered = true;
            return null;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY) OnHotkey(m.WParam.ToInt32());
            base.WndProc(ref m);
        }

        void OnHotkey(int id)
        {
            if (done) return;
            if (id == WholeWindowId)
            {
                if (points.Count == 2) Finish(null);
                return;
            }
            if (id != MarkId) return;
            IntPtr hwnd = findGame();
            if (hwnd == IntPtr.Zero)
            {
                Say("The game window is gone. Start the game again.\n" + CurrentStep);
                return;
            }
            Rectangle area = GameWindow.ClientRect(hwnd);
            Point p = GameWindow.CursorPos();
            if (area.Width <= 0 || area.Height <= 0) return;
            double fx = (p.X - area.Left) / (double)area.Width;
            double fy = (p.Y - area.Top) / (double)area.Height;
            if (fx < 0 || fx > 1 || fy < 0 || fy > 1)
            {
                Say("The mouse wasn't over the game. Try again.\n" + CurrentStep);
                return;
            }
            points.Add(new PointF((float)Math.Round(fx, 4), (float)Math.Round(fy, 4)));
            try
            {
                Console.Beep(1000, 120);
            }
            catch (Exception)
            {
            }
            if (points.Count == 4) Finish(Rect(points[2], points[3]));
            else Say(CurrentStep);
        }

        static double[] Rect(PointF a, PointF b)
        {
            return new double[] { a.X, a.Y, b.X, b.Y };
        }

        void Finish(double[] capture)
        {
            done = true;
            double[] button = Rect(points[0], points[1]);
            string error = null;
            if (!Frac.Valid(button)) error = "The two corners of the button were too close together. Try again.";
            else if (capture != null && !Frac.Valid(capture)) error = "The two corners of the panel were too close together. Try again.";
            Dispose();
            var h = Finished;
            if (h != null) h(button, capture, error);
        }

        void Say(string text)
        {
            var h = Prompt;
            if (h != null) h(text);
        }

        public void Dispose()
        {
            if (registered && Handle != IntPtr.Zero)
            {
                Native.UnregisterHotKey(Handle, MarkId);
                Native.UnregisterHotKey(Handle, WholeWindowId);
                registered = false;
            }
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

    /// <summary>A small always-on-top note over the game during calibration. Clicks pass through it.</summary>
    internal sealed class HintOverlay : Form
    {
        readonly Label label = new Label();

        public HintOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(24, 24, 24);
            Opacity = 0.92;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            label.AutoSize = true;
            label.ForeColor = Color.White;
            label.Font = new Font("Segoe UI", 12f);
            label.Padding = new Padding(14, 10, 14, 10);
            label.MaximumSize = new Size(Ui.Scale(this, 760), 0);
            Controls.Add(label);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        public void ShowText(string text, IntPtr game)
        {
            label.Text = text + "\n(Ctrl+Alt+M marks the spot under the mouse. Nothing is clicked.)";
            Rectangle area = game != IntPtr.Zero ? GameWindow.ClientRect(game) : Rectangle.Empty;
            if (area.Width <= 0) area = Screen.PrimaryScreen.Bounds;
            if (!Visible) Show();
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + Ui.Scale(this, 60));
        }
    }
}
