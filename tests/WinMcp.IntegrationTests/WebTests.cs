using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WinMcp.IntegrationTests;

[Collection("desktop")]
public class WebTests(ServerFixture f)
{
    private static string ChromeExe()
    {
        foreach (var p in new[] { Environment.GetEnvironmentVariable("WINMCP_CHROME"), @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\devin\chrome\chrome-win64\chrome.exe",
                     @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" })
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
        throw new InvalidOperationException("No Chromium browser found");
    }

    private async Task<string> OpenForm()
    {
        var url = new Uri(Path.Combine(ServerFixture.RepoRoot, "tests", "fixtures", "web", "form.html")).AbsoluteUri;
        var profile = Path.Combine(Path.GetTempPath(), "winmcp-chrome-profile");
        var launch = await f.Ok("app", new { action = "launch", name = ChromeExe(), args = $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --new-window {url}" }, 40);
        await f.Ok("wait", new { until = "window_open", name = "WinMcp Test Form", timeout = 15 });
        var w = await f.Ok("app", new { action = "focus", name = "WinMcp Test Form" });
        return ServerFixture.Handle(w);
    }

    private static void CloseChrome()
    {
        foreach (var p in Process.GetProcessesByName("chrome").Concat(Process.GetProcessesByName("msedge")))
        {
            try { if (p.MainWindowTitle.Contains("WinMcp Test Form")) p.CloseMainWindow(); } catch { }
        }
    }

    [Fact]
    public async Task Chromium_form_fill_submit_ocr_and_scrape()
    {
        var win = await OpenForm();
        try
        {
            var full = await f.Measure("Chrome (form page, full window)", new { window = win });
            Assert.Contains("Address and search bar", full, StringComparison.OrdinalIgnoreCase);
            var web = await f.Measure("Chrome (form page, web only)", new { window = win, scope = "web" });
            Assert.DoesNotContain("Address and search bar", web, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Contact form", web);

            int first = ServerFixture.Id(web, "edit", "First name");
            int last = ServerFixture.Id(web, "edit", "Last name");
            int email = ServerFixture.Id(web, "edit", "Email");
            int pw = ServerFixture.Id(web, "edit", "Password");
            int country = ServerFixture.Id(web, "combobox", "Country");
            int music = ServerFixture.Id(web, "checkbox", "Music");
            int books = ServerFixture.Id(web, "checkbox", "Books");
            int pro = ServerFixture.Id(web, "radio", "Pro");
            int msg = ServerFixture.Id(web, "edit", "Message");
            int submit = ServerFixture.Id(web, "button", "Submit");

            var fill = await f.Ok("fill", new
            {
                fields = new object[]
                {
                    new { id = first, text = "Γιώργος" }, new { id = last, text = "Παπαδόπουλος" }, new { id = email, text = "g@example.com" },
                    new { id = pw, text = "s3cret!" }, new { id = country, option = "Italy" }, new { id = music, @checked = true },
                    new { id = books, @checked = true }, new { id = pro, @checked = true }, new { id = msg, text = "Line one" },
                },
                submit,
            });
            Console.WriteLine(fill);
            Assert.True(fill.Contains("9/9 fields set"), fill);
            Assert.DoesNotContain("s3cret", fill);

            var done = await f.Ok("wait", new { until = "appear", window = win, name = "Submitted:", timeout = 5 });

            // Scrape returns the page as markdown.
            var md = await f.Ok("scrape", new { window = win });
            Assert.True(md.Contains("Submitted: Γιώργος Παπαδόπουλος <g@example.com> Italy [music,books] plan=pro msg=Line one"), md);
            Assert.Contains("# Contact form", md);
            Assert.Contains("Γεια σου κόσμε", md);

            // OCR reads Greek and can click text.
            var ocr = await f.Ok("ocr", new { window = win });
            Assert.Matches("(?i)contact form", ocr);
            Assert.Matches("Γεια σου|κόσμε", ocr);
            // Clicking the label text "Sports" toggles its checkbox.
            var clickText = await f.Ok("ocr", new { window = win, click = "Sports" });
            Assert.Contains("clicked OCR text", clickText);
            int sports = ServerFixture.Id(web, "checkbox", "Sports");
            await f.Ok("wait", new { seconds = 0.5 });
            var afterOcr = await f.Ok("snapshot", new { window = win, scope = "web" });
            Assert.Contains("checked", ServerFixture.LineOf(afterOcr, sports));

            // Screenshot with marks returns an image plus a legend of ids.
            var (shotText, err, raw) = await f.Call("screenshot", new { window = win, marks = true, max_size = 1000 });
            Assert.False(err, shotText);
            Assert.Contains(raw.Content, c => c is ModelContextProtocol.Protocol.ImageContentBlock);
            Assert.Contains("marks:", shotText);
            Assert.Contains($"[{submit}]", shotText);
        }
        finally { CloseChrome(); }
    }
}
