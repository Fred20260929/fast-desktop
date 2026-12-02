using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace FastDesktopWpfBench {
    internal static class Program {
        [STAThread]
        public static int Main(string[] args) {
            try { Console.InputEncoding = new UTF8Encoding(false); } catch {}
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch {}

            Application app = new Application();
            Window win = new Window();
            win.Title = "WpfBenchApp";
            win.Width = 720;
            win.Height = 380;
            win.Left = 940;
            win.Top = 100;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Background = new SolidColorBrush(Color.FromRgb(245, 247, 250));

            StackPanel root = new StackPanel();
            root.Margin = new Thickness(20);

            StackPanel topRow = new StackPanel();
            topRow.Orientation = Orientation.Horizontal;

            TextBox wpfInput = new TextBox();
            wpfInput.Width = 280;
            wpfInput.Height = 32;
            wpfInput.FontSize = 14;
            AutomationProperties.SetAutomationId(wpfInput, "WpfInput");
            AutomationProperties.SetName(wpfInput, "WpfInput");

            Button applyBtn = new Button();
            applyBtn.Content = "WPF Apply";
            applyBtn.Width = 120;
            applyBtn.Height = 32;
            applyBtn.Margin = new Thickness(12, 0, 0, 0);
            AutomationProperties.SetAutomationId(applyBtn, "WpfApplyBtn");

            CheckBox checkBox = new CheckBox();
            checkBox.Content = "WPF Option";
            checkBox.VerticalAlignment = VerticalAlignment.Center;
            checkBox.Margin = new Thickness(16, 0, 0, 0);
            AutomationProperties.SetAutomationId(checkBox, "WpfCheck");

            topRow.Children.Add(wpfInput);
            topRow.Children.Add(applyBtn);
            topRow.Children.Add(checkBox);

            TextBlock statusLbl = new TextBlock();
            statusLbl.Text = "WPF_READY";
            statusLbl.FontSize = 16;
            statusLbl.Margin = new Thickness(0, 16, 0, 12);
            AutomationProperties.SetAutomationId(statusLbl, "WpfStatus");

            ListBox list = new ListBox();
            list.Height = 140;
            AutomationProperties.SetAutomationId(list, "WpfList");
            list.Items.Add("Item Alpha");
            list.Items.Add("Item Beta");
            list.Items.Add("Item Gamma");

            applyBtn.Click += delegate(object sender, RoutedEventArgs e) {
                statusLbl.Text = "WPF_APPLIED:" + (wpfInput.Text ?? "");
            };

            root.Children.Add(topRow);
            root.Children.Add(statusLbl);
            root.Children.Add(list);
            win.Content = root;

            bool printed = false;
            win.ContentRendered += delegate(object sender, EventArgs e) {
                if (printed) return;
                printed = true;
                long hwnd = new WindowInteropHelper(win).Handle.ToInt64();
                int pid = Process.GetCurrentProcess().Id;
                byte[] bytes = Encoding.UTF8.GetBytes(string.Format("{{\"hwnd\":{0},\"pid\":{1}}}\n", hwnd, pid));
                Stream stdout = Console.OpenStandardOutput();
                stdout.Write(bytes, 0, bytes.Length);
                stdout.Flush();
            };

            Thread reader = new Thread(delegate() {
                try {
                    string ln;
                    while ((ln = Console.In.ReadLine()) != null) {
                        if (ln.Trim() == "quit") break;
                    }
                } catch {}
                try {
                    app.Dispatcher.BeginInvoke(new Action(delegate() {
                        app.Shutdown();
                    }));
                } catch {}
            });
            reader.IsBackground = true;
            reader.Start();

            app.Run(win);
            return 0;
        }
    }
}
