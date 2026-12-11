using Microsoft.AspNetCore.Http;
using Monq.Core.HttpClientExtensions;
using System.Net;
using System.Net.Http.Headers;

namespace Microsoft.Extensions.DependencyInjection;

static class GrpcClientConsoleCredentialsExtensions
{
    /// <summary>
    /// Forwards incoming authorization with a system token fallback, or always obtains a system
    /// token when <paramref name="alwaysUseSystemToken"/> is true.
    /// </summary>
    public static IHttpClientBuilder AddConsoleCallCredentials(this IHttpClientBuilder builder,
        bool alwaysUseSystemToken = false) =>
        builder
            .ConfigureChannel(channelOptions =>
                channelOptions.UnsafeUseInsecureChannelCallCredentials = true)
            .AddCallCredentials(async (context, metadata, provider) =>
            {
                var httpContextAccessor = provider.GetService<IHttpContextAccessor>();

                if (!alwaysUseSystemToken && httpContextAccessor?.HttpContext?.Request.Headers
                        .TryGetValue(nameof(HttpRequestHeader.Authorization), out var token) == true
                    && !string.IsNullOrEmpty(token))
                {
                    metadata.Add(nameof(HttpRequestHeader.Authorization), token!);
                    return;
                }

                var restHttpClient = provider.GetService<RestHttpClient>();

                if (restHttpClient is null)
                {
                    if (alwaysUseSystemToken)
                        throw new InvalidOperationException("The system token provider is not registered.");
                    return;
                }

                var tokenResponse = await restHttpClient.GetAccessToken(false);

                if (alwaysUseSystemToken && string.IsNullOrEmpty(tokenResponse?.AccessToken))
                    throw new InvalidOperationException("Failed to obtain a system token for the gRPC request.");

                if (tokenResponse is null)
                    return;

                const string scheme = "Bearer";
                var authorizationHeaderValue = new AuthenticationHeaderValue(scheme, tokenResponse.AccessToken);
                metadata.Add(nameof(HttpRequestHeader.Authorization), authorizationHeaderValue.ToString());
            });
}
