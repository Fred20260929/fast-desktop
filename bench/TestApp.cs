using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FastDesktopBench {
    internal sealed class SelfDrawnPanel : Panel {
        public Action<Point> OnCustomClick;
        public string DynamicBadge = "";
        public Color StatusBlockColor = Color.FromArgb(34, 197, 94);

        public SelfDrawnPanel() {
            this.DoubleBuffered = true;
            this.ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            int midX = this.ClientSize.Width / 2;
            using (Brush lightBg = new SolidBrush(Color.FromArgb(245, 245, 245))) {
                g.FillRectangle(lightBg, 0, 0, midX, this.ClientSize.Height);
            }
            using (Brush darkBg = new SolidBrush(Color.FromArgb(24, 26, 31))) {
                g.FillRectangle(darkBg, midX, 0, this.ClientSize.Width - midX, this.ClientSize.Height);
            }

            using (Font yahei12 = new Font("Microsoft YaHei", 12f, FontStyle.Regular, GraphicsUnit.Point))
            using (Font segoe12 = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Point))
            using (Brush darkText = new SolidBrush(Color.FromArgb(25, 25, 25)))
            using (Brush greenBg = new SolidBrush(Color.FromArgb(7, 193, 96)))
            using (Brush whiteText = new SolidBrush(Color.FromArgb(242, 244, 248))) {
                g.DrawString("檔案傳輸", yahei12, darkText, 36f, 28f);
                g.DrawString("文件传输助手", yahei12, darkText, 36f, 92f);
                g.FillRectangle(greenBg, 240, 180, 96, 38);
                g.DrawString("傳送", yahei12, whiteText, 265f, 187f);

                if (!string.IsNullOrEmpty(DynamicBadge)) {
                    g.DrawString(DynamicBadge, yahei12, darkText, 36f, 232f);
                }

                g.DrawString("确认导出", yahei12, whiteText, midX + 36f, 32f);
                g.DrawString("Save Report", segoe12, whiteText, midX + 36f, 96f);
            }

            using (Brush statusBrush = new SolidBrush(StatusBlockColor)) {
                g.FillRectangle(statusBrush, this.ClientSize.Width - 64, this.ClientSize.Height - 52, 42, 32);
            }

            // Textless high-contrast geometric icon at (120, 180, 36x36) for template matching
            using (Brush iconBg = new SolidBrush(Color.FromArgb(24, 52, 110)))
            using (Pen orangeRing = new Pen(Color.FromArgb(249, 115, 22), 3f))
            using (Brush yellowCorner = new SolidBrush(Color.FromArgb(250, 204, 21)))
            using (Pen whiteCross = new Pen(Color.White, 2.5f)) {
                g.FillRectangle(iconBg, 120, 180, 36, 36);
                g.FillRectangle(yellowCorner, 123, 183, 8, 8);
                g.DrawEllipse(orangeRing, 126, 186, 24, 24);
                g.DrawLine(whiteCross, 138, 189, 138, 207);
                g.DrawLine(whiteCross, 129, 198, 147, 198);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (OnCustomClick != null) OnCustomClick(e.Location);
        }
    }

    internal sealed class BenchForm : Form {
        private TextBox _noteInput;
        private Button _applyBtn;
        private CheckBox _autoCheck;
        private Button _freezeBtn;
        private Label _statusLabel;
        private SelfDrawnPanel _canvas;

        public BenchForm() {
            this.Text = "FastDesktopBenchApp";
            this.StartPosition = FormStartPosition.Manual;
            this.Location = new Point(80, 80);
            this.ClientSize = new Size(800, 480);
            this.Font = new Font("Microsoft YaHei", 10f, FontStyle.Regular, GraphicsUnit.Point);

            _noteInput = new TextBox();
            _noteInput.Name = "NoteInput";
            _noteInput.AccessibleName = "NoteInput";
            _noteInput.Location = new Point(24, 24);
            _noteInput.Size = new Size(340, 30);

            _applyBtn = new Button();
            _applyBtn.Name = "ApplyAction";
            _applyBtn.AccessibleName = "ApplyAction";
            _applyBtn.Text = "Apply Action";
            _applyBtn.Location = new Point(380, 22);
            _applyBtn.Size = new Size(136, 34);
            _applyBtn.Click += delegate(object sender, EventArgs e) {
                string txt = _noteInput.Text ?? "";
                _statusLabel.Text = "APPLIED:" + txt;
                if (txt.StartsWith("DYN:", StringComparison.Ordinal)) {
                    _canvas.DynamicBadge = "动态状态: " + txt.Substring(4);
                    _canvas.StatusBlockColor = Color.FromArgb(59, 130, 246);
                    _canvas.Invalidate();
                    _canvas.Update();
                } else if (txt == "RESET_BADGE") {
                    _canvas.DynamicBadge = "";
                    _canvas.StatusBlockColor = Color.FromArgb(34, 197, 94);
                    _canvas.Invalidate();
                    _canvas.Update();
                }
            };

            _autoCheck = new CheckBox();
            _autoCheck.Name = "AutoSyncCheck";
            _autoCheck.AccessibleName = "AutoSyncCheck";
            _autoCheck.Text = "Auto Sync";
            _autoCheck.Location = new Point(530, 26);
            _autoCheck.Size = new Size(124, 28);

            _freezeBtn = new Button();
            _freezeBtn.Name = "FreezeBtn";
            _freezeBtn.AccessibleName = "FreezeBtn";
            _freezeBtn.Text = "Freeze 3.2s";
            _freezeBtn.Location = new Point(664, 22);
            _freezeBtn.Size = new Size(112, 34);
            _freezeBtn.Click += delegate(object sender, EventArgs e) {
                BenchForm self = this;
                Thread t = new Thread(delegate() {
                    Thread.Sleep(50);
                    try {
                        self.BeginInvoke(new MethodInvoker(delegate() {
                            Thread.Sleep(3200);
                            _statusLabel.Text = "UNFROZEN";
                        }));
                    } catch {}
                });
                t.IsBackground = true;
                t.Start();
            };

            _statusLabel = new Label();
            _statusLabel.Name = "StatusLabel";
            _statusLabel.Text = "READY";
            _statusLabel.Location = new Point(24, 76);
            _statusLabel.Size = new Size(740, 30);

            _canvas = new SelfDrawnPanel();
            _canvas.Location = new Point(20, 160);
            _canvas.Size = new Size(760, 290);
            _canvas.OnCustomClick = delegate(Point pt) {
                int midX = _canvas.ClientSize.Width / 2;
                if (pt.X < midX && pt.Y < 80) {
                    _statusLabel.Text = "CUSTOM_CLICK:檔案傳輸";
                } else if (pt.X >= midX && pt.Y < 80) {
                    _statusLabel.Text = "DARK_CLICK:确认导出";
                } else if (pt.X >= 116 && pt.X <= 160 && pt.Y >= 176 && pt.Y <= 220) {
                    _statusLabel.Text = "ICON_CLICK:GEAR_TOOL";
                } else {
                    _statusLabel.Text = string.Format("CANVAS_CLICK:{0},{1}", pt.X, pt.Y);
                }
            };

            this.Controls.Add(_noteInput);
            this.Controls.Add(_applyBtn);
            this.Controls.Add(_autoCheck);
            this.Controls.Add(_freezeBtn);
            this.Controls.Add(_statusLabel);
            this.Controls.Add(_canvas);

            this.Shown += delegate(object sender, EventArgs e) {
                int pid = Process.GetCurrentProcess().Id;
                long hwnd = this.Handle.ToInt64();
                Point scrIcon = _canvas.PointToScreen(new Point(120, 180));
                int irx = scrIcon.X - this.Bounds.X;
                int iry = scrIcon.Y - this.Bounds.Y;
                byte[] bytes = Encoding.UTF8.GetBytes(string.Format("{{\"hwnd\":{0},\"pid\":{1},\"iconRx\":{2},\"iconRy\":{3},\"iconW\":36,\"iconH\":36}}\n", hwnd, pid, irx, iry));
                System.IO.Stream stdout = Console.OpenStandardOutput();
                stdout.Write(bytes, 0, bytes.Length);
                stdout.Flush();
            };
        }
    }

    internal static class Program {
        [STAThread]
        public static void Main(string[] args) {
            try { Console.InputEncoding = new UTF8Encoding(false); } catch {}
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch {}
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            BenchForm form = new BenchForm();

            Thread reader = new Thread(delegate() {
                try {
                    string ln;
                    while ((ln = Console.In.ReadLine()) != null) {
                        if (ln.Trim() == "quit") break;
                    }
                } catch {}
                try {
                    if (!form.IsDisposed && form.IsHandleCreated) {
                        form.BeginInvoke(new MethodInvoker(Application.Exit));
                    }
                } catch {}
            });
            reader.IsBackground = true;
            reader.Start();

            Application.Run(form);
        }
    }
}
