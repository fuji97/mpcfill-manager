using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;

namespace MpcOrderManager.Views;

/// <summary>
/// Loads Scryfall CDN images through the app's .NET <c>HttpClient</c> instead of
/// <c>BitmapImage(Uri)</c>: the Windows network stack behind the latter checks certificate
/// revocation and can fail or stall for many seconds where .NET's client works at once.
/// </summary>
internal static class ScryfallImageLoader
{
    /// <summary>
    /// Null when the url is missing or the download/decode fails; the image is decoration. Decoded at
    /// <paramref name="displayWidth"/> (DIP): SetSourceAsync runs before the image is on screen, so
    /// WinUI cannot size the decode to the element itself.
    /// </summary>
    public static async Task<BitmapImage?> LoadAsync(ScryfallClient client, string? url, int displayWidth, CancellationToken cancellationToken = default)
    {
        if (url is null) return null;

        try
        {
            var bytes = await client.GetImageBytesAsync(url, cancellationToken).ConfigureAwait(true);
            var image = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = displayWidth };
            using var stream = new MemoryStream(bytes);
            await image.SetSourceAsync(stream.AsRandomAccessStream());
            return image;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or OperationCanceledException or COMException)
        {
            return null;
        }
    }
}
