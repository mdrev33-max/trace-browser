using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TraceBrowser
{
    // An editable native search field in the browser chrome, not a webpage renderer.
    public sealed class NewTabSearchControl : Panel
    {
        private const int EmSetCueBanner = 0x1501;
        private string prompt = "Search Google or type a URL";
        private bool inputFocused;
        private readonly Font inputFont;

        public readonly TextBox Input;
        public readonly Button Go;
        public event Action<string> Submitted;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr parameter, string text);

        public string Prompt
        {
            get { return prompt; }
            set
            {
                prompt = value ?? String.Empty;
                Input.AccessibleDescription = prompt;
                UpdateCueBanner();
            }
        }

        public NewTabSearchControl()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            Size = new Size(566, 58);
            MinimumSize = new Size(180, 58);
            Cursor = Cursors.IBeam;
            inputFont = new Font("Segoe UI", 12f, FontStyle.Regular);
            Input = new TextBox
            {
                BorderStyle = BorderStyle.None,
                Font = inputFont,
                BackColor = Color.White,
                ForeColor = ChromeTheme.Ink,
                Location = new Point(51, 17),
                Size = new Size(459, 26),
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                AccessibleName = "New tab search",
                AccessibleDescription = prompt,
                TabIndex = 0
            };
            Go = new ChromeIconButton("go", "Search")
            {
                BackColor = Color.White,
                Location = new Point(Width - 46, 10),
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                TabStop = true,
                TabIndex = 1
            };
            Controls.Add(Input);
            Controls.Add(Go);
            Input.HandleCreated += delegate { UpdateCueBanner(); };
            Input.Enter += delegate { inputFocused = true; Invalidate(); };
            Input.Leave += delegate { inputFocused = false; Invalidate(); };
            Input.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.Handled = true;
                e.SuppressKeyPress = true;
                Submit();
            };
            Go.Click += delegate { Submit(); };
            MouseDown += delegate { Input.Focus(); };
        }

        private void UpdateCueBanner()
        {
            if (Input.IsHandleCreated)
                SendMessage(Input.Handle, EmSetCueBanner, IntPtr.Zero, prompt);
        }

        private void Submit()
        {
            Action<string> handler = Submitted;
            if (handler != null) handler(Input.Text);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath shadow = ChromeTheme.Rounded(new RectangleF(1, 3, Width - 2, Height - 4), 28))
            using (SolidBrush shade = new SolidBrush(Color.FromArgb(243,244,246))) g.FillPath(shade,shadow);
            using (GraphicsPath shadow = ChromeTheme.Rounded(new RectangleF(2, 3, Width - 4, Height - 6), 27))
            using (SolidBrush shade = new SolidBrush(Color.FromArgb(226,229,234))) g.FillPath(shade,shadow);
            using (GraphicsPath shape = ChromeTheme.Rounded(new RectangleF(3, 2, Width - 6, Height - 8), 25))
            using (SolidBrush fill = new SolidBrush(Color.White))
            using (Pen border = new Pen(inputFocused ? Color.FromArgb(26,115,232) : Color.FromArgb(221,224,230), inputFocused ? 1.5f : .7f))
            {
                g.FillPath(fill, shape);
                g.DrawPath(border, shape);
            }
            using (Pen icon = new Pen(Color.FromArgb(122, 131, 143), 1.8f))
            {
                icon.StartCap = LineCap.Round;
                icon.EndCap = LineCap.Round;
                float centerY = Height / 2f-2;
                g.DrawEllipse(icon, 21, centerY - 7, 12, 12);
                g.DrawLine(icon, 31, centerY + 3, 37, centerY + 9);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) inputFont.Dispose();
        }
    }
}
