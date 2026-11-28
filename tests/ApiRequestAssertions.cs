// Independent regression expectation: inspect the actual outgoing request,
// rather than reading the endpoint constant from application configuration.
internal static class ApiRequestAssertions
{
    public static void Check(HttpRequestMessage request)
    {
        var uri = request.RequestUri ?? throw new Exception("API request has no URI");
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host != "api.fonado.ai" || uri.Port != 443 ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.StartsWith("/v1/", StringComparison.Ordinal))
            throw new Exception("API request must use exactly https://api.fonado.ai/v1/; observed host: " + uri.Host);
    }
}
