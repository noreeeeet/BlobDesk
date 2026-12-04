using System;
using System.Drawing;
using System.Windows.Forms;

namespace BlobDesk
{
    internal sealed class ConnectionDialog : Form
    {
        private readonly TextBox address = new TextBox(), tenant = new TextBox();
        private readonly CheckBox login = new CheckBox();
        public string Endpoint { get { return address.Text; } }
        public string Tenant { get { return tenant.Text; } }
        public bool Login { get { return login.Checked; } }

        public ConnectionDialog(Form owner, string endpoint, string tenantId, bool signIn)
        {
            Text = "コンテナーへの接続";
            Font = owner.Font;
            Icon = owner.Icon;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            int unit = Font.Height;
            Padding = new Padding(unit);
            var screen = Screen.FromControl(owner).WorkingArea;
            Size frame = Size - ClientSize;
            int width = Math.Min(30 * unit, screen.Width - frame.Width);
            int contentWidth = width - Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
            var fields = new TableLayoutPanel { ColumnCount = 1, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            address.Text = endpoint;
            tenant.Text = tenantId;
            address.Dock = tenant.Dock = DockStyle.Top;
            login.Text = "Azure CLI でユーザーを選んでサインインする";
            login.Checked = signIn;
            login.AutoSize = true;
            var rows = new Control[] {
                new Label { Text = "Blob コンテナー URL" }, address,
                new Label { Text = "https://アカウント名.blob.core.windows.net/コンテナー名" },
                new Label { Text = "テナント ID（任意・空欄なら Azure CLI から自動取得）" }, tenant, login,
                new Label { Text = "90 日の履歴保持には、Azure 側で Blob の論理削除の設定が必要です。" }
            };
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                row.AutoSize = true;
                if (!(row is TextBox)) row.MaximumSize = new Size(contentWidth, 0);
                row.Margin = new Padding(0, i == 3 || i == 6 ? unit / 2 : 0, 0, unit / 4);
                fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                fields.Controls.Add(row, 0, i);
            }
            var body = new Panel { AutoScroll = true, Dock = DockStyle.Fill };
            body.Controls.Add(fields);
            var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Bottom, WrapContents = false, FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, unit / 2, 0, 0) };
            var ok = new Button { Text = "接続", DialogResult = DialogResult.OK, TabIndex = 0 };
            var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, TabIndex = 1 };
            foreach (var button in new[] { cancel, ok })
            {
                button.AutoSize = true;
                button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                button.MinimumSize = new Size(5 * unit, 0);
                button.Padding = new Padding(unit / 3, unit / 6, unit / 3, unit / 6);
                button.Margin = new Padding(unit / 3, 0, 0, 0);
                buttons.Controls.Add(button);
            }
            Controls.Add(body);
            Controls.Add(buttons);
            int height = fields.GetPreferredSize(new Size(width - Padding.Horizontal, 0)).Height
                + buttons.PreferredSize.Height + Padding.Vertical;
            ClientSize = new Size(width, Math.Min(height, screen.Height - frame.Height));
            AcceptButton = ok;
            CancelButton = cancel;
            ActiveControl = address;
        }
    }
}
