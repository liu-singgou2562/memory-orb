using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MemoryOrb
{
    /// <summary>A small click-through toast that appears next to the ball.</summary>
    internal sealed class ToastForm : Form
    {
        private static ToastForm _current;
        private readonly Timer _timer;
        private readonly string _title;
        private readonly string _detail;
        private readonly float _u;
        private readonly Font _titleFont;
        private readonly Font _detailFont;
        private readonly Rectangle _screenBounds;

        private ToastForm(string title, string detail, Rectangle bounds, float u, Rectangle screenBounds)
        {
            _title = title ?? "";
            _detail = detail ?? "";
            _u = u;
            _screenBounds = screenBounds;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(21, 27, 38);
            Bounds = bounds;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _titleFont = UiUtil.Font(13.5f * u, FontStyle.Bold);
            _detailFont = UiUtil.Font(10.5f * u, FontStyle.Regular);

            using (GraphicsPath path = UiUtil.RoundedRect(new RectangleF(0, 0, Width, Height), 12f * u))
                Region = new Region(path);

            _timer = new Timer();
            _timer.Interval = 3000;
            _timer.Tick += OnTick;
            _timer.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                cp.ExStyle |= 0x00000020; // WS_EX_TRANSPARENT (click-through)
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.Clear(BackColor);

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(255, 21, 27, 38)))
                g.FillRectangle(bg, ClientRectangle);

            using (GraphicsPath path = UiUtil.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1.5f), 12f * _u))
            using (Pen border = new Pen(Color.FromArgb(255, 48, 60, 82), Math.Max(1f, _u)))
                g.DrawPath(border, path);

            // Accent icon: a check inside a soft disc.
            float cy = Height / 2f;
            float iconR = 12f * _u;
            float iconCx = 22f * _u;
            using (SolidBrush disc = new SolidBrush(Color.FromArgb(50, 66, 224, 176)))
                g.FillEllipse(disc, iconCx - iconR, cy - iconR, iconR * 2f, iconR * 2f);
            using (Pen check = new Pen(Color.FromArgb(255, 88, 235, 196), 2.2f * _u))
            {
                check.StartCap = LineCap.Round;
                check.EndCap = LineCap.Round;
                check.LineJoin = LineJoin.Round;
                PointF a = new PointF(iconCx - 5.2f * _u, cy + 0.2f * _u);
                PointF b = new PointF(iconCx - 1.3f * _u, cy + 4.2f * _u);
                PointF c = new PointF(iconCx + 5.6f * _u, cy - 3.8f * _u);
                g.DrawLines(check, new PointF[] { a, b, c });
            }

            float textX = 43f * _u;
            float textW = Width - textX - 14f * _u;
            using (SolidBrush titleBrush = new SolidBrush(Color.FromArgb(255, 236, 242, 252)))
                g.DrawString(_title, _titleFont, titleBrush, new RectangleF(textX, 11f * _u, textW, 20f * _u));
            using (SolidBrush detailBrush = new SolidBrush(Color.FromArgb(255, 172, 185, 208)))
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(_detail, _detailFont, detailBrush, new RectangleF(textX, 35f * _u, textW, 18f * _u), sf);
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            _timer.Stop();
            Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            _titleFont.Dispose();
            _detailFont.Dispose();
            if (ReferenceEquals(_current, this)) _current = null;
            base.OnFormClosed(e);
        }

        /// <summary>Show a toast next to the ball (left side when the ball is on the right half of the screen).</summary>
        public static void ShowToast(string title, string detail, Rectangle anchor, Rectangle workingArea, float u)
        {
            int width = (int)Math.Round(280f * u);
            int height = (int)Math.Round(68f * u);
            int gap = (int)Math.Round(10f * u);
            int x;
            if (anchor.X + anchor.Width / 2 > workingArea.Left + workingArea.Width / 2)
                x = anchor.X - width - gap;
            else
                x = anchor.Right + gap;
            int y = anchor.Y + (int)Math.Round(18f * u);
            x = Math.Max(workingArea.Left + 8, Math.Min(x, workingArea.Right - width - 8));
            y = Math.Max(workingArea.Top + 8, Math.Min(y, workingArea.Bottom - height - 8));

            if (_current != null && !_current.IsDisposed)
            {
                try { _current.Close(); } catch { }
            }

            ToastForm toast = new ToastForm(title, detail, new Rectangle(x, y, width, height), u, workingArea);
            _current = toast;
            toast.Show();
        }
    }
}
