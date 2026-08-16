namespace MpcOrderManager.Services;

/// <summary>
/// Where the interactive crop tool (<c>Views/ImageCropDialog</c>) writes its baked output. Kept in
/// the app's own %LOCALAPPDATA% folder — same base directory <see cref="ImageCache"/> uses for its
/// thumb/full caches — rather than next to the user's originally-picked file, so cropping never
/// writes into a folder the user doesn't expect files to appear in.
/// </summary>
public static class CustomImagePaths
{
    private static readonly string Directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MpcOrderManager",
        "cropped");

    /// <summary>A fresh, unique destination path for a newly-cropped custom image.</summary>
    public static string NewCroppedFilePath()
    {
        System.IO.Directory.CreateDirectory(Directory);
        return Path.Combine(Directory, $"{Guid.NewGuid():N}.png");
    }
}
