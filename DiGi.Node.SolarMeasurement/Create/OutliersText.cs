using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Create
    {
        /// <summary>
        /// Writes every outlier of every comparison as one CSV line.
        /// </summary>
        /// <param name="solarLabelComparisons">The comparisons of the labels.</param>
        /// <returns>The CSV text, with the invariant culture and lines ending with '\n'.</returns>
        public static string OutliersText(IEnumerable<Classes.SolarLabelComparison> solarLabelComparisons)
        {
            StringBuilder stringBuilder = new();
            stringBuilder.Append("label,building,radius,surface,quantity,hour,value_reference,value,difference").Append('\n');
            foreach (Classes.SolarLabelComparison solarLabelComparison in solarLabelComparisons)
            {
                foreach (Classes.SolarOutlier solarOutlier in solarLabelComparison.Outliers)
                {
                    stringBuilder.Append(Text(solarLabelComparison.SolarMachine.Label))
                        .Append(',')
                        .Append(Text(solarOutlier.Reference))
                        .Append(',')
                        .Append(solarOutlier.Radius.ToString("R", CultureInfo.InvariantCulture))
                        .Append(',')
                        .Append(Text(solarOutlier.SurfaceReference))
                        .Append(',')
                        .Append(Text(solarOutlier.Quantity))
                        .Append(',')
                        .Append(solarOutlier.Hour.HasValue ? solarOutlier.Hour.Value.ToString(CultureInfo.InvariantCulture) : string.Empty)
                        .Append(',')
                        .Append(solarOutlier.Value_Reference.ToString("R", CultureInfo.InvariantCulture))
                        .Append(',')
                        .Append(solarOutlier.Value.ToString("R", CultureInfo.InvariantCulture))
                        .Append(',')
                        .Append((solarOutlier.Value - solarOutlier.Value_Reference).ToString("R", CultureInfo.InvariantCulture))
                        .Append('\n');
                }
            }

            return stringBuilder.ToString();

            static string Text(string? text)
            {
                if (text == null)
                {
                    return string.Empty;
                }

                if (text.IndexOf(',') < 0 && text.IndexOf('"') < 0 && text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0)
                {
                    return text;
                }

                return "\"" + text.Replace("\"", "\"\"") + "\"";
            }
        }
    }
}