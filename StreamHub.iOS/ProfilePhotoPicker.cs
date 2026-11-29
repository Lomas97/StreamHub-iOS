using CoreGraphics;
using Foundation;
using ObjCRuntime;
using PhotosUI;
using StreamHub.Mobile;
using UIKit;

namespace StreamHub.iOS;

internal sealed class ProfilePhotoPicker : IProfilePhotoPicker
{
    public Task<string?> PickAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        var window = await NativePresentation.WaitForWindowAsync();
        using var config = new PHPickerConfiguration
        {
            SelectionLimit = 1,
            Filter = PHPickerFilter.ImagesFilter
        };
        using var picker = new PHPickerViewController(config);
        using var handler = new PhotoHandler();
        picker.Delegate = handler;
        window.PresentViewController(picker, true, null);
        return await handler.Result;
    });

    private sealed class PhotoHandler : PHPickerViewControllerDelegate
    {
        private readonly TaskCompletionSource<string?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> Result => result.Task;

        public override void DidFinishPicking(PHPickerViewController picker, PHPickerResult[] results)
        {
            var item = results.FirstOrDefault()?.ItemProvider;
            picker.DismissViewController(true, () =>
            {
                if (item is null)
                {
                    result.TrySetResult(null);
                    return;
                }
                item.LoadObject(new Class(typeof(UIImage)), (value, error) =>
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (error is not null || value is not UIImage image)
                        {
                            result.TrySetException(new InvalidOperationException("No se pudo leer la foto seleccionada."));
                            return;
                        }
                        try { result.TrySetResult(CreateThumbnail(image)); }
                        catch (Exception ex) { result.TrySetException(new InvalidOperationException("No se pudo preparar la foto.", ex)); }
                    });
                });
            });
        }
    }

    private static string CreateThumbnail(UIImage image)
    {
        const int size = 256;
        var width = (double)image.Size.Width;
        var height = (double)image.Size.Height;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            throw new InvalidOperationException("La foto no tiene dimensiones válidas.");
        var scale = size / Math.Min(width, height);
        var cropped = new CGRect((size - width * scale) / 2, (size - height * scale) / 2, width * scale, height * scale);
        using var format = UIGraphicsImageRendererFormat.DefaultFormat;
        format.Scale = 1;
        format.Opaque = true;
        using var renderer = new UIGraphicsImageRenderer(new CGSize(size, size), format);
        using var output = renderer.CreateImage(context =>
        {
            context.CGContext.SetFillColor(UIColor.Black.CGColor);
            context.CGContext.FillRect(new CGRect(0, 0, size, size));
            image.Draw(cropped);
        });
        using var jpeg = output.AsJPEG(0.85f) ?? throw new InvalidOperationException("No se pudo guardar la foto.");
        return "data:image/jpeg;base64," + Convert.ToBase64String(jpeg.ToArray());
    }
}
