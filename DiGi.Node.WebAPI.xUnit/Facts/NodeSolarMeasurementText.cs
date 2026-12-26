using DiGi.Node.SolarMeasurement.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the percentile by the nearest rank: one of the values and never a number between two, for unsorted, single and no values, without a change of the input; a share outside 0 to 1 is refused.
        /// </summary>
        [Fact]
        public void NodeSolarMeasurementText_Percentile()
        {
            List<double> values = [.. Enumerable.Range(1, 100).Select(x => (double)x)];
            Random random = new(1);
            for (int i = values.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (values[i], values[j]) = (values[j], values[i]);
            }

            List<double> values_Original = [.. values];
            Assert.Equal(50, SolarMeasurement.Query.Percentile(values, 0.5));
            Assert.Equal(99, SolarMeasurement.Query.Percentile(values, 0.99));
            Assert.Equal(100, SolarMeasurement.Query.Percentile(values, 1));
            Assert.Equal(1, SolarMeasurement.Query.Percentile(values, 0));
            Assert.Equal(values_Original, values);

            Assert.Equal(0, SolarMeasurement.Query.Percentile([], 0.5));

            List<double> values_Single = [42];
            Assert.Equal(42, SolarMeasurement.Query.Percentile(values_Single, 0));
            Assert.Equal(42, SolarMeasurement.Query.Percentile(values_Single, 0.5));
            Assert.Equal(42, SolarMeasurement.Query.Percentile(values_Single, 1));

            Assert.Throws<ArgumentOutOfRangeException>(() => SolarMeasurement.Query.Percentile(values, -0.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SolarMeasurement.Query.Percentile(values, 1.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SolarMeasurement.Query.Percentile(values, double.NaN));
        }

        /// <summary>
        /// Verifies the list of outliers as CSV: empty fields for a value of the whole building or year, numbers with a point also under Polish settings, and quotes around a text with a comma or a quote.
        /// </summary>
        [Fact]
        public void NodeSolarMeasurementText_Outliers()
        {
            SolarLabelComparison solarLabelComparison = new(MeasurementMachine("Machine A"));
            solarLabelComparison.Outliers.Add(new SolarOutlier("Building 1", 10, null, "Irradiance", null, 0.5, 0.25));
            solarLabelComparison.Outliers.Add(new SolarOutlier("Building \"A\", North", 20, "Surface 1", "Temperature", 42, 1, 2));
            List<SolarLabelComparison> solarLabelComparisons = [solarLabelComparison];

            CultureInfo cultureInfo_CurrentCulture = CultureInfo.CurrentCulture;
            string outliersText;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
                outliersText = SolarMeasurement.Create.OutliersText(solarLabelComparisons);
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo_CurrentCulture;
            }

            Assert.Equal("label,building,radius,surface,quantity,hour,value_reference,value,difference\nMachine A,Building 1,10,,Irradiance,,0.5,0.25,-0.25\nMachine A,\"Building \"\"A\"\", North\",20,Surface 1,Temperature,42,1,2,1\n", outliersText);

            Assert.Equal("label,building,radius,surface,quantity,hour,value_reference,value,difference\n", SolarMeasurement.Create.OutliersText([]));
        }
    }
}
