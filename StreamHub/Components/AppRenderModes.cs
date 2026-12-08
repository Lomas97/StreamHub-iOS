using Microsoft.AspNetCore.Components.Web;

namespace StreamHub.Components;

public static class AppRenderModes
{
    /// <summary>Interactivo sin prerenderizado (el perfil activo vive en el navegador).</summary>
    public static readonly InteractiveServerRenderMode Server = new(prerender: false);
}
