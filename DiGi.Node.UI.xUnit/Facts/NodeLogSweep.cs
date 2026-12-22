using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Days before today get the name of the application and go after LogDays; today's file and files of another name stay.
        /// </summary>
        /// <param name="days">The LogDays setting, at both ends of its range.</param>
        [Theory]
        [InlineData(7)]
        [InlineData(90)]
        public void NodeLogSweep_KeepsLogDays(int days)
        {
            string directory = NewNodeDirectory();
            try
            {
                DateTime today = new(2026, 12, 22, 15, 30, 0);
                string Logger(int age, string suffix = "") => "log-" + today.AddDays(-age).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + suffix + ".txt";
                string Swept(int age, string suffix = "") => "DiGi.Node.UI-" + today.AddDays(-age).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + suffix + ".log";

                string[] names_Before =
                [
                    Logger(0), Logger(1), Logger(1, "_001"), Logger(days), Logger(days + 1),
                    Swept(2), Swept(days - 1), Swept(days + 1, "_001"), Swept(400),
                    "notes.txt", "log-20000101.bak", "other-2000-01-01.log"
                ];
                foreach (string name in names_Before)
                {
                    File.WriteAllText(Path.Combine(directory, name), name);
                }

                Modify.SweepLogs(directory, days, today);
                Modify.SweepLogs(directory, days, today);

                List<string> names_Expected = [Logger(0), Swept(1), Swept(1, "_001"), Swept(days), Swept(2), Swept(days - 1), "notes.txt", "log-20000101.bak", "other-2000-01-01.log"];
                Assert.Equal(names_Expected.Order(StringComparer.Ordinal), Directory.GetFiles(directory).Select(x => Path.GetFileName(x)).Order(StringComparer.Ordinal));
                Assert.Equal(Logger(1), File.ReadAllText(Path.Combine(directory, Swept(1))));

                Modify.SweepLogs(Path.Combine(directory, "missing"), days, today);
                Modify.SweepLogs(null, days, today);
                Assert.False(Directory.Exists(Path.Combine(directory, "missing")));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
