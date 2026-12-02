using Stripe;
using Stripe.Checkout;

namespace Umbraco.Commerce.PaymentProviders.Stripe.UnitTests
{
    // These specs read and change Stripe's process-wide settings, so nothing else may run beside them.
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class StripeGlobalSettingsCollection
    {
        public const string Name = "Stripe global settings";
    }

    // Feature: Specs cannot reach a real Stripe host
    [Collection(StripeGlobalSettingsCollection.Name)]
    public class NoNetworkGuardTests
    {
        // Scenario: a service is created without its own client
        [Fact]
        public async Task Given_A_Service_Without_Its_Own_Client_When_Calling_Stripe_Then_The_Call_Is_Blocked()
        {
            // preparation
            var service = new SessionService();

            // execution
            Func<Task> act = () => service.GetAsync("cs_test_x");

            // asserts
            var ex = await Assert.ThrowsAnyAsync<Exception>(act);
            Assert.True(ContainsBlocked(ex), $"Expected the guard to block the call, got: {ex}");
        }

        // Scenario: two stores with different secret keys are used in one process
        [Fact]
        public async Task Given_Two_Secret_Keys_When_Closing_Payments_Then_Each_Call_Uses_Its_Own_Key_And_Not_The_Global_One()
        {
            // preparation
            var http = new StripeCheckoutCloseOpenPaymentTests.FakeStripeHandler(sessionStatus: "open");
            var provider = StripeCheckoutCloseOpenPaymentTests.NewProvider(http);
            var previousApiKey = StripeConfiguration.ApiKey;
            var previousClient = StripeConfiguration.StripeClient;
            StripeConfiguration.ApiKey = "sk_test_global";

            try
            {
                // execution
                await provider.CloseOpenPaymentAsync(StripeCheckoutCloseOpenPaymentTests.NewContext("cs_test_a", "sk_test_storeA"));
                await provider.CloseOpenPaymentAsync(StripeCheckoutCloseOpenPaymentTests.NewContext("cs_test_b", "sk_test_storeB"));
            }
            finally
            {
                StripeConfiguration.ApiKey = previousApiKey;
                StripeConfiguration.StripeClient = previousClient;
            }

            // asserts
            Assert.Equal(["Bearer sk_test_storeA", "Bearer sk_test_storeA", "Bearer sk_test_storeB", "Bearer sk_test_storeB"], http.Authorizations);
        }

        private static bool ContainsBlocked(Exception? ex)
        {
            for (; ex != null; ex = ex.InnerException)
            {
                if (ex is NoNetworkGuard.BlockedException)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
