using DiGi.Core.Classes;

namespace DiGi.Core.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the Clamp method returns the minimum value when the given value is below the bounds, for both int and double.
        /// </summary>
        [Fact]
        public void Clamp_Below()
        {
            int int_Value = -10;
            int int_Min = 0;
            int int_Max = 100;
            Assert.Equal(int_Min, int_Value.Clamp(int_Min, int_Max));

            double double_Value = -10.5;
            double double_Min = 0.0;
            double double_Max = 100.0;
            Assert.Equal(double_Min, double_Value.Clamp(double_Min, double_Max));
        }

        /// <summary>
        /// Tests that the Clamp method returns the given value unchanged when it is inside the bounds, for both int and double.
        /// </summary>
        [Fact]
        public void Clamp_Inside()
        {
            int int_Value = 50;
            int int_Min = 0;
            int int_Max = 100;
            Assert.Equal(int_Value, int_Value.Clamp(int_Min, int_Max));

            double double_Value = 50.5;
            double double_Min = 0.0;
            double double_Max = 100.0;
            Assert.Equal(double_Value, double_Value.Clamp(double_Min, double_Max));
        }

        /// <summary>
        /// Tests that the Clamp method returns the maximum value when the given value is above the bounds, for both int and double.
        /// </summary>
        [Fact]
        public void Clamp_Above()
        {
            int int_Value = 110;
            int int_Min = 0;
            int int_Max = 100;
            Assert.Equal(int_Max, int_Value.Clamp(int_Min, int_Max));

            double double_Value = 110.5;
            double double_Min = 0.0;
            double double_Max = 100.0;
            Assert.Equal(double_Max, double_Value.Clamp(double_Min, double_Max));
        }

        /// <summary>
        /// Tests that the Clamp method returns the given value unchanged when it is equal to one of the bounds, for both int and double.
        /// </summary>
        [Fact]
        public void Clamp_EqualToBound()
        {
            int int_Min = 0;
            int int_Max = 100;
            Assert.Equal(int_Min, int_Min.Clamp(int_Min, int_Max));
            Assert.Equal(int_Max, int_Max.Clamp(int_Min, int_Max));

            double double_Min = 0.0;
            double double_Max = 100.0;
            Assert.Equal(double_Min, double_Min.Clamp(double_Min, double_Max));
            Assert.Equal(double_Max, double_Max.Clamp(double_Min, double_Max));
        }

        /// <summary>
        /// Tests that the Clamp method limits the values of a Range to the specified bounds when the range is partly outside them.
        /// </summary>
        [Fact]
        public void Clamp_Range_PartlyOutsideBounds()
        {
            Range<int> range_Int = new(-5, 15);
            Range<int>? range_Int_Clamped = range_Int.Clamp(0, 10);
            Assert.NotNull(range_Int_Clamped);
            Assert.Equal(0, range_Int_Clamped.Min);
            Assert.Equal(10, range_Int_Clamped.Max);

            Range<double> range_Double = new(-5.5, 15.5);
            Range<double>? range_Double_Clamped = range_Double.Clamp(0.0, 10.0);
            Assert.NotNull(range_Double_Clamped);
            Assert.Equal(0.0, range_Double_Clamped.Min);
            Assert.Equal(10.0, range_Double_Clamped.Max);
        }

        /// <summary>
        /// Tests that the Clamp method returns null when the given range is null.
        /// </summary>
        [Fact]
        public void Clamp_Range_Null()
        {
            Range<int>? range_Null = null;
            Range<int>? range_Int_Clamped = range_Null.Clamp(0, 10);
            Assert.Null(range_Int_Clamped);

            Range<double>? range_Double_Null = null;
            Range<double>? range_Double_Clamped = range_Double_Null.Clamp(0.0, 10.0);
            Assert.Null(range_Double_Clamped);
        }
    }
}
