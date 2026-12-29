using System.Xml.Linq;
using System.Xml.Serialization;

namespace TorpediaElectricalOverhaul.Automation.Tests;

public sealed class SaveDataTests
{
    [Test]
    public async Task Rules_of_a_newer_version_are_written_back_as_they_were_read()
    {
        const string xml = """<ServerData><Rules Version="99"><Rule Id="a" New="1"><Later Value="2" /></Rule></Rules></ServerData>""";
        XmlSerializer serializer = new(typeof(ServerData));

        var data = (ServerData)serializer.Deserialize(new StringReader(xml))!;
        StringWriter written = new();
        serializer.Serialize(written, data);

        await Assert.That(XElement.Parse(written.ToString()).Element("Rules")!.ToString(SaveOptions.DisableFormatting))
            .IsEqualTo(XElement.Parse(xml).Element("Rules")!.ToString(SaveOptions.DisableFormatting));
    }
}
