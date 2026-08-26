using System.Security.Cryptography;
using System.Collections.Concurrent;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Edge;
using OpenQA.Selenium.Support.UI;
using MpcOrderManager.Models;
using MpcOrderManager.Services;

namespace MpcOrderManager.Autofill;

/// <summary>
/// Browser automation for the MPC editor. It intentionally stops at the review page and never
/// invokes cart, checkout, or payment actions.
/// </summary>
public sealed class AutofillEngine : IAutofillEngine
{
    // An Autofill run deliberately hands the live editor to the user. Keeping the driver rooted
    // prevents Dispose/finalization from closing that browser while the app is still running;
    // Chromium's detach option keeps it open when the CLI process itself exits.
    private static readonly ConcurrentBag<IWebDriver> RetainedDrivers = [];

    public async Task<AutofillRunResult> RunAsync(MpcOrder order, AutofillOptions options,
        IAutofillImageSource imageSource, IProgress<AutofillProgress>? progress,
        IAutofillInteraction interaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(imageSource);
        ArgumentNullException.ThrowIfNull(interaction);
        var projects = AutofillPreflight.Build(order, options);
        var completed = 0;
        AutofillProgressTracker? tracker = null;
        try
        {
            for (var i = 0; i < projects.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var project = projects[i];
                tracker = new AutofillProgressTracker(
                    progress, project.ProjectIndex, project.ProjectCount,
                    project.ImageRequests.Count, project.Order.Quantity * 2);
                await RunProjectAsync(project, options, imageSource, tracker, interaction, cancellationToken)
                    .ConfigureAwait(false);
                completed++;
                if (i + 1 < projects.Count)
                {
                    tracker.Overall(AutofillPhase.Reviewing,
                        "Review this project, then continue to prepare the next project.");
                    await interaction.WaitForUserAsync("Next project", "Add the reviewed project to your cart if desired, then continue to prepare the next project.", cancellationToken).ConfigureAwait(false);
                }
            }
            tracker?.Terminal(AutofillPhase.Finished,
                "Automation finished at the review page. The browser remains open.");
            return new(true, false, completed);
        }
        catch (OperationCanceledException)
        {
            tracker?.Terminal(AutofillPhase.Cancelled,
                "Automation cancelled. The browser was left open for recovery.");
            return new(false, true, completed);
        }
        catch (Exception ex)
        {
            tracker?.Terminal(AutofillPhase.Failed, ex.Message);
            return new(false, false, completed, ex.Message);
        }
    }

    private static async Task RunProjectAsync(AutofillProjectPlan plan, AutofillOptions options, IAutofillImageSource source,
        AutofillProgressTracker progress, IAutofillInteraction interaction, CancellationToken token)
    {
        var order = plan.Order;
        await using var pipeline = new AutofillImagePipeline(
            plan, source, options.ImagePostProcessing, progress, token);
        var target = TargetSites.For(options.TargetSite);
        progress.Overall(AutofillPhase.StartingBrowser, "Opening printing site…");
        var driver = CreateDriver(options);
        RetainedDrivers.Add(driver);
        driver.Manage().Timeouts().ImplicitWait = TimeSpan.FromSeconds(5);
        driver.Manage().Timeouts().PageLoad = TimeSpan.FromSeconds(45);

        if (options.AutoSaveThreshold is not null || options.Fulfilment != AutofillFulfilment.NewProject)
            await AuthenticateAsync(driver, target, interaction, progress, token).ConfigureAwait(false);

        if (options.Fulfilment == AutofillFulfilment.NewProject)
            await DefineNewProjectAsync(driver, target, order, progress, token).ConfigureAwait(false);
        else
            await ContinueProjectAsync(driver, target, order, options.Fulfilment, interaction, progress, token).ConfigureAwait(false);

        var fronts = plan.ImageRequests.Where(x => x.Key.StartsWith("front:", StringComparison.Ordinal)).ToList();
        await UploadFaceAsync(driver, fronts, pipeline, AutofillPhase.UploadingFronts,
            progress, interaction, token).ConfigureAwait(false);
        PageToBacks(driver, order, token);
        var backs = plan.ImageRequests.Where(x => x.Key.StartsWith("back:", StringComparison.Ordinal)).ToList();
        await UploadFaceAsync(driver, backs, pipeline, AutofillPhase.UploadingBacks,
            progress, interaction, token).ConfigureAwait(false);
        NextStepAndWait(driver, token);
        NextStepAndWait(driver, token);
        progress.Overall(AutofillPhase.Reviewing,
            "Cards populated. Review the project in the browser; cart and checkout are never automated.");
    }

    private static IWebDriver CreateDriver(AutofillOptions options)
    {
        var binary = options.BrowserBinaryPath;
        if (!string.IsNullOrWhiteSpace(binary) && !File.Exists(binary)) throw new FileNotFoundException("Browser executable not found.", binary);
        return options.Browser switch
        {
            AutofillBrowser.Edge => CreateEdge(binary),
            AutofillBrowser.Chrome or AutofillBrowser.Brave => CreateChrome(binary),
            _ => throw new ArgumentOutOfRangeException()
        };
    }
    private static IWebDriver CreateEdge(string? binary) { var o = new EdgeOptions { LeaveBrowserRunning = true }; if (binary is not null) o.BinaryLocation = binary; return new EdgeDriver(o); }
    private static IWebDriver CreateChrome(string? binary) { var o = new ChromeOptions { LeaveBrowserRunning = true }; if (binary is not null) o.BinaryLocation = binary; return new ChromeDriver(o); }

    private static async Task AuthenticateAsync(IWebDriver driver, TargetSiteDefinition target, IAutofillInteraction interaction,
        AutofillProgressTracker progress, CancellationToken token)
    {
        driver.Navigate().GoToUrl(target.StartingUrl);
        if (driver.FindElements(By.XPath($"//a[@href='{target.Url("logout.aspx")}']")).Count == 1) return;
        driver.Navigate().GoToUrl(target.LoginUrl);
        progress.Overall(AutofillPhase.AwaitingSignIn, "Sign in in the browser, then continue here.");
        await interaction.WaitForUserAsync("Sign in required", "Sign in to the printing site in the browser. Return here after the account page has loaded.", token).ConfigureAwait(false);
    }

    private static Task DefineNewProjectAsync(IWebDriver driver, TargetSiteDefinition target, MpcOrder order,
        AutofillProgressTracker progress, CancellationToken token)
    {
        driver.Navigate().GoToUrl(target.StartingUrl);
        progress.Overall(AutofillPhase.DefiningProject, "Configuring card stock and quantity…");
        var stock = CanonicalStock(order.Details.Stock);
        if (!target.CardstockNames.TryGetValue(stock, out var siteStock)) throw new InvalidOperationException($"{stock} is not supported by this target site.");
        new SelectElement(driver.FindElement(By.Id("dro_paper_type"))).SelectByText(siteStock);
        SelectSmallestBracket(driver, "dro_choosesize", order.Quantity);
        if (order.Details.Foil && target.SupportsFoil) new SelectElement(driver.FindElement(By.Id("dro_product_effect"))).SelectByValue("EF_055");
        ((IJavaScriptExecutor)driver).ExecuteScript(
            "doPersonalize(arguments[0]);",
            target.PersonalizeUrl);
        WaitForFrameAndSwitch(driver, "sysifm_loginFrame", token);
        var quantity = WaitForElement(driver, By.Id("txt_card_number"), token);
        quantity.Clear();
        quantity.SendKeys(order.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ((IJavaScriptExecutor)driver).ExecuteScript("setMode('ImageText', 0);");
        driver.SwitchTo().DefaultContent();
        WaitForFrameToClose(driver, "sysifm_loginFrame", token);
        return Task.CompletedTask;
    }

    private static async Task ContinueProjectAsync(IWebDriver driver, TargetSiteDefinition target, MpcOrder order, AutofillFulfilment fulfilment,
        IAutofillInteraction interaction, AutofillProgressTracker progress, CancellationToken token)
    {
        driver.Navigate().GoToUrl(target.SavedProjectsUrl);
        progress.Overall(AutofillPhase.AwaitingExistingProject, "Select ‘Continue to edit’ for the saved project in the browser.");
        await interaction.WaitForUserAsync("Select existing project", "Open the saved project in the browser and wait for its editor to load, then continue here.", token).ConfigureAwait(false);
        var ssid = new Uri(driver.Url).Query.Split("ssid=", StringSplitOptions.None).Skip(1).FirstOrDefault()?.Split('&')[0];
        if (string.IsNullOrWhiteSpace(ssid)) throw new InvalidOperationException("The selected page was not a printing-site project editor.");
        ((IJavaScriptExecutor)driver).ExecuteScript($"oTrackerBar.setFlow('{target.InsertFrontsUrl}?ssid={ssid}');");
        await Task.Delay(1000, token).ConfigureAwait(false);
        progress.Overall(AutofillPhase.DefiningProject,
            fulfilment == AutofillFulfilment.AppendToProject ? "Appending cards to project…" : "Updating existing project…");
    }

    private static async Task UploadFaceAsync(IWebDriver driver, IReadOnlyList<AutofillImageRequest> requests,
        AutofillImagePipeline pipeline, AutofillPhase phase, AutofillProgressTracker progress,
        IAutofillInteraction interaction, CancellationToken token)
    {
        progress.StartUpload(phase,
            phase == AutofillPhase.UploadingFronts ? "Uploading card fronts to MPC…" : "Uploading card backs to MPC…");
        foreach (var request in requests)
        {
            token.ThrowIfCancellationRequested();
            progress.WaitingToUpload(request.Name ?? request.Id);
            var image = await pipeline.GetAsync(request).ConfigureAwait(false);
            var placed = 0;
            var skipped = false;
            while (true)
            {
                try
                {
                    progress.Uploading(image.Name);
                    driver.FindElement(By.Id("uploadId")).SendKeys(image.Path);
                    await WaitForUploadAsync(driver, token).ConfigureAwait(false);
                    var pid = Convert.ToHexString(SHA1.HashData(await File.ReadAllBytesAsync(image.Path, token).ConfigureAwait(false)));
                    foreach (var slot in image.Slots)
                    {
                        var element = $"PageLayout.prototype.getElement3('dnImg', '{slot}')";
                        ((IJavaScriptExecutor)driver).ExecuteScript($"PageLayout.prototype.applyDragPhoto({element}, 0, '{pid}')");
                        placed++;
                    }
                    break;
                }
                catch (Exception ex) when (ex is WebDriverException or IOException)
                {
                    var action = await interaction.ResolveFailureAsync("Image upload failed", $"{image.Name}: {ex.Message}", token).ConfigureAwait(false);
                    if (action == AutofillFailureAction.Retry) continue;
                    if (action == AutofillFailureAction.Stop) throw;
                    skipped = true;
                    break;
                }
            }
            if (skipped)
                progress.UploadSkipped(image.Name);
            else
                progress.Uploaded(image.Name, placed);
        }
    }

    private static void PageToBacks(IWebDriver driver, MpcOrder order, CancellationToken token)
    {
        NextStepAndWait(driver, token);
        NextStepAndWait(driver, token);
        ((IJavaScriptExecutor)driver).ExecuteScript("""
            try {
                oDesign.layout.readyDesignCount();
            } catch (error) {
                // The current MPC page can throw from its save hook after showing the mode
                // popup. If it failed before rendering, invoke the popup renderer directly.
                try { oDesign.layout.renderDesignCount(); } catch (_) { }
            }
            """);
        WaitForFrameAndSwitch(driver, "sysifm_loginFrame", token);
        WaitForJavaScriptFunction(driver, "setMode", token);
        var distinctBacks = order.Slots.Select(s =>
            s.CustomBackImagePath ?? s.BackId
            ?? order.CustomCardbackImagePath ?? order.CardbackId).Distinct(StringComparer.Ordinal).Count();
        ((IJavaScriptExecutor)driver).ExecuteScript($"setMode('ImageText', {(distinctBacks <= 1 ? 1 : 0)});");
        driver.SwitchTo().DefaultContent();
        WaitForFrameToClose(driver, "sysifm_loginFrame", token);
    }
    private static void NextStep(IWebDriver driver) => ((IJavaScriptExecutor)driver).ExecuteScript("oDesign.setNextStep();");
    private static void NextStepAndWait(IWebDriver driver, CancellationToken token)
    {
        WaitForEditorReady(driver, token);
        var previousUrl = driver.Url;
        NextStep(driver);
        var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(45))
        {
            Message = $"The printing site did not advance from {previousUrl}."
        };
        wait.IgnoreExceptionTypes(typeof(StaleElementReferenceException), typeof(WebDriverException));
        wait.Until(d =>
            !string.Equals(d.Url, previousUrl, StringComparison.Ordinal)
            && string.Equals(
                ((IJavaScriptExecutor)d).ExecuteScript("return document.readyState") as string,
                "complete",
                StringComparison.Ordinal), token);
    }
    private static void WaitForEditorReady(IWebDriver driver, CancellationToken token)
    {
        var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(120))
        {
            Message = "The printing-site editor did not finish saving the populated card faces."
        };
        wait.IgnoreExceptionTypes(typeof(StaleElementReferenceException), typeof(WebDriverException));
        wait.Until(d => ((IJavaScriptExecutor)d).ExecuteScript("""
            return typeof oDesign !== 'undefined'
                && typeof oDesign.setNextStep === 'function'
                && (!oDesign.layout
                    || (typeof oDesign.layout.checkAllowDo === 'function'
                        && oDesign.layout.checkAllowDo()
                        && typeof oDesign.layout.getEmptyDesigns === 'function'
                        && oDesign.layout.getEmptyDesigns().length === 0))
                && (typeof oLayer === 'undefined' || oLayer.LoadStatus !== 'Loading')
                && (typeof oDesignImage === 'undefined' || oDesignImage.UploadStatus !== 'Uploading');
            """) is true, token);
    }
    private static async Task WaitForUploadAsync(IWebDriver driver, CancellationToken token)
    {
        for (var i = 0; i < 120; i++)
        {
            token.ThrowIfCancellationRequested();
            if (((IJavaScriptExecutor)driver).ExecuteScript("return oDesignImage.UploadStatus == 'Uploading'") is not bool uploading || !uploading) return;
            await Task.Delay(500, token).ConfigureAwait(false);
        }
        throw new TimeoutException("The printing site did not finish uploading the image.");
    }
    private static IWebElement WaitForElement(IWebDriver driver, By by, CancellationToken token)
    {
        var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(45))
        {
            Message = $"The printing site did not expose {by} before the editor timeout."
        };
        wait.IgnoreExceptionTypes(typeof(NoSuchElementException), typeof(StaleElementReferenceException));
        return wait.Until(d => d.FindElement(by), token);
    }
    private static void WaitForFrameAndSwitch(IWebDriver driver, string frameName, CancellationToken token)
    {
        var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(45))
        {
            Message = $"The printing site did not expose editor frame '{frameName}' before the timeout."
        };
        wait.IgnoreExceptionTypes(typeof(NoSuchFrameException), typeof(NoSuchElementException), typeof(StaleElementReferenceException));
        wait.Until(d =>
        {
            foreach (var handle in d.WindowHandles)
            {
                d.SwitchTo().Window(handle);
                d.SwitchTo().DefaultContent();
                var frame = d.FindElements(By.TagName("iframe")).FirstOrDefault(candidate =>
                    string.Equals(candidate.GetAttribute("name"), frameName, StringComparison.Ordinal)
                    || string.Equals(candidate.GetAttribute("id"), frameName, StringComparison.Ordinal));
                if (frame is null) continue;
                d.SwitchTo().Frame(frame);
                return true;
            }
            return false;
        }, token);
    }
    private static void WaitForJavaScriptFunction(IWebDriver driver, string functionName, CancellationToken token)
    {
        var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(45))
        {
            Message = $"The printing-site editor did not expose JavaScript function '{functionName}'."
        };
        wait.IgnoreExceptionTypes(typeof(WebDriverException));
        wait.Until(d => string.Equals(
            ((IJavaScriptExecutor)d).ExecuteScript($"return typeof {functionName}") as string,
            "function",
            StringComparison.Ordinal), token);
    }
    private static void WaitForFrameToClose(IWebDriver driver, string frameName, CancellationToken token)
    {
        var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(45))
        {
            Message = $"The printing-site editor did not finish applying mode selection in frame '{frameName}'."
        };
        wait.IgnoreExceptionTypes(typeof(StaleElementReferenceException), typeof(WebDriverException));
        wait.Until(d => d.FindElements(By.TagName("iframe")).All(frame =>
            !(string.Equals(frame.GetAttribute("name"), frameName, StringComparison.Ordinal)
              || string.Equals(frame.GetAttribute("id"), frameName, StringComparison.Ordinal))
            || !frame.Displayed), token);
    }
    private static void SelectSmallestBracket(IWebDriver driver, string id, int quantity)
    {
        var select = new SelectElement(driver.FindElement(By.Id(id)));
        var bracket = select.Options.Select(x => int.TryParse(x.GetAttribute("value"), out var v) ? v : 0).Where(v => v >= quantity).DefaultIfEmpty().Min();
        if (bracket == 0) throw new InvalidOperationException($"No available project bracket can contain {quantity} cards.");
        select.SelectByValue(bracket.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    private static string CanonicalStock(string stock) => stock.StartsWith("(S27)", StringComparison.Ordinal) ? "(S27) Smooth" : stock.StartsWith("(M31)", StringComparison.Ordinal) ? "(M31) Linen" : stock;
}
