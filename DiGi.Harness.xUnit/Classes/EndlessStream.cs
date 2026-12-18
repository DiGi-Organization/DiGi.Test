using System.Text;

namespace DiGi.Harness.xUnit
{
    /// <summary>
    /// A read-only stream that keeps producing text chunks, standing in for a model that never stops. It ends after a number of bytes, so that a reader without a limit finishes and can be told apart by <see cref="Exhausted"/>.
    /// </summary>
    public sealed class EndlessStream : Stream
    {
        private readonly Func<int, string> func;
        private readonly long maxBytes;

        private byte[] bytes = [];
        private int index;
        private long position;
        private int offset_Chunk;

        /// <summary>
        /// Initializes a new instance of the <see cref="EndlessStream"/> class.
        /// </summary>
        /// <param name="func">The function producing the chunk with the given index.</param>
        /// <param name="maxBytes">The number of bytes after which the stream ends.</param>
        public EndlessStream(Func<int, string> func, long maxBytes)
        {
            this.func = func;
            this.maxBytes = maxBytes;
        }

        /// <summary>
        /// Gets whether the reader read the stream to its end.
        /// </summary>
        public bool Exhausted { get; private set; }

        /// <inheritdoc/>
        public override bool CanRead => true;

        /// <inheritdoc/>
        public override bool CanSeek => false;

        /// <inheritdoc/>
        public override bool CanWrite => false;

        /// <inheritdoc/>
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc/>
        public override long Position { get => position; set => throw new NotSupportedException(); }

        /// <inheritdoc/>
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (position >= maxBytes)
            {
                Exhausted = true;
                return 0;
            }

            if (offset_Chunk >= bytes.Length)
            {
                bytes = Encoding.UTF8.GetBytes(func(index));
                index++;
                offset_Chunk = 0;
            }

            int result = Math.Min(count, bytes.Length - offset_Chunk);
            Array.Copy(bytes, offset_Chunk, buffer, offset, result);
            offset_Chunk += result;
            position += result;
            return result;
        }

        /// <inheritdoc/>
        public override void Flush()
        {
        }

        /// <inheritdoc/>
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc/>
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc/>
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
