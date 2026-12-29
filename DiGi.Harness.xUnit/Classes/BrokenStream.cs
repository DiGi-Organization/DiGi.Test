using System.Text;

namespace DiGi.Harness.xUnit
{
    /// <summary>
    /// A stream that gives a text and then fails, as a dropped connection does.
    /// </summary>
    public sealed class BrokenStream : MemoryStream
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="BrokenStream"/> class.
        /// </summary>
        /// <param name="text">The text given before the failure.</param>
        public BrokenStream(string text)
            : base(Encoding.UTF8.GetBytes(text))
        {
        }

        /// <inheritdoc/>
        public override int Read(byte[] buffer, int offset, int count)
        {
            int result = base.Read(buffer, offset, count);
            return result == 0 ? throw new IOException("The connection dropped.") : result;
        }

        /// <inheritdoc/>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int result = await base.ReadAsync(buffer, cancellationToken);
            return result == 0 ? throw new IOException("The connection dropped.") : result;
        }
    }
}
