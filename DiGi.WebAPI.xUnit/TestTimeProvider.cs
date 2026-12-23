using System;

namespace DiGi.WebAPI.xUnit
{
    /// <summary>
    /// A clock that moves only when a fact moves it.
    /// </summary>
    public sealed class TestTimeProvider : TimeProvider
    {
        private long timestamp;

        /// <inheritdoc/>
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>
        /// Moves the clock forward.
        /// </summary>
        /// <param name="timeSpan">How far.</param>
        public void Advance(TimeSpan timeSpan)
        {
            timestamp += timeSpan.Ticks;
        }

        /// <inheritdoc/>
        public override long GetTimestamp()
        {
            return timestamp;
        }
    }
}
