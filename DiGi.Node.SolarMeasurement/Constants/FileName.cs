namespace DiGi.Node.SolarMeasurement.Constants
{
    /// <summary>
    /// The names of the files and folders of a measurement in the git-ignored <c>user files</c>.
    /// </summary>
    public static class FileName
    {
        /// <summary>
        /// The folder of a measurement.
        /// </summary>
        public const string Directory = "Node_SolarMeasurement";

        /// <summary>
        /// The folder of the answers <c>CaptureSolarMeasurement.ps1</c> keeps.
        /// </summary>
        public const string Captured = "captured";

        /// <summary>
        /// What the script captured: the tiles and their files.
        /// </summary>
        public const string Capture = "capture.json";

        /// <summary>
        /// The folder every machine solves.
        /// </summary>
        public const string Set = "set";

        /// <summary>
        /// The description of the set, beside its tiles.
        /// </summary>
        public const string SetDescription = "set.json";

        /// <summary>
        /// The folder of the results, one folder per label in it.
        /// </summary>
        public const string Results = "results";

        /// <summary>
        /// The description of the machine a label was solved on, beside its results.
        /// </summary>
        public const string Machine = "machine.json";

        /// <summary>
        /// The report of the comparison.
        /// </summary>
        public const string Report = "report.md";

        /// <summary>
        /// Every value beyond a limit.
        /// </summary>
        public const string Outliers = "outliers.csv";
    }
}
