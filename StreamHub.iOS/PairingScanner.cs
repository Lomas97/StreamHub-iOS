using AVFoundation;
using CoreFoundation;
using Foundation;
using StreamHub.Mobile;
using UIKit;

namespace StreamHub.iOS;

internal sealed class PairingScanner : IPairingScanner
{
    public Task<string?> ScanAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        var permission = AVCaptureDevice.GetAuthorizationStatus(AVMediaTypes.Video.GetConstant()!);
        if (permission != AVAuthorizationStatus.Authorized &&
            (permission != AVAuthorizationStatus.NotDetermined ||
             !await AVCaptureDevice.RequestAccessForMediaTypeAsync(AVAuthorizationMediaType.Video)))
            throw new InvalidOperationException("Activa Cámara para StreamHub en Ajustes del iPhone o pega el código del PC.");

        var parent = await ActiveWindowAsync();

        using var device = AVCaptureDevice.GetDefaultDevice(AVMediaTypes.Video);
        using var input = device is null ? null : AVCaptureDeviceInput.FromDevice(device, out _);
        using var session = new AVCaptureSession();
        using var output = new AVCaptureMetadataOutput();
        if (input is null || !session.CanAddInput(input) || !session.CanAddOutput(output))
            throw new InvalidOperationException("La cámara no está disponible. Puedes pegar el código que muestra el PC.");
        session.AddInput(input);
        session.AddOutput(output);
        if (!output.AvailableMetadataObjectTypes.HasFlag(AVMetadataObjectType.QRCode))
            throw new InvalidOperationException("Esta cámara no puede leer el QR. Puedes pegar el código que muestra el PC.");
        output.MetadataObjectTypes = AVMetadataObjectType.QRCode;

        using var scanner = new ScannerView(session, output) { ModalPresentationStyle = UIModalPresentationStyle.FullScreen };
        parent.PresentViewController(scanner, true, null);
        return await scanner.Result;
    });

    private static async Task<UIViewController> ActiveWindowAsync()
    {
        // The camera permission alert can finish before the app has become active again.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var root = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
                .Where(scene => scene.ActivationState == UISceneActivationState.ForegroundActive)
                .SelectMany(scene => scene.Windows).FirstOrDefault(window => window.IsKeyWindow)?.RootViewController;
            if (root is { PresentedViewController: null } && root.ViewIfLoaded?.Window is not null) return root;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("La cámara no pudo abrirse. Cierra cualquier aviso y vuelve a pulsar Escanear QR.");
    }

    private sealed class ScannerView(AVCaptureSession session, AVCaptureMetadataOutput output) : UIViewController
    {
        private readonly DispatchQueue cameraQueue = new("app.streamhub.mobile.pairing-camera");
        private readonly TaskCompletionSource<string?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private AVCaptureVideoPreviewLayer? preview;
        private QrCallback? callback;
        private NSObject? errorObserver;
        private bool started;
        private bool closing;

        public Task<string?> Result => completion.Task;

        public override void ViewDidLoad()
        {
            base.ViewDidLoad();
            var view = View!;
            view.BackgroundColor = UIColor.Black;
            preview = AVCaptureVideoPreviewLayer.FromSession(session);
            preview.VideoGravity = AVLayerVideoGravity.ResizeAspectFill;
            view.Layer.AddSublayer(preview);

            var instructions = new UILabel
            {
                Text = "Apunta al QR de StreamHub que aparece en el PC",
                TextColor = UIColor.White,
                TextAlignment = UITextAlignment.Center,
                BackgroundColor = UIColor.FromRGBA(0, 0, 0, 210),
                Lines = 0,
                TranslatesAutoresizingMaskIntoConstraints = false
            };
            var cancel = UIButton.FromType(UIButtonType.System);
            cancel.SetTitle("Cancelar", UIControlState.Normal);
            cancel.SetTitleColor(UIColor.White, UIControlState.Normal);
            cancel.BackgroundColor = UIColor.FromRGBA(0, 0, 0, 210);
            cancel.Layer.CornerRadius = 20;
            cancel.TranslatesAutoresizingMaskIntoConstraints = false;
            cancel.TouchUpInside += (_, _) => Finish(null);
            view.AddSubview(instructions);
            view.AddSubview(cancel);
            var safe = view.SafeAreaLayoutGuide;
            NSLayoutConstraint.ActivateConstraints([
                instructions.TopAnchor.ConstraintEqualTo(safe.TopAnchor, 12),
                instructions.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 16),
                instructions.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -16),
                instructions.HeightAnchor.ConstraintGreaterThanOrEqualTo(54),
                cancel.CenterXAnchor.ConstraintEqualTo(safe.CenterXAnchor),
                cancel.BottomAnchor.ConstraintEqualTo(safe.BottomAnchor, -18),
                cancel.WidthAnchor.ConstraintEqualTo(116),
                cancel.HeightAnchor.ConstraintEqualTo(44)
            ]);

            callback = new QrCallback(value => Finish(value));
            output.SetDelegate(callback, DispatchQueue.MainQueue);
            errorObserver = NSNotificationCenter.DefaultCenter.AddObserver(AVCaptureSession.RuntimeErrorNotification,
                _ => MainThread.BeginInvokeOnMainThread(() => Finish(null, CameraError())), session);
        }

        public override void ViewDidLayoutSubviews()
        {
            base.ViewDidLayoutSubviews();
            if (preview is not null && View is { } view) preview.Frame = view.Bounds;
        }

        public override void ViewDidAppear(bool animated)
        {
            base.ViewDidAppear(animated);
            if (started || closing) return;
            started = true;
            cameraQueue.DispatchAsync(() =>
            {
                session.StartRunning();
                if (!session.Running)
                    MainThread.BeginInvokeOnMainThread(() => Finish(null, CameraError()));
            });
        }

        private static InvalidOperationException CameraError() =>
            new("La cámara no pudo arrancar. Vuelve a intentarlo o pega el código que muestra el PC.");

        private void Finish(string? value, Exception? error = null)
        {
            if (closing) return;
            closing = true;
            cameraQueue.DispatchAsync(() =>
            {
                if (session.Running) session.StopRunning();
                MainThread.BeginInvokeOnMainThread(() => DismissViewController(true, () =>
                {
                    if (error is null) completion.TrySetResult(value);
                    else completion.TrySetException(error);
                }));
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (errorObserver is not null)
                {
                    NSNotificationCenter.DefaultCenter.RemoveObserver(errorObserver);
                    errorObserver.Dispose();
                }
                preview?.Dispose();
                callback?.Dispose();
                cameraQueue.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class QrCallback(Action<string> finish) : AVCaptureMetadataOutputObjectsDelegate
    {
        public override void DidOutputMetadataObjects(AVCaptureMetadataOutput output, AVMetadataObject[] objects, AVCaptureConnection connection)
        {
            foreach (var qr in objects.OfType<AVMetadataMachineReadableCodeObject>())
                if (qr.StringValue is { Length: <= 256 } value && value.StartsWith("streamhub-lan:1|", StringComparison.Ordinal))
                {
                    finish(value);
                    return;
                }
        }
    }
}
