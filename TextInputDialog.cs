using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MemoryOrb
{
    /// <summary>Compact dark dialog used by the text annotation tool.</summary>
    internal sealed class TextInputDialog : Form
    {
        private readonly float _u;
        private readonly TextBox _box;
        private readonly Button _ok;
        private readonly Button _cancel;

        public string Value
        {
            get { return _box.Text; }
        }

        public TextInputDialog(float u)
        {
            _u = u;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(24, 30, 42);
            ClientSize = new Size((int)Math.Round(420f * u), (int)Math.Round(142f * u));
            KeyPreview = true;
            Text = "添加文字";

            using (GraphicsPath path = UiUtil.RoundedRect(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), 10f * u))
                Region = new Region(path);

            _box = new TextBox();
            _box.BorderStyle = BorderStyle.FixedSingle;
            _box.BackColor = Color.FromArgb(14, 19, 28);
            _box.ForeColor = Color.FromArgb(238, 244, 252);
            _box.Font = UiUtil.Font(14f * u, FontStyle.Regular);
            _box.Location = new Point((int)Math.Round(18f * u), (int)Math.Round(44f * u));
            _box.Size = new Size(ClientSize.Width - (int)Math.Round(36f * u), (int)Math.Round(28f * u));
            _box.MaxLength = 120;
            Controls.Add(_box);

            _ok = new Button();
            _ok.Text = "确定";
            _ok.FlatStyle = FlatStyle.Flat;
            _ok.FlatAppearance.BorderSize = 0;
            _ok.BackColor = Color.FromArgb(47, 107, 255);
            _ok.ForeColor = Color.White;
            _ok.Font = UiUtil.Font(12.5f * u, FontStyle.Bold);
            _ok.UseVisualStyleBackColor = false;
            _ok.Size = new Size((int)Math.Round(76f * u), (int)Math.Round(30f * u));
            _ok.Location = new Point(ClientSize.Width - (int)Math.Round(18f * u) - _ok.Width - (int)Math.Round(8f * u) - _ok.Width, (int)Math.Round(100f * u));
            _ok.MouseEnter += delegate { _ok.BackColor = Color.FromArgb(64, 124, 255); };
            _ok.MouseLeave += delegate { _ok.BackColor = Color.FromArgb(47, 107, 255); };
            _ok.Click += OnOkClick;
            Controls.Add(_ok);

            _cancel = new Button();
            _cancel.Text = "取消";
            _cancel.FlatStyle = FlatStyle.Flat;
            _cancel.FlatAppearance.BorderSize = 0;
            _cancel.BackColor = Color.FromArgb(42, 50, 68);
            _cancel.ForeColor = Color.FromArgb(220, 229, 244);
            _cancel.Font = UiUtil.Font(12.5f * u, FontStyle.Regular);
            _cancel.UseVisualStyleBackColor = false;
            _cancel.Size = _ok.Size;
            _cancel.Location = new Point(ClientSize.Width - (int)Math.Round(18f * u) - _cancel.Width, (int)Math.Round(100f * u));
            _cancel.MouseEnter += delegate { _cancel.BackColor = Color.FromArgb(54, 64, 86); };
            _cancel.MouseLeave += delegate { _cancel.BackColor = Color.FromArgb(42, 50, 68); };
            _cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(_cancel);

            AcceptButton = _ok;
            CancelButton = _cancel;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _box.Focus();
            _box.SelectAll();
        }

        private void OnOkClick(object sender, EventArgs e)
        {
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen border = new Pen(Color.FromArgb(64, 78, 102), Math.Max(1f, _u)))
            using (GraphicsPath path = UiUtil.RoundedRect(new RectangleF(0.5f, 0.5f, ClientSize.Width - 1f, ClientSize.Height - 1.5f), 10f * _u))
                g.DrawPath(border, path);
            using (Font titleFont = UiUtil.Font(12.5f * _u, FontStyle.Bold))
            using (SolidBrush titleBrush = new SolidBrush(Color.FromArgb(225, 234, 248)))
                g.DrawString("添加文字", titleFont, titleBrush, new PointF(18f * _u, 14f * _u));
        }
    }
}
