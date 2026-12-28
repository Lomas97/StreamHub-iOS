using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using WebKit;

namespace StreamHub.Services;

/// <summary>
/// DNS seguro en iPhone: desde iOS 17 el visor (WKWebView) puede salir por un intermediario. Con el modo activo, sale por
/// el local, que busca cada dirección en xdp.es. Se usa por reflexión para no depender del nombre exacto del enlace de
/// .NET con Network.framework: si no existe en este iOS, el visor sigue como siempre.
/// </summary>
internal static class SecureDnsIos
{
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "Network.NWProxyConfig", "Microsoft.iOS")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "Network.NWEndpoint", "Microsoft.iOS")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(WKWebsiteDataStore))]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Tipos conservados con DynamicDependency.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Tipos conservados con DynamicDependency.")]
    [UnconditionalSuppressMessage("Trimming", "IL2057", Justification = "Tipos conservados con DynamicDependency.")]
    internal static void Apply(WKWebsiteDataStore store)
    {
        if (!SecureDns.Active || !UIKit.UIDevice.CurrentDevice.CheckSystemVersion(17, 0)) return;
        try
        {
            var proxyType = Type.GetType("Network.NWProxyConfig, Microsoft.iOS");
            var endpointType = Type.GetType("Network.NWEndpoint, Microsoft.iOS");
            var property = typeof(WKWebsiteDataStore).GetProperty("ProxyConfigurations");
            var createEndpoint = endpointType?.GetMethod("Create", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(string)]);
            var createProxy = proxyType?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(method => method.Name == "CreateHttpConnect" && method.GetParameters().Length == 2);
            if (proxyType is null || property is null || createEndpoint is null || createProxy is null)
            {
                Console.WriteLine("DNS seguro: este iOS no permite intermediario en el visor.");
                return;
            }
            var port = SecureDnsProxy.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var endpoint = createEndpoint.Invoke(null, ["127.0.0.1", port]);
            var proxy = createProxy.Invoke(null, [endpoint, null]);
            var list = Array.CreateInstance(proxyType, 1);
            list.SetValue(proxy, 0);
            property.SetValue(store, list);
        }
        catch (Exception ex) when (ex is TargetInvocationException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Console.WriteLine("DNS seguro en el visor: " + ex.GetType().Name);
        }
    }
}
