using DiGi.Core.xUnit;

// Declared in the Xunit namespace beside [SkippableFact], for the reason given in DiGi.Core.xUnit's MediumFactAttribute.cs.
namespace Xunit
{
    /// <summary>
    /// A <see cref="SkippableFactAttribute"/> for a <see cref="TestDuration.Long"/> test (more than 30 s).
    /// <para>Skipped unless <see cref="Query.MaxTestDuration"/> is <see cref="TestDuration.Long"/>;
    /// <see cref="Skip"/> calls inside the test keep working.</para>
    /// </summary>
    public sealed class LongSkippableFactAttribute : SkippableFactAttribute
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="LongSkippableFactAttribute"/> class, setting <see cref="FactAttribute.Skip"/> from <see cref="Query.SkipReason(TestDuration)"/>.
        /// </summary>
        public LongSkippableFactAttribute()
        {
            Skip = Query.SkipReason(TestDuration.Long);
        }
    }
}
