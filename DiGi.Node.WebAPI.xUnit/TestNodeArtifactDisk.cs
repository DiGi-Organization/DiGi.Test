using DiGi.Node.WebAPI.Classes;

namespace DiGi.Node.WebAPI.xUnit
{
    /// <summary>
    /// A disk for the artifacts whose free space a fact chooses, so no fact depends on the computer it runs on.
    /// </summary>
    internal sealed class TestNodeArtifactDisk : NodeArtifactDisk
    {
        /// <summary>
        /// Gets or sets the free space in GB, or null for a disk that cannot be measured. The disk has 400 GB, so the default settings keep 50 of them free.
        /// </summary>
        public long? FreeGigabytes { get; set; } = 400;

        /// <inheritdoc/>
        public override (long FreeBytes, long TotalBytes)? Space(string directory)
        {
            return FreeGigabytes is long freeGigabytes ? (freeGigabytes * DiGi.Node.Constants.Limit.GigabyteBytes, 400 * DiGi.Node.Constants.Limit.GigabyteBytes) : null;
        }
    }
}
