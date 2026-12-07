using System.Diagnostics;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Setup;

internal static class SetupNotice
{
    public static void AddLinks(Control parent, string? payloadDirectory, string? sourceRepositoryUrl, int x, int y)
    {
        var notices = new Button
        {
            Location = new Point(x, y),
            Size = new Size(132, 32),
            Text = "제3자 라이선스",
            UseVisualStyleBackColor = true
        };
        notices.Click += (_, _) => ShowNotices(parent, payloadDirectory);
        parent.Controls.Add(notices);

        if (!GitHubRepositoryLink.TryNormalize(sourceRepositoryUrl, out var url))
        {
            return;
        }

        var source = new LinkLabel
        {
            AutoSize = true,
            Location = new Point(x + 140, y + 8),
            Text = "소스 저장소"
        };
        source.LinkClicked += (_, _) => OpenRepository(url);
        parent.Controls.Add(source);
    }

    private static void ShowNotices(Control owner, string? payloadDirectory)
    {
        var text = ThirdPartyNotices.Text;
        if (!string.IsNullOrWhiteSpace(payloadDirectory))
        {
            var path = PayloadLayout.GetThirdPartyNoticesPath(payloadDirectory);
            if (File.Exists(path))
            {
                text = File.ReadAllText(path);
            }
        }

        using var dialog = new Form
        {
            Text = "제3자 라이선스",
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(640, 480),
            Font = new Font("Segoe UI", 9F)
        };
        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            Text = text
        };
        dialog.Controls.Add(box);
        dialog.ShowDialog(owner);
    }

    private static void OpenRepository(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                SetupPaths.ProductName,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
