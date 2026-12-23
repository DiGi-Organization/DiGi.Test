using DiGi.Node.Classes;
using DiGi.Node.Interfaces;
using DiGi.PostgreSQL.Classes;
using DiGi.User.PostgreSQL.Classes;
using DiGi.User.WebAPI.Classes;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="Modify.InitializeAsync(IServiceCollection)"/> registers the directory DiGi.Node reads accounts through; without it every node route of a signed-in user answered 401 and the web pages signed themselves out.
        /// </summary>
        [Fact]
        public async Task UserDirectory_Registration()
        {
            ServiceCollection serviceCollection = new();
            await serviceCollection.InitializeAsync();

            await using ServiceProvider serviceProvider = serviceCollection.BuildServiceProvider();
            Assert.IsType<UserDirectory>(serviceProvider.GetService<IUserDirectory>());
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
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            UserDirectory userDirectory = new(userWebAPITestUser.UserPostgreSQLConverter);

            NodeUser? nodeUser = (await userDirectory.TryGetUserAsync(UserWebAPITestUser.Email))?.NodeUser;
            Assert.NotNull(nodeUser);
            Assert.Equal(UserWebAPITestUser.Email, nodeUser.Email);
            Assert.Equal(UserWebAPITestUser.Email, (await userDirectory.TryGetUserAsync(nodeUser.UserId))?.NodeUser?.Email);
            Assert.Equal([nodeUser.UserId], await userDirectory.ExistingUserIdsAsync([nodeUser.UserId, int.MaxValue]));

            Assert.False(await userDirectory.IsSharedDataWriterAsync(nodeUser.UserId));
            Assert.True(await userWebAPITestUser.UserPostgreSQLConverter.SetSharedDataWriterAsync(UserWebAPITestUser.Email, true));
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
