using UIKit;

namespace StreamHub.iOS;

internal static class NativePresentation
{
    public static async Task<UIViewController> WaitForWindowAsync()
    {
        // iOS permission alerts can finish before the app has become active again.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var root = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
                .Where(scene => scene.ActivationState == UISceneActivationState.ForegroundActive)
                .SelectMany(scene => scene.Windows).FirstOrDefault(window => window.IsKeyWindow)?.RootViewController;
            if (root is { PresentedViewController: null } && root.ViewIfLoaded?.Window is not null) return root;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("No se pudo abrir la ventana. Cierra cualquier aviso y vuelve a intentarlo.");
    }
}
