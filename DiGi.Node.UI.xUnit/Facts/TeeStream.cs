using DiGi.Node.UI.Classes;
using System;
using System.IO;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that reading a 100000 byte MemoryStream through a TeeStream in 1000 byte chunks until Read gives 0 copies every byte to the target, that Position ends at 100000 and that source and target stay usable after the TeeStream is disposed.
        /// </summary>
        [Fact]
        public void TeeStream_Copies()
        {
            byte[] bytes = new byte[100000];
            new Random(0).NextBytes(bytes);
            using MemoryStream stream_Source = new(bytes);
            using MemoryStream stream_Target = new();
            using MemoryStream stream_Read = new();
            TeeStream teeStream = new(stream_Source, stream_Target, null);

            byte[] buffer = new byte[1000];
            int read;
            while ((read = teeStream.Read(buffer, 0, buffer.Length)) != 0)
            {
                stream_Read.Write(buffer, 0, read);
            }

            teeStream.Dispose();

            Assert.Equal(100000L, teeStream.Position);
            Assert.Equal(100000L, stream_Source.Position);
            Assert.Equal(bytes, stream_Read.ToArray());
            Assert.Equal(bytes, stream_Target.ToArray());

            Assert.True(stream_Source.CanRead);
            Assert.True(stream_Target.CanWrite);
            stream_Source.Position = 0;
            Assert.Equal(1, stream_Source.Read(buffer, 0, 1));
            stream_Target.WriteByte(1);
            Assert.Equal(100001L, stream_Target.Length);
        }

        /// <summary>
        /// Verifies that when func_HasSpace gives false the first Read throws an IOException and the target stays empty.
        /// </summary>
        [Fact]
        public void TeeStream_NoSpace()
        {
            using MemoryStream stream_Source = new(new byte[100000]);
            using MemoryStream stream_Target = new();
            using TeeStream teeStream = new(stream_Source, stream_Target, () => false);

            Assert.Throws<IOException>(() => teeStream.Read(new byte[1000], 0, 1000));
            Assert.Equal(0L, stream_Target.Length);
        }

        /// <summary>
        /// Verifies that the stream is read-only: CanRead is true, CanSeek and CanWrite are false and Length, Seek, SetLength and Write throw NotSupportedException.
        /// </summary>
        [Fact]
        public void TeeStream_ReadOnly()
        {
            using MemoryStream stream_Source = new(new byte[100000]);
            using MemoryStream stream_Target = new();
            using TeeStream teeStream = new(stream_Source, stream_Target, null);

            Assert.True(teeStream.CanRead);
            Assert.False(teeStream.CanSeek);
            Assert.False(teeStream.CanWrite);
            Assert.Throws<NotSupportedException>(() => teeStream.Length);
            Assert.Throws<NotSupportedException>(() => teeStream.Seek(0, SeekOrigin.Begin));
            Assert.Throws<NotSupportedException>(() => teeStream.SetLength(1));
            Assert.Throws<NotSupportedException>(() => teeStream.Write(new byte[1], 0, 1));
        }
    }
}
