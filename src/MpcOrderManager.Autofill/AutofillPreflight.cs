using MpcOrderManager.Models;
using MpcOrderManager.Services;

namespace MpcOrderManager.Autofill;

/// <summary>
/// Builds the deterministic portion of an Autofill run without opening a browser or contacting a
/// printing site. This is the safe boundary for validating a real order in CI or from a script.
/// </summary>
public static class AutofillPreflight
{
    public static IReadOnlyList<AutofillProjectPlan> Build(MpcOrder order, AutofillOptions options)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(options);
        Validate(order, options);

        var projects = Split(order, options.ProjectSizes);
        return projects.Select((project, index) => new AutofillProjectPlan(
            index + 1,
            projects.Count,
            project,
            BuildImageRequests(project))).ToList();
    }

    public static IReadOnlyList<AutofillImageRequest> BuildImageRequests(MpcOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);

        var requests = new Dictionary<string, AutofillImageRequest>(StringComparer.Ordinal);
        for (var slotIndex = 0; slotIndex < order.Slots.Count; slotIndex++)
        {
            var slot = order.Slots[slotIndex];
            Add("front:" + (slot.HasCustomFrontImage ? slot.CustomFrontImagePath : slot.FrontId),
                slot, slot.FrontId, slot.FrontName, slotIndex);

            if (slot.HasCustomBackImage)
            {
                // Keyed and identified by the file: the placeholder id would fetch the wrong art.
                Add("back:" + slot.CustomBackImagePath, slot, slot.CustomBackImagePath!,
                    slot.CustomBackName ?? slot.BackName, slotIndex);
                continue;
            }

            var backId = slot.BackId ?? order.CardbackId;
            var backName = slot.BackName ?? order.CardbackName;
            if (!string.IsNullOrWhiteSpace(backId))
            {
                Add("back:" + (slot.BackId is null && order.HasCustomCardback ? order.CustomCardbackImagePath : backId),
                    slot.BackId is null && order.HasCustomCardback ? null : slot, backId, backName, slotIndex);
            }
        }

        return requests.Values.ToList();

        void Add(string key, CardSlot? slot, string id, string? name, int slotIndex)
        {
            if (!requests.TryGetValue(key, out var request))
            {
                request = new AutofillImageRequest(key, slot, id, name, []);
                requests[key] = request;
            }
            request.Slots.Add(slotIndex);
        }
    }

    /// <summary>
    /// The local file behind an image request, or null when it must come from Drive: a card's
    /// custom back (requested by its path), its custom front (by placeholder id), or the order's
    /// custom global back (requested without a slot).
    /// </summary>
    public static string? LocalImagePath(CardSlot? slot, MpcOrder order, string imageId)
    {
        if (slot?.HasCustomBackImage == true && string.Equals(slot.CustomBackImagePath, imageId, StringComparison.Ordinal))
            return slot.CustomBackImagePath;
        if (slot?.HasCustomFrontImage == true && string.Equals(slot.FrontId, imageId, StringComparison.Ordinal))
            return slot.CustomFrontImagePath;
        if (slot is null && order.HasCustomCardback && string.Equals(order.CardbackId, imageId, StringComparison.Ordinal))
            return order.CustomCardbackImagePath;
        return null;
    }

    private static void Validate(MpcOrder order, AutofillOptions options)
    {
        if (order.Quantity == 0) throw new InvalidOperationException("There are no cards to autofill.");
        if (string.IsNullOrWhiteSpace(order.CardbackId)) throw new InvalidOperationException("A global card back is required.");
        options.ImagePostProcessing?.Validate();
        options.PdfExport?.Validate();
    }

    private static List<MpcOrder> Split(MpcOrder order, IReadOnlyList<int>? sizes)
    {
        if (order.Quantity <= BracketCalculator.ProjectMaxSize) return [order];
        sizes ??= Enumerable.Repeat(BracketCalculator.ProjectMaxSize, order.Quantity / BracketCalculator.ProjectMaxSize)
            .Append(order.Quantity % BracketCalculator.ProjectMaxSize).Where(x => x > 0).ToArray();
        if (sizes.Any(x => x < 1 || x > BracketCalculator.ProjectMaxSize) || sizes.Sum() != order.Quantity)
            throw new InvalidOperationException("Project sizes must be between 1 and 612 and sum to the order quantity.");

        var result = new List<MpcOrder>();
        var offset = 0;
        foreach (var size in sizes)
        {
            var copy = new MpcOrder
            {
                CardbackId = order.CardbackId,
                CustomCardbackImagePath = order.CustomCardbackImagePath,
                CardbackName = order.CardbackName,
                CardbackQuery = order.CardbackQuery,
                Details = new OrderDetails { Stock = order.Details.Stock, Foil = order.Details.Foil },
            };
            copy.Slots.AddRange(order.Slots.Skip(offset).Take(size).Select(x => x.Clone()));
            result.Add(copy);
            offset += size;
        }
        return result;
    }
}

/// <summary>A browser-free project plan produced by <see cref="AutofillPreflight"/>.</summary>
public sealed record AutofillProjectPlan(
    int ProjectIndex,
    int ProjectCount,
    MpcOrder Order,
    IReadOnlyList<AutofillImageRequest> ImageRequests);

/// <summary>One unique image that Autofill will resolve, upload, and place on the listed slots.</summary>
public sealed record AutofillImageRequest(string Key, CardSlot? Slot, string Id, string? Name, List<int> Slots);
