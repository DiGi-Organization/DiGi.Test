using DiGi.WebAPI.Interfaces;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    /// <summary>
    /// Stands in for the database read of <c>users.sessions_valid_from</c>, for the facts that have to pass the session
    /// check without a database, or to decide what it reads.
    /// </summary>
    internal sealed class UserWebAPISessionsValidFromProvider : ISessionsValidFromProvider
    {
        /// <summary>
        /// Gets or sets the moment every account's sessions became valid; null ends none.
        /// </summary>
        public DateTimeOffset? ValidFrom { get; set; }

        /// <summary>
        /// Gets or sets whether the read fails, as with an unreachable database.
        /// </summary>
        public bool Fails { get; set; }

        /// <inheritdoc/>
        public Task<DateTimeOffset?> SessionsValidFromAsync(string email, CancellationToken cancellationToken = default)
        {
            if (Fails)
            {
                throw new TimeoutException("The user database does not answer.");
            }

            return Task.FromResult(ValidFrom);
        }
    }
}
