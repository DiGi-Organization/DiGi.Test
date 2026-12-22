using System;
using System.Globalization;
using System.Threading;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the cursor of the older events gives back the serial and the id it was made of, under a culture that writes numbers differently too.
        /// </summary>
        [Fact]
        public void NodeEventCursor_RoundTrip()
        {
            DateTimeOffset createdAt = new DateTimeOffset(2026, 12, 22, 10, 30, 15, TimeSpan.Zero).AddTicks(1234560);
            Guid id = Guid.NewGuid();
            long serial = Query.NodeEventSerial(createdAt)!.Value;

            CultureInfo cultureInfo = Thread.CurrentThread.CurrentCulture;
            try
            {
                foreach (string name in new[] { string.Empty, "pl-PL" })
                {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(name);

                    string cursor = Query.NodeEventCursor(serial, id);

                    Assert.Equal($"{serial.ToString(CultureInfo.InvariantCulture)}.{id:N}", cursor);
                    Assert.True(Query.TryNodeEventCursor(cursor, out DateTimeOffset createdAt_Read, out Guid id_Read));
                    Assert.Equal((createdAt, id), (createdAt_Read, id_Read));
                }
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = cultureInfo;
            }
        }

        /// <summary>
        /// Verifies that a text that is no cursor is refused: a serial alone, a negative or too large one, another form of the id and nothing at all.
        /// </summary>
        /// <param name="cursor">The text.</param>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("1766398215000000")]
        [InlineData("-1.0f8fad5bd9cb469fa16570867728950e")]
        [InlineData("9223372036854775807.0f8fad5bd9cb469fa16570867728950e")]
        [InlineData("1766398215000000.0f8fad5b-d9cb-469f-a165-70867728950e")]
        [InlineData("1766398215000000.abc")]
        [InlineData("abc.0f8fad5bd9cb469fa16570867728950e")]
        [InlineData("1766398215000000.0f8fad5bd9cb469fa16570867728950e.1")]
        public void NodeEventCursor_Refused(string? cursor)
        {
            Assert.False(Query.TryNodeEventCursor(cursor, out _, out _));
        }
    }
}
