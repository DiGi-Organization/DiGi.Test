using DiGi.WebAPI.Interfaces;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.DevelopmentServer.Classes
{
    /// <summary>
    /// Says that no session of the account was ended early. Without a provider the service refuses every session.
    /// </summary>
    public sealed class DevelopmentSessionsValidFromProvider : ISessionsValidFromProvider
    {
        /// <inheritdoc/>
        public Task<DateTimeOffset?> SessionsValidFromAsync(string email, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<DateTimeOffset?>(null);
        }
    }
}
