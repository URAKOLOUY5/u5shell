using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace u5shell;

internal sealed class ErrorDialog : Form
{
    readonly Button report;
    readonly TextBox detailsBox;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SetWindowTheme(IntPtr window, string theme, string classes);

    public ErrorDialog(bool startup, string status, string failure)
    {
        var version = FileVersionInfo.GetVersionInfo(typeof(ErrorDialog).Assembly.Location).ProductVersion;
        var revision = version.IndexOf('+');
        if (revision >= 0 && version.Length > revision + 9) version = version.Substring(0, revision + 9);
        var build = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
            "CurrentBuildNumber", "unknown").ToString();
        var details = $"u5shell {version}   ·   Windows build {build}\r\n\r\n" + failure;
        Text = "u5shell";
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(600, 402);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = ShowIcon = false;
        Controls.Add(new PictureBox { Location = new Point(24, 24), Size = new Size(32, 32),
            Image = SystemIcons.Warning.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom });
        Controls.Add(new Label { Text = startup ? "u5shell couldn’t start" : "u5shell stopped unexpectedly",
            Font = new Font("Segoe UI", 16, FontStyle.Bold), Bounds = new Rectangle(66, 22, 510, 38) });
        Controls.Add(new Label { Text = status.Length == 0 ? "You can copy the error details below." : status,
            Bounds = new Rectangle(24, 69, 552, 47) });
        detailsBox = new TextBox { Text = details, ReadOnly = true, Multiline = true,
            ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9.5f), Bounds = new Rectangle(24, 116, 552, 152) };
        Controls.Add(detailsBox);
        var hint = new Label { Text = "Sorry that this piece of software crashed on you. You can submit GitHub issue, but please review any details you paste before submitting!",
            Bounds = new Rectangle(24, 280, 552, 50) };
        Controls.Add(hint);
        var copy = new Button { Text = "Copy details", Bounds = new Rectangle(24, 342, 126, 36) };
        copy.Click += delegate
        {
            try { Clipboard.SetText(details); copy.Text = "Copied"; }
            catch { hint.Text = "Clipboard unavailable. Select the text above and press Ctrl+C."; }
        };
        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel,
            Bounds = new Rectangle(478, 342, 98, 36) };
        report = new Button { Text = "Report on GitHub", Bounds = new Rectangle(302, 342, 164, 36) };
        report.FlatAppearance.BorderSize = 0;
        report.Click += delegate
        {
            try
            {
                using var browser = Process.Start(new ProcessStartInfo(CrashReport.IssueUrl(startup, version, build))
                    { UseShellExecute = true });
            }
            catch { hint.Text = "Open https://github.com/URAKOLOUY5/u5shell/issues/new in your browser."; }
        };
        Controls.AddRange(new Control[] { copy, report, close });
        AcceptButton = CancelButton = close;
        ActiveControl = close;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ReadTheme();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x001A && IsHandleCreated && report != null) ReadTheme(); // WM_SETTINGCHANGE
    }

    void ReadTheme()
    {
        var dark = false;
        try
        {
            dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        }
        catch { } // The crash dialog must also work without access to personalization settings.
        ApplyTheme(dark, SystemInformation.HighContrast);
    }

    void ApplyTheme(bool dark, bool highContrast)
    {
        dark &= !highContrast;
        BackColor = highContrast ? SystemColors.Control : dark ? Color.FromArgb(32, 32, 32) : Color.White;
        ForeColor = highContrast ? SystemColors.ControlText : dark ? Color.WhiteSmoke : Color.FromArgb(30, 39, 55);
        detailsBox.BackColor = highContrast ? SystemColors.Window : dark ? Color.FromArgb(21, 21, 21) : Color.FromArgb(246, 248, 251);
        detailsBox.ForeColor = highContrast ? SystemColors.WindowText : ForeColor;
        foreach (var control in Controls)
        {
            if (control is not Button button) continue;
            button.FlatStyle = highContrast ? FlatStyle.System : FlatStyle.Flat;
            button.FlatAppearance.BorderColor = dark ? Color.DimGray : Color.Silver;
            button.BackColor = highContrast ? SystemColors.Control : dark ? Color.FromArgb(52, 52, 52) : Color.White;
            button.ForeColor = ForeColor;
        }
        if (!highContrast)
        {
            report.BackColor = dark ? Color.FromArgb(110, 195, 255) : Color.FromArgb(0, 94, 175);
            report.ForeColor = dark ? Color.Black : Color.White;
        }

        var value = dark ? 1 : 0;
        if (DwmSetWindowAttribute(Handle, 20, ref value, sizeof(int)) != 0)
            DwmSetWindowAttribute(Handle, 19, ref value, sizeof(int));
        SetWindowTheme(detailsBox.Handle, highContrast ? null : dark ? "DarkMode_Explorer" : "Explorer", null);
    }
}
