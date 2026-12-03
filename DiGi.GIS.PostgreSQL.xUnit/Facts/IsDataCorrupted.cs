using Npgsql;
using System;
using System.IO;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// <see cref="Query.IsDataCorrupted(Exception?)"/> answers true only for the server's unreadable-data errors - <c>XX001</c> (both production messages of DiGi.GIS.PostgreSQL#178) and <c>XX002</c> - also when wrapped, and false for the failures that must still stop the acquisition backfill: a lost connection, an administrator shutdown, a statement timeout, a missing table, a non-server exception and null.
        /// </summary>
        [Fact]
        public void IsDataCorrupted()
        {
            PostgresException postgresException_Chunk = new("unexpected chunk number 11 (expected 0) for toast value 37360157 in pg_toast_5399192", "ERROR", "ERROR", "XX001");
            PostgresException postgresException_Pglz = new("compressed pglz data is corrupt", "ERROR", "ERROR", "XX001");
            PostgresException postgresException_Index = new("index contains unexpected zero page", "ERROR", "ERROR", "XX002");

            Assert.True(postgresException_Chunk.IsDataCorrupted());
            Assert.True(postgresException_Pglz.IsDataCorrupted());
            Assert.True(postgresException_Index.IsDataCorrupted());
            Assert.True(new InvalidOperationException("wrapped", postgresException_Chunk).IsDataCorrupted());

            Assert.False(new PostgresException("terminating connection due to administrator command", "FATAL", "FATAL", "57P01").IsDataCorrupted());
            Assert.False(new PostgresException("canceling statement due to statement timeout", "ERROR", "ERROR", "57014").IsDataCorrupted());
            Assert.False(new PostgresException("relation does not exist", "ERROR", "ERROR", "42P01").IsDataCorrupted());
            Assert.False(new PostgresException("internal error", "ERROR", "ERROR", "XX000").IsDataCorrupted());
            Assert.False(new NpgsqlException("Exception while reading from stream", new IOException("connection reset")).IsDataCorrupted());
            Assert.False(new OperationCanceledException().IsDataCorrupted());
            Assert.False(((Exception?)null).IsDataCorrupted());
        }
    }
}
