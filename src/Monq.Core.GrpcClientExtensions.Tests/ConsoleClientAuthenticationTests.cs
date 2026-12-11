using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Grpc.Core;
using IdentityModel.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Monq.Core.HttpClientExtensions;

namespace Monq.Core.GrpcClientExtensions.Tests;

public class ConsoleClientAuthenticationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(null, false)]
    [InlineData(null, true)]
    public async Task ConsoleClientSelectsCredentialsAndPreservesUserspace(bool? hasUserToken, bool forceSystem)
    {
        await Execute(hasUserToken, forceSystem, tokenAvailable: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForcedSystemAuthenticationFailsWithoutToken(bool hasUserToken)
    {
        await Execute(hasUserToken, forceSystem: true, tokenAvailable: false);
    }

    static async Task Execute(bool? hasUserToken, bool forceSystem, bool tokenAvailable)
    {
        using var tokenHttpClient = new HttpClient();
        var tokenClient = new RestHttpClient(tokenHttpClient, NullLoggerFactory.Instance, new RestHttpClientOptions(), null);
        RestHttpClient.AuthorizationRequestHandler getToken = async _ =>
        {
            using var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(tokenAvailable
                    ? """{"access_token":"system-token","token_type":"Bearer","expires_in":0}"""
                    : """{"token_type":"Bearer","expires_in":0}""", Encoding.UTF8, "application/json")
            };
            return await ProtocolResponse.FromHttpResponseAsync<TokenResponse>(response);
        };
        RestHttpClient.ResetAccessToken();
        RestHttpClient.AuthorizationRequest += getToken;
        try
        {
            var context = hasUserToken.HasValue ? new DefaultHttpContext() : null;
            if (context is not null)
            {
                context.Request.Headers["X-Smon-Userspace-Id"] = "23";
                if (hasUserToken == true)
                    context.Request.Headers.Authorization = "Bearer user-token";
            }
            var services = new ServiceCollection();
            services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = context });
            var transport = new CaptureHandler();
            services.AddGrpcPreConfiguredConsoleClient<TestClient>(new Uri("http://workgroups.test"),
                    options: new GrpcClientOptions { AlwaysUseSystemToken = forceSystem })
                .ConfigurePrimaryHttpMessageHandler(() => transport);
            services.AddSingleton(tokenClient);
            using var provider = services.BuildServiceProvider();
            var client = provider.GetRequiredService<TestClient>();
            var headers = context is null ? new Metadata { { "x-smon-userspace-id", "23" } } : null;
            using var call = client.Call(headers);
            if (!tokenAvailable)
            {
                var error = await Assert.ThrowsAsync<RpcException>(() => call.ResponseAsync);
                Assert.Equal(StatusCode.Internal, error.StatusCode);
                Assert.False(transport.Called);
                return;
            }
            await call.ResponseAsync;
            Assert.Equal(hasUserToken == true && !forceSystem ? "Bearer user-token" : "Bearer system-token",
                transport.Authorization);
            Assert.Equal("23", transport.Userspace);
        }
        finally
        {
            RestHttpClient.AuthorizationRequest -= getToken;
            RestHttpClient.ResetAccessToken();
        }
    }

    sealed class CaptureHandler : HttpMessageHandler
    {
        public bool Called { get; private set; }
        public string? Authorization { get; private set; }
        public string? Userspace { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Called = true;
            Authorization = request.Headers.Authorization?.ToString();
            Userspace = request.Headers.GetValues("x-smon-userspace-id").Single();
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Version = HttpVersion.Version20,
                Content = new ByteArrayContent(new byte[5])
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
            response.TrailingHeaders.Add("grpc-status", "0");
            return Task.FromResult(response);
        }
    }

    public sealed class TestClient : ClientBase<TestClient>
    {
        static readonly Marshaller<string> Marshaller = Marshallers.Create(
            value => Encoding.UTF8.GetBytes(value), bytes => Encoding.UTF8.GetString(bytes));
        static readonly Method<string, string> Method = new(MethodType.Unary, "test.Access", "Get", Marshaller, Marshaller);

        public TestClient(CallInvoker invoker) : base(invoker) { }
        TestClient(ClientBaseConfiguration configuration) : base(configuration) { }
        protected override TestClient NewInstance(ClientBaseConfiguration configuration) => new(configuration);
        public AsyncUnaryCall<string> Call(Metadata? headers) =>
            CallInvoker.AsyncUnaryCall(Method, null, new CallOptions(headers), string.Empty);
    }
}
