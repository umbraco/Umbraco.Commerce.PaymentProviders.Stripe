using Stripe;

namespace Umbraco.Commerce.PaymentProviders.Stripe.UnitTests
{
    // Makes sure no spec in this project can reach a real host. Specs that need Stripe answers pass their own
    // client; any service created without one falls back to this client, whose handler never forwards the request.
    internal static class NoNetworkGuard
    {
#pragma warning disable CA2255 // ModuleInitializer is the only way to install the guard before any spec runs
        [System.Runtime.CompilerServices.ModuleInitializer]
#pragma warning restore CA2255
        internal static void Install() =>
            StripeConfiguration.StripeClient = new StripeClient("sk_test_guard", httpClient: new SystemNetHttpClient(new HttpClient(new Handler())));

        internal sealed class BlockedException(string message) : InvalidOperationException(message);

        private sealed class Handler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new BlockedException($"A spec tried to call {request.RequestUri} without its own Stripe client");
            }
        }
    }
}
