using DiGi.GIS.PostgreSQL.Solar.Compute;
using System;
using System.Collections.Generic;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <c>Query.IsOutOfMemory</c>, the decision behind recognising which building and radius solves of a batch ran out of memory (DiGi-Organization/DiGi.Node#59).
        /// <para>True for a plain <see cref="OutOfMemoryException"/>, for one wrapped as the <see cref="Exception.InnerException"/> of another exception, for one among the <see cref="AggregateException.InnerExceptions"/> of an aggregate, and for one two links deep in an inner exception chain; false for null, for an ordinary exception and for an aggregate of ordinary exceptions. An aggregate whose <see cref="AggregateException.InnerExceptions"/> names itself does not loop.</para>
        /// </summary>
        [Fact]
        public void Query_IsOutOfMemory()
        {
#pragma warning disable CA2201 // OutOfMemoryException is reserved by the runtime; the fact needs instances to classify against
            OutOfMemoryException outOfMemoryException = new();
            Assert.True(outOfMemoryException.IsOutOfMemory());

            InvalidOperationException invalidOperationException = new("wrapped", new OutOfMemoryException());
            Assert.True(invalidOperationException.IsOutOfMemory());

            AggregateException aggregateException = new([new InvalidOperationException("inner"), new OutOfMemoryException()]);
            Assert.True(aggregateException.IsOutOfMemory());

            InvalidOperationException invalidOperationException_Deep = new("outer", new InvalidOperationException("middle", new OutOfMemoryException()));
            Assert.True(invalidOperationException_Deep.IsOutOfMemory());

            Assert.False(((Exception?)null).IsOutOfMemory());

            InvalidOperationException invalidOperationException_Ordinary = new("ordinary");
            Assert.False(invalidOperationException_Ordinary.IsOutOfMemory());

            AggregateException aggregateException_Ordinary = new(new List<Exception> { new InvalidOperationException("one"), new InvalidOperationException("two") });
            Assert.False(aggregateException_Ordinary.IsOutOfMemory());

            // An aggregate listing itself among its inner exceptions must not loop (the classification walks them all).
            List<Exception> exceptions = [];
            AggregateException aggregateException_Self = new(exceptions);
            exceptions.Add(aggregateException_Self);
            Assert.False(aggregateException_Self.IsOutOfMemory());
#pragma warning restore CA2201
        }
    }
}
