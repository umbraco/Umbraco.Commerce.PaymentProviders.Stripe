using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using FluentAssertions;
using Stripe;
using Umbraco.Commerce.Common.Logging;
using Umbraco.Commerce.Core.Models;
using Umbraco.Commerce.Core.PaymentProviders;

namespace Umbraco.Commerce.PaymentProviders.Stripe.UnitTests
{
    // Feature: Close the open Stripe Checkout session when a started payment is reset
    public class StripeCheckoutCloseOpenPaymentTests
    {
        private const string SessionId = "cs_test_a1B2c3";

        // Scenario: the order's Checkout session is still open
        [Fact]
        public async Task Given_An_Open_Session_When_Closing_Then_Stripe_Is_Asked_To_Expire_That_Session()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open");
            StripeCheckoutPaymentProvider provider = NewProvider(http);

            // execution
            await provider.CloseOpenPaymentAsync(NewContext(SessionId));

            // asserts
            http.Requests.Should().ContainSingle(r => r == $"POST /v1/checkout/sessions/{SessionId}/expire");
        }

        [Fact]
        public async Task Given_An_Open_Session_When_Closing_Then_The_Cancellation_Token_Reaches_The_Stripe_Call()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open");
            StripeCheckoutPaymentProvider provider = NewProvider(http);
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            // execution
            Func<Task> act = () => provider.CloseOpenPaymentAsync(NewContext(SessionId), cts.Token);

            // asserts
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Fact]
        public async Task Given_An_Open_Session_When_Closing_Then_The_Request_Uses_The_Secret_Key_From_Settings()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open");
            StripeCheckoutPaymentProvider provider = NewProvider(http);

            // execution
            await provider.CloseOpenPaymentAsync(NewContext(SessionId));

            // asserts
            http.Authorizations.Should().OnlyContain(a => a == "Bearer sk_test_store");
        }

        // Scenario: the order's Checkout session is no longer open
        [Fact]
        public async Task Given_A_Completed_Session_When_Closing_Then_Stripe_Is_Not_Asked_To_Expire_It()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "complete");
            StripeCheckoutPaymentProvider provider = NewProvider(http);

            // execution
            await provider.CloseOpenPaymentAsync(NewContext(SessionId));

            // asserts
            http.Requests.Should().NotContain(r => r.EndsWith("/expire", StringComparison.Ordinal));
        }

        // Scenario: the order's Checkout session no longer exists at Stripe
        [Fact]
        public async Task Given_A_Session_Stripe_Does_Not_Know_When_Closing_Then_It_Completes_Without_Error()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open", respondWith: HttpStatusCode.NotFound);
            StripeCheckoutPaymentProvider provider = NewProvider(http);

            // execution
            Func<Task> act = () => provider.CloseOpenPaymentAsync(NewContext(SessionId));

            // asserts
            await act.Should().NotThrowAsync();
        }

        [Fact]
        public async Task Given_Stripe_Rejects_The_Request_When_Closing_Then_The_Error_Propagates()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open", respondWith: HttpStatusCode.Unauthorized);
            StripeCheckoutPaymentProvider provider = NewProvider(http);

            // execution
            Func<Task> act = () => provider.CloseOpenPaymentAsync(NewContext(SessionId));

            // asserts
            await act.Should().ThrowAsync<StripeException>();
        }

        // Scenario: the session id is not written above Debug
        [Fact]
        public async Task Given_A_Session_Stripe_Does_Not_Know_When_Closing_Then_An_Info_Entry_Names_The_Order_And_The_Session_Id_Is_Only_Logged_At_Debug()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open", respondWith: HttpStatusCode.NotFound);
            var (logger, log) = NewCapturingLogger();

            // execution
            await NewProvider(http, logger).CloseOpenPaymentAsync(NewContext(SessionId));

            // asserts
            log.Entries.Should().Contain(e => e.Method == "Info" && e.Args.Contains("1001"));
            log.Entries.Should().NotContain(e => e.Method == "Warn");
            AssertSessionIdOnlyLoggedAtDebug(log);
        }

        // Scenario: a new session is started and the previous one is closed first
        [Fact]
        public async Task Given_A_Session_Stripe_Does_Not_Know_When_Closing_The_Previous_Session_Then_It_Is_Info_Not_A_Warning()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open", respondWith: HttpStatusCode.NotFound);
            var (logger, log) = NewCapturingLogger();
            var provider = NewProvider(http, logger);

            // execution
            await provider.TryExpirePreviousSessionAsync(provider.CreateSessionService("sk_test_store"), SessionId, "1001", CancellationToken.None);

            // asserts
            log.Entries.Should().Contain(e => e.Method == "Info" && e.Args.Contains("1001"));
            log.Entries.Should().NotContain(e => e.Method == "Warn");
            AssertSessionIdOnlyLoggedAtDebug(log);
        }

        [Fact]
        public async Task Given_Stripe_Fails_When_Closing_The_Previous_Session_Then_One_Warning_Names_The_Order_And_The_Session_Id_Is_Only_Logged_At_Debug()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open", respondWith: HttpStatusCode.InternalServerError);
            var (logger, log) = NewCapturingLogger();
            var provider = NewProvider(http, logger);

            // execution
            await provider.TryExpirePreviousSessionAsync(provider.CreateSessionService("sk_test_store"), SessionId, "1001", CancellationToken.None);

            // asserts
            log.Entries.Should().ContainSingle(e => e.Method == "Warn" && e.Args.Contains("1001"));
            AssertSessionIdOnlyLoggedAtDebug(log);
        }

        [Fact]
        public async Task Given_The_Caller_Cancels_When_Closing_The_Previous_Session_Then_The_Cancellation_Propagates()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open");
            StripeCheckoutPaymentProvider provider = NewProvider(http);
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            // execution
            Func<Task> act = () => provider.TryExpirePreviousSessionAsync(provider.CreateSessionService("sk_test_store"), SessionId, "1001", cts.Token);

            // asserts
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Fact]
        public async Task Given_Stripe_Fails_When_Closing_The_Previous_Session_Then_The_Failure_Is_Swallowed()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open", respondWith: HttpStatusCode.InternalServerError);
            StripeCheckoutPaymentProvider provider = NewProvider(http);

            // execution
            Func<Task> act = () => provider.TryExpirePreviousSessionAsync(provider.CreateSessionService("sk_test_store"), SessionId, "1001", CancellationToken.None);

            // asserts
            await act.Should().NotThrowAsync();
        }

        // Scenario: the order has no Checkout session
        [Fact]
        public async Task Given_No_Session_Id_When_Closing_Then_No_Http_Call_Is_Made()
        {
            // preparation
            var http = new FakeStripeHandler(sessionStatus: "open");
            StripeCheckoutPaymentProvider provider = NewProvider(http);

            // execution
            await provider.CloseOpenPaymentAsync(NewContext(null));

            // asserts
            http.Requests.Should().BeEmpty();
        }

        internal static StripeCheckoutPaymentProvider NewProvider(FakeStripeHandler http, ILogger<StripeCheckoutPaymentProvider>? logger = null)
        {
            return new StripeCheckoutPaymentProvider(null!, logger ?? DispatchProxy.Create<ILogger<StripeCheckoutPaymentProvider>, NoopProxy>())
            {
                StripeHttpClient = new SystemNetHttpClient(new HttpClient(http)),
            };
        }

        // Core's order and context types have internal constructors, so build them by reflection.
        internal static PaymentProviderContext<StripeCheckoutSettings> NewContext(string? sessionId, string secretKey = "sk_test_store")
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

            var state = (OrderState)Activator.CreateInstance(typeof(OrderState), flags, null, [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true], null)!;
            typeof(OrderState).GetProperty(nameof(OrderState.OrderNumber))!.SetValue(state, "1001");
            if (sessionId != null)
            {
                state.Properties.Add("stripeSessionId", new PropertyValue(sessionId));
            }

            var order = (OrderReadOnly)Activator.CreateInstance(typeof(OrderReadOnly), flags, null, [state], null)!;
            var urls = Activator.CreateInstance(typeof(PaymentProviderUrlsContext), flags, null, ["", "", "", ""], null)!;
            var baseCtx = Activator.CreateInstance(typeof(PaymentProviderContext), flags, null, [order, new Dictionary<string, string>(), urls], null)!;

            return (PaymentProviderContext<StripeCheckoutSettings>)Activator.CreateInstance(
                typeof(PaymentProviderContext<StripeCheckoutSettings>), flags, null, [baseCtx, new StripeCheckoutSettings { TestMode = true, TestSecretKey = secretKey }], null)!;
        }

        private static (ILogger<StripeCheckoutPaymentProvider> Logger, CapturingLogger Entries) NewCapturingLogger()
        {
            var logger = DispatchProxy.Create<ILogger<StripeCheckoutPaymentProvider>, CapturingLogger>();
            return (logger, (CapturingLogger)(object)logger);
        }

        // Every entry above Debug must be free of the session id, including in the text of any argument or exception.
        private static void AssertSessionIdOnlyLoggedAtDebug(CapturingLogger log)
        {
            IEnumerable<string> aboveDebug = log.Entries
                .Where(e => e.Method != "Debug")
                .SelectMany(e => e.Args)
                .Select(a => a?.ToString() ?? string.Empty);

            log.Entries.Where(e => e.Method != "Debug").SelectMany(e => e.Args).Should().NotContain(a => a is Exception);
            aboveDebug.Should().NotContain(text => text.Contains(SessionId, StringComparison.Ordinal));
            log.Entries.Should().Contain(e => e.Method == "Debug" && e.Args.Contains(SessionId));
        }

        private class CapturingLogger : DispatchProxy
        {
            public List<(string Method, object?[] Args)> Entries { get; } = [];

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                if (targetMethod!.Name != "IsEnabled")
                {
                    Entries.Add((targetMethod.Name, (args ?? []).SelectMany(a => a is object?[] arr ? arr : [a]).ToArray()));
                }

                return targetMethod.ReturnType == typeof(bool) ? true : null;
            }
        }

        private class NoopProxy : DispatchProxy
        {
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
        }

        internal sealed class FakeStripeHandler(string sessionStatus, HttpStatusCode respondWith = HttpStatusCode.OK) : HttpMessageHandler
        {
            private readonly ConcurrentQueue<string> _requests = new();

            private readonly ConcurrentQueue<string?> _authorizations = new();

            public IReadOnlyCollection<string> Requests => _requests;

            public IReadOnlyCollection<string?> Authorizations => _authorizations;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                _authorizations.Enqueue(request.Headers.Authorization?.ToString());
                _requests.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");
                var status = request.RequestUri.AbsolutePath.EndsWith("/expire", StringComparison.Ordinal) ? "expired" : sessionStatus;
                return Task.FromResult(new HttpResponseMessage(respondWith)
                {
                    Content = new StringContent(respondWith != HttpStatusCode.OK
                        ? $"{{\"error\":{{\"type\":\"invalid_request_error\",\"code\":\"resource_missing\",\"message\":\"No such checkout.session: '{SessionId}'\"}}}}"
                        : $"{{\"id\":\"{SessionId}\",\"object\":\"checkout.session\",\"status\":\"{status}\"}}", Encoding.UTF8, "application/json"),
                });
            }
        }
    }
}
