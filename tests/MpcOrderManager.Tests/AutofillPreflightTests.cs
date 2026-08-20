using MpcOrderManager.Autofill;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class AutofillPreflightTests
{
    [SkippableFact]
    public void SuppliedOrder_IsReadyForAutofillWithoutLaunchingABrowser()
    {
        var path = Environment.GetEnvironmentVariable("MPCFILL_AUTOFILL_TEST_ORDER");
        Skip.If(string.IsNullOrWhiteSpace(path) || !File.Exists(path),
            "Set MPCFILL_AUTOFILL_TEST_ORDER to an order.xml file to test it.");

        var loaded = OrderXmlSerializer.LoadSkippingInvalidSlots(path);
        var order = loaded.Order;
        var plan = Assert.Single(AutofillPreflight.Build(order, new AutofillOptions()));

        Assert.Equal(order.Quantity, plan.Order.Quantity);
        Assert.Equal(1, plan.ProjectIndex);
        Assert.All(plan.ImageRequests, request => Assert.NotEmpty(request.Slots));
        Assert.All(Enumerable.Range(0, order.Quantity), slot =>
            Assert.Contains(plan.ImageRequests, request => request.Slots.Contains(slot)));
    }

    [Fact]
    public void Build_SplitsLargeOrdersAndKeepsEveryPhysicalSlot()
    {
        var order = new MpcOrderManager.Models.MpcOrder { CardbackId = "back" };
        for (var i = 0; i < 613; i++)
            order.Slots.Add(new() { FrontId = "front-" + i, FrontName = "Front " + i });

        var plans = AutofillPreflight.Build(order, new AutofillOptions());

        Assert.Equal([612, 1], plans.Select(plan => plan.Order.Quantity));
        Assert.Equal(613, plans.Sum(plan => plan.Order.Quantity));
    }

    [Fact]
    public void LoadSkippingInvalidSlots_CompactsFrontsAndDropsOrphanedBacks()
    {
        const string xml = """
            <order>
              <details><quantity>3</quantity></details>
              <fronts>
                <card><id>one</id><slots>0</slots></card>
                <card><id>three</id><slots>2</slots></card>
              </fronts>
              <backs><card><id>orphan</id><slots>1</slots></card></backs>
              <cardback>back</cardback>
            </order>
            """;

        var loaded = OrderXmlSerializer.ParseSkippingInvalidSlots(System.Xml.Linq.XDocument.Parse(xml), "test");

        Assert.Equal(2, loaded.Order.Quantity);
        Assert.Equal(["one", "three"], loaded.Order.Slots.Select(slot => slot.FrontId));
        Assert.Equal(2, loaded.SkippedSlotReferences);
    }
}
