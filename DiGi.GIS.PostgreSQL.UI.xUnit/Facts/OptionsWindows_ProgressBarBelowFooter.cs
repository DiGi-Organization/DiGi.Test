using DiGi.GIS.PostgreSQL.UI.Windows;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Size = System.Windows.Size;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the coverage progress bar of the acquisition backfill window, once shown, lies below the footer buttons rather than over the Import/Export settings buttons.
        /// </summary>
        [Fact]
        public void PostgreSQLOrtoDatasAcquisitionUpdateOptionsWindow_ProgressBarBelowFooter()
        {
            List<string> failures = [];

            Exception? exception = RunSTA(() =>
            {
                PostgreSQLOrtoDatasAcquisitionUpdateOptionsWindow postgreSQLOrtoDatasAcquisitionUpdateOptionsWindow = new(null, OpenBuildingImportOptionsWindowCounties(60));

                OptionsWindowProgressBarFailures(nameof(PostgreSQLOrtoDatasAcquisitionUpdateOptionsWindow), postgreSQLOrtoDatasAcquisitionUpdateOptionsWindow, postgreSQLOrtoDatasAcquisitionUpdateOptionsWindow.ProgressBar_Coverage, [postgreSQLOrtoDatasAcquisitionUpdateOptionsWindow.Button_ImportSettings, postgreSQLOrtoDatasAcquisitionUpdateOptionsWindow.Button_ExportSettings, postgreSQLOrtoDatasAcquisitionUpdateOptionsWindow.Button_OK, postgreSQLOrtoDatasAcquisitionUpdateOptionsWindow.Button_Cancel], failures);
            });

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        /// <summary>
        /// Verifies that the density progress bar of the TerrainPoint gap-filling window, once shown, lies below the footer buttons rather than over the Import/Export settings buttons.
        /// </summary>
        [Fact]
        public void PostgreSQLTerrainPointFillGapsOptionsWindow_ProgressBarBelowFooter()
        {
            List<string> failures = [];

            Exception? exception = RunSTA(() =>
            {
                PostgreSQLTerrainPointFillGapsOptionsWindow postgreSQLTerrainPointFillGapsOptionsWindow = new(null, OpenBuildingImportOptionsWindowCounties(60));

                OptionsWindowProgressBarFailures(nameof(PostgreSQLTerrainPointFillGapsOptionsWindow), postgreSQLTerrainPointFillGapsOptionsWindow, postgreSQLTerrainPointFillGapsOptionsWindow.ProgressBar_Density, [postgreSQLTerrainPointFillGapsOptionsWindow.Button_ImportSettings, postgreSQLTerrainPointFillGapsOptionsWindow.Button_ExportSettings, postgreSQLTerrainPointFillGapsOptionsWindow.Button_OK, postgreSQLTerrainPointFillGapsOptionsWindow.Button_Cancel], failures);
            });

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        /// <summary>
        /// Verifies that the density progress bar of the TerrainPoint update window, once shown, lies below the footer buttons rather than over the Import/Export settings buttons.
        /// </summary>
        [Fact]
        public void PostgreSQLTerrainPointUpdateOptionsWindow_ProgressBarBelowFooter()
        {
            List<string> failures = [];

            Exception? exception = RunSTA(() =>
            {
                PostgreSQLTerrainPointUpdateOptionsWindow postgreSQLTerrainPointUpdateOptionsWindow = new(null, OpenBuildingImportOptionsWindowCounties(60));

                OptionsWindowProgressBarFailures(nameof(PostgreSQLTerrainPointUpdateOptionsWindow), postgreSQLTerrainPointUpdateOptionsWindow, postgreSQLTerrainPointUpdateOptionsWindow.ProgressBar_Density, [postgreSQLTerrainPointUpdateOptionsWindow.Button_ImportSettings, postgreSQLTerrainPointUpdateOptionsWindow.Button_ExportSettings, postgreSQLTerrainPointUpdateOptionsWindow.Button_OK, postgreSQLTerrainPointUpdateOptionsWindow.Button_Cancel], failures);
            });

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        /// <summary>
        /// Verifies that the coverage progress bar of the Year Built window, once shown, lies below the pinned footer buttons rather than over the Import/Export settings buttons.
        /// </summary>
        [Fact]
        public void YearBuiltPredictionsOptionsWindow_ProgressBarBelowFooter()
        {
            List<string> failures = [];

            Exception? exception = RunSTA(() =>
            {
                YearBuiltPredictionsOptionsWindow yearBuiltPredictionsOptionsWindow = new(null, OpenBuildingImportOptionsWindowCounties(60));

                OptionsWindowProgressBarFailures(nameof(YearBuiltPredictionsOptionsWindow), yearBuiltPredictionsOptionsWindow, yearBuiltPredictionsOptionsWindow.ProgressBar_Coverage, [yearBuiltPredictionsOptionsWindow.Button_ImportSettings, yearBuiltPredictionsOptionsWindow.Button_ExportSettings, yearBuiltPredictionsOptionsWindow.Button_OK, yearBuiltPredictionsOptionsWindow.Button_Cancel], failures);
            });

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        /// <summary>
        /// Shows the progress bar of a prompt window and lays its detached content out at the default and the minimum size, failing when the bar is unsized, leaves the window, or starts above the bottom of any footer button.
        /// <para>The layout facts of these windows lay them out with the bar collapsed, which the shared walk skips, so a bar sharing the footer cell with the Import/Export settings buttons was never seen there.</para>
        /// </summary>
        /// <param name="typeName">The window type name, prefixed to every failure.</param>
        /// <param name="window">The window, whose content is detached here.</param>
        /// <param name="progressBar">The window's progress bar, made visible here.</param>
        /// <param name="buttons">The footer buttons the bar must lie below.</param>
        /// <param name="failures">The list the failures are added to.</param>
        private static void OptionsWindowProgressBarFailures(string typeName, Window window, ProgressBar progressBar, IEnumerable<FrameworkElement> buttons, List<string> failures)
        {
            if (window.Content is not FrameworkElement root)
            {
                failures.Add($"{typeName}: no content");
                return;
            }

            window.Content = null;

            progressBar.Visibility = Visibility.Visible;

            // A single-border window takes about 16 px of width and 39 px of height for its frame and caption.
            Size size_Default = new(window.Width - 16, window.Height - 39);
            Size size_Min = new(window.MinWidth - 16, window.MinHeight - 39);

            foreach (Size size in new Size[] { size_Default, size_Min })
            {
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();

                Rect rect_ProgressBar = progressBar.TransformToAncestor(root).TransformBounds(new Rect(progressBar.RenderSize));

                if (rect_ProgressBar.Width < 1 || rect_ProgressBar.Height < 1)
                {
                    failures.Add($"{typeName} at {size}: the shown progress bar is {rect_ProgressBar.Width:F0} x {rect_ProgressBar.Height:F0} px");
                    continue;
                }

                if (rect_ProgressBar.Left < -0.5 || rect_ProgressBar.Right > size.Width + 0.5 || rect_ProgressBar.Bottom > size.Height + 0.5)
                {
                    failures.Add($"{typeName} at {size}: the shown progress bar spans {rect_ProgressBar} - outside the window");
                }

                foreach (FrameworkElement button in buttons)
                {
                    Rect rect_Button = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));

                    if (rect_ProgressBar.Top < rect_Button.Bottom - 0.5)
                    {
                        failures.Add($"{typeName} at {size}: the shown progress bar starts at {rect_ProgressBar.Top:F0} px, above the bottom of {button.Name} at {rect_Button.Bottom:F0} px - it is not below the footer");
                    }
                }
            }
        }
    }
}
