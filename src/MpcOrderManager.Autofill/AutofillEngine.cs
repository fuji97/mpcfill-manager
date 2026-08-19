using System.Security.Cryptography;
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
    private sealed record PreparedImage(string Id, string Name, string Path, IReadOnlyList<int> Slots);

    public async Task<AutofillRunResult> RunAsync(MpcOrder order, AutofillOptions options,
        IAutofillImageSource imageSource, IProgress<AutofillProgress>? progress,
        IAutofillInteraction interaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(imageSource);
        ArgumentNullException.ThrowIfNull(interaction);
        Validate(order, options);

        var projects = Split(order, options.ProjectSizes);
        var completed = 0;
        try
        {
            for (var i = 0; i < projects.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RunProjectAsync(projects[i], options, imageSource, progress, interaction, i, projects.Count, cancellationToken)
                    .ConfigureAwait(false);
                completed++;
                if (i + 1 < projects.Count)
                    await interaction.WaitForUserAsync("Next project", "Add the reviewed project to your cart if desired, then continue to prepare the next project.", cancellationToken).ConfigureAwait(false);
            }
            Report(progress, AutofillPhase.Finished, completed, projects.Count, message: "Automation finished at the review page. The browser remains open.");
            return new(true, false, completed);
        }
        catch (OperationCanceledException)
        {
            Report(progress, AutofillPhase.Cancelled, completed, projects.Count, message: "Automation cancelled. The browser was left open for recovery.");
            return new(false, true, completed);
        }
        catch (Exception ex)
        {
            Report(progress, AutofillPhase.Failed, completed, projects.Count, message: ex.Message);
            return new(false, false, completed, ex.Message);
        }
    }

    private static async Task RunProjectAsync(MpcOrder order, AutofillOptions options, IAutofillImageSource source,
        IProgress<AutofillProgress>? progress, IAutofillInteraction interaction, int index, int count, CancellationToken token)
    {
        var images = await PrepareAsync(order, source, progress, index, count, token).ConfigureAwait(false);
        var target = TargetSites.For(options.TargetSite);
        using var driver = CreateDriver(options);
        driver.Manage().Timeouts().ImplicitWait = TimeSpan.FromSeconds(5);
        Report(progress, AutofillPhase.StartingBrowser, index, count, 0, images.Count, message: "Opening printing site…");

        if (options.AutoSaveThreshold is not null || options.Fulfilment != AutofillFulfilment.NewProject)
            await AuthenticateAsync(driver, target, interaction, progress, index, count, token).ConfigureAwait(false);

        if (options.Fulfilment == AutofillFulfilment.NewProject)
            await DefineNewProjectAsync(driver, target, order, progress, index, count, token).ConfigureAwait(false);
        else
            await ContinueProjectAsync(driver, target, order, options.Fulfilment, interaction, progress, index, count, token).ConfigureAwait(false);

        var fronts = images.Where(x => x.Id.StartsWith("front:", StringComparison.Ordinal)).ToList();
        await UploadFaceAsync(driver, fronts, AutofillPhase.UploadingFronts, order, options, progress, interaction, index, count, token).ConfigureAwait(false);
        await PageToBacksAsync(driver, order, token).ConfigureAwait(false);
        var backs = images.Where(x => x.Id.StartsWith("back:", StringComparison.Ordinal)).ToList();
        await UploadFaceAsync(driver, backs, AutofillPhase.UploadingBacks, order, options, progress, interaction, index, count, token).ConfigureAwait(false);
        NextStep(driver); NextStep(driver);
        Report(progress, AutofillPhase.Reviewing, index, count, images.Count, images.Count, order.Quantity * 2, order.Quantity * 2,
            message: "Cards populated. Review the project in the browser; cart and checkout are never automated.");
    }

    private static async Task<List<PreparedImage>> PrepareAsync(MpcOrder order, IAutofillImageSource source,
        IProgress<AutofillProgress>? progress, int index, int count, CancellationToken token)
    {
        var requests = new Dictionary<string, (CardSlot? Slot, string Id, string? Name, List<int> Slots)>(StringComparer.Ordinal);
        for (var slot = 0; slot < order.Slots.Count; slot++)
        {
            var card = order.Slots[slot];
            Add("front:" + (card.HasCustomFrontImage ? card.CustomFrontImagePath : card.FrontId), card, card.FrontId, card.FrontName, slot);
            var backId = card.BackId ?? order.CardbackId;
            var backName = card.BackName ?? order.CardbackName;
            if (!string.IsNullOrWhiteSpace(backId)) Add("back:" + (card.BackId is null && order.HasCustomCardback ? order.CustomCardbackImagePath : backId),
                card.BackId is null && order.HasCustomCardback ? null : card, backId!, backName, slot);
        }
        var result = new List<PreparedImage>();
        var done = 0;
        foreach (var item in requests)
        {
            token.ThrowIfCancellationRequested();
            var value = item.Value;
            Report(progress, AutofillPhase.PreparingImages, index, count, done, requests.Count, message: $"Preparing {value.Name ?? value.Id}…");
            var path = await source.ResolveAsync(value.Slot, order, value.Id, value.Name, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new InvalidOperationException($"Could not prepare image '{value.Name ?? value.Id}'.");
            result.Add(new(item.Key, value.Name ?? value.Id, path, value.Slots));
            done++;
        }
        Report(progress, AutofillPhase.PreparingImages, index, count, done, requests.Count, message: "Images prepared.");
        return result;

        void Add(string key, CardSlot? slot, string id, string? name, int slotIndex)
        {
            if (!requests.TryGetValue(key, out var request))
            {
                request = (slot, id, name, []);
                requests[key] = request;
            }
            request.Slots.Add(slotIndex);
        }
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
    private static IWebDriver CreateEdge(string? binary) { var o = new EdgeOptions(); o.AddAdditionalOption("detach", true); if (binary is not null) o.BinaryLocation = binary; return new EdgeDriver(o); }
    private static IWebDriver CreateChrome(string? binary) { var o = new ChromeOptions(); o.AddAdditionalOption("detach", true); if (binary is not null) o.BinaryLocation = binary; return new ChromeDriver(o); }

    private static async Task AuthenticateAsync(IWebDriver driver, TargetSiteDefinition target, IAutofillInteraction interaction,
        IProgress<AutofillProgress>? progress, int index, int count, CancellationToken token)
    {
        driver.Navigate().GoToUrl(target.StartingUrl);
        if (driver.FindElements(By.XPath($"//a[@href='{target.Url("logout.aspx")}']")).Count == 1) return;
        driver.Navigate().GoToUrl(target.LoginUrl);
        Report(progress, AutofillPhase.AwaitingSignIn, index, count, message: "Sign in in the browser, then continue here.");
        await interaction.WaitForUserAsync("Sign in required", "Sign in to the printing site in the browser. Return here after the account page has loaded.", token).ConfigureAwait(false);
    }

    private static async Task DefineNewProjectAsync(IWebDriver driver, TargetSiteDefinition target, MpcOrder order,
        IProgress<AutofillProgress>? progress, int index, int count, CancellationToken token)
    {
        driver.Navigate().GoToUrl(target.StartingUrl);
        Report(progress, AutofillPhase.DefiningProject, index, count, message: "Configuring card stock and quantity…");
        var stock = CanonicalStock(order.Details.Stock);
        if (!target.CardstockNames.TryGetValue(stock, out var siteStock)) throw new InvalidOperationException($"{stock} is not supported by this target site.");
        new SelectElement(driver.FindElement(By.Id("dro_paper_type"))).SelectByText(siteStock);
        SelectSmallestBracket(driver, "dro_choosesize", order.Quantity);
        if (order.Details.Foil && target.SupportsFoil) new SelectElement(driver.FindElement(By.Id("dro_product_effect"))).SelectByValue("EF_055");
        ((IJavaScriptExecutor)driver).ExecuteScript("doPersonalize('products/pro_item_process_flow.aspx');");
        await Task.Delay(1000, token).ConfigureAwait(false);
        driver.SwitchTo().Frame("sysifm_loginFrame");
        var quantity = driver.FindElement(By.Id("txt_card_number")); quantity.Clear(); quantity.SendKeys(order.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ((IJavaScriptExecutor)driver).ExecuteScript("setMode('ImageText', 0);");
        driver.SwitchTo().DefaultContent();
    }

    private static async Task ContinueProjectAsync(IWebDriver driver, TargetSiteDefinition target, MpcOrder order, AutofillFulfilment fulfilment,
        IAutofillInteraction interaction, IProgress<AutofillProgress>? progress, int index, int count, CancellationToken token)
    {
        driver.Navigate().GoToUrl(target.SavedProjectsUrl);
        Report(progress, AutofillPhase.AwaitingExistingProject, index, count, message: "Select ‘Continue to edit’ for the saved project in the browser.");
        await interaction.WaitForUserAsync("Select existing project", "Open the saved project in the browser and wait for its editor to load, then continue here.", token).ConfigureAwait(false);
        var ssid = new Uri(driver.Url).Query.Split("ssid=", StringSplitOptions.None).Skip(1).FirstOrDefault()?.Split('&')[0];
        if (string.IsNullOrWhiteSpace(ssid)) throw new InvalidOperationException("The selected page was not a printing-site project editor.");
        ((IJavaScriptExecutor)driver).ExecuteScript($"oTrackerBar.setFlow('{target.InsertFrontsUrl}?ssid={ssid}');");
        await Task.Delay(1000, token).ConfigureAwait(false);
        Report(progress, AutofillPhase.DefiningProject, index, count, message: fulfilment == AutofillFulfilment.AppendToProject ? "Appending cards to project…" : "Updating existing project…");
    }

    private static async Task UploadFaceAsync(IWebDriver driver, IReadOnlyList<PreparedImage> images, AutofillPhase phase,
        MpcOrder order, AutofillOptions options, IProgress<AutofillProgress>? progress, IAutofillInteraction interaction, int index, int count, CancellationToken token)
    {
        for (var i = 0; i < images.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var image = images[i];
            var placed = 0;
            while (true)
            {
                try
                {
                    Report(progress, phase, index, count, i, images.Count, message: $"Uploading {image.Name}…");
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
                    break;
                }
            }
            Report(progress, phase, index, count, i + 1, images.Count, i + 1, images.Count, placed, order.Quantity,
                $"Processed {image.Name}.");
        }
    }

    private static async Task PageToBacksAsync(IWebDriver driver, MpcOrder order, CancellationToken token)
    {
        NextStep(driver); await Task.Delay(750, token).ConfigureAwait(false); NextStep(driver); await Task.Delay(750, token).ConfigureAwait(false);
        ((IJavaScriptExecutor)driver).ExecuteScript($"setMode('ImageText', {(order.Slots.Select(s => s.BackId).Distinct().Count() <= 1 ? 1 : 0)});");
    }
    private static void NextStep(IWebDriver driver) => ((IJavaScriptExecutor)driver).ExecuteScript("oDesign.setNextStep();");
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
    private static void SelectSmallestBracket(IWebDriver driver, string id, int quantity)
    {
        var select = new SelectElement(driver.FindElement(By.Id(id)));
        var bracket = select.Options.Select(x => int.TryParse(x.GetAttribute("value"), out var v) ? v : 0).Where(v => v >= quantity).DefaultIfEmpty().Min();
        if (bracket == 0) throw new InvalidOperationException($"No available project bracket can contain {quantity} cards.");
        select.SelectByValue(bracket.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    private static void Validate(MpcOrder order, AutofillOptions options)
    {
        if (order.Quantity == 0) throw new InvalidOperationException("There are no cards to autofill.");
        if (string.IsNullOrWhiteSpace(order.CardbackId)) throw new InvalidOperationException("A global card back is required.");
        options.ImagePostProcessing?.Validate(); options.PdfExport?.Validate();
    }
    private static List<MpcOrder> Split(MpcOrder order, IReadOnlyList<int>? sizes)
    {
        if (order.Quantity <= BracketCalculator.ProjectMaxSize) return [order];
        sizes ??= Enumerable.Repeat(BracketCalculator.ProjectMaxSize, order.Quantity / BracketCalculator.ProjectMaxSize)
            .Append(order.Quantity % BracketCalculator.ProjectMaxSize).Where(x => x > 0).ToArray();
        if (sizes.Any(x => x < 1 || x > BracketCalculator.ProjectMaxSize) || sizes.Sum() != order.Quantity) throw new InvalidOperationException("Project sizes must be between 1 and 612 and sum to the order quantity.");
        var result = new List<MpcOrder>(); var offset = 0;
        foreach (var size in sizes) { var copy = new MpcOrder { CardbackId = order.CardbackId, CustomCardbackImagePath = order.CustomCardbackImagePath, CardbackName = order.CardbackName, CardbackQuery = order.CardbackQuery, Details = new OrderDetails { Stock = order.Details.Stock, Foil = order.Details.Foil } }; copy.Slots.AddRange(order.Slots.Skip(offset).Take(size).Select(x => x.Clone())); result.Add(copy); offset += size; }
        return result;
    }
    private static string CanonicalStock(string stock) => stock.StartsWith("(S27)", StringComparison.Ordinal) ? "(S27) Smooth" : stock.StartsWith("(M31)", StringComparison.Ordinal) ? "(M31) Linen" : stock;
    private static void Report(IProgress<AutofillProgress>? sink, AutofillPhase phase, int project, int count, int downloaded = 0, int downloadTotal = 0, int uploaded = 0, int uploadTotal = 0, int placed = 0, int placeTotal = 0, string message = "") => sink?.Report(new(phase, project + 1, count, downloaded, downloadTotal, uploaded, uploadTotal, placed, placeTotal, message));
}
