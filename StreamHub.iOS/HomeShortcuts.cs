using Foundation;
using StreamHub.Mobile;
using UIKit;

namespace StreamHub.iOS;

// iPhone: «Continuar viendo» en los accesos rápidos del icono (mantener pulsado). Un widget de verdad
// necesita una extensión nativa aparte; esto da el mismo atajo sin ella.
public sealed class IosHomeShortcuts : IHomeWidget
{
    internal const string OpenType = "app.streamhub.open-title";
    internal const string KeyField = "key";

    public void Publish(IReadOnlyList<HomeWidgetItem> items)
    {
        var shortcuts = items.Take(4).Select(item => (UIApplicationShortcutItem)new UIApplicationShortcutItem(
            OpenType, item.Title, item.Subtitle, UIApplicationShortcutIcon.FromType(UIApplicationShortcutIconType.Play),
            new NSDictionary<NSString, NSObject>(new NSString(KeyField), new NSString(item.Key)))).ToArray();
        UIApplication.SharedApplication.BeginInvokeOnMainThread(() => UIApplication.SharedApplication.ShortcutItems = shortcuts);
    }

    internal static bool Open(UIApplicationShortcutItem? item)
    {
        if (item?.Type != OpenType || item.UserInfo?[KeyField] is not NSString key) return false;
        HomeLaunch.Request(key.ToString());
        return true;
    }
}
