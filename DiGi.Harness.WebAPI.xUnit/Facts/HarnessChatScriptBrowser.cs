using DiGi.Harness.Enums;
using Microsoft.Playwright;
using System.Text.Json.Nodes;

namespace DiGi.Harness.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the words the chat widget's script finds for each error: for an own model of Anthropic and for DiGi's model, KeyRefused, LimitReached, TooManyRequests (20 seconds, and 300 shown in minutes), Unavailable, UpstreamFault, RequestRefused, ModelNotFound, MaxTokens and MaxToolIterations each give their exact message, the kinds whose wording differs between the two models included.
        /// <para>Medium test (6 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task HarnessChatScriptBrowser_ErrorText()
        {
            IPlaywright playwright = await Playwright.CreateAsync();
            IBrowser? browser = null;
            try
            {
                // The channel runs the facts on the machine's own Microsoft Edge; without it they skip below.
                browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge" });
            }
            catch (PlaywrightException)
            {
                playwright.Dispose();
            }

            Skip.If(browser is null, "Microsoft Edge is not installed; the chat script's browser facts run where it is.");

            try
            {
                IPage page = await HarnessChatScriptBrowser_PageAsync(browser!, (method, url) => (500, "{}"));

                JsonObject jsonObject_Own = new() { ["Name"] = "own:1", ["Service"] = "Anthropic" };
                JsonObject jsonObject_DiGi = new() { ["Name"] = "digi" };

                (JsonObject Event, JsonObject Provider, string Expected)[] cases =
                [
                    (HarnessChatScriptBrowser_Event(ErrorCategory.KeyRefused), jsonObject_Own, "Anthropic refused your key. Replace it in Settings \u2192 Integrations."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.KeyRefused), jsonObject_DiGi, "DiGi's model is not available at the moment. Try again later, or choose another model."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.LimitReached), jsonObject_Own, "Your Anthropic account has reached its limit. Check it there, or choose another model."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.LimitReached), jsonObject_DiGi, "DiGi's model has reached its limit. Try again later, or choose another model."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.TooManyRequests, 20), jsonObject_Own, "Anthropic asks to wait. Try again in 20 seconds."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.TooManyRequests, 300), jsonObject_Own, "Anthropic asks to wait. Try again in 5 minutes."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.TooManyRequests, 20), jsonObject_DiGi, "DiGi's model asks to wait. Try again in 20 seconds."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.TooManyRequests, 300), jsonObject_DiGi, "DiGi's model asks to wait. Try again in 5 minutes."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.Unavailable), jsonObject_Own, "Anthropic has a problem at the moment. Try again later, or choose another model."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.UpstreamFault), jsonObject_Own, "Anthropic has a problem at the moment. Try again later, or choose another model."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.Unavailable), jsonObject_DiGi, "DiGi's model has a problem at the moment. Try again later, or choose another model."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.UpstreamFault), jsonObject_DiGi, "DiGi's model has a problem at the moment. Try again later, or choose another model."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.RequestRefused), jsonObject_Own, "Anthropic refused this request, and sending it again will not help. A shorter message, a new chat or another model may."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.RequestRefused), jsonObject_DiGi, "DiGi's model refused this request, and sending it again will not help. A shorter message, a new chat or another model may."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.ModelNotFound), jsonObject_Own, "Anthropic no longer offers this model. Choose another one in Settings \u2192 Integrations."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.ModelNotFound), jsonObject_DiGi, "DiGi's model is no longer offered. Choose another model."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.MaxTokens), jsonObject_Own, "The model's answer was incomplete. It reached the maximum length."),
                    (HarnessChatScriptBrowser_Event(ErrorCategory.MaxToolIterations), jsonObject_Own, "The model's answer was incomplete. It used all the steps it may take."),
                ];

                foreach ((JsonObject jsonObject_Event, JsonObject jsonObject_Provider, string expected) in cases)
                {
                    string actual = await page.EvaluateAsync<string>($"() => DiGiHarnessChat.errorText({jsonObject_Event.ToJsonString()}, {jsonObject_Provider.ToJsonString()})") ?? string.Empty;
                    Assert.Equal(expected, actual);
                }
            }
            finally
            {
                await browser!.DisposeAsync();
                playwright.Dispose();
            }
        }

        /// <summary>
        /// Tests that the chat widget's script offers no model whose name could hide or fake something in the list: a model name with a control character or with 201 characters gives isOffered false, one with exactly 200 characters and a normal one give true.
        /// <para>Medium test (6 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task HarnessChatScriptBrowser_IsOffered()
        {
            IPlaywright playwright = await Playwright.CreateAsync();
            IBrowser? browser = null;
            try
            {
                // The channel runs the facts on the machine's own Microsoft Edge; without it they skip below.
                browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge" });
            }
            catch (PlaywrightException)
            {
                playwright.Dispose();
            }

            Skip.If(browser is null, "Microsoft Edge is not installed; the chat script's browser facts run where it is.");

            try
            {
                IPage page = await HarnessChatScriptBrowser_PageAsync(browser!, (method, url) => (500, "{}"));

                JsonArray jsonArray =
                [
                    new JsonObject { ["Name"] = "own:1", ["Model"] = "a\u0001b" },
                    new JsonObject { ["Name"] = "own:1", ["Model"] = new string('m', 201) },
                    new JsonObject { ["Name"] = "own:1", ["Model"] = new string('m', 200) },
                    new JsonObject { ["Name"] = "own:1", ["Model"] = "model-x" },
                ];

                bool[] expected = [false, false, true, true];
                bool[] actual = await page.EvaluateAsync<bool[]>($"() => {jsonArray.ToJsonString()}.map(x => DiGiHarnessChat.isOffered(x))") ?? [];
                Assert.Equal(expected, actual);
            }
            finally
            {
                await browser!.DisposeAsync();
                playwright.Dispose();
            }
        }

        /// <summary>
        /// Tests that a model's name reaches the page only as text: a display name of &lt;b&gt;x&lt;/b&gt; is shown literally by providerText and by the widget's option and the DOM holds no b element, and an own model's name of more than 60 characters is cut to 60 code points ending in the ellipsis (one of exactly 60 is left alone, and an emoji counts as a single character).
        /// <para>Medium test (6 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task HarnessChatScriptBrowser_ProviderText()
        {
            IPlaywright playwright = await Playwright.CreateAsync();
            IBrowser? browser = null;
            try
            {
                // The channel runs the facts on the machine's own Microsoft Edge; without it they skip below.
                browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge" });
            }
            catch (PlaywrightException)
            {
                playwright.Dispose();
            }

            Skip.If(browser is null, "Microsoft Edge is not installed; the chat script's browser facts run where it is.");

            try
            {
                (int StatusCode, string Body) Stub(string method, string url)
                {
                    return (200, """{"Enabled":true,"DefaultProviderName":"digi","Providers":[{"Name":"digi","DisplayName":"<b>x</b>","Model":"model-d"}],"ThinkingVisibilities":["Full","Summary","None"]}""");
                }

                IPage page = await HarnessChatScriptBrowser_PageAsync(browser!, Stub);

                JsonArray jsonArray =
                [
                    new JsonObject { ["Name"] = "own:1", ["DisplayName"] = "X", ["Model"] = new string('m', 70) },
                    new JsonObject { ["Name"] = "own:1", ["DisplayName"] = "X", ["Model"] = string.Concat(Enumerable.Repeat("\U0001F600", 70)) },
                    new JsonObject { ["Name"] = "own:1", ["DisplayName"] = "X", ["Model"] = new string('m', 60) },
                ];

                string[] expected =
                [
                    "X \u00B7 " + new string('m', 59) + "\u2026",
                    "X \u00B7 " + string.Concat(Enumerable.Repeat("\U0001F600", 59)) + "\u2026",
                    "X \u00B7 " + new string('m', 60),
                ];

                string[] actual = await page.EvaluateAsync<string[]>($"() => {jsonArray.ToJsonString()}.map(x => DiGiHarnessChat.providerText(x))") ?? [];
                Assert.Equal(expected, actual);

                await page.EvaluateAsync<string>("() => { window.widget = DiGiHarnessChat.create(document.getElementById('chat')); return 'created'; }");
                Assert.Equal("loaded", await page.EvaluateAsync<string>("() => window.widget.loadConfiguration().then(x => x === null ? 'failed' : 'loaded')"));
                Assert.Equal("<b>x</b>", await page.EvaluateAsync<string>("""() => DiGiHarnessChat.providerText({ Name: 'digi', DisplayName: '<b>x</b>' })""") ?? string.Empty);
                Assert.Equal("<b>x</b>", await page.EvaluateAsync<string>("""() => document.querySelector('select[aria-label="Model"] option').textContent""") ?? string.Empty);
                Assert.Equal(0, await page.EvaluateAsync<int>("""() => document.querySelectorAll('b').length"""));
            }
            finally
            {
                await browser!.DisposeAsync();
                playwright.Dispose();
            }
        }

        /// <summary>
        /// Tests that a stored chat whose transcript cannot be read is not dropped: while the server answers 502 with Your models could not be read. Try again., the panel shows that reason with a Try again button and the stored chat stays, and when the server then answers 404 the chat is cleared - the log empty and the stored session removed.
        /// <para>Asserts the behaviour DiGi.GIS.WebAPI.UI#106 G1 requires of the widget; it fails while a stored chat is dropped instead of kept.</para>
        /// <para>Medium test (6 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task HarnessChatScriptBrowser_UnreadKeepsChat()
        {
            IPlaywright playwright = await Playwright.CreateAsync();
            IBrowser? browser = null;
            try
            {
                // The channel runs the facts on the machine's own Microsoft Edge; without it they skip below.
                browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge" });
            }
            catch (PlaywrightException)
            {
                playwright.Dispose();
            }

            Skip.If(browser is null, "Microsoft Edge is not installed; the chat script's browser facts run where it is.");

            try
            {
                bool gone = false;
                List<(string Method, string Url)> requests = [];

                (int StatusCode, string Body) Stub(string method, string url)
                {
                    requests.Add((method, url));
                    if (url.EndsWith("/configuration", StringComparison.Ordinal))
                    {
                        return (200, """{"Enabled":true,"DefaultProviderName":"digi","Providers":[{"Name":"digi","DisplayName":"DiGi model","Model":"model-d"}],"ThinkingVisibilities":["Full","Summary","None"]}""");
                    }

                    return gone
                        ? (404, """{"Message":"The chat has expired."}""")
                        : (502, """{"Message":"Your models could not be read. Try again."}""");
                }

                IPage page = await HarnessChatScriptBrowser_PageAsync(browser!, Stub);
                await page.EvaluateAsync<string>("() => { sessionStorage.setItem('digi.harness.session', 'session-1'); return 'set'; }");
                await page.EvaluateAsync<string>("() => { window.widget = DiGiHarnessChat.create(document.getElementById('chat')); return 'created'; }");
                Assert.Equal("loaded", await page.EvaluateAsync<string>("() => window.widget.loadConfiguration().then(x => x === null ? 'failed' : 'loaded')"));
                Assert.Equal("restored", await page.EvaluateAsync<string>("() => window.widget.restoreSession().then(() => 'restored')"));

                // The unread chat says the server's own reason and offers the retry; it is not dropped.
                Assert.Equal(1, await page.Locator(".harness-chat-error-text").CountAsync());
                Assert.Equal("Your models could not be read. Try again.", await page.Locator(".harness-chat-error-text").TextContentAsync());
                Assert.Equal(1, await page.Locator(".harness-chat-error .harness-chat-choose").CountAsync());
                Assert.Equal("Try again", await page.Locator(".harness-chat-error .harness-chat-choose").TextContentAsync());
                Assert.Equal("session-1", await page.EvaluateAsync<string>("() => sessionStorage.getItem('digi.harness.session')"));

                // A chat the server does not know any more is gone: its log and its stored session go.
                gone = true;
                Assert.Equal("restored", await page.EvaluateAsync<string>("() => window.widget.restoreSession().then(() => 'restored')"));
                Assert.Null(await page.EvaluateAsync<string>("() => sessionStorage.getItem('digi.harness.session')"));
                Assert.Equal(0, await page.Locator(".harness-chat-log .harness-chat-error").CountAsync());
                Assert.Equal(0, await page.Locator(".harness-chat-log .harness-chat-message").CountAsync());
                Assert.Equal(2, requests.Count(x => x.Url.Contains("/sessions/session-1", StringComparison.Ordinal)));
            }
            finally
            {
                await browser!.DisposeAsync();
                playwright.Dispose();
            }
        }

        /// <summary>
        /// Tests a configuration whose only model cannot be used and that names no default: the destination line is shown in error style and reads Studio workstation: This service is no longer offered, and a message sent anyway is answered with 409 and that reason, which the panel shows while no endpoint besides the configuration and the session routes is called (no DiGi model request).
        /// <para>Asserts the behaviour DiGi.GIS.WebAPI.UI#106 G2 requires of the widget; it fails while the destination line stays hidden.</para>
        /// <para>Medium test (6 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task HarnessChatScriptBrowser_UnusableDefault()
        {
            IPlaywright playwright = await Playwright.CreateAsync();
            IBrowser? browser = null;
            try
            {
                // The channel runs the facts on the machine's own Microsoft Edge; without it they skip below.
                browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge" });
            }
            catch (PlaywrightException)
            {
                playwright.Dispose();
            }

            Skip.If(browser is null, "Microsoft Edge is not installed; the chat script's browser facts run where it is.");

            try
            {
                List<(string Method, string Url)> requests = [];

                (int StatusCode, string Body) Stub(string method, string url)
                {
                    requests.Add((method, url));
                    return url.EndsWith("/configuration", StringComparison.Ordinal)
                        ? (200, """{"Enabled":true,"DefaultProviderName":null,"Providers":[{"Name":"own:1","DisplayName":"Studio workstation","Model":"m","Service":"Ollama","Unusable":"This service is no longer offered"}],"ThinkingVisibilities":["Full","Summary","None"]}""")
                        : (409, """{"Message":"This service is no longer offered","Reason":"ServiceRemoved"}""");
                }

                IPage page = await HarnessChatScriptBrowser_PageAsync(browser!, Stub);
                await page.EvaluateAsync<string>("() => { window.widget = DiGiHarnessChat.create(document.getElementById('chat')); return 'created'; }");
                Assert.Equal("loaded", await page.EvaluateAsync<string>("() => window.widget.loadConfiguration().then(x => x === null ? 'failed' : 'loaded')"));

                ILocator locator_Destination = page.Locator(".harness-chat-destination");
                Assert.True(await locator_Destination.IsVisibleAsync());
                Assert.Contains("harness-chat-destination-error", await locator_Destination.GetAttributeAsync("class") ?? string.Empty);
                Assert.Equal("Studio workstation: This service is no longer offered", await locator_Destination.TextContentAsync());

                await page.FillAsync(".harness-chat-input", "Hello");
                await page.ClickAsync(".harness-chat-send");
                await page.WaitForSelectorAsync(".harness-chat-error-text", new PageWaitForSelectorOptions { Timeout = 15000 });
                Assert.Equal("This service is no longer offered", await page.Locator(".harness-chat-error-text").TextContentAsync());

                Assert.Contains(requests, x => x.Method == "POST" && x.Url.EndsWith("/sessions", StringComparison.Ordinal));
                Assert.All(requests, x => Assert.True(x.Url.EndsWith("/configuration", StringComparison.Ordinal) || x.Url.EndsWith("/sessions", StringComparison.Ordinal), x.Url));
            }
            finally
            {
                await browser!.DisposeAsync();
                playwright.Dispose();
            }
        }

        /// <summary>
        /// Opens a page on a stub host that serves the real <c>harness-chat-core.js</c> from the repository and answers every <c>harness/harnesschat</c> request with <paramref name="stub"/>, which is given the method and address and answers the status and JSON body.
        /// </summary>
        private static async Task<IPage> HarnessChatScriptBrowser_PageAsync(IBrowser browser, Func<string, string, (int StatusCode, string Body)> stub)
        {
            // The script under test is read from the repository, as a host's build target copies it into wwwroot.
            // The test output is DiGi.Test/bin/<project>, three folders below the workspace.
            string path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Harness.WebAPI", "DiGi.Harness.WebAPI", "wwwroot", "js", "harness-chat-core.js");
            string script = File.ReadAllText(path);

            IPage page = await browser.NewPageAsync();
            await page.RouteAsync("**/harness/harnesschat/**", async route =>
            {
                (int statusCode, string body) = stub(route.Request.Method, route.Request.Url);
                await route.FulfillAsync(new RouteFulfillOptions { Status = statusCode, ContentType = "application/json", Body = body });
            });
            await page.RouteAsync("**/js/harness-chat-core.js", route => route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/javascript", Body = script }));
            await page.RouteAsync("https://digi.test/", route => route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                ContentType = "text/html",
                Body = """
                    <!DOCTYPE html>
                    <html><head><meta charset="utf-8"><title>Harness chat</title></head>
                    <body><div id="chat"></div><script src="/js/harness-chat-core.js"></script></body></html>
                    """,
            }));
            await page.GotoAsync("https://digi.test/");
            return page;
        }

        /// <summary>
        /// Builds one ErrorEvent as the event stream carries it, with the service's own words that the panel must not show.
        /// </summary>
        private static JsonObject HarnessChatScriptBrowser_Event(ErrorCategory errorCategory, int? retryAfterSeconds = null)
        {
            JsonObject jsonObject = new() { ["ErrorCategory"] = (int)errorCategory, ["Message"] = "The service's own words." };
            if (retryAfterSeconds.HasValue)
            {
                jsonObject["RetryAfterSeconds"] = retryAfterSeconds.Value;
            }

            return jsonObject;
        }
    }
}
