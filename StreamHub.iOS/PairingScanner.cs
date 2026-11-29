using CoreImage;
using Foundation;
using StreamHub.Mobile;

namespace StreamHub.iOS;

internal sealed class PairingScanner : IPairingScanner
{
    public Task<string?> ScanAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        var photo = await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions
            { Title = "Fotografía el QR de StreamHub", SaveToGallery = false });
        if (photo is null) return null;
        try
        {
            using var imageData = NSData.FromFile(photo.FullPath);
            using var image = imageData is null ? null : CIImage.FromData(imageData);
            using var detector = CIDetector.CreateQRDetector(null!, new CIDetectorOptions());
            return image is not null && detector is not null
                ? detector.FeaturesInImage(image).OfType<CIQRCodeFeature>().Select(feature => feature.MessageString)
                    .FirstOrDefault(value => value?.StartsWith("streamhub-lan:1|", StringComparison.Ordinal) == true)
                    ?? ""
                : "";
        }
        finally
        {
            var cache = Path.GetFullPath(FileSystem.CacheDirectory) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(photo.FullPath).StartsWith(cache, StringComparison.Ordinal))
                File.Delete(photo.FullPath);
        }
    });
}
