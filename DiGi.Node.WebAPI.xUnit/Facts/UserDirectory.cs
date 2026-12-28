using DiGi.Node.Classes;
using DiGi.Node.Interfaces;
using DiGi.Node.WebAPI.Classes;
using DiGi.PostgreSQL.Classes;
using DiGi.User.PostgreSQL.Classes;
using DiGi.User.WebAPI.xUnit;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves that <see cref="Modify.InitializeAsync(IServiceCollection)"/> registers the directory over the converter of the extension user, whichever of the two extensions is loaded first, and that there is none without that converter.
        /// </summary>
        [Fact]
        public async Task UserDirectory_Registration()
        {
            ServiceCollection serviceCollection_Missing = new();
            await serviceCollection_Missing.InitializeAsync();
            await using ServiceProvider serviceProvider_Missing = serviceCollection_Missing.BuildServiceProvider();
            Assert.Null(serviceProvider_Missing.GetService<IUserDirectory>());

            ServiceCollection serviceCollection_Before = new();
            serviceCollection_Before.AddSingleton(new UserPostgreSQLConverter(null));
            await serviceCollection_Before.InitializeAsync();
            await using ServiceProvider serviceProvider_Before = serviceCollection_Before.BuildServiceProvider();
            Assert.IsType<UserDirectory>(serviceProvider_Before.GetService<IUserDirectory>());

            ServiceCollection serviceCollection_After = new();
            await serviceCollection_After.InitializeAsync();
            serviceCollection_After.AddSingleton(new UserPostgreSQLConverter(null));
            await using ServiceProvider serviceProvider_After = serviceCollection_After.BuildServiceProvider();
            Assert.IsType<UserDirectory>(serviceProvider_After.GetService<IUserDirectory>());
        }

        /// <summary>
        /// Proves on every <c>node/user/</c> route that a host without the accounts of the extension user answers 503, and neither fails nor lets anybody in.
        /// </summary>
        [MediumFact]
        public async Task NodeUserRoutes_MissingUserDirectoryAnswers503()
        {
            // Takes away the directory of the host of the facts, so the one of InitializeAsync is left, and that has no converter to read with.
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(action_Services: x => x.Remove(x.Last(y => y.ServiceType == typeof(IUserDirectory))));
            Assert.Null(nodeWebAPIHost.Services.GetService<IUserDirectory>());

            string token = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            List<string> mismatches = [];
            foreach ((string method, string route) in UserRoutes(nodeWebAPIHost))
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), Regex.Replace(route, @"\{[^}]+\}", Guid.NewGuid().ToString()), token, UserRouteBody(method, route));
                if (httpResponseMessage.StatusCode != System.Net.HttpStatusCode.ServiceUnavailable)
                {
                    mismatches.Add($"{method} {route}: {(int)httpResponseMessage.StatusCode}");
                }
            }

            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        }

        /// <summary>
        /// Tests that a database that cannot be read is answered as a failed read - no account, no list, no shared data writer - and that a requested cancellation is rethrown.
        /// </summary>
        [MediumFact]
        public async Task UserDirectory_Unavailable()
        {
            // Nothing listens on port 1, so every read fails at the connection.
            ConnectionData connectionData = new("localhost", "xunit", "xunit", "xunit", 1);
            UserDirectory userDirectory = new(new UserPostgreSQLConverter(connectionData));

            Assert.Null(await userDirectory.TryGetUserAsync("xunit.directory@example.com"));
            Assert.Null(await userDirectory.TryGetUserAsync(1));
            Assert.Null(await userDirectory.ExistingUserIdsAsync([1]));
            Assert.False(await userDirectory.IsSharedDataWriterAsync(1));

            UserDirectory userDirectory_Unconfigured = new(new UserPostgreSQLConverter(null));
            Assert.Null(await userDirectory_Unconfigured.TryGetUserAsync("xunit.directory@example.com"));
            Assert.Null(await userDirectory_Unconfigured.TryGetUserAsync(1));

            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => userDirectory.ExistingUserIdsAsync([1], cancellationToken: cancellationTokenSource.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => userDirectory.TryGetUserAsync("xunit.directory@example.com", cancellationToken: cancellationTokenSource.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => userDirectory.TryGetUserAsync(1, cancellationToken: cancellationTokenSource.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => userDirectory.IsSharedDataWriterAsync(1, cancellationToken: cancellationTokenSource.Token));
        }

        /// <summary>
        /// Tests each read of the directory for a stored account and for a missing one against the database.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// </summary>
        [MediumFact]
        public async Task UserDirectory_RoundTrip()
        {
            // Another account than the one of DiGi.User.WebAPI.xUnit, which may run at the same time.
            const string email = "xunit.node.directory@example.com";

            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync(email, Core.xUnit.Query.UserFilesDirectory(typeof(Facts).Assembly));
            if (userWebAPITestUser is null)
            {
                return;
            }

            UserDirectory userDirectory = new(userWebAPITestUser.UserPostgreSQLConverter);

            NodeUser? nodeUser = (await userDirectory.TryGetUserAsync(email))?.NodeUser;
            Assert.NotNull(nodeUser);
            Assert.Equal(email, nodeUser.Email);
            Assert.Equal(email, (await userDirectory.TryGetUserAsync(nodeUser.UserId))?.NodeUser?.Email);
            Assert.Equal([nodeUser.UserId], await userDirectory.ExistingUserIdsAsync([nodeUser.UserId, int.MaxValue]));

            Assert.False(await userDirectory.IsSharedDataWriterAsync(nodeUser.UserId));
            Assert.True(await userWebAPITestUser.UserPostgreSQLConverter.SetSharedDataWriterAsync(email, true));
            Assert.True(await userDirectory.IsSharedDataWriterAsync(nodeUser.UserId));

            // A read that was made and found nothing is an answer, unlike a read that failed.
            NodeUserResult? nodeUserResult_Email = await userDirectory.TryGetUserAsync("xunit.directory.nobody@example.com");
            Assert.NotNull(nodeUserResult_Email);
            Assert.Null(nodeUserResult_Email.NodeUser);
            NodeUserResult? nodeUserResult_UserId = await userDirectory.TryGetUserAsync(int.MaxValue);
            Assert.NotNull(nodeUserResult_UserId);
            Assert.Null(nodeUserResult_UserId.NodeUser);
            Assert.False(await userDirectory.IsSharedDataWriterAsync(int.MaxValue));

            List<int>? existingUserIds = await userDirectory.ExistingUserIdsAsync([int.MaxValue]);
            Assert.NotNull(existingUserIds);
            Assert.Empty(existingUserIds);
        }
    }
}
