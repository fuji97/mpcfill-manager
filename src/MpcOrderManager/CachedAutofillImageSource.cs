using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using MpcOrderManager.Services;

namespace MpcOrderManager;

/// <summary>Bridges the app's validated full-image cache to the UI-free automation engine.</summary>
public sealed class CachedAutofillImageSource(ImageCache cache) : IAutofillImageSource
{
    public async Task<string?> ResolveAsync(CardSlot? slot, MpcOrder order, string imageId, string? displayName,
        CancellationToken cancellationToken)
    {
        if (slot?.HasCustomFrontImage == true && string.Equals(slot.FrontId, imageId, StringComparison.Ordinal))
            return slot.CustomFrontImagePath;
        if (slot is null && order.HasCustomCardback && string.Equals(order.CardbackId, imageId, StringComparison.Ordinal))
            return order.CustomCardbackImagePath;
        return await cache.GetFullImageAsync(imageId, cancellationToken).ConfigureAwait(false);
    }
}
