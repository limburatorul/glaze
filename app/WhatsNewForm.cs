using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Glaze;

/// <summary>
/// whatsnew.html (built into the exe, like settings.html) in its own window: releases by month on the left,
/// the picked one under its 960 x 170 banner on the right. <paramref name="since"/>: null shows every
/// release (Settings), "" only this version's (a first start), a version everything after it (an update).
/// </summary>
public sealed class WhatsNewForm : Form
{
    private const string Host = "glaze.settings";
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x16, 0x16, 0x1c) };

    public WhatsNewForm(Form owner, CoreWebView2Environment env, string? since)
    {
        Text = "What's new in Glaze";
        Icon = owner.Icon;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        // One release needs only the banner's width; the list of releases takes 250 px more.
        ClientSize = new Size(since == "" ? 1012 : 1212, 720);
        MinimumSize = new Size(640, 400);
        BackColor = Color.FromArgb(0x16, 0x16, 0x1c);
        Controls.Add(_web);
        var page = $"https://{Host}/whatsnew.html?current={Updater.Current}" + (since == null ? "" : $"&since={Uri.EscapeDataString(since)}");
        Load += async (_, _) =>
        {
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, Resources.Web, CoreWebView2HostResourceAccessKind.DenyCors);
            // The page only ever navigates to itself.
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != page;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += (_, e) =>
            {
                JsonNode? msg;
                try { msg = JsonNode.Parse(e.WebMessageAsJson); } catch (JsonException) { return; }
                if (e.Source == page && msg?["type"]?.GetValueKind() == JsonValueKind.String && (string?)msg["type"] == "close") Close();
            };
            core.Navigate(page);
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, BackColor);
    }
}
