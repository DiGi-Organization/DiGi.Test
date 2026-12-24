using DiGi.Node.Classes;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Windows;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Every setting of the file has a row with its range and default; the two battery rows only with a battery and the two idle rows only while "Only when idle" is on.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_HasEverySettingWithRangeAndDefault()
        {
            RunSta(() =>
            {
                SettingsWindow settingsWindow = new(new NodeSettingOptions(), true, null);
                foreach (PropertyInfo propertyInfo in SettingProperties())
                {
                    Named<FrameworkElement>(settingsWindow, "Panel_" + propertyInfo.Name);
                    Named<Button>(settingsWindow, "Button_Reset_" + propertyInfo.Name);
                }

                foreach (NodeSettingDefinition nodeSettingDefinition in DiGi.Node.Create.NodeSettingDefinitions().Where(x => SettingProperties().Any(y => y.Name == x.Key) && x.Unit != "switch"))
                {
                    string expected = $"{nodeSettingDefinition.Minimum} to {nodeSettingDefinition.Maximum}, default {nodeSettingDefinition.DefaultValue}";
                    StackPanel stackPanel = Named<StackPanel>(settingsWindow, "Panel_" + nodeSettingDefinition.Key);
                    Assert.Contains(stackPanel.Children.OfType<TextBlock>(), x => x.Text.StartsWith(expected, StringComparison.Ordinal));
                }

                Assert.Equal(Visibility.Collapsed, Named<FrameworkElement>(settingsWindow, "Panel_IdleMinutes").Visibility);
                Assert.Equal(Visibility.Collapsed, Named<FrameworkElement>(settingsWindow, "Panel_InUseCpuPercent").Visibility);
                Named<CheckBox>(settingsWindow, "CheckBox_OnlyWhenIdle").IsChecked = true;
                Assert.Equal(Visibility.Visible, Named<FrameworkElement>(settingsWindow, "Panel_IdleMinutes").Visibility);
                Assert.Equal(Visibility.Visible, Named<FrameworkElement>(settingsWindow, "Panel_InUseCpuPercent").Visibility);

                SettingsWindow settingsWindow_Desktop = new(null, false, null);
                Assert.Null(settingsWindow_Desktop.FindName("Panel_RunOnBattery"));
                Assert.Null(settingsWindow_Desktop.FindName("Panel_StopOnBatteryPercent"));

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// The two cache sizes, which are read now, no longer say that they have no effect; a setting nothing reads yet does.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_OnlyUnusedSettingsSayTheyHaveNoEffect()
        {
            RunSta(() =>
            {
                SettingsWindow settingsWindow = new(new NodeSettingOptions(), false, null);
                foreach ((string key, bool noEffect) in new[] { ("PackageCacheGiB", false), ("ArtifactCacheGiB", false), ("AcceptSharedJobs", true), ("MaxDataDiskGiB", false), ("MinFreeDiskGiB", false) })
                {
                    Assert.Equal(noEffect, Named<StackPanel>(settingsWindow, "Panel_" + key).Children.OfType<TextBlock>().Any(x => x.Text.Contains("Has no effect yet.", StringComparison.Ordinal)));
                }

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// "Reset to default" on every row and Save give the default of every setting.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_ResetToDefaultGivesTheDefaults()
        {
            RunSta(() =>
            {
                string directory = NewNodeDirectory();
                try
                {
                    string path = Path.Combine(directory, "settings.json");
                    NodeSettingOptions nodeSettingOptions = new()
                    {
                        DisplayName = "Studio",
                        StartWithWindows = false,
                        MaxCpuPercent = 80,
                        MaxMemoryPercent = 70,
                        MinFreeMemoryGiB = 8,
                        MaxDataDiskGiB = 100,
                        MinFreeDiskGiB = 30,
                        PackageCacheGiB = 10,
                        ArtifactCacheGiB = 20,
                        MaxConcurrentJobs = 4,
                        OnlyWhenIdle = true,
                        IdleMinutes = 10,
                        InUseCpuPercent = 20,
                        Paused = true,
                        AutoApproveOwnScripts = true,
                        AcceptSharedJobs = true,
                        OwnerJobsFirst = false,
                        RunOnBattery = true,
                        StopOnBatteryPercent = 40,
                        KeepAwakeWhileRunning = false,
                        UpdateWhenIdle = true,
                        QuietWhileWorking = true,
                        LogDays = 30
                    };
                    MainWindow mainWindow = new();
                    mainWindow.SetData(nodeSettingOptions, path, false);
                    mainWindow.SetSpecification(new NodeSpecification(null, 65536, null, 200, null, 26100, null, null, true, null));

                    SettingsWindow settingsWindow = mainWindow.CreateSettingsWindow();
                    foreach (PropertyInfo propertyInfo in SettingProperties())
                    {
                        Click(settingsWindow, "Button_Reset_" + propertyInfo.Name);
                    }

                    Assert.True(settingsWindow.Save());

                    NodeSettingOptions nodeSettingOptions_Read = DiGi.Node.UI.Create.NodeSettingOptions(path);
                    NodeSettingOptions nodeSettingOptions_Default = new();
                    Assert.All(SettingProperties(), x => Assert.Equal(x.GetValue(nodeSettingOptions_Default), x.GetValue(nodeSettingOptions_Read)));

                    mainWindow.Close();
                }
                finally
                {
                    Directory.Delete(directory, true);
                }

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// "Reset to default" can be clicked only while the value of its row is not the default.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_ResetIsEnabledOnlyAwayFromTheDefault()
        {
            RunSta(() =>
            {
                SettingsWindow settingsWindow = new(new NodeSettingOptions() { MaxCpuPercent = 60, Paused = true }, true, null);
                foreach (PropertyInfo propertyInfo in SettingProperties())
                {
                    Assert.Equal(propertyInfo.Name is "MaxCpuPercent" or "Paused", Named<Button>(settingsWindow, "Button_Reset_" + propertyInfo.Name).IsEnabled);
                }

                Click(settingsWindow, "Button_Reset_MaxCpuPercent");
                Click(settingsWindow, "Button_Reset_Paused");
                Named<TextBox>(settingsWindow, "TextBox_DisplayName").Text = "Studio";
                Named<CheckBox>(settingsWindow, "CheckBox_StartWithWindows").IsChecked = false;

                Assert.False(Named<Button>(settingsWindow, "Button_Reset_MaxCpuPercent").IsEnabled);
                Assert.False(Named<Button>(settingsWindow, "Button_Reset_Paused").IsEnabled);
                Assert.True(Named<Button>(settingsWindow, "Button_Reset_DisplayName").IsEnabled);
                Assert.True(Named<Button>(settingsWindow, "Button_Reset_StartWithWindows").IsEnabled);

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// The palette for a contrast theme of Windows replaces every colour of the DiGi theme and adds none.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_ContrastPaletteHasEveryColour()
        {
            RunSta(() =>
            {
                SettingsWindow settingsWindow = new(null, false, null);
                ResourceDictionary resourceDictionary = new() { Source = new Uri(DiGi.Node.UI.Constants.ResourceName.HighContrast, UriKind.Relative) };

                List<string> keys = [.. settingsWindow.Resources.MergedDictionaries[0].Keys.OfType<string>().Where(x => x.StartsWith("SolidColorBrush_", StringComparison.Ordinal)).Order()];
                Assert.NotEmpty(keys);
                Assert.Equal(keys, resourceDictionary.Keys.OfType<string>().Order());

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// A refused change writes nothing, and the window names the values that disagree by their labels.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_RefusalWritesNothingAndNamesTheValues()
        {
            RunSta(() =>
            {
                string directory = NewNodeDirectory();
                try
                {
                    string path = Path.Combine(directory, "settings.json");
                    Assert.True(new NodeSettingOptions() { MaxCpuPercent = 60 }.Write(path));
                    string content = File.ReadAllText(path);

                    MainWindow mainWindow = new();
                    mainWindow.SetData(DiGi.Node.UI.Create.NodeSettingOptions(path), path, false);
                    int changes = 0;
                    mainWindow.NodeSettingOptionsChanged += (s, e) => changes++;

                    Refused([("MaxCpuPercent", "91")], "Processor share for all jobs", "91", "10 to 90");
                    Refused([("PackageCacheGiB", "25"), ("ArtifactCacheGiB", "26")], "Cache for scripts and tools", "Cache for input files", "Disk space for caches and job folders", "25", "26", "50");
                    Refused([("InUseCpuPercent", "40"), ("MaxCpuPercent", "30")], "Processor share while somebody uses the PC", "Processor share for all jobs", "40", "30", "Only when idle");
                    Refused([("LogDays", "a week")], "Keep the log files for", "a week");
                    Refused([("LogDays", "")], "Keep the log files for");

                    // A good value beside a bad one is not saved either.
                    Refused([("MaxMemoryPercent", "70"), ("LogDays", "6")], "Keep the log files for", "6", "7 to 90");

                    Assert.Equal(0, changes);
                    Assert.Equal(60, mainWindow.NodeSettingOptions.MaxCpuPercent);
                    Assert.Equal(60, mainWindow.NodeSettingOptions.MaxMemoryPercent);

                    mainWindow.Close();

                    void Refused((string Key, string Text)[] values, params string[] expected)
                    {
                        SettingsWindow settingsWindow = mainWindow.CreateSettingsWindow();
                        foreach ((string key, string text) in values)
                        {
                            Named<TextBox>(settingsWindow, "TextBox_" + key).Text = text;
                        }

                        Assert.False(settingsWindow.Save());
                        Assert.Equal(content, File.ReadAllText(path));
                        string error = ShownText(settingsWindow, "TextBlock_Error")!;
                        Assert.EndsWith("Nothing was saved.", error);
                        Assert.All(expected, x => Assert.Contains(x, error));
                    }
                }
                finally
                {
                    Directory.Delete(directory, true);
                }

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// Save writes only what the user changed: a change made elsewhere while the window is open stays, a battery setting that is not shown stays, and an unchanged window writes nothing.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_SaveWritesOnlyWhatChanged()
        {
            RunSta(() =>
            {
                string directory = NewNodeDirectory();
                try
                {
                    string path = Path.Combine(directory, "settings.json");
                    MainWindow mainWindow = new();
                    mainWindow.SetData(new NodeSettingOptions() { RunOnBattery = true }, path, false);

                    SettingsWindow settingsWindow = mainWindow.CreateSettingsWindow();
                    Assert.True(settingsWindow.Save());
                    Assert.False(File.Exists(path));

                    // Paused from the tray menu meanwhile.
                    Assert.True(mainWindow.Apply(x => x.Paused = true));
                    Named<TextBox>(settingsWindow, "TextBox_LogDays").Text = "90";
                    Named<TextBox>(settingsWindow, "TextBox_DisplayName").Text = "  Studio  ";

                    Assert.True(settingsWindow.Save());
                    Assert.Null(ShownText(settingsWindow, "TextBlock_Error"));

                    NodeSettingOptions nodeSettingOptions = DiGi.Node.UI.Create.NodeSettingOptions(path);
                    Assert.Equal(90, nodeSettingOptions.LogDays);
                    Assert.Equal("Studio", nodeSettingOptions.DisplayName);
                    Assert.True(nodeSettingOptions.Paused);
                    Assert.True(nodeSettingOptions.RunOnBattery);

                    mainWindow.Close();
                }
                finally
                {
                    Directory.Delete(directory, true);
                }

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// The entered texts are taken by the name of the setting; the machine's own name returns to the Windows name, an unknown name or a broken text is an error.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_TextsAreRead()
        {
            NodeSettingOptions nodeSettingOptions = new() { DisplayName = "Studio" };

            Assert.True(nodeSettingOptions.TrySet([new("DisplayName", Environment.MachineName), new("QuietWhileWorking", "True"), new("LogDays", " 7 ")], out List<string> errors));
            Assert.Empty(errors);
            Assert.Null(nodeSettingOptions.DisplayName);
            Assert.True(nodeSettingOptions.QuietWhileWorking);
            Assert.Equal(7, nodeSettingOptions.LogDays);
            Assert.Equal("7", DiGi.Node.UI.Query.NodeSettingValue(nodeSettingOptions, "LogDays"));
            Assert.Null(DiGi.Node.UI.Query.NodeSettingValue(nodeSettingOptions, "Nothing"));

            Assert.False(nodeSettingOptions.TrySet([new("Nothing", "1"), new("LogDays", "7.5"), new("Paused", "yes")], out errors));
            Assert.Equal(3, errors.Count);
            Assert.Equal(7, nodeSettingOptions.LogDays);
            Assert.False(nodeSettingOptions.Paused);
        }

        /// <summary>
        /// A settings file whose values disagree with each other is replaced by the defaults.
        /// </summary>
        [Fact]
        public void NodeSettingsWindow_FileThatBreaksARuleBetweenValuesGivesDefaults()
        {
            string directory = NewNodeDirectory();
            try
            {
                string path = Path.Combine(directory, "settings.json");
                File.WriteAllText(path, "{\"PackageCacheGiB\": 30, \"ArtifactCacheGiB\": 30, \"AcceptSharedJobs\": true}");

                NodeSettingOptions nodeSettingOptions = DiGi.Node.UI.Create.NodeSettingOptions(path);

                Assert.Equal(new NodeSettingOptions().PackageCacheGiB, nodeSettingOptions.PackageCacheGiB);
                Assert.False(nodeSettingOptions.AcceptSharedJobs);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        private static List<PropertyInfo> SettingProperties()
        {
            return [.. typeof(NodeSettingOptions).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).Where(x => x.CanWrite)];
        }
    }
}
