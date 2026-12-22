using DiGi.Node.UI.Classes;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a valid change is written to the settings file, that the file holds the change and that the given instance keeps its old value.
        /// </summary>
        [Fact]
        public void NodeTrayModify_TryUpdate_ValidChange()
        {
            string directoryPath = Path.Combine(Path.GetTempPath(), "DiGi.Node.UI.xUnit_" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(directoryPath);
                string filePath = Path.Combine(directoryPath, "settings.json");

                NodeSettingOptions nodeSettingOptions = new();
                bool result = DiGi.Node.UI.Modify.TryUpdate(nodeSettingOptions, x => x.MaxCpuPercent = 42, filePath, out NodeSettingOptions? nodeSettingOptions_Updated, out List<string> errors);

                Assert.True(result);
                Assert.Empty(errors);
                Assert.NotNull(nodeSettingOptions_Updated);
                Assert.NotSame(nodeSettingOptions, nodeSettingOptions_Updated);
                Assert.Equal(42, nodeSettingOptions_Updated!.MaxCpuPercent);
                Assert.Equal(75, nodeSettingOptions.MaxCpuPercent);
                Assert.True(File.Exists(filePath));

                NodeSettingOptions? nodeSettingOptions_Read = DiGi.Node.UI.Create.NodeSettingOptions(filePath);

                Assert.NotNull(nodeSettingOptions_Read);
                Assert.Equal(42, nodeSettingOptions_Read!.MaxCpuPercent);
            }
            finally
            {
                if (Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }

        /// <summary>
        /// Verifies that a change breaking a rule is refused: nothing is returned, the errors say why and no file is written.
        /// </summary>
        [Fact]
        public void NodeTrayModify_TryUpdate_RuleBroken()
        {
            string directoryPath = Path.Combine(Path.GetTempPath(), "DiGi.Node.UI.xUnit_" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(directoryPath);
                string filePath = Path.Combine(directoryPath, "settings.json");

                NodeSettingOptions nodeSettingOptions = new();
                bool result = DiGi.Node.UI.Modify.TryUpdate(nodeSettingOptions, x => x.MaxCpuPercent = 99, filePath, out NodeSettingOptions? nodeSettingOptions_Updated, out List<string> errors);

                Assert.False(result);
                Assert.Null(nodeSettingOptions_Updated);
                Assert.NotEmpty(errors);
                Assert.Equal(75, nodeSettingOptions.MaxCpuPercent);
                Assert.False(File.Exists(filePath));
            }
            finally
            {
                if (Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }

        /// <summary>
        /// Verifies that null settings or a null change are refused with an error and that no file is written.
        /// </summary>
        [Fact]
        public void NodeTrayModify_TryUpdate_NullInput()
        {
            string directoryPath = Path.Combine(Path.GetTempPath(), "DiGi.Node.UI.xUnit_" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(directoryPath);
                string filePath = Path.Combine(directoryPath, "settings.json");

                NodeSettingOptions? nodeSettingOptions_Null = null;
                bool resultWithoutSettings = DiGi.Node.UI.Modify.TryUpdate(nodeSettingOptions_Null, x => x.MaxCpuPercent = 42, filePath, out NodeSettingOptions? nodeSettingOptions_UpdatedWithoutSettings, out List<string> errorsWithoutSettings);

                Assert.False(resultWithoutSettings);
                Assert.Null(nodeSettingOptions_UpdatedWithoutSettings);
                Assert.NotEmpty(errorsWithoutSettings);

                NodeSettingOptions nodeSettingOptions = new();
                Action<NodeSettingOptions>? action_Null = null;
                bool resultWithoutAction = DiGi.Node.UI.Modify.TryUpdate(nodeSettingOptions, action_Null, filePath, out NodeSettingOptions? nodeSettingOptions_UpdatedWithoutAction, out List<string> errorsWithoutAction);

                Assert.False(resultWithoutAction);
                Assert.Null(nodeSettingOptions_UpdatedWithoutAction);
                Assert.NotEmpty(errorsWithoutAction);
                Assert.False(File.Exists(filePath));
            }
            finally
            {
                if (Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }

        /// <summary>
        /// Verifies that the Run entry of the test's own sub key is added with the quoted command, removed again by the second call and that the removal stays true; a null path or a blank name is refused.
        /// </summary>
        [Fact]
        public void NodeTrayModify_SetStartWithWindows()
        {
            string subKeyName = "Software\\DiGi.Node.UI.xUnit\\" + Guid.NewGuid().ToString("N");
            string valueName = "DiGi.Node.UI.xUnit_Test";
            string path = "C:\\Program Files\\x y\\a.exe";
            string expectedCommand = "\"C:\\Program Files\\x y\\a.exe\" --autostart";

            try
            {
                Assert.True(DiGi.Node.UI.Modify.SetStartWithWindows(true, path, subKeyName, valueName));

                using (RegistryKey? registryKey = Registry.CurrentUser.OpenSubKey(subKeyName))
                {
                    Assert.NotNull(registryKey);
                    Assert.Equal(expectedCommand, registryKey?.GetValue(valueName) as string);
                }

                Assert.True(DiGi.Node.UI.Modify.SetStartWithWindows(false, path, subKeyName, valueName));

                using (RegistryKey? registryKey = Registry.CurrentUser.OpenSubKey(subKeyName))
                {
                    Assert.Null(registryKey?.GetValue(valueName) as string);
                }

                Assert.True(DiGi.Node.UI.Modify.SetStartWithWindows(false, path, subKeyName, valueName));

                Assert.False(DiGi.Node.UI.Modify.SetStartWithWindows(true, null, subKeyName, valueName));

                using (RegistryKey? registryKey = Registry.CurrentUser.OpenSubKey(subKeyName))
                {
                    Assert.Null(registryKey?.GetValue(valueName) as string);
                }

                Assert.False(DiGi.Node.UI.Modify.SetStartWithWindows(true, path, null, valueName));
                Assert.False(DiGi.Node.UI.Modify.SetStartWithWindows(true, path, "", valueName));
                Assert.False(DiGi.Node.UI.Modify.SetStartWithWindows(true, path, " ", valueName));
                Assert.False(DiGi.Node.UI.Modify.SetStartWithWindows(true, path, subKeyName, null));
                Assert.False(DiGi.Node.UI.Modify.SetStartWithWindows(true, path, subKeyName, ""));
                Assert.False(DiGi.Node.UI.Modify.SetStartWithWindows(true, path, subKeyName, " "));
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(subKeyName, false);

                // The shared parent key is removed too once no run holds anything under it.
                bool empty;
                using (RegistryKey? registryKey = Registry.CurrentUser.OpenSubKey("Software\\DiGi.Node.UI.xUnit"))
                {
                    empty = registryKey is not null && registryKey.SubKeyCount == 0 && registryKey.ValueCount == 0;
                }

                if (empty)
                {
                    Registry.CurrentUser.DeleteSubKey("Software\\DiGi.Node.UI.xUnit", false);
                }
            }
        }
    }
}