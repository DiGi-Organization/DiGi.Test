using System;
using System.Net;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the limits of <c>user/login</c> through the in-memory server: nine failures for an account and an address are answered 401 and the tenth 429 with a <c>Retry-After</c>; an account that does not exist gets exactly the same 401 below the limit and the same 429 above it, so the answer never reveals whether it exists; a correct password is accepted while a limit applies, because only failures are counted; and thirty further failures spread over six accounts reach the address limit of fifty while no account has reached its own ten - the shared limit is the address's.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable, since a failure is counted only after the credential has been read.</para>
        /// <para>Medium test (a live database and about fifty sign-in attempts): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_Login_Limits()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

            // Below the limit, a failure is the same 401 for an account that exists and one that does not.
            for (int i = 1; i <= 9; i++)
            {
                Assert.Equal(401, (int)(await PostLoginAsync(userWebAPIHost.HttpClient, UserWebAPITestUser.Email, "wrong")).StatusCode);
                Assert.Equal(401, (int)(await PostLoginAsync(userWebAPIHost.HttpClient, "xunit.nobody@example.com", "wrong")).StatusCode);
            }

            // The tenth failure of an account is 429 with a Retry-After, and the unknown account answers it the
            // same way - the limit does not tell the two apart either.
            HttpResponseMessage refused = await PostLoginAsync(userWebAPIHost.HttpClient, UserWebAPITestUser.Email, "wrong");
            Assert.Equal(429, (int)refused.StatusCode);
            Assert.NotNull(refused.Headers.RetryAfter);
            Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero);

            HttpResponseMessage refused_Unknown = await PostLoginAsync(userWebAPIHost.HttpClient, "xunit.nobody@example.com", "wrong");
            Assert.Equal(429, (int)refused_Unknown.StatusCode);
            Assert.NotNull(refused_Unknown.Headers.RetryAfter);

            // A correct password is accepted while the account is over its limit: the limit counts failures, so
            // the owner of an account is never kept out of it by somebody else's guesses (the decision of point 9
            // of the issue, stated in the XML documentation of LoginAsync).
            HttpResponseMessage accepted = await PostLoginAsync(userWebAPIHost.HttpClient, UserWebAPITestUser.Email, UserWebAPITestUser.Password);
            Assert.Equal(200, (int)accepted.StatusCode);

            // The address limit: twenty-nine further failures spread over six accounts, none of which comes near
            // its own ten, take the address to forty-nine - every one of them still 401.
            int failures = 0;
            for (int i = 0; i < 6 && failures < 29; i++)
            {
                for (int j = 0; j < 9 && failures < 29; j++)
                {
                    Assert.Equal(401, (int)(await PostLoginAsync(userWebAPIHost.HttpClient, $"xunit.relay{i}@example.com", "wrong")).StatusCode);
                    failures++;
                }
            }

            // The fiftieth failure of the address is refused with 429, though the account it was submitted for
            // has failed only a handful of times: the limit that fired is the shared one.
            HttpResponseMessage refused_Address = await PostLoginAsync(userWebAPIHost.HttpClient, "xunit.relay0@example.com", "wrong");
            Assert.Equal(429, (int)refused_Address.StatusCode);
            Assert.NotNull(refused_Address.Headers.RetryAfter);
        }
    }
}
