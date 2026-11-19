using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using MpcOrderManager.Services;

namespace MpcOrderManager;

/// <summary>Bridges the app's validated full-image cache to the UI-free automation engine.</summary>
public sealed class CachedAutofillImageSource(ImageCache cache) : IAutofillImageSource
{
    public async Task<string?> ResolveAsync(CardSlot? slot, MpcOrder order, string imageId, string? displayName,
        CancellationToken cancellationToken) =>
        AutofillPreflight.LocalImagePath(slot, order, imageId)
        ?? await cache.GetFullImageAsync(imageId, cancellationToken).ConfigureAwait(false);
}
