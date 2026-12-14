using System.IO;
using System.Reflection;
using System.Xml;

namespace DiGi.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Asserts that the IIS request-filtering ceiling committed in <c>files/web.config</c> is strictly above
        /// <see cref="Constants.Default.View3DMaxUploadBytes"/>, so an upload over the application limit reaches the
        /// application and is refused by <c>View3DController.PostGLBAsync</c> with its own message instead of IIS's
        /// generic text.
        /// <para>The two were equal (52428800) and IIS always answered first: on 2026-12-14 a 51.1 MB upload to the
        /// deployed host returned "The page was not displayed because the request entity is too large." rather than
        /// "The files exceed the upload limit of 50 MB." (DiGi.WebAPI.UI#7).</para>
        /// <para>The ceiling is read from the committed file, not from a deployed copy, so a value raised only on the
        /// server fails here too.</para>
        /// </summary>
        [Fact]
        public void MaxAllowedContentLength_AboveView3DMaxUploadBytes()
        {
            string? directory_Files = Core.xUnit.Query.FilesDirectory(Assembly.GetExecutingAssembly());
            Assert.False(string.IsNullOrWhiteSpace(directory_Files));

            DirectoryInfo? directoryInfo_Workspace = Directory.GetParent(directory_Files!)?.Parent;
            Assert.NotNull(directoryInfo_Workspace);

            string path_WebConfig = Path.Combine(directoryInfo_Workspace!.FullName, "DiGi.WebAPI.UI", "files", "web.config");
            Assert.True(File.Exists(path_WebConfig), $"The committed IIS configuration was not found at '{path_WebConfig}'.");

            XmlDocument xmlDocument = new();
            xmlDocument.Load(path_WebConfig);

            XmlNode? xmlNode = xmlDocument.SelectSingleNode("//requestLimits");
            Assert.NotNull(xmlNode);

            XmlAttribute? xmlAttribute = xmlNode!.Attributes?["maxAllowedContentLength"];
            Assert.NotNull(xmlAttribute);

            Assert.True(ulong.TryParse(xmlAttribute!.Value, out ulong maxAllowedContentLength), $"maxAllowedContentLength '{xmlAttribute.Value}' is not a byte count.");

            Assert.True(maxAllowedContentLength > (ulong)Constants.Default.View3DMaxUploadBytes, $"files/web.config caps the request body at {maxAllowedContentLength} bytes, which is not above the application limit of {Constants.Default.View3DMaxUploadBytes} bytes. IIS would answer the 413 before View3DController.PostGLBAsync sees the request.");
        }
    }
}
