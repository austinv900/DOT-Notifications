using Microsoft.AspNetCore.Http;

namespace DotNotify.Web;

/// <summary>The public address from PUBLIC_URL. Default ports stay off the Host header so OAuth redirect URIs match Discord.</summary>
public static class PublicOrigin
{
    public static void Apply(HttpRequest request, Uri publicUrl)
    {
        request.Scheme = publicUrl.Scheme;
        request.Host = Host(publicUrl);
    }

    /// <summary>Host and, only when it is not the scheme default, the port. 443 for https and 80 for http are omitted.</summary>
    public static HostString Host(Uri publicUrl)
    {
        var name = publicUrl.HostNameType == UriHostNameType.IPv6 ? $"[{publicUrl.IdnHost}]" : publicUrl.IdnHost;
        return publicUrl.IsDefaultPort ? new HostString(name) : new HostString(name, publicUrl.Port);
    }
}
