// Declared in the Xunit namespace beside [SkippableFact], for the reason given in DiGi.Core.xUnit's MediumFactAttribute.cs.
// The DiGi.Core.xUnit names are qualified rather than imported: 'using DiGi.Core.xUnit;' is refused by CheckGuidelineRules.
namespace Xunit
{
    /// <summary>
    /// A <see cref="SkippableFactAttribute"/> for a <see cref="DiGi.Core.xUnit.TestDuration.Medium"/> test (2-30 s).
    /// <para>Skipped unless <see cref="DiGi.Core.xUnit.Query.MaxTestDuration"/> is <see cref="DiGi.Core.xUnit.TestDuration.Medium"/> (the default) or <see cref="DiGi.Core.xUnit.TestDuration.Long"/>;
    /// <see cref="Skip"/> calls inside the test keep working.</para>
    /// </summary>
    public sealed class MediumSkippableFactAttribute : SkippableFactAttribute
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="MediumSkippableFactAttribute"/> class, setting <see cref="FactAttribute.Skip"/> from <see cref="DiGi.Core.xUnit.Query.SkipReason(DiGi.Core.xUnit.TestDuration)"/>.
        /// </summary>
        public MediumSkippableFactAttribute()
        {
            Skip = DiGi.Core.xUnit.Query.SkipReason(DiGi.Core.xUnit.TestDuration.Medium);
        }
    }
}
