extern alias Worker;

using System.Collections.Generic;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that with a single media type the worker returns it whatever the file name is: 'a.epw', 'a' and null all give that one media type.
        /// </summary>
        [Fact]
        public void NodeWorkerStep_MediaTypeSingle()
        {
            IReadOnlyList<string> mediaTypes = ["application/epw+zip"];

            Assert.Equal("application/epw+zip", Worker::DiGi.Node.Worker.Query.MediaType("a.epw", mediaTypes));
            Assert.Equal("application/epw+zip", Worker::DiGi.Node.Worker.Query.MediaType("a", mediaTypes));
            Assert.Equal("application/epw+zip", Worker::DiGi.Node.Worker.Query.MediaType(null, mediaTypes));
        }

        /// <summary>
        /// Verifies that with the media types text/csv and Application/JSON the worker returns text/csv for 'a.CSV' and Application/JSON as written in the list for 'b.json', null for 'a.png', 'a.epw', 'a' and null, and null for 'a.csv' when the list is empty.
        /// </summary>
        [Fact]
        public void NodeWorkerStep_MediaTypeByEnding()
        {
            IReadOnlyList<string> mediaTypes = ["text/csv", "Application/JSON"];

            Assert.Equal("text/csv", Worker::DiGi.Node.Worker.Query.MediaType("a.CSV", mediaTypes));
            Assert.Equal("Application/JSON", Worker::DiGi.Node.Worker.Query.MediaType("b.json", mediaTypes));
            Assert.Null(Worker::DiGi.Node.Worker.Query.MediaType("a.png", mediaTypes));
            Assert.Null(Worker::DiGi.Node.Worker.Query.MediaType("a.epw", mediaTypes));
            Assert.Null(Worker::DiGi.Node.Worker.Query.MediaType("a", mediaTypes));
            Assert.Null(Worker::DiGi.Node.Worker.Query.MediaType(null, mediaTypes));

            Assert.Null(Worker::DiGi.Node.Worker.Query.MediaType("a.csv", []));
        }
    }
}
