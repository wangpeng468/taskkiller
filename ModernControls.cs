using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace XTaskKiller
{
    internal enum ButtonVariant
    {
        Secondary,
        Accent,
        DangerRed,
        DangerOrange,
        DangerCrimson
    }

    internal static class Theme
    {
        public static bool IsDark { get; set; }

        public static Color CanvasBg { get { return IsDark ? Color.FromArgb(13, 17, 23) : Color.FromArgb(238, 242, 247); } }
        public static Color CardBg { get { return IsDark ? Color.FromArgb(22, 27, 34) : Color.White; } }
        public static Color CardBorder { get { return IsDark ? Color.FromArgb(39, 50, 68) : Color.FromArgb(219, 227, 238); } }
        public static Color InputBg { get { return IsDark ? Color.FromArgb(10, 14, 20) : Color.FromArgb(248, 250, 252); } }
        public static Color InputRecordingBg { get { return IsDark ? Color.FromArgb(46, 36, 12) : Color.FromArgb(254, 249, 195); } }
        public static Color InputBorder { get { return IsDark ? Color.FromArgb(48, 58, 74) : Color.FromArgb(203, 213, 225); } }
        public static Color InputFocusBorder { get { return IsDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199); } }

        public static Color TextPrimary { get { return IsDark ? Color.FromArgb(241, 245, 249) : Color.FromArgb(15, 23, 42); } }
        public static Color TextSecondary { get { return IsDark ? Color.FromArgb(148, 163, 184) : Color.FromArgb(71, 85, 105); } }
        public static Color TextMuted { get { return IsDark ? Color.FromArgb(100, 116, 139) : Color.FromArgb(148, 163, 184); } }
        public static Color ListTextNormal { get { return IsDark ? Color.FromArgb(203, 213, 225) : Color.FromArgb(30, 41, 59); } }
        public static Color ListSelectedBg { get { return IsDark ? Color.FromArgb(23, 46, 74) : Color.FromArgb(224, 242, 254); } }

        public static Color AccentCyan { get { return IsDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199); } }
        public static Color AccentBlue { get { return IsDark ? Color.FromArgb(14, 165, 233) : Color.FromArgb(2, 132, 199); } }
        public static Color ErrorText { get { return IsDark ? Color.FromArgb(251, 113, 133) : Color.FromArgb(220, 38, 38); } }

        public static Color SuccessGreen { get { return IsDark ? Color.FromArgb(16, 185, 129) : Color.FromArgb(5, 150, 105); } }
        public static Color SuccessBg { get { return IsDark ? Color.FromArgb(13, 47, 38) : Color.FromArgb(220, 252, 231); } }
        public static Color SuccessBorder { get { return IsDark ? Color.FromArgb(90, 16, 185, 129) : Color.FromArgb(134, 239, 172); } }

        public static Color WarnAmber { get { return IsDark ? Color.FromArgb(245, 158, 11) : Color.FromArgb(180, 83, 9); } }
        public static Color WarnBg { get { return IsDark ? Color.FromArgb(45, 34, 13) : Color.FromArgb(254, 243, 199); } }
        public static Color WarnBorder { get { return IsDark ? Color.FromArgb(90, 245, 158, 11) : Color.FromArgb(252, 211, 77); } }

        public static Color SecondaryBtnBg { get { return IsDark ? Color.FromArgb(33, 38, 45) : Color.White; } }
        public static Color SecondaryBtnHover { get { return IsDark ? Color.FromArgb(45, 53, 64) : Color.FromArgb(241, 245, 249); } }
        public static Color SecondaryBtnBorder { get { return IsDark ? Color.FromArgb(59, 71, 88) : Color.FromArgb(203, 213, 225); } }

        public static Color AccentBtnBg { get { return IsDark ? Color.FromArgb(20, 42, 66) : Color.FromArgb(224, 242, 254); } }
        public static Color AccentBtnHover { get { return IsDark ? Color.FromArgb(26, 56, 88) : Color.FromArgb(186, 230, 253); } }
        public static Color AccentBtnText { get { return IsDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(3, 105, 161); } }
        public static Color AccentBtnBorder { get { return IsDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(56, 189, 248); } }

        public static Color DisabledBtnBg { get { return IsDark ? Color.FromArgb(24, 30, 39) : Color.FromArgb(226, 232, 240); } }
        public static Color DisabledBtnBorder { get { return IsDark ? Color.FromArgb(44, 54, 69) : Color.FromArgb(203, 213, 225); } }
        public static Color DisabledBtnText { get { return IsDark ? Color.FromArgb(124, 142, 166) : Color.FromArgb(100, 116, 139); } }

        public static GraphicsPath CreateRoundedPath(RectangleF bounds, float radius)
        {
            float d = radius * 2f;
            if (d > bounds.Width) d = bounds.Width;
            if (d > bounds.Height) d = bounds.Height;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class HighlightOverlayForm : Form
    {
        private const int BorderThickness = 3;

        public HighlightOverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Color.FromArgb(244, 63, 94);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        public void ShowBounds(NativeMethods.RECT rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                Hide();
                return;
            }

            Region outer = new Region(new Rectangle(0, 0, rect.Width, rect.Height));
            if (rect.Width > BorderThickness * 2 && rect.Height > BorderThickness * 2)
            {
                outer.Exclude(new Rectangle(
                    BorderThickness,
                    BorderThickness,
                    rect.Width - BorderThickness * 2,
                    rect.Height - BorderThickness * 2));
            }
            Region oldRegion = Region;
            Region = outer;
            if (oldRegion != null) oldRegion.Dispose();

            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HWND_TOPMOST,
                rect.Left,
                rect.Top,
                rect.Width,
                rect.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
    }

    internal sealed class RoundedCardPanel : Panel
    {
        public int CornerRadius { get; set; }
        public bool UseInputPalette { get; set; }

        public RoundedCardPanel()
        {
            CornerRadius = 9;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SyncBackColor()
        {
            BackColor = UseInputPalette ? Theme.InputBg : Theme.CardBg;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CanvasBg);

            Color fillColor = UseInputPalette ? Theme.InputBg : Theme.CardBg;
            Color borderColor = UseInputPalette ? Theme.InputBorder : Theme.CardBorder;

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            using (GraphicsPath path = Theme.CreateRoundedPath(rect, CornerRadius))
            using (SolidBrush fill = new SolidBrush(fillColor))
            using (Pen border = new Pen(borderColor, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
        }
    }

    internal sealed class CrosshairBox : Control
    {
        private bool _hover;
        public bool IsDragging { get; set; }

        public CrosshairBox()
        {
            Size = new Size(46, 46);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CardBg);

            RectangleF card = new RectangleF(1f, 1f, Width - 3f, Height - 3f);
            Color bg1, bg2;
            if (Theme.IsDark)
            {
                bg1 = IsDragging ? Color.FromArgb(14, 42, 71) : Color.FromArgb(15, 23, 42);
                bg2 = IsDragging ? Color.FromArgb(18, 56, 92) : Color.FromArgb(26, 36, 56);
            }
            else
            {
                bg1 = IsDragging ? Color.FromArgb(224, 242, 254) : Color.White;
                bg2 = IsDragging ? Color.FromArgb(186, 230, 253) : Color.FromArgb(241, 245, 249);
            }

            using (GraphicsPath path = Theme.CreateRoundedPath(card, 9f))
            using (LinearGradientBrush bg = new LinearGradientBrush(card, bg1, bg2, LinearGradientMode.ForwardDiagonal))
            {
                g.FillPath(bg, path);

                Color c1 = (IsDragging || _hover) ? Theme.AccentCyan : Color.FromArgb(160, Theme.AccentCyan);
                Color c2 = IsDragging ? Theme.AccentCyan : Color.FromArgb(200, 225, 29, 72);
                using (LinearGradientBrush rim = new LinearGradientBrush(card, c1, c2, LinearGradientMode.ForwardDiagonal))
                using (Pen borderPen = new Pen(rim, IsDragging || _hover ? 1.8f : 1.3f))
                {
                    g.DrawPath(borderPen, path);
                }
            }

            float cx = Width / 2f;
            float cy = Height / 2f;
            if (IsDragging)
            {
                using (Pen dash = new Pen(Theme.AccentCyan, 1.6f))
                {
                    dash.DashStyle = DashStyle.Dash;
                    g.DrawEllipse(dash, cx - 10f, cy - 10f, 20f, 20f);
                }
                return;
            }

            float ringR = 10.5f;
            using (Pen arcPen = new Pen(Theme.AccentCyan, 2f))
            {
                arcPen.StartCap = LineCap.Round;
                arcPen.EndCap = LineCap.Round;
                RectangleF ringRect = new RectangleF(cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
                g.DrawArc(arcPen, ringRect, 20, 55);
                g.DrawArc(arcPen, ringRect, 110, 55);
                g.DrawArc(arcPen, ringRect, 200, 55);
                g.DrawArc(arcPen, ringRect, 290, 55);
            }

            using (Pen crossPen = new Pen(Color.FromArgb(225, 29, 72), 1.8f))
            {
                crossPen.StartCap = LineCap.Round;
                crossPen.EndCap = LineCap.Round;
                g.DrawLine(crossPen, cx - 15f, cy, cx - 6f, cy);
                g.DrawLine(crossPen, cx + 6f, cy, cx + 15f, cy);
                g.DrawLine(crossPen, cx, cy - 15f, cx, cy - 6f);
                g.DrawLine(crossPen, cx, cy + 6f, cx, cy + 15f);
            }

            using (SolidBrush dot = new SolidBrush(Theme.IsDark ? Color.White : Color.FromArgb(15, 23, 42)))
            {
                g.FillEllipse(dot, cx - 2f, cy - 2f, 4f, 4f);
            }
        }
    }

    internal sealed class ModernButton : Button
    {
        private bool _hover;
        private bool _pressed;

        public ButtonVariant Variant { get; set; }
        public int CornerRadius { get; set; }

        public ModernButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            CornerRadius = 6;
            Variant = ButtonVariant.Secondary;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(mevent);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        private void GetPalette(out Color normalBg, out Color hoverBg, out Color border, out Color fore)
        {
            switch (Variant)
            {
                case ButtonVariant.Accent:
                    normalBg = Theme.AccentBtnBg;
                    hoverBg = Theme.AccentBtnHover;
                    border = Theme.AccentBtnBorder;
                    fore = Theme.AccentBtnText;
                    break;
                case ButtonVariant.DangerRed:
                    normalBg = Color.FromArgb(225, 29, 72);
                    hoverBg = Color.FromArgb(190, 18, 60);
                    border = Color.FromArgb(244, 63, 94);
                    fore = Color.White;
                    break;
                case ButtonVariant.DangerOrange:
                    normalBg = Color.FromArgb(217, 119, 6);
                    hoverBg = Color.FromArgb(180, 83, 9);
                    border = Color.FromArgb(245, 158, 11);
                    fore = Color.White;
                    break;
                case ButtonVariant.DangerCrimson:
                    normalBg = Color.FromArgb(159, 18, 57);
                    hoverBg = Color.FromArgb(136, 19, 55);
                    border = Color.FromArgb(225, 29, 72);
                    fore = Color.White;
                    break;
                default:
                    normalBg = Theme.SecondaryBtnBg;
                    hoverBg = Theme.SecondaryBtnHover;
                    border = _hover ? Theme.AccentCyan : Theme.SecondaryBtnBorder;
                    fore = Theme.TextPrimary;
                    break;
            }
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CanvasBg);

            Color normalBg, hoverBg, activeBorder, activeFore;
            GetPalette(out normalBg, out hoverBg, out activeBorder, out activeFore);

            Color fill = !Enabled ? Theme.DisabledBtnBg : (_pressed ? ControlPaint.Dark(hoverBg, 0.06f) : (_hover ? hoverBg : normalBg));
            Color textColor = !Enabled ? Theme.DisabledBtnText : activeFore;
            Color border = !Enabled ? Theme.DisabledBtnBorder : activeBorder;

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            using (GraphicsPath path = Theme.CreateRoundedPath(rect, CornerRadius))
            using (SolidBrush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(border, 1f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            TextRenderer.DrawText(
                g,
                Text,
                Font,
                ClientRectangle,
                textColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class ThemeSwitchButton : Control
    {
        private bool _hover;
        private bool _pressed;

        public ThemeSwitchButton()
        {
            Size = new Size(82, 24);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CardBg);

            Color fill = _pressed
                ? ControlPaint.Dark(Theme.SecondaryBtnHover, 0.04f)
                : (_hover ? Theme.SecondaryBtnHover : Theme.SecondaryBtnBg);
            Color border = _hover ? Theme.AccentCyan : Theme.SecondaryBtnBorder;

            RectangleF rect = new RectangleF(0.5f, 1f, Width - 2f, Height - 3f);
            using (GraphicsPath path = Theme.CreateRoundedPath(rect, rect.Height / 2f))
            using (SolidBrush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(border, 1f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            float iconCx = 14.5f;
            float iconCy = Height / 2f;
            if (Theme.IsDark)
            {
                // Draw crisp crescent moon for Dark Mode
                using (SolidBrush moon = new SolidBrush(Color.FromArgb(250, 204, 21)))
                using (SolidBrush cutout = new SolidBrush(fill))
                {
                    g.FillEllipse(moon, iconCx - 5.2f, iconCy - 5.2f, 10.4f, 10.4f);
                    g.FillEllipse(cutout, iconCx - 2.2f, iconCy - 6.0f, 8.6f, 8.6f);
                }
            }
            else
            {
                // Draw crisp sun icon for Light Mode
                Color sunColor = Color.FromArgb(234, 88, 12);
                using (SolidBrush core = new SolidBrush(sunColor))
                using (Pen ray = new Pen(sunColor, 1.3f))
                {
                    ray.StartCap = LineCap.Round;
                    ray.EndCap = LineCap.Round;
                    g.FillEllipse(core, iconCx - 3.2f, iconCy - 3.2f, 6.4f, 6.4f);
                    for (int i = 0; i < 8; i++)
                    {
                        double rad = i * Math.PI / 4.0;
                        float x1 = iconCx + (float)Math.Cos(rad) * 4.6f;
                        float y1 = iconCy + (float)Math.Sin(rad) * 4.6f;
                        float x2 = iconCx + (float)Math.Cos(rad) * 6.5f;
                        float y2 = iconCy + (float)Math.Sin(rad) * 6.5f;
                        g.DrawLine(ray, x1, y1, x2, y2);
                    }
                }
            }

            string label = Theme.IsDark ? "暗夜黑" : "极简白";
            Rectangle textRect = new Rectangle(24, 0, Width - 30, Height);
            TextRenderer.DrawText(g, label, Font, textRect, Theme.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    internal sealed class ClearIconButton : Control
    {
        private bool _hover;
        private bool _pressed;

        public ClearIconButton()
        {
            Size = new Size(20, 18);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBg = Parent != null ? Parent.BackColor : Theme.InputBg;
            g.Clear(parentBg);

            float cx = Width / 2f;
            float cy = Height / 2f;
            if (_hover)
            {
                Color circleBg = _pressed
                    ? Theme.AccentBlue
                    : (Theme.IsDark ? Color.FromArgb(45, 58, 78) : Color.FromArgb(226, 232, 240));
                using (SolidBrush b = new SolidBrush(circleBg))
                {
                    g.FillEllipse(b, cx - 7.5f, cy - 7.5f, 15f, 15f);
                }
            }

            Color xColor = _hover
                ? (_pressed ? Color.White : Theme.TextPrimary)
                : Theme.TextMuted;
            using (Pen p = new Pen(xColor, 1.5f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                float r = 3.2f;
                g.DrawLine(p, cx - r, cy - r, cx + r, cy + r);
                g.DrawLine(p, cx + r, cy - r, cx - r, cy + r);
            }
        }
    }

    internal sealed class InputFramePanel : Panel
    {
        private bool _focused;
        private bool _recording;
        private TextBox _inputBox;

        public InputFramePanel()
        {
            Padding = new Padding(8, 4, 8, 3);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void AttachInput(TextBox box)
        {
            _inputBox = box;
            box.BorderStyle = BorderStyle.None;
            box.Dock = DockStyle.Fill;
            box.Enter += delegate { _focused = true; Invalidate(); };
            box.Leave += delegate { _focused = false; Invalidate(); };
            Controls.Add(box);
            SyncTheme();
        }

        public void AttachRightButton(Control button)
        {
            Padding = new Padding(8, 4, 4, 3);
            button.Dock = DockStyle.Right;
            Controls.Add(button);
            if (_inputBox != null)
            {
                _inputBox.BringToFront();
            }
            SyncTheme();
        }

        public void SetRecordingState(bool recording)
        {
            _recording = recording;
            SyncTheme();
        }

        public void SyncTheme()
        {
            Color fill = _recording ? Theme.InputRecordingBg : Theme.InputBg;
            BackColor = fill;
            foreach (Control c in Controls)
            {
                c.BackColor = fill;
                c.ForeColor = Theme.TextPrimary;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CardBg);

            Color fill = _recording ? Theme.InputRecordingBg : Theme.InputBg;
            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            using (GraphicsPath path = Theme.CreateRoundedPath(rect, 6f))
            using (SolidBrush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(_focused ? Theme.InputFocusBorder : Theme.InputBorder, _focused ? 1.4f : 1f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
        }
    }

    internal sealed class DarkDropdown : Control
    {
        private readonly List<object> _items = new List<object>();
        private int _selectedIndex = -1;
        private bool _hover;
        private bool _dropped;
        private ToolStripDropDown _popup;

        public event EventHandler SelectedIndexChanged;

        public IList<object> Items { get { return _items; } }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (value < -1 || value >= _items.Count) value = -1;
                if (_selectedIndex == value) return;
                _selectedIndex = value;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public object SelectedItem
        {
            get { return _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null; }
        }

        public bool IsPopupOpen { get { return _popup != null && _popup.Visible; } }

        public void ClosePopup()
        {
            if (_popup != null && _popup.Visible) _popup.Close();
        }

        public DarkDropdown()
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void ClearItems()
        {
            _items.Clear();
            _selectedIndex = -1;
            Invalidate();
        }

        public void SetItems(IEnumerable<object> items, int selectIndex)
        {
            _items.Clear();
            foreach (object item in items) _items.Add(item);
            _selectedIndex = (selectIndex >= 0 && selectIndex < _items.Count) ? selectIndex : -1;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (_items.Count == 0) return;

            if (_popup != null && _popup.Visible)
            {
                _popup.Close();
                return;
            }

            ListBox list = new ListBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.InputBg,
                ForeColor = Theme.TextPrimary,
                Font = Font,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 24,
                IntegralHeight = false
            };
            foreach (object item in _items) list.Items.Add(item);
            if (_selectedIndex >= 0 && _selectedIndex < list.Items.Count) list.SelectedIndex = _selectedIndex;

            int visibleRows = Math.Min(6, _items.Count);
            list.Size = new Size(Math.Max(Width - 2, 120), visibleRows * list.ItemHeight + 4);

            list.DrawItem += delegate(object s, DrawItemEventArgs de)
            {
                if (de.Index < 0 || de.Index >= list.Items.Count) return;
                bool sel = (de.State & DrawItemState.Selected) == DrawItemState.Selected;
                using (SolidBrush b = new SolidBrush(sel ? Theme.ListSelectedBg : Theme.InputBg))
                {
                    de.Graphics.FillRectangle(b, de.Bounds);
                }
                if (sel)
                {
                    using (SolidBrush bar = new SolidBrush(Theme.AccentCyan))
                    {
                        de.Graphics.FillRectangle(bar, de.Bounds.X, de.Bounds.Y + 2, 3, de.Bounds.Height - 4);
                    }
                }
                Rectangle tr = new Rectangle(de.Bounds.X + 8, de.Bounds.Y, Math.Max(0, de.Bounds.Width - 12), de.Bounds.Height);
                TextRenderer.DrawText(de.Graphics, list.Items[de.Index].ToString(), list.Font, tr, sel ? Theme.AccentCyan : Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            };

            Panel wrapper = new Panel
            {
                BackColor = Theme.InputBorder,
                Padding = new Padding(1),
                Size = new Size(list.Width + 2, list.Height + 2)
            };
            list.Location = new Point(1, 1);
            wrapper.Controls.Add(list);

            ToolStripControlHost host = new ToolStripControlHost(wrapper)
            {
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                AutoSize = false,
                Size = wrapper.Size
            };

            _popup = new ToolStripDropDown
            {
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                BackColor = Theme.InputBorder
            };
            _popup.Items.Add(host);
            _popup.Closed += delegate { _dropped = false; Invalidate(); };

            list.Click += delegate
            {
                if (list.SelectedIndex >= 0)
                {
                    SelectedIndex = list.SelectedIndex;
                    _popup.Close();
                }
            };

            _dropped = true;
            Invalidate();
            _popup.Show(this, new Point(0, Height + 2));
            if (list.IsHandleCreated) ProcessInspector.ApplyScrollBarTheme(list.Handle, Theme.IsDark);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CardBg);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            Color borderColor = (_dropped || _hover) ? Theme.InputFocusBorder : Theme.InputBorder;
            using (GraphicsPath path = Theme.CreateRoundedPath(rect, 6f))
            using (SolidBrush fill = new SolidBrush(Theme.InputBg))
            using (Pen pen = new Pen(borderColor, _dropped ? 1.4f : 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            string text = SelectedItem != null ? SelectedItem.ToString() : "尚未锁定实例";
            Color textColor = SelectedItem != null ? Theme.TextPrimary : Theme.TextMuted;
            Rectangle textRect = new Rectangle(9, 0, Math.Max(0, Width - 30), Height);
            TextRenderer.DrawText(g, text, Font, textRect, textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

            int ax = Width - 16;
            int ay = Height / 2 - 2;
            Point[] tri = new Point[] { new Point(ax, ay), new Point(ax + 8, ay), new Point(ax + 4, ay + 5) };
            using (SolidBrush arrowBrush = new SolidBrush(_items.Count > 0 ? Theme.TextSecondary : Theme.TextMuted))
            {
                g.FillPolygon(arrowBrush, tri);
            }
        }
    }

    internal sealed class ModernToggleSwitch : Control
    {
        private bool _checked;
        private bool _hover;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        public ModernToggleSwitch()
        {
            Size = new Size(96, 24);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CardBg);

            int trackW = 34;
            int trackH = 18;
            int trackX = Width - trackW - 1;
            int trackY = (Height - trackH) / 2;

            Rectangle textRect = new Rectangle(0, 0, Math.Max(0, trackX - 4), Height);
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                textRect,
                _checked ? Theme.TextPrimary : Theme.TextSecondary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            RectangleF trackRect = new RectangleF(trackX, trackY, trackW, trackH);
            Color offTrack = Theme.IsDark ? Color.FromArgb(51, 65, 85) : Color.FromArgb(203, 213, 225);
            Color offHover = Theme.IsDark ? Color.FromArgb(71, 85, 105) : Color.FromArgb(148, 163, 184);
            Color trackColor = _checked
                ? (_hover ? Theme.AccentCyan : Theme.AccentBlue)
                : (_hover ? offHover : offTrack);

            using (GraphicsPath trackPath = Theme.CreateRoundedPath(trackRect, trackH / 2f))
            using (SolidBrush trackBrush = new SolidBrush(trackColor))
            {
                g.FillPath(trackBrush, trackPath);
            }

            float knobSize = trackH - 4f;
            float knobX = _checked ? (trackX + trackW - knobSize - 2f) : (trackX + 2f);
            float knobY = trackY + 2f;
            using (SolidBrush knobBrush = new SolidBrush(Color.White))
            {
                g.FillEllipse(knobBrush, knobX, knobY, knobSize, knobSize);
            }
        }
    }

    internal sealed class ModernCheckBox : Control
    {
        private bool _checked;
        private bool _hover;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        public ModernCheckBox()
        {
            Size = new Size(280, 22);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CanvasBg);

            int boxSize = 15;
            int boxY = (Height - boxSize) / 2;
            RectangleF boxRect = new RectangleF(1f, boxY, boxSize, boxSize);

            using (GraphicsPath path = Theme.CreateRoundedPath(boxRect, 4f))
            {
                if (_checked)
                {
                    using (SolidBrush fill = new SolidBrush(_hover ? Theme.AccentCyan : Theme.AccentBlue))
                    {
                        g.FillPath(fill, path);
                    }
                    using (Pen checkPen = new Pen(Color.White, 2f))
                    {
                        checkPen.StartCap = LineCap.Round;
                        checkPen.EndCap = LineCap.Round;
                        checkPen.LineJoin = LineJoin.Round;
                        g.DrawLines(checkPen, new PointF[]
                        {
                            new PointF(4.2f, boxY + 7.8f),
                            new PointF(7.0f, boxY + 10.8f),
                            new PointF(12.2f, boxY + 4.8f)
                        });
                    }
                }
                else
                {
                    using (SolidBrush fill = new SolidBrush(Theme.InputBg))
                    using (Pen border = new Pen(_hover ? Theme.AccentCyan : Theme.InputBorder, 1.3f))
                    {
                        g.FillPath(fill, path);
                        g.DrawPath(border, path);
                    }
                }
            }

            Rectangle textRect = new Rectangle(boxSize + 8, 0, Math.Max(0, Width - boxSize - 10), Height);
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                textRect,
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class BadgeLabel : Control
    {
        public Color BadgeBackColor { get; set; }
        public Color BadgeForeColor { get; set; }
        public Color BadgeBorderColor { get; set; }

        public BadgeLabel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetBadge(string text, Color back, Color fore, Color border)
        {
            Text = text;
            BadgeBackColor = back;
            BadgeForeColor = fore;
            BadgeBorderColor = border;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.CardBg);

            RectangleF rect = new RectangleF(0.5f, 1.5f, Width - 2f, Height - 4f);
            using (GraphicsPath path = Theme.CreateRoundedPath(rect, rect.Height / 2f))
            using (SolidBrush fill = new SolidBrush(BadgeBackColor))
            using (Pen border = new Pen(BadgeBorderColor, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            Rectangle textRect = new Rectangle(6, 0, Math.Max(0, Width - 12), Height);
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                textRect,
                BadgeForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class TrayMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.CardBg; } }
        public override Color MenuBorder { get { return Theme.CardBorder; } }
        public override Color MenuItemBorder { get { return Theme.ListSelectedBg; } }
        public override Color MenuItemSelected { get { return Theme.ListSelectedBg; } }
        public override Color ImageMarginGradientBegin { get { return Theme.CardBg; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.CardBg; } }
        public override Color ImageMarginGradientEnd { get { return Theme.CardBg; } }
        public override Color SeparatorDark { get { return Theme.CardBorder; } }
        public override Color SeparatorLight { get { return Theme.CardBorder; } }
        public override Color CheckBackground { get { return Theme.SuccessBg; } }
        public override Color CheckSelectedBackground { get { return Theme.SuccessBg; } }
    }

    internal sealed class TrayMenuRenderer : ToolStripProfessionalRenderer
    {
        public TrayMenuRenderer() : base(new TrayMenuColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.TextPrimary : Theme.TextMuted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(e.ImageRectangle.X + 2, e.ImageRectangle.Y + 2, 14, 14);
            using (GraphicsPath path = Theme.CreateRoundedPath(r, 3.5f))
            using (SolidBrush fill = new SolidBrush(Theme.AccentBlue))
            {
                g.FillPath(fill, path);
            }
            using (Pen p = new Pen(Color.White, 1.8f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new PointF[]
                {
                    new PointF(r.X + 3.2f, r.Y + 7.2f),
                    new PointF(r.X + 6.0f, r.Y + 10.0f),
                    new PointF(r.X + 10.8f, r.Y + 4.2f)
                });
            }
        }
    }

    internal sealed class TrayZoomGhostForm : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const uint ULW_ALPHA = 0x00000002;
        private const byte AC_SRC_OVER = 0x00;

        private Bitmap _snapshot;

        public TrayZoomGhostForm(Bitmap snapshot, Rectangle initialBounds, bool topMost)
        {
            _snapshot = snapshot;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = topMost;
            Bounds = initialBounds;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0014) // WM_ERASEBKGND
            {
                m.Result = new IntPtr(1);
                return;
            }
            base.WndProc(ref m);
        }

        public void EnsureReady()
        {
            if (!IsHandleCreated) CreateHandle();
        }

        public void RenderFrame(Rectangle bounds, byte alpha)
        {
            if (_snapshot == null || IsDisposed || !IsHandleCreated) return;
            int w = Math.Max(1, bounds.Width);
            int h = Math.Max(1, bounds.Height);

            using (Bitmap frameBmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(frameBmp))
                {
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.CompositingQuality = CompositingQuality.HighSpeed;
                    g.DrawImage(_snapshot, new Rectangle(0, 0, w, h));
                }

                IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
                IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
                IntPtr hBitmap = IntPtr.Zero;
                IntPtr oldBitmap = IntPtr.Zero;
                try
                {
                    hBitmap = frameBmp.GetHbitmap();
                    oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

                    NativeMethods.POINT topPos = new NativeMethods.POINT { X = bounds.Left, Y = bounds.Top };
                    NativeMethods.SIZE size = new NativeMethods.SIZE { cx = w, cy = h };
                    NativeMethods.POINT srcPos = new NativeMethods.POINT { X = 0, Y = 0 };
                    NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION
                    {
                        BlendOp = AC_SRC_OVER,
                        BlendFlags = 0,
                        SourceConstantAlpha = alpha,
                        AlphaFormat = 0
                    };

                    NativeMethods.UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref srcPos, 0, ref blend, ULW_ALPHA);
                }
                finally
                {
                    if (oldBitmap != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBitmap);
                    if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
                    if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
                    if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _snapshot != null)
            {
                _snapshot.Dispose();
                _snapshot = null;
            }
            base.Dispose(disposing);
        }
    }
}
