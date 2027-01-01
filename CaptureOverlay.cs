using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MemoryOrb
{
    /// <summary>Full-screen snipping overlay. Draws a frozen screenshot, freezes the selection and returns the crop.</summary>
    internal sealed class CaptureOverlay : Form
    {
        private readonly Bitmap _screen;
        private readonly Bitmap _dimmed;
        private readonly float _u;
        private readonly Font _hintFont;
        private readonly Font _sizeFont;

        private Point _start;
        private Point _current;
        private bool _dragging;

        /// <summary>The cropped region, owned by the caller. Null when cancelled.</summary>
        public Bitmap SelectedImage;

        public CaptureOverlay(Bitmap screen, float u)
        {
            _screen = screen;
            _u = u;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            Cursor = Cursors.Cross;
            Text = "MemoryOrb 截图";
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            Rectangle virtualScreen = SystemInformation.VirtualScreen;
            Bounds = virtualScreen;

            _hintFont = UiUtil.Font(12.5f * u, FontStyle.Regular);
            _sizeFont = UiUtil.Font(11.5f * u, FontStyle.Bold);

            _dimmed = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_dimmed))
            {
                g.DrawImageUnscaled(screen, 0, 0);
                using (SolidBrush shade = new SolidBrush(Color.FromArgb(116, 6, 10, 17)))
                    g.FillRectangle(shade, 0, 0, screen.Width, screen.Height);
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        /// <summary>Capture all monitors as one bitmap, starting from the virtual-screen origin.</summary>
        public static Bitmap CaptureVirtualScreen()
        {
            Rectangle bounds = SystemInformation.VirtualScreen;
            Bitmap bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            Focus();
            Cursor = Cursors.Cross;
        }

        private Point ClampPoint(Point p)
        {
            int x = Math.Max(0, Math.Min(ClientSize.Width, p.X));
            int y = Math.Max(0, Math.Min(ClientSize.Height, p.Y));
            return new Point(x, y);
        }

        private Rectangle SelectionLocal()
        {
            if (!_dragging) return Rectangle.Empty;
            int x = Math.Min(_start.X, _current.X);
            int y = Math.Min(_start.Y, _current.Y);
            int r = Math.Max(_start.X, _current.X);
            int b = Math.Max(_start.Y, _current.Y);
            return Rectangle.FromLTRB(x, y, r, b);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            // Frozen desktop, dimmed.
            g.DrawImageUnscaled(_dimmed, 0, 0);

            Rectangle sel = SelectionLocal();
            bool hasSelection = sel.Width > 0 && sel.Height > 0;

            if (hasSelection)
            {
                // Clear window into the selected area.
                g.DrawImage(_screen, sel, sel, GraphicsUnit.Pixel);
            }
            else
            {
                // Light crosshair guides for precise aiming.
                using (Pen guide = new Pen(Color.FromArgb(80, 255, 255, 255), 1f))
                {
                    guide.DashStyle = DashStyle.Dash;
                    guide.DashPattern = new float[] { 4f, 4f };
                    g.DrawLine(guide, _current.X, 0, _current.X, ClientSize.Height);
                    g.DrawLine(guide, 0, _current.Y, ClientSize.Width, _current.Y);
                }
            }

            if (hasSelection)
            {
                Color accent = Color.FromArgb(255, 54, 214, 255);
                using (Pen border = new Pen(accent, 2f * _u))
                using (SolidBrush handle = new SolidBrush(Color.FromArgb(255, 255, 255, 255)))
                {
                    g.DrawRectangle(border, sel.X, sel.Y, sel.Width, sel.Height);
                    float hs = 3.2f * _u;
                    float[] xs = new float[] { sel.Left, sel.Right };
                    float[] ys = new float[] { sel.Top, sel.Bottom };
                    for (int i = 0; i < 2; i++)
                        for (int j = 0; j < 2; j++)
                            g.FillRectangle(handle, xs[i] - hs, ys[j] - hs, hs * 2f, hs * 2f);
                }

                // Size badge.
                string sizeText = sel.Width.ToString() + " × " + sel.Height.ToString();
                SizeF measured = g.MeasureString(sizeText, _sizeFont, 1000, StringFormat.GenericTypographic);
                float pw = measured.Width + 16f * _u;
                float ph = measured.Height + 8f * _u;
                float px = Math.Max(6f * _u, Math.Min(sel.X, ClientSize.Width - pw - 6f * _u));
                float py = sel.Y - ph - 8f * _u;
                if (py < 6f * _u) py = sel.Y + 8f * _u;
                RectangleF pill = new RectangleF(px, py, pw, ph);
                using (GraphicsPath path = UiUtil.RoundedRect(pill, 6f * _u))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(225, 14, 20, 30)))
                using (Pen line = new Pen(Color.FromArgb(150, 54, 214, 255), Math.Max(1f, _u)))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(line, path);
                }
                using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(255, 240, 247, 255)))
                    g.DrawString(sizeText, _sizeFont, textBrush, new PointF(px + 8f * _u, py + 4f * _u), StringFormat.GenericTypographic);
            }
            else if (!_dragging)
            {
                // Top instruction pill.
                string hint = "拖动鼠标选择截图区域   ·   Esc / 右键取消";
                SizeF measured = g.MeasureString(hint, _hintFont, 1200, StringFormat.GenericTypographic);
                float pw = measured.Width + 36f * _u;
                float ph = measured.Height + 16f * _u;
                float px = (ClientSize.Width - pw) / 2f;
                float py = 22f * _u;
                RectangleF pill = new RectangleF(px, py, pw, ph);
                using (GraphicsPath path = UiUtil.RoundedRect(pill, ph / 2f))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(220, 14, 20, 30)))
                using (Pen line = new Pen(Color.FromArgb(90, 140, 160, 190), Math.Max(1f, _u)))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(line, path);
                }
                using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(255, 230, 238, 250)))
                    g.DrawString(hint, _hintFont, textBrush, new PointF(px + 18f * _u, py + 8f * _u), StringFormat.GenericTypographic);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Cursor = Cursors.Cross;
                _start = ClampPoint(e.Location);
                _current = _start;
                _dragging = true;
                Capture = true;
                Invalidate();
            }
            else if (e.Button == MouseButtons.Right)
            {
                CancelCapture();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _current = ClampPoint(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging || e.Button != MouseButtons.Left) return;
            _current = ClampPoint(e.Location);
            Rectangle sel = SelectionLocal();
            _dragging = false;
            Capture = false;
            if (sel.Width >= 4 && sel.Height >= 4)
            {
                SelectedImage = _screen.Clone(sel, PixelFormat.Format32bppPArgb);
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                Invalidate();
            }
        }

        private void CancelCapture()
        {
            if (SelectedImage != null)
            {
                SelectedImage.Dispose();
                SelectedImage = null;
            }
            DialogResult = DialogResult.Cancel;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                CancelCapture();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hintFont.Dispose();
                _sizeFont.Dispose();
                _dimmed.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
