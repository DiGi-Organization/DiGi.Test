using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// 300,000 random bytes written in one call split into more than one part; every part file unpacks alone with a GZipStream, the parts one after the other equal the content, and StoredBytes read before Dispose equals the sum of the file lengths.
        /// </summary>
        [Fact]
        public void NodePartStream_SplitsIntoCompleteParts()
        {
            string directory = Directory.CreateTempSubdirectory("digi-node-").FullName;
            try
            {
                Random random = new(7);
                byte[] bytes = new byte[300_000];
                random.NextBytes(bytes);

                NodePartStream nodePartStream = new(directory, 3, 100_000, long.MaxValue);
                nodePartStream.Write(bytes, 0, bytes.Length);
                nodePartStream.Complete();
                long storedBytes = nodePartStream.StoredBytes;
                nodePartStream.Dispose();

                Assert.True(nodePartStream.PartCount > 1);

                List<byte> unpackedBytes = [];
                long fileBytesSum = 0;
                for (int number = 1; number <= nodePartStream.PartCount; number++)
                {
                    string partPath = DiGi.Node.UI.Query.OutputPartPath(directory, 3, number);
                    fileBytesSum += new FileInfo(partPath).Length;

                    using (FileStream fileStream = new(partPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (GZipStream gZipStream = new(fileStream, CompressionMode.Decompress))
                    using (MemoryStream memoryStream = new())
                    {
                        gZipStream.CopyTo(memoryStream);
                        unpackedBytes.AddRange(memoryStream.ToArray());
                    }
                }

                Assert.Equal(bytes, unpackedBytes.ToArray());
                Assert.Equal(fileBytesSum, storedBytes);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Nothing written and Complete(): PartCount is 1, the single part file is not empty and unpacks to nothing.
        /// </summary>
        [Fact]
        public void NodePartStream_Empty()
        {
            string directory = Directory.CreateTempSubdirectory("digi-node-").FullName;
            try
            {
                NodePartStream nodePartStream = new(directory, 3, 100_000, long.MaxValue);
                nodePartStream.Complete();
                Assert.Equal(1, nodePartStream.PartCount);
                nodePartStream.Dispose();

                string partPath = DiGi.Node.UI.Query.OutputPartPath(directory, 3, 1);
                byte[] partBytes = File.ReadAllBytes(partPath);
                Assert.True(partBytes.Length > 0);

                using (FileStream fileStream = new(partPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (GZipStream gZipStream = new(fileStream, CompressionMode.Decompress))
                using (MemoryStream memoryStream = new())
                {
                    gZipStream.CopyTo(memoryStream);
                    Assert.Empty(memoryStream.ToArray());
                }
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// 300,000 random bytes with maxStoredBytes 200,000 throw IOException and IsTooLarge is true; with maxStoredBytes 400,000 nothing throws and IsTooLarge is false.
        /// </summary>
        [Fact]
        public void NodePartStream_TooLarge()
        {
            string directory = Directory.CreateTempSubdirectory("digi-node-").FullName;
            try
            {
                Random random = new(7);
                byte[] bytes = new byte[300_000];
                random.NextBytes(bytes);

                NodePartStream nodePartStream = new(directory, 3, 100_000, 200_000);
                Assert.Throws<IOException>(() => nodePartStream.Write(bytes, 0, bytes.Length));
                Assert.True(nodePartStream.IsTooLarge);
                nodePartStream.Dispose();

                NodePartStream nodePartStream_Fits = new(directory, 4, 100_000, 400_000);
                nodePartStream_Fits.Write(bytes, 0, bytes.Length);
                nodePartStream_Fits.Complete();
                Assert.False(nodePartStream_Fits.IsTooLarge);
                nodePartStream_Fits.Dispose();
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}