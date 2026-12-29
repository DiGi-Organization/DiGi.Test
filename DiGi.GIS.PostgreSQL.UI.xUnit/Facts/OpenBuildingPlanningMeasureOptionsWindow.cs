using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.UI.Windows;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Size = System.Windows.Size;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what OK reads from the planning measure window (DiGi-Organization/DiGi.GIS.PostgreSQL#128), through <c>TryGetOptions</c>: the defaults, lists typed with spaces and semicolons and a comma decimal under <c>pl-PL</c>, the box scope, Defaults, and refusals that leave the options as they were.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureOptionsWindow_TryGetOptions()
        {
            List<string> failures = [];

            Exception? exception = RunSTA(() =>
            {
                CultureInfo cultureInfo_Current = CultureInfo.CurrentCulture;
                try
                {
                    OpenBuildingPlanningMeasureOptionsWindow openBuildingPlanningMeasureOptionsWindow = new(null, OpenBuildingImportOptionsWindowCounties(5));
                    PostgreSQLOpenBuildingPlanningMeasureTaskOptions held = openBuildingPlanningMeasureOptionsWindow.PostgreSQLOpenBuildingPlanningMeasureTaskOptions;

                    Expect(openBuildingPlanningMeasureOptionsWindow.CheckBox_BDOT10k.IsChecked == true && openBuildingPlanningMeasureOptionsWindow.CheckBox_Microsoft.IsChecked == true, "not every dataset is checked by default");
                    Expect(openBuildingPlanningMeasureOptionsWindow.TextBoxControl_CellSizes.Value == "100 250 500 1000" && openBuildingPlanningMeasureOptionsWindow.TextBoxControl_MinAreas.Value == "0" && openBuildingPlanningMeasureOptionsWindow.TextBoxControl_MaxSearchDistance.Value == "500", "the proposed measures are not shown");

                    Expect(!openBuildingPlanningMeasureOptionsWindow.TryGetOptions(out string? message_NoCounty) && message_NoCounty is not null, "an empty county selection was accepted");

                    openBuildingPlanningMeasureOptionsWindow.ListBoxControl_Counties.SelectItems<AdministrativeAreal2DReference>(x => x.Id == 1001 || x.Id == 1003);
                    Expect(openBuildingPlanningMeasureOptionsWindow.TryGetOptions(out string? message_All) && message_All is null, $"a valid read was refused: {message_All}");
                    Expect(held.DatasetKeys is null, "every dataset checked was not stored as all");
                    Expect(held.CountyIds is HashSet<int> countyIds && countyIds.SetEquals([1001, 1003]) && held.BoundingBox2D is null, "the county scope was not stored");

                    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
                    openBuildingPlanningMeasureOptionsWindow.CheckBox_Overture.IsChecked = false;
                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_CellSizes.Value = "1000";
                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_MinAreas.Value = "0; 12,5 20";
                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_MaxSearchDistance.Value = "250";
                    openBuildingPlanningMeasureOptionsWindow.CheckBox_Persist.IsChecked = false;

                    Expect(openBuildingPlanningMeasureOptionsWindow.TryGetOptions(out string? message_Lists) && message_Lists is null, $"valid lists were refused: {message_Lists}");
                    Expect(held.DatasetKeys is HashSet<string> datasetKeys && datasetKeys.SetEquals(["bdot10k", "eubucco", "osm", "dbsm", "microsoft"]), "the dataset subset was not stored");
                    Expect(held.CellSizes is HashSet<int> cellSizes && cellSizes.SetEquals([1000]), "the cell sizes were not read");
                    Expect(held.MinAreas is HashSet<double> minAreas && minAreas.SetEquals([0, 12.5, 20]), "the minimum areas were not read");
                    Expect(held.MaxSearchDistance == 250 && !held.Persist, "the search distance or the store box was not read");

                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_MaxSearchDistance.Value = "0";
                    Expect(!openBuildingPlanningMeasureOptionsWindow.TryGetOptions(out _), "a search distance of 0 was accepted");
                    Expect(held.MaxSearchDistance == 250, "a refused read changed the search distance");

                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_CellSizes.Value = "ten";
                    Expect(!openBuildingPlanningMeasureOptionsWindow.TryGetOptions(out _), "a cell size that is not a number was accepted");

                    openBuildingPlanningMeasureOptionsWindow.Button_Defaults.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    openBuildingPlanningMeasureOptionsWindow.RadioButton_BoundingBox.IsChecked = true;
                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_X1.Value = "629000";
                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_Y1.Value = "519000";
                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_X2.Value = "631000";
                    openBuildingPlanningMeasureOptionsWindow.TextBoxControl_Y2.Value = "521000";

                    Expect(openBuildingPlanningMeasureOptionsWindow.TryGetOptions(out string? message_Box) && message_Box is null, $"a valid box read was refused: {message_Box}");
                    Expect(held.CellSizes is HashSet<int> cellSizes_Default && cellSizes_Default.SetEquals([100, 250, 500, 1000]) && held.MaxSearchDistance == 500, "Defaults did not put the measures back");
                    Expect(held.CountyIds is null && held.BoundingBox2D is BoundingBox2D boundingBox2D && boundingBox2D.Min.X == 629000, "the box scope was not stored in place of the county list");
                }
                finally
                {
                    CultureInfo.CurrentCulture = cultureInfo_Current;
                }
            });

            void Expect(bool condition, string failure)
            {
                if (!condition)
                {
                    failures.Add(failure);
                }
            }

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        /// <summary>
        /// Verifies that the settings of the planning measure window survive the settings file: what Export reads serializes to one file, and a window opened without options filled from it reads the same settings out again through OK.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureOptionsWindow_SettingsRoundTrip()
        {
            PostgreSQLOpenBuildingPlanningMeasureTaskOptions postgreSQLOpenBuildingPlanningMeasureTaskOptions = new()
            {
                DatasetKeys = ["bdot10k", "osm"],
                CountyIds = [1001, 1003],
                CellSizes = [1000],
                MinAreas = [20],
                MaxSearchDistance = 250,
                Persist = false,
            };

            List<string> failures = [];
            string? json = null;
            string? json_AfterImport = null;
            PostgreSQLOpenBuildingPlanningMeasureTaskOptions? postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read = null;

            Exception? exception = RunSTA(() =>
            {
                OpenBuildingPlanningMeasureOptionsWindow openBuildingPlanningMeasureOptionsWindow = new(postgreSQLOpenBuildingPlanningMeasureTaskOptions, OpenBuildingImportOptionsWindowCounties(5));

                if (!openBuildingPlanningMeasureOptionsWindow.TryReadOptions(false, out PostgreSQLOpenBuildingPlanningMeasureTaskOptions? postgreSQLOpenBuildingPlanningMeasureTaskOptions_Exported, out string? message_Export) || postgreSQLOpenBuildingPlanningMeasureTaskOptions_Exported is null)
                {
                    failures.Add($"the export was refused: {message_Export}");
                    return;
                }

                json = Core.Convert.ToSystem_String(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Exported);

                if (OpenBuildingPlanningMeasureOptionsWindow.TryReadSettings(json, out string? message_Read) is not PostgreSQLOpenBuildingPlanningMeasureTaskOptions postgreSQLOpenBuildingPlanningMeasureTaskOptions_Imported)
                {
                    failures.Add($"the exported file was refused: {message_Read}");
                    return;
                }

                OpenBuildingPlanningMeasureOptionsWindow openBuildingPlanningMeasureOptionsWindow_Imported = new(null, OpenBuildingImportOptionsWindowCounties(5));
                openBuildingPlanningMeasureOptionsWindow_Imported.SetControls(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Imported);

                if (!openBuildingPlanningMeasureOptionsWindow_Imported.TryGetOptions(out string? message_Accepted))
                {
                    failures.Add($"the imported settings were refused by OK: {message_Accepted}");
                    return;
                }

                postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read = openBuildingPlanningMeasureOptionsWindow_Imported.PostgreSQLOpenBuildingPlanningMeasureTaskOptions;
                json_AfterImport = Core.Convert.ToSystem_String(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read);
            });

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
            Assert.NotNull(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read);
            Assert.Equal(json, json_AfterImport);
            Assert.True(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read.DatasetKeys!.SetEquals(["bdot10k", "osm"]));
            Assert.True(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read.CountyIds!.SetEquals([1001, 1003]));
            Assert.True(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read.CellSizes!.SetEquals([1000]));
            Assert.True(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read.MinAreas!.SetEquals([20]));
            Assert.Equal(250, postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read.MaxSearchDistance);
            Assert.False(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read.Persist);
            Assert.Null(postgreSQLOpenBuildingPlanningMeasureTaskOptions_Read.BoundingBox2D);
        }

        /// <summary>
        /// Verifies the edges of the settings file: an unfinished window exports (no scope, no dataset as an empty set), what does not read as numbers and a half-filled box are refused, an out-of-range value exports and is refused by OK, and the file read accepts only one settings object of this window.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureOptionsWindow_SettingsRefusals()
        {
            List<string> failures = [];

            Exception? exception = RunSTA(() =>
            {
                OpenBuildingPlanningMeasureOptionsWindow openBuildingPlanningMeasureOptionsWindow = new(null, OpenBuildingImportOptionsWindowCounties(5));

                Expect(openBuildingPlanningMeasureOptionsWindow.TryReadOptions(false, out PostgreSQLOpenBuildingPlanningMeasureTaskOptions? postgreSQLOpenBuildingPlanningMeasureTaskOptions_NoScope, out string? message_NoScope), $"an unscoped export was refused: {message_NoScope}");
                Expect(postgreSQLOpenBuildingPlanningMeasureTaskOptions_NoScope?.CountyIds is null && postgreSQLOpenBuildingPlanningMeasureTaskOptions_NoScope?.BoundingBox2D is null, "an empty scope was written as a scope");

                foreach (CheckBox checkBox in new CheckBox[] { openBuildingPlanningMeasureOptionsWindow.CheckBox_BDOT10k, openBuildingPlanningMeasureOptionsWindow.CheckBox_EUBUCCO, openBuildingPlanningMeasureOptionsWindow.CheckBox_Overture, openBuildingPlanningMeasureOptionsWindow.CheckBox_OSM, openBuildingPlanningMeasureOptionsWindow.CheckBox_DBSM, openBuildingPlanningMeasureOptionsWindow.CheckBox_Microsoft })
                {
                    checkBox.IsChecked = false;
                }

                Expect(openBuildingPlanningMeasureOptionsWindow.TryReadOptions(false, out PostgreSQLOpenBuildingPlanningMeasureTaskOptions? postgreSQLOpenBuildingPlanningMeasureTaskOptions_NoDataset, out _) && postgreSQLOpenBuildingPlanningMeasureTaskOptions_NoDataset?.DatasetKeys?.Count == 0, "no dataset checked was not written as an empty set");

                openBuildingPlanningMeasureOptionsWindow.TextBoxControl_MinAreas.Value = "-1";
                Expect(openBuildingPlanningMeasureOptionsWindow.TryReadOptions(false, out _, out _), "an out-of-range minimum area was not exported");
                openBuildingPlanningMeasureOptionsWindow.CheckBox_OSM.IsChecked = true;
                openBuildingPlanningMeasureOptionsWindow.ListBoxControl_Counties.SelectItems<AdministrativeAreal2DReference>(x => x.Id == 1001);
                Expect(!openBuildingPlanningMeasureOptionsWindow.TryGetOptions(out string? message_Range) && message_Range is not null, "OK accepted a negative minimum area");

                openBuildingPlanningMeasureOptionsWindow.TextBoxControl_MinAreas.Value = "small";
                Expect(!openBuildingPlanningMeasureOptionsWindow.TryReadOptions(false, out _, out string? message_Text) && message_Text is not null, "a minimum area that is not a number was exported");
                openBuildingPlanningMeasureOptionsWindow.TextBoxControl_MinAreas.Value = "0";

                openBuildingPlanningMeasureOptionsWindow.RadioButton_BoundingBox.IsChecked = true;
                openBuildingPlanningMeasureOptionsWindow.TextBoxControl_X1.Value = "629000";
                Expect(!openBuildingPlanningMeasureOptionsWindow.TryReadOptions(false, out _, out string? message_HalfBox) && message_HalfBox is not null && message_HalfBox.Contains("four coordinates", StringComparison.Ordinal), "a half-filled box was exported");
            });

            void Expect(bool condition, string failure)
            {
                if (!condition)
                {
                    failures.Add(failure);
                }
            }

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

            string? json_Self = Core.Convert.ToSystem_String(new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [1001] });
            string? json_Foreign = Core.Convert.ToSystem_String(new PostgreSQLOpenBuildingMatchTaskOptions());

            Assert.NotNull(OpenBuildingPlanningMeasureOptionsWindow.TryReadSettings(json_Self, out string? message_Self));
            Assert.Null(message_Self);
            Assert.Null(OpenBuildingPlanningMeasureOptionsWindow.TryReadSettings(json_Foreign, out _));
            Assert.Null(OpenBuildingPlanningMeasureOptionsWindow.TryReadSettings("this is not JSON", out _));
            Assert.Null(OpenBuildingPlanningMeasureOptionsWindow.TryReadSettings($"[{json_Self},{json_Self}]", out _));
        }

        /// <summary>
        /// Verifies the layout of the planning measure window without the host, at its opening and minimum size, for both scopes: no control clipped, no caption cut short, the county list showing at least 25 rows at the default size.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureOptionsWindow_Layout()
        {
            List<string> failures = [];

            Exception? exception = RunSTA(() =>
            {
                OpenBuildingPlanningMeasureOptionsWindow openBuildingPlanningMeasureOptionsWindow = new(null, OpenBuildingImportOptionsWindowCounties(60));

                if (openBuildingPlanningMeasureOptionsWindow.Content is not FrameworkElement root)
                {
                    failures.Add($"{nameof(OpenBuildingPlanningMeasureOptionsWindow)}: no content");
                    return;
                }

                openBuildingPlanningMeasureOptionsWindow.Content = null;

                Size size_Default = new(openBuildingPlanningMeasureOptionsWindow.Width - 16, openBuildingPlanningMeasureOptionsWindow.Height - 39);
                Size size_Min = new(openBuildingPlanningMeasureOptionsWindow.MinWidth - 16, openBuildingPlanningMeasureOptionsWindow.MinHeight - 39);

                root.Measure(size_Default);
                root.Arrange(new Rect(size_Default));
                root.UpdateLayout();

                ListBox? listBox = OpenBuildingImportOptionsWindowListBox(openBuildingPlanningMeasureOptionsWindow.ListBoxControl_Counties);
                if (listBox is null)
                {
                    failures.Add($"{nameof(OpenBuildingPlanningMeasureOptionsWindow)}: the county list holds no list box to measure");
                    return;
                }

                OpenBuildingImportOptionsWindowLayoutFailures(nameof(OpenBuildingPlanningMeasureOptionsWindow), size_Default, root, true, listBox, openBuildingPlanningMeasureOptionsWindow.Grid_CountyScope, 25, failures);
                OpenBuildingImportOptionsWindowLayoutFailures(nameof(OpenBuildingPlanningMeasureOptionsWindow), size_Min, root, true, listBox, openBuildingPlanningMeasureOptionsWindow.Grid_CountyScope, 0, failures);

                Rect rect_Export = openBuildingPlanningMeasureOptionsWindow.Button_ExportSettings.TransformToAncestor(root).TransformBounds(new Rect(openBuildingPlanningMeasureOptionsWindow.Button_ExportSettings.RenderSize));
                Rect rect_OK = openBuildingPlanningMeasureOptionsWindow.Button_OK.TransformToAncestor(root).TransformBounds(new Rect(openBuildingPlanningMeasureOptionsWindow.Button_OK.RenderSize));
                if (rect_Export.Right > rect_OK.Left)
                {
                    failures.Add($"{nameof(OpenBuildingPlanningMeasureOptionsWindow)}: the settings buttons run into OK");
                }

                openBuildingPlanningMeasureOptionsWindow.RadioButton_BoundingBox.IsChecked = true;
                OpenBuildingImportOptionsWindowLayoutFailures(nameof(OpenBuildingPlanningMeasureOptionsWindow), size_Default, root, false, listBox, openBuildingPlanningMeasureOptionsWindow.StackPanel_BoundingBox, 0, failures);
                OpenBuildingImportOptionsWindowLayoutFailures(nameof(OpenBuildingPlanningMeasureOptionsWindow), size_Min, root, false, listBox, openBuildingPlanningMeasureOptionsWindow.StackPanel_BoundingBox, 0, failures);
            });

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
    }
}
