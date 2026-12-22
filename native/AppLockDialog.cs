using Windows.Security.Credentials.UI;

namespace HereSprint;

internal sealed class AppLockDialog : Form
{
    private readonly TextBox _password = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill, MaxLength = 256 };
    private readonly TextBox _confirm = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill, MaxLength = 256 };
    private readonly CheckBox _enrollHello = new() { Text = "Enable Windows Hello on this PC", AutoSize = true, Visible = false };
    private readonly Button _hello = new() { Text = "Use Windows Hello", AutoSize = true, Visible = false };
    private readonly Label _notice = new() { AutoSize = true, MaximumSize = new Size(365, 0), ForeColor = Color.PeachPuff };

    public AppLockDialog(AppLock privacy, bool setup)
    {
        Text = setup ? "Protect HereSprint" : "Unlock HereSprint";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(440, setup ? 340 : 270);
        BackColor = Color.FromArgb(17, 23, 27);
        ForeColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(24), AutoScroll = true };
        Controls.Add(layout);
        layout.Controls.Add(new Label { Text = Text, AutoSize = true, ForeColor = Color.MediumAquamarine,
            Font = new Font(Font.FontFamily, 20, FontStyle.Bold) });
        layout.Controls.Add(new Label { Text = setup ? "Choose a password you can keep. There is no recovery password." :
            "Unlock your chats, characters, and saved profile pictures.", AutoSize = true, MaximumSize = new Size(365, 0),
            Margin = new Padding(3, 4, 3, 10) });
        layout.Controls.Add(new Label { Text = "Password", AutoSize = true });
        layout.Controls.Add(_password);
        _password.AccessibleName = "Password";
        if (setup)
        {
            layout.Controls.Add(new Label { Text = "Confirm password", AutoSize = true });
            _confirm.AccessibleName = "Confirm password";
            layout.Controls.Add(_confirm);
            layout.Controls.Add(_enrollHello);
        }
        layout.Controls.Add(_notice);
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        var submit = new Button { Text = setup ? "Enable app lock" : "Unlock", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        row.Controls.AddRange([submit, _hello, cancel]);
        layout.Controls.Add(row);
        AcceptButton = submit;
        CancelButton = cancel;
        FormClosing += (_, args) =>
        {
            if (!cancel.Enabled && DialogResult != DialogResult.OK) args.Cancel = true;
        };

        Shown += async (_, _) =>
        {
            _password.Focus();
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
            try
            {
                bool available = await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available;
                if (IsDisposed || !available) return;
                _enrollHello.Visible = setup;
                _hello.Visible = !setup && privacy.HelloEnabled;
                if (_hello.Visible && _password.TextLength == 0) BeginInvoke(() => _hello.PerformClick());
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        };
        submit.Click += async (_, _) =>
        {
            submit.Enabled = false;
            _hello.Enabled = false;
            cancel.Enabled = false;
            _notice.Text = "";
            try
            {
                string password = _password.Text;
                if (setup)
                {
                    if (password != _confirm.Text) throw new UserError("The passwords do not match.");
                    bool hello = _enrollHello.Checked;
                    if (hello && !await VerifyHelloAsync()) throw new UserError("Windows Hello did not verify you. Try again or clear the option.");
                    await Task.Run(() => privacy.Enroll(password, hello));
                }
                else if (!await Task.Run(() => privacy.OpenPassword(password)))
                    throw new UserError("That password is incorrect.");
                _password.Clear();
                _confirm.Clear();
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is UserError or IOException or UnauthorizedAccessException or
                System.Security.Cryptography.CryptographicException or System.Runtime.InteropServices.COMException)
            { _notice.Text = error.Message; }
            finally { submit.Enabled = true; _hello.Enabled = true; cancel.Enabled = true; }
        };
        _hello.Click += async (_, _) =>
        {
            submit.Enabled = false;
            _hello.Enabled = false;
            cancel.Enabled = false;
            try
            {
                if (!await VerifyHelloAsync()) throw new UserError("Windows Hello did not verify you. You can use your password.");
                privacy.OpenVerifiedHello();
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is UserError or System.Security.Cryptography.CryptographicException or
                System.Runtime.InteropServices.COMException or IOException or InvalidOperationException)
            { _notice.Text = "Windows Hello could not unlock HereSprint. Use your password."; }
            finally { submit.Enabled = true; _hello.Enabled = true; cancel.Enabled = true; }
        };
    }

    private async Task<bool> VerifyHelloAsync() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
        await UserConsentVerifierInterop.RequestVerificationForWindowAsync(Handle, "Unlock HereSprint") ==
        UserConsentVerificationResult.Verified;
}
